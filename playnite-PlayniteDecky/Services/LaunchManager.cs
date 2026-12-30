using Playnite.SDK;
using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Services
{
    internal class ConflictException : Exception
    {
        public ConflictException(string message) : base(message) { }
    }

    /// <summary>What happens to the PC's monitors for a stream. The Deck's user picks one.</summary>
    internal static class ScreenChoice
    {
        /// <summary>The main monitor gets the Deck's resolution.</summary>
        public const string Resize = "resize";
        /// <summary>No resolution is changed.</summary>
        public const string Leave = "leave";
        /// <summary>
        /// Apollo adds a display of its own when the stream starts. Its settings are its own too: nothing here talks to it, and
        /// its web page has another kind of login than Sunshine's.
        /// </summary>
        public const string Virtual = "virtual";
    }

    /// <summary>
    /// Starts one game at a time for the Deck, finds the monitor it opens on, and points Sunshine at that monitor.
    /// </summary>
    internal class LaunchManager : IDisposable
    {
        private const string None = "none", Starting = "starting", WaitingForStream = "waitingForStream", WaitingForWindow = "waitingForWindow",
            ChoosingOnPc = "choosingOnPc", PreparingStream = "preparingStream", Ready = "ready", Stopped = "stopped", Failed = "failed";

        private static readonly ILogger Logger = LogManager.GetLogger();
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
        // Splash screens and launchers often open on another monitor before the game does. They rarely fill it.
        private static readonly TimeSpan FullscreenSettleTime = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan WindowedSettleTime = TimeSpan.FromSeconds(8);
        // A play action goes through another Playnite process, which takes a moment.
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ScreenSettleTime = TimeSpan.FromSeconds(1);
        // Some games start minimized, or minimize for a moment while they load.
        private static readonly TimeSpan MinimizedTime = TimeSpan.FromSeconds(3);
        // The main window can follow a splash screen or launcher that was taken for the game.
        private static readonly TimeSpan FocusTime = TimeSpan.FromMinutes(1);
        // A launcher may be all there is until someone presses Play in it, so the stream does not wait for the chosen window for long.
        private static readonly TimeSpan ChosenWindowTime = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ChosenFocusTime = TimeSpan.FromMinutes(10);
        // The Deck has to open Moonlight first, and Moonlight has to connect.
        private static readonly TimeSpan StreamDisplayTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan RequestMemory = TimeSpan.FromMinutes(1);

        private class Session
        {
            public string Id { get; } = Guid.NewGuid().ToString("N");
            public CancellationTokenSource Cancellation { get; } = new CancellationTokenSource();
            public string? RequestId { get; set; }
            public Guid GameId { get; set; }
            public string GameName { get; set; } = string.Empty;
            public string State { get; set; } = Starting;
            public DisplayMonitor? Monitor { get; set; }
            public MonitorMatch? Match { get; set; }
            public string? Message { get; set; }
            public string? ScreenMessage { get; set; }
            public GameFocus Focus { get; } = new GameFocus();
            /// <summary>Done once no earlier session is busy with Sunshine anymore. Cancelled if this one ends before that.</summary>
            public TaskCompletionSource<bool> Turn { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>Done once the monitor has its mode or the stream has its display, or could not get it.</summary>
            public TaskCompletionSource<bool> ScreenPrepared { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>The Deck streams while the user answers on the PC, so Sunshine must stay up.</summary>
            public bool ChoosesOnPc { get; set; }
            /// <summary>What the Deck asked for. It has to stream in the same.</summary>
            public DisplaySize? Display { get; set; }
            /// <summary>One of <see cref="ScreenChoice"/>.</summary>
            public string ScreenMode { get; set; } = ScreenChoice.Resize;
            public bool IsVirtual => ScreenMode == ScreenChoice.Virtual;
            public bool Resizes => ScreenMode == ScreenChoice.Resize && Display != null;
            public bool StreamNow { get; set; }
            public DateTime? GiveUpStartingAt { get; set; }
            /// <summary>The start that this session follows, once Playnite has reported it.</summary>
            public RunningGame? Running { get; set; }
            public bool IsOver => State == Stopped || State == Failed;
            public bool IsStarting => State != Ready && !IsOver;
        }

        /// <summary>A start that Playnite reported, whether or not the Deck asked for it. Replaced, never changed.</summary>
        private class RunningGame
        {
            /// <summary>Tells one run of a game from the next, so that a late "quit" cannot hit the wrong one.</summary>
            public string Id { get; set; } = Guid.NewGuid().ToString("N");
            public DateTime StartingAt { get; set; }
            /// <summary>The game was open before this extension, so StartingAt says nothing about it.</summary>
            public bool IsOlder { get; set; }
            public bool Started { get; set; }
            public int ProcessId { get; set; }
            public DateTime? ProcessStart { get; set; }
        }

        private readonly IPlayniteAPI _api;
        private readonly PluginSettings _settings;
        private readonly object _sync = new object();
        private readonly SemaphoreSlim _worker = new SemaphoreSlim(1, 1);
        private readonly string _dataFolder;
        private readonly ScreenMode _screen;
        private readonly GameWindowChoices _choices;
        // These can overtake the play request that they are for.
        private readonly Dictionary<string, DateTime> _cancelled = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _streamNow = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Guid, RunningGame> _running = new Dictionary<Guid, RunningGame>();
        private Session? _session;
        private static readonly MonitorMatch SunshineDown =
            new MonitorMatch(MonitorMatch.Failed, "Sunshine is not running. Start it on the PC.") { IsSunshineDown = true };
        // Sunshine did not come back from a restart. Only the session that has its turn uses this.
        private bool _isSunshineDown;

        public LaunchManager(IPlayniteAPI api, PluginSettings settings, string dataFolder)
        {
            _api = api;
            _settings = settings;
            _dataFolder = dataFolder;
            _screen = new ScreenMode(dataFolder, () => new SunshineClient(settings).IsFree);
            _screen.Recover();
            _choices = new GameWindowChoices(dataFolder);
        }

        public SessionDto GetSession()
        {
            lock (_sync) return ToDto(_session);
        }

        private SessionDto ToDto(Session? session) => new SessionDto
        {
            SessionId = session?.Id,
            RequestId = session?.RequestId,
            GameId = session?.GameId.ToString(),
            GameName = session?.GameName,
            State = session?.State ?? None,
            RunId = session?.Running?.Id,
            Monitor = session?.Monitor?.ToDto(),
            MonitorMatch = session?.Match?.Result,
            Message = session?.Message,
            // Apollo adds its display for this entry of its own. Its Desktop entry streams a real monitor.
            StreamApp = session?.IsVirtual == true && _settings.StreamApp == "Desktop" ? "Virtual Display" : _settings.StreamApp,
            Display = session?.Display,
            ScreenMode = session?.ScreenMode
        };

        public Task<PlayActionsDto> GetActions(Game game) => UiThread.Run(_api, () => PlayActions.Get(_api, game));

        public async Task<SessionDto> Play(Game game, int? actionIndex, string? requestId, DisplaySize? display, string screenMode)
        {
            if (!game.IsInstalled) throw new ArgumentException($"{game.Name} is not installed on the PC");

            var isRunning = game.IsRunning || game.IsLaunching;
            var actions = isRunning ? new PlayActionsDto() : await GetActions(game);
            if (!isRunning && !actions.ChoiceOnPc)
            {
                if (actions.Actions.Length == 0) throw new ArgumentException($"{game.Name} has no play action in Playnite");
                if (actionIndex < 0 || actionIndex >= actions.Actions.Length) throw new ArgumentException("There is no play action with that index");
            }

            var hasChoice = actions.ChoiceOnPc || actions.Actions.Length > 1;
            // An index means nothing if the list could not be made.
            var useIndex = hasChoice && !actions.ChoiceOnPc && actionIndex != null;
            var choosesOnPc = hasChoice && !useIndex;
            var session = new Session
            {
                RequestId = requestId,
                GameId = game.Id,
                GameName = game.Name,
                ChoosesOnPc = choosesOnPc,
                Display = display,
                ScreenMode = screenMode,
                // "Choosing" lets the Deck stream, so that waits until Sunshine is known to be up.
                State = game.IsRunning ? WaitingForWindow : Starting,
                GiveUpStartingAt = isRunning || choosesOnPc ? (DateTime?)null : DateTime.UtcNow + StartTimeout
            };

            lock (_sync)
            {
                if (requestId != null && IsRemembered(_cancelled, requestId))
                {
                    session.State = Failed;
                    session.Message = "Cancelled.";
                    return ToDto(session);
                }
                // The Deck repeats a request whose answer got lost.
                if (requestId != null && IsCurrent(requestId)) return ToDto(_session);
                if (_session?.IsStarting == true)
                    throw new ConflictException($"{_session.GameName} is still starting. Cancel it first.");
                session.StreamNow = requestId != null && IsRemembered(_streamNow, requestId);
                _session?.Cancellation.Cancel();
                _session = session;
            }
            Diagnostics.Note($"Play {game.Name}, action {actionIndex?.ToString() ?? "default"}, " +
                $"{(display == null ? "no resolution asked for" : display.ToString())}, screen mode {screenMode}{(isRunning ? ", already running" : "")}");

            _ = Task.Run(() => Watch(session));
            _ = Task.Run(async () =>
            {
                await PrepareScreen(session, isRunning);
                _ = _api.MainView.UIDispatcher.BeginInvoke(new Action(() => Start(session, isRunning, useIndex ? actionIndex : null)));
            });
            return GetSession();
        }

        /// <summary>Games open on the main monitor unless they were told otherwise, so that one gets the Deck's mode.</summary>
        private async Task PrepareScreen(Session session, bool isRunning)
        {
            try
            {
                if (!session.Resizes)
                {
                    // A cancelled session's change may be halfway, and this release has to come after it.
                    _screen.WaitForChange();
                    // Under the lock, this comes before a newer session's change.
                    lock (_sync)
                    {
                        if (session == _session) _screen.Release();
                    }
                    if (session.IsVirtual && !isRunning) await WaitForStreamDisplay(session);
                    return;
                }
                var display = session.Display;
                await _screen.WaitForRevert(display!.Value, session.Cancellation.Token);
                var monitor = DisplayMonitor.GetActive().FirstOrDefault(m => m.IsPrimary);
                if (monitor == null) return;
                var message = _screen.Use(monitor, display.Value, session.Cancellation.Token, out var changed);
                lock (_sync)
                {
                    session.ScreenMessage = message;
                    Diagnostics.Note($"Main monitor {monitor.DeviceName} {monitor.FriendlyName}: {message ?? (changed ? "mode changed" : "mode already right")}");
                    // It may have ended in between, without noticing this change.
                    if (session.Cancellation.IsCancellationRequested && (_session == null || _session == session || !_session.Resizes)) _screen.Release();
                }
                // Windows moves the desktop's windows around first.
                if (changed) await Task.Delay(ScreenSettleTime);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // The game can do without.
                Logger.Error(ex, "Could not prepare the screen");
            }
            finally
            {
                lock (_sync)
                {
                    if (session.State == WaitingForStream) session.State = session.Running?.Started == true ? WaitingForWindow : Starting;
                    if (session.GiveUpStartingAt != null) session.GiveUpStartingAt = DateTime.UtcNow + StartTimeout;
                }
                session.ScreenPrepared.TrySetResult(true);
            }
        }

        /// <summary>
        /// Apollo adds its display when the stream starts, and games choose a monitor when they start. So the Deck streams first,
        /// and the game waits for that display.
        /// </summary>
        private async Task WaitForStreamDisplay(Session session)
        {
            var cancellation = session.Cancellation.Token;
            // An earlier session may still be restarting Sunshine, which would end the stream.
            await session.Turn.Task;
            // Before the Deck is told to stream.
            var display = new NewDisplay(DisplayMonitor.GetActive());
            lock (_sync)
            {
                cancellation.ThrowIfCancellationRequested();
                session.State = WaitingForStream;
            }

            var deadline = DateTime.UtcNow + StreamDisplayTimeout;
            while (true)
            {
                await Task.Delay(PollInterval, cancellation);
                var isSettled = display.Update(DisplayMonitor.GetActive(), DateTime.UtcNow);
                lock (_sync)
                {
                    // Someone at the PC has started it.
                    if (session.Running != null) return;
                    if (!isSettled && !session.StreamNow && DateTime.UtcNow < deadline) continue;
                    if (!display.IsThere)
                    {
                        session.ScreenMessage = session.StreamNow
                            ? "The game started without waiting for the stream's display."
                            : "The stream added no display, so the game started without one. This screen mode needs Apollo on the PC.";
                    }
                    Diagnostics.Note(display.IsThere ? "The stream has its display" : "The stream added no display");
                    return;
                }
            }
        }

        /// <summary>Without a request ID, any session is meant.</summary>
        public SessionDto StreamNow(string? requestId)
        {
            lock (_sync)
            {
                if (requestId != null && !IsCurrent(requestId)) _streamNow[requestId] = DateTime.UtcNow;
                else if (_session != null) _session.StreamNow = true;
                return ToDto(_session);
            }
        }

        /// <summary>Without a request ID, any session is meant.</summary>
        public SessionDto Cancel(string? requestId)
        {
            lock (_sync)
            {
                if (requestId != null) _cancelled[requestId] = DateTime.UtcNow;
                if (requestId == null || IsCurrent(requestId))
                {
                    _session?.Cancellation.Cancel();
                    if (_session != null)
                    {
                        Diagnostics.Note($"The Deck let go of {_session.GameName}");
                        _screen.Release();
                    }
                    _session = null;
                }
                return ToDto(_session);
            }
        }

        private bool IsCurrent(string requestId) => string.Equals(_session?.RequestId, requestId, StringComparison.OrdinalIgnoreCase);

        private static bool IsRemembered(Dictionary<string, DateTime> requests, string requestId)
        {
            var oldest = DateTime.UtcNow - RequestMemory;
            foreach (var old in requests.Where(item => item.Value < oldest).Select(item => item.Key).ToList()) requests.Remove(old);
            return requests.ContainsKey(requestId);
        }

        public void Dispose()
        {
            Cancel(null);
            _screen.Dispose();
        }

        public void OnGameStarting(Game game)
        {
            lock (_sync) Follow(game.Id, new RunningGame { StartingAt = DateTime.UtcNow });
        }

        public void OnGameStarted(Game game, int processId)
        {
            var processStart = processId > 0 ? GameWindowFinder.GetProcessStart(processId) : null;
            lock (_sync)
            {
                var startingAt = _running.TryGetValue(game.Id, out var starting) ? starting.StartingAt : DateTime.UtcNow;
                Follow(game.Id, new RunningGame
                {
                    Id = starting?.Id ?? Guid.NewGuid().ToString("N"),
                    StartingAt = startingAt,
                    Started = true,
                    ProcessId = processId,
                    // The process may be gone already, with the game as its child.
                    ProcessStart = processStart ?? startingAt
                });
            }
        }

        private void Follow(Guid gameId, RunningGame running)
        {
            _running[gameId] = running;
            Diagnostics.Note(running.Started ? $"Playnite reports the game as started, process {running.ProcessId}" : "Playnite is starting a game");
            if (_session?.GameId != gameId) return;
            _session.Running = running;
            if (running.Started && _session.State == Starting) _session.State = WaitingForWindow;
        }

        public void OnGameStopped(Game game) => End(game.Id, Stopped, null);

        public void OnGameStartupCancelled(Game game) => End(game.Id, Failed, $"The start of {game.Name} was cancelled on the PC.");

        private void End(Guid gameId, string state, string? message)
        {
            lock (_sync)
            {
                if (!_running.TryGetValue(gameId, out var running)) return;
                _running.Remove(gameId);
                // A session that waits for a new start has nothing to do with the end of an old one.
                if (_session != null && _session.Running == running) End(_session, state, message);
            }
        }

        private void End(Session session, string state, string? message)
        {
            lock (_sync)
            {
                if (session.IsOver) return;
                session.State = state;
                session.Message = message;
                session.Cancellation.Cancel();
                Diagnostics.Note($"{session.GameName} {state}. {message}");
                // Otherwise a newer session has the monitor.
                if (session == _session) _screen.Release();
            }
        }

        /// <summary>Runs on the UI thread, where a game's state cannot change in between.</summary>
        private void Start(Session session, bool expectRunning, int? actionIndex)
        {
            if (session.Cancellation.IsCancellationRequested) return;
            var game = _api.Database.Games.Get(session.GameId);
            if (game != null && (game.IsRunning || game.IsLaunching))
            {
                Join(session, game.IsRunning);
                return;
            }
            if (expectRunning)
            {
                // Its play actions were not looked at.
                End(session, Failed, $"{session.GameName} has just closed. Play it again to start it.");
                return;
            }
            if (actionIndex != null)
            {
                Task.Run(() => StartWithIndex(session, actionIndex.Value));
                return;
            }

            try
            {
                // Returns once the game is launching, or once the user has closed Playnite's dialogs.
                _api.StartGame(session.GameId);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not start the game");
            }

            lock (_sync)
            {
                if (session.Running != null) return;
                End(session, Failed, session.ChoosesOnPc
                    ? "Nothing was chosen on the PC, so the game did not start."
                    : "Playnite did not start the game. Check for a message on the PC.");
            }
        }

        private void Join(Session session, bool isRunning)
        {
            lock (_sync)
            {
                if (session != _session) return;
                // The game can be older than this extension.
                if (!_running.TryGetValue(session.GameId, out var running) || running.Started != isRunning)
                    running = new RunningGame { StartingAt = DateTime.UtcNow, Started = isRunning, IsOlder = true };
                Follow(session.GameId, running);
            }
        }

        // The SDK cannot start a play action with tracking and scripts, but Playnite's own URI can.
        private void StartWithIndex(Session session, int index)
        {
            try
            {
                string playnite;
                using (var current = Process.GetCurrentProcess()) playnite = current.MainModule.FileName;
                var start = new ProcessStartInfo(playnite, $"--uridata playnite://playnite/start/{session.GameId}/{index}")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(playnite)
                };
                lock (_sync)
                {
                    // Under the lock, a cancel comes either before this or after the start.
                    if (session != _session || session.IsOver) return;
                    Process.Start(start)?.Dispose();
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not pass the play action to Playnite");
                End(session, Failed, "Playnite could not start the chosen action.");
            }
        }

        private async Task Watch(Session session)
        {
            var cancellation = session.Cancellation.Token;
            var hasTurn = false;
            try
            {
                // A cancelled session may still be waiting for Sunshine to come back.
                await _worker.WaitAsync(cancellation);
                hasTurn = true;
                session.Turn.TrySetResult(true);
                // From here on, the Deck may be told to stream.
                await session.ScreenPrepared.Task;
                cancellation.ThrowIfCancellationRequested();
                if (session.ChoosesOnPc)
                {
                    // The Deck needs the stream for the choice. In virtual mode it has one by now.
                    if (!session.IsVirtual && IsSunshineMissing())
                    {
                        SetReady(session, SunshineDown);
                        return;
                    }
                    lock (_sync)
                    {
                        if (session.State == Starting) session.State = ChoosingOnPc;
                    }
                }
                var monitor = await WaitForMonitor(session, cancellation);
                cancellation.ThrowIfCancellationRequested();
                _ = Task.Run(() => KeepInFront(session, cancellation));
                Finish(session, monitor, cancellation);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not prepare the stream");
                SetReady(session, new MonitorMatch(MonitorMatch.Failed, "Could not match the game's monitor. Playnite's log has the details."));
            }
            finally
            {
                // Has no effect if it had its turn.
                session.Turn.TrySetCanceled();
                if (hasTurn) _worker.Release();
            }
        }

        /// <summary>Brings the game to the front, and for a while each window that it opens after that, once.</summary>
        private async Task KeepInFront(Session session, CancellationToken cancellation)
        {
            try
            {
                GameWindowFinder? finder = null;
                DateTime? end = null;
                var hasFront = false;
                var isWaitingForChosen = false;
                DateTime? missingSince = null;
                while (end == null || DateTime.UtcNow < end || (isWaitingForChosen && DateTime.UtcNow < end + ChosenFocusTime))
                {
                    RunningGame? running;
                    lock (_sync) running = session.Running;
                    if (running?.Started == true)
                    {
                        end = end ?? DateTime.UtcNow + FocusTime;
                        finder = finder ?? CreateFinder(session, running);
                        var seen = session.Focus.Seen;
                        var isFirst = !hasFront;
                        var window = finder.FindWindow();
                        if (window.IsChosen) isWaitingForChosen = false;
                        else if (isFirst) isWaitingForChosen = finder.HasChoice;
                        // Only new ones after the first: a launcher that stays open behind the game must not cover it.
                        if (hasFront && window.Monitor != null && finder.FindWindow(seen) is { Monitor: { } } next &&
                            next.IsChosen == window.IsChosen) window = next;
                        missingSince = await BringToFront(session, finder, window, missingSince, cancellation);
                        hasFront |= window.Monitor != null;
                        if (isFirst && hasFront) seen.UnionWith(finder.FindWindows());
                    }
                    await Task.Delay(PollInterval, cancellation);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not bring the game to the front");
            }
        }

        /// <summary>Returns since when the game has had no window, or null if it has one.</summary>
        private static async Task<DateTime?> BringToFront(
            Session session, GameWindowFinder finder, GameWindow window, DateTime? missingSince, CancellationToken cancellation)
        {
            if (window.Monitor != null)
            {
                await session.Focus.BringToFront(window.Handle, cancellation);
                return null;
            }
            var now = DateTime.UtcNow;
            if (now - missingSince >= MinimizedTime) await session.Focus.BringToFront(finder.FindMinimized(), cancellation);
            return missingSince ?? now;
        }

        private GameWindowFinder CreateFinder(Session session, RunningGame running)
        {
            var game = _api.Database.Games.Get(session.GameId);
            return new GameWindowFinder(
                game == null ? null : _api.ExpandGameVariables(game, game.InstallDirectory),
                running.ProcessId, running.ProcessStart, running.StartingAt, () => _choices.Get(session.GameId));
        }

        /// <summary>For a game that may have been started by hand, or before this extension. Null if it is not running.</summary>
        private RunningGame? GetRunning(Game game)
        {
            if (!game.IsRunning) return null;
            lock (_sync)
            {
                if (!_running.TryGetValue(game.Id, out var running))
                    _running[game.Id] = running = new RunningGame { StartingAt = DateTime.UtcNow, Started = true, IsOlder = true };
                return running;
            }
        }

        public string? GetRunId(Game game) => GetRunning(game)?.Id;

        private GameWindowFinder CreateFinder(Game game, RunningGame running, string? folder) => new GameWindowFinder(
            folder, running.ProcessId, running.ProcessStart, running.IsOlder ? DateTime.MinValue : running.StartingAt, () => _choices.Get(game.Id));

        /// <summary>The install folder, unless other installed games are in it too. Then it does not tell which game a program is.</summary>
        private string? GetOwnFolder(Game game)
        {
            string? Folder(Game other) => GameWindowFinder.GetUsableFolder(_api.ExpandGameVariables(other, other.InstallDirectory));
            var own = Folder(game);
            return own == null || _api.Database.Games.ToList().Any(other => other.Id != game.Id && other.IsInstalled &&
                !string.IsNullOrEmpty(other.InstallDirectory) && Folder(other)?.StartsWith(own, StringComparison.OrdinalIgnoreCase) == true) ? null : own;
        }

        /// <summary>Playnite notices when the game is gone, which ends the session as if it was closed on the PC.</summary>
        /// <param name="runId">What the Deck was told when it offered to quit.</param>
        public Task Quit(Game game, string runId, bool force) => Task.Run(() =>
        {
            // Taken first: another run that starts while this one is being closed is newer than this.
            var startedBy = DateTime.UtcNow;
            var running = GetRunning(game) ?? throw new ConflictException($"{game.Name} is not running on the PC.");
            if (running.Id != runId) throw new ConflictException($"{game.Name} was started again since. Quit it once more if you want to close it.");
            // Then everything in its folder would count, also what was open before the game.
            if (running.IsOlder) throw new ConflictException($"{game.Name} was started before Playnite, so it is not clear which programs belong to it. Close it on the PC.");
            var finder = CreateFinder(game, running, GetOwnFolder(game));
            if (!force)
            {
                var asked = finder.CloseWindows(startedBy);
                Diagnostics.Note($"Asked {asked} windows of {game.Name} to close");
                if (asked == 0) throw new ConflictException($"Could not tell which window belongs to {game.Name}, so nothing was closed.");
                return;
            }
            var (ended, refused) = finder.EndProcesses(startedBy);
            Diagnostics.Note($"Ended {ended} processes of {game.Name}, {refused} refused");
            if (refused > 0) throw new ConflictException($"Windows did not allow closing {game.Name}. It may be running as administrator.");
            if (ended == 0) throw new ConflictException($"Could not tell which program is {game.Name}, so nothing was closed. Close it on the PC.");
        });

        public Task<GameWindowsDto> GetWindows(Game game) => Task.Run(() =>
        {
            var running = GetRunning(game);
            var finder = running == null ? null : CreateFinder(game, running, _api.ExpandGameVariables(game, game.InstallDirectory));
            return new GameWindowsDto
            {
                Chosen = _choices.Get(game.Id),
                IsRunning = finder != null,
                Windows = finder?.FindPrograms().Select(item => new GameWindowDto { Program = item.Key, Title = item.Value }).ToArray()
                    ?? Array.Empty<GameWindowDto>()
            };
        });

        /// <summary>Counts from now on. If the game is running, the window comes to the front at once.</summary>
        public Task<GameWindowsDto> ChooseWindow(Game game, string? program) => Task.Run(async () =>
        {
            _choices.Set(game.Id, program);
            Diagnostics.Note($"Window of {game.Name}: {program ?? "automatic"}");
            if (program != null && GetRunning(game) is RunningGame running)
            {
                var window = CreateFinder(game, running, _api.ExpandGameVariables(game, game.InstallDirectory)).FindWindow();
                if (window.IsChosen) await new GameFocus().BringToFront(window.Handle, CancellationToken.None);
            }
            return await GetWindows(game);
        });

        /// <summary>Returns the monitor of the game's window, or the best guess when time is up.</summary>
        private async Task<string?> WaitForMonitor(Session session, CancellationToken cancellation)
        {
            GameWindowFinder? finder = null;
            var window = default(GameWindow);
            var seenSince = DateTime.UtcNow;
            DateTime? deadline = null;
            DateTime? missingSince = null;
            var idlePolls = 0;

            while (true)
            {
                await Task.Delay(PollInterval, cancellation);
                var now = DateTime.UtcNow;
                RunningGame? running;
                lock (_sync)
                {
                    if (session.StreamNow) return window.Monitor;
                    running = session.Running;
                    if (running == null)
                    {
                        if (now > session.GiveUpStartingAt)
                            End(session, Failed, "Playnite did not start the game. Check for a message on the PC.");
                        continue;
                    }
                }

                deadline = deadline ?? now + TimeSpan.FromSeconds(_settings.WindowTimeout);
                if (now > deadline) return window.Monitor;

                var game = _api.Database.Games.Get(session.GameId);
                if (!running.Started)
                {
                    // Playnite reports no event if a start fails with an error.
                    idlePolls = game != null && (game.IsLaunching || game.IsRunning) ? 0 : idlePolls + 1;
                    if (idlePolls < 4) continue;
                    lock (_sync)
                    {
                        // Only if nothing newer came in since.
                        if (session.Running == running) End(session, Failed, "The game did not start. Check for a message on the PC.");
                    }
                    continue;
                }

                finder = finder ?? CreateFinder(session, running);
                var found = finder.FindWindow();
                // A window that is there has to settle first: being in front, a launcher would outrank the game.
                if (found.Monitor != null) missingSince = null;
                else missingSince = await BringToFront(session, finder, found, missingSince, cancellation);
                if (!found.Equals(window))
                {
                    window = found;
                    seenSince = now;
                }
                if (window.Monitor != null && now - seenSince >= GetSettleTime(window, finder.HasChoice))
                    return window.Monitor;
            }
        }

        private static TimeSpan GetSettleTime(GameWindow window, bool hasChoice) =>
            hasChoice && !window.IsChosen ? ChosenWindowTime : window.CoversMonitor ? FullscreenSettleTime : WindowedSettleTime;

        private void Finish(Session session, string? deviceName, CancellationToken cancellation)
        {
            var monitors = DisplayMonitor.GetActive();
            // With one monitor there is nothing to find or to switch.
            var monitor = monitors.Count == 1 ? monitors[0] : monitors.FirstOrDefault(m => m.DeviceName == deviceName);
            lock (_sync)
            {
                if (session.IsOver) return;
                session.Monitor = monitor;
                if (session.IsVirtual)
                {
                    // Apollo streams the display that it added, whatever monitor the game is on.
                    SetReady(session, new MonitorMatch(MonitorMatch.Matched));
                    return;
                }
                if (!session.ChoosesOnPc) session.State = PreparingStream;
            }
            var match = MatchMonitor(session, monitor, monitors.Count, cancellation);
            SetReady(session, match.IsSunshineDown || !IsSunshineStillDown() ? match : SunshineDown);
        }

        private bool IsSunshineMissing()
        {
            var sunshine = new SunshineClient(_settings);
            // Without a user name and password, its port may be wrong too.
            return IsSunshineStillDown() || (sunshine.IsConfigured && !sunshine.IsRunning);
        }

        private bool IsSunshineStillDown()
        {
            if (_isSunshineDown) _isSunshineDown = !new SunshineClient(_settings).IsRunning;
            return _isSunshineDown;
        }

        private MonitorMatch MatchMonitor(Session session, DisplayMonitor? monitor, int monitorCount, CancellationToken cancellation)
        {
            if (monitor == null)
                return new MonitorMatch(MonitorMatch.NotFound, "Could not tell which monitor the game is on, so Sunshine streams the one it is set to.");
            if (monitorCount == 1) return new MonitorMatch(MonitorMatch.Matched);
            if (!_settings.MatchMonitor)
                return new MonitorMatch(MonitorMatch.NotConfigured, "Streaming the game's monitor is turned off in the extension's settings in Playnite.");

            var sunshine = new SunshineClient(_settings);
            if (!sunshine.IsConfigured)
                return new MonitorMatch(MonitorMatch.NotConfigured, "To stream the game's monitor, enter the Sunshine user name and password in the extension's settings in Playnite.");
            if (monitor.SunshineId == null)
                return new MonitorMatch(MonitorMatch.Failed, $"Windows did not identify {monitor.FriendlyName}, so Sunshine streams the monitor it is set to.");

            var match = sunshine.StreamMonitor(monitor.SunshineId, !session.ChoosesOnPc, _dataFolder, () => session.StreamNow, cancellation);
            _isSunshineDown |= match.IsSunshineDown;
            return match;
        }

        private void SetReady(Session session, MonitorMatch match)
        {
            lock (_sync)
            {
                if (session.IsOver) return;
                session.Match = match;
                session.Message = match.Message ?? session.ScreenMessage;
                if (match.IsSunshineDown)
                {
                    End(session, Failed, match.Message);
                    return;
                }
                session.State = Ready;
            }
            var summary = $"Stream for {session.GameName} is ready: {match.Result} on {session.Monitor?.DeviceName ?? "an unknown monitor"}";
            Logger.Info(summary);
            Diagnostics.Note($"{summary}. {session.Message}");
        }
    }
}
