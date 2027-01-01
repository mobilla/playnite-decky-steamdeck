using Newtonsoft.Json;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Services
{
    public struct DisplaySize
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int Fps { get; set; }

        public override string ToString() => $"{Width}x{Height} at {Fps} Hz";
    }

    /// <summary>
    /// Puts a monitor in the Deck's resolution before a game starts, and back once the game and the stream are over.
    /// Sunshine can only do this when the stream starts, which is too late for games that read it at startup.
    /// </summary>
    internal class ScreenMode : IDisposable
    {
        /// <summary>Kept on disk, because Sunshine can bring the Deck's mode back after Playnite was killed.</summary>
        internal class Change
        {
            /// <summary>Sunshine's ID. Windows can give a device name to another monitor.</summary>
            public string MonitorId { get; set; } = string.Empty;
            public DisplaySize Original { get; set; }
            public DisplaySize Applied { get; set; }
            /// <summary>Whether the original mode is the one that Windows has saved.</summary>
            public bool IsSaved { get; set; }
            /// <summary>Old ones, of a monitor that was off since, only count while it still has the Deck's mode.</summary>
            [JsonIgnore] public bool IsInUse { get; set; }
        }

        private const int CurrentMode = -1, SavedMode = -2;
        private const uint UpdateRegistry = 0x01, Temporary = 0x04;
        private static readonly ILogger Logger = LogManager.GetLogger();
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan FreeTime = TimeSpan.FromSeconds(2);
        // Sunshine puts back the mode that it found, which was the Deck's. It waits 3 seconds by default.
        private static readonly TimeSpan GuardTime = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan RevertTime = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan RevertTimeout = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

        private readonly object _sync = new object();
        private readonly string _file;
        private readonly Func<bool> _isStreamFree;
        private readonly List<Change> _changes = new List<Change>();
        private int _generation;

        public ScreenMode(string dataFolder, Func<bool> isStreamFree)
        {
            _file = Path.Combine(dataFolder, "screen-mode.json");
            _isStreamFree = isStreamFree;
        }

        /// <summary>Puts back what an earlier Playnite left behind.</summary>
        public void Recover()
        {
            lock (_sync)
            {
                try
                {
                    if (!File.Exists(_file)) return;
                    _changes.AddRange(JsonConvert.DeserializeObject<List<Change>>(File.ReadAllText(_file),
                        new JsonSerializerSettings { MaxDepth = 32 }) ?? new List<Change>());
                    // Earlier versions fell back to device names, which can mean another monitor by now.
                    _changes.RemoveAll(change => change.MonitorId.StartsWith(@"\\.\"));
                }
                catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
                {
                    Logger.Warn(ex, "Could not read the saved screen mode");
                }
            }
            Release();
        }

        /// <summary>
        /// Sunshine could still bring back the mode of the last game, while the next one starts in another.
        /// </summary>
        public async Task WaitForRevert(DisplaySize wanted, CancellationToken cancellation)
        {
            lock (_sync)
            {
                if (_changes.All(change => IsSame(change.Applied, wanted))) return;
            }
            var start = DateTime.UtcNow;
            DateTime? freeSince = null;
            while (DateTime.UtcNow - start < RevertTimeout)
            {
                freeSince = _isStreamFree() ? freeSince ?? DateTime.UtcNow : (DateTime?)null;
                if (DateTime.UtcNow - freeSince >= RevertTime) return;
                await Task.Delay(PollInterval, cancellation);
            }
        }

        /// <summary>
        /// Returns a message if the monitor cannot do this. Does nothing once cancelled, so that a release has the last word.
        /// </summary>
        public string? Use(DisplayMonitor monitor, DisplaySize wanted, CancellationToken cancellation, out bool changed)
        {
            changed = false;
            lock (_sync)
            {
                if (cancellation.IsCancellationRequested) return null;
                Interlocked.Increment(ref _generation);
                // Without an ID, a record could later be taken for that of another monitor.
                if (monitor.SunshineId == null) return $"Windows did not identify {monitor.FriendlyName}, so it keeps its own resolution.";
                var id = monitor.SunshineId;
                // Another monitor was the main one before.
                RestoreAll(DisplayMonitor.GetActive(), change => change.MonitorId != id && change.IsInUse);

                var name = monitor.FriendlyName;
                var known = _changes.FirstOrDefault(change => change.MonitorId == id);
                var current = Read(monitor.DeviceName, CurrentMode);
                var mode = FindMode(monitor.DeviceName, wanted);
                if (current == null || mode == null)
                {
                    Logger.Warn($"{name} has no mode for {wanted}");
                    // Not the mode of an earlier game either.
                    if (known?.IsInUse == true) Restore(known, monitor.DeviceName);
                    return $"{name} does not support {wanted.Width}x{wanted.Height}, so it keeps its own resolution.";
                }

                var applied = ToSize(mode.Value);
                if (IsSame(ToSize(current.Value), applied)) return null;
                if (known?.IsInUse == false && !IsSame(ToSize(current.Value), known.Applied)) known = null;
                var original = known?.Original ?? ToSize(current.Value);
                var saved = Read(monitor.DeviceName, SavedMode);
                var change = new Change
                {
                    MonitorId = id,
                    Original = original,
                    Applied = applied,
                    IsInUse = true,
                    IsSaved = known?.IsSaved ?? (saved != null && IsSame(ToSize(saved.Value), original))
                };
                _changes.RemoveAll(other => other.MonitorId == id);
                _changes.Add(change);
                // Written first: a mode without a record could not be undone.
                var isRecorded = Save();
                var result = isRecorded ? Apply(monitor.DeviceName, applied, Temporary) : 0;
                if (!isRecorded || result != 0)
                {
                    _changes.Remove(change);
                    if (known != null) _changes.Add(known);
                    if (!isRecorded) return "Could not change the PC's resolution. Playnite's log has the details.";
                    Save();
                    Logger.Warn($"Windows refused {applied} on {name}: {result}");
                    return $"Windows could not set {name} to {wanted.Width}x{wanted.Height}.";
                }
                changed = true;
                Logger.Info($"Changed {name} from {original} to {applied}");
                return null;
            }
        }

        /// <summary>Returns once no change is halfway. Not for the UI thread, which Windows can wait for while the mode changes.</summary>
        public void WaitForChange()
        {
            lock (_sync) { }
        }

        /// <summary>Puts the monitor back once Sunshine has no app open. A later Use stops this.</summary>
        public void Release()
        {
            // No lock here: the caller may be the UI thread, which Windows can wait for while the mode changes.
            var generation = Interlocked.Increment(ref _generation);
            Task.Run(async () =>
            {
                try
                {
                    await WaitAndRestore(generation);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Could not put the screen mode back");
                }
            });
        }

        private async Task WaitAndRestore(int generation)
        {
            lock (_sync)
            {
                if (_changes.Count == 0) return;
            }
            DateTime? freeSince = null, restoredAt = null;
            while (true)
            {
                // Can take seconds if Sunshine does not answer.
                var isFree = _isStreamFree();
                var now = DateTime.UtcNow;
                freeSince = isFree ? freeSince ?? now : (DateTime?)null;
                lock (_sync)
                {
                    if (generation != _generation) return;
                    if (now - freeSince >= FreeTime)
                    {
                        var monitors = DisplayMonitor.GetActive();
                        var isFirst = restoredAt == null;
                        restoredAt = restoredAt ?? now;
                        RestoreAll(monitors, change => (isFirst && change.IsInUse) || IsApplied(change, monitors));
                        if (now - restoredAt >= GuardTime)
                        {
                            // The others are switched off or refused. They get another chance next time.
                            _changes.RemoveAll(change => Find(change, monitors) is DisplayMonitor monitor &&
                                Read(monitor.DeviceName, CurrentMode) is DisplayMonitor.DevMode current && !IsSame(ToSize(current), change.Applied));
                            foreach (var change in _changes) change.IsInUse = false;
                            Save();
                            return;
                        }
                    }
                    // Someone streams again, and Sunshine reverts once more after that.
                    else if (freeSince == null) restoredAt = null;
                }
                await Task.Delay(PollInterval);
            }
        }

        /// <summary>
        /// Playnite is closing. The record stays for the next start, as Sunshine could still bring the Deck's mode back.
        /// </summary>
        public void Dispose()
        {
            Interlocked.Increment(ref _generation);
            // Windows undoes a temporary mode by itself when Playnite exits.
            if (!Monitor.TryEnter(_sync, CloseTimeout)) return;
            try
            {
                if (_changes.Count > 0) RestoreAll(DisplayMonitor.GetActive(), change => change.IsInUse);
            }
            finally
            {
                Monitor.Exit(_sync);
            }
        }

        private static DisplayMonitor? Find(Change change, List<DisplayMonitor> monitors) =>
            monitors.FirstOrDefault(monitor => monitor.SunshineId == change.MonitorId);

        private static bool IsApplied(Change change, List<DisplayMonitor> monitors) =>
            Find(change, monitors) is DisplayMonitor monitor && Read(monitor.DeviceName, CurrentMode) is DisplayMonitor.DevMode current &&
            IsSame(ToSize(current), change.Applied);

        private void RestoreAll(List<DisplayMonitor> monitors, Func<Change, bool> filter)
        {
            foreach (var change in _changes.Where(filter))
            {
                if (Find(change, monitors) is DisplayMonitor monitor) Restore(change, monitor.DeviceName);
            }
        }

        private static void Restore(Change change, string deviceName)
        {
            var saved = Read(deviceName, SavedMode);
            int result;
            if (!change.IsSaved)
                result = Apply(deviceName, change.Original, 0);
            else if (saved != null && IsSame(ToSize(saved.Value), change.Original))
                result = ChangeDisplaySettingsEx(deviceName, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
            else
                // Sunshine saves the modes that it sets.
                result = Apply(deviceName, change.Original, UpdateRegistry);
            if (result == 0) Logger.Info($"Changed {deviceName} back to {change.Original}");
            else Logger.Warn($"Could not change {deviceName} back to {change.Original}: {result}");
        }

        /// <summary>In one step, so that a crash cannot leave half a record.</summary>
        private bool Save()
        {
            try
            {
                if (_changes.Count == 0)
                {
                    File.Delete(_file);
                    return true;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                var temporary = _file + ".tmp";
                File.WriteAllText(temporary, JsonConvert.SerializeObject(_changes));
                if (File.Exists(_file)) File.Replace(temporary, _file, null);
                else File.Move(temporary, _file);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.Error(ex, "Could not save the screen mode");
                return false;
            }
        }

        /// <summary>The lowest refresh rate that is enough, or else the highest there is.</summary>
        private static DisplayMonitor.DevMode? FindMode(string deviceName, DisplaySize wanted)
        {
            DisplayMonitor.DevMode? best = null;
            for (var index = 0; Read(deviceName, index) is DisplayMonitor.DevMode mode; index++)
            {
                if (mode.PelsWidth != wanted.Width || mode.PelsHeight != wanted.Height || mode.BitsPerPel < 32) continue;
                if (best == null || IsBetter((int)mode.DisplayFrequency, (int)best.Value.DisplayFrequency, wanted.Fps)) best = mode;
            }
            return best;
        }

        internal static bool IsBetter(int rate, int best, int wanted) =>
            rate >= wanted ? best < wanted || rate < best : best < wanted && rate > best;

        private static bool IsSame(DisplaySize a, DisplaySize b) => a.Width == b.Width && a.Height == b.Height && a.Fps == b.Fps;


        private static DisplaySize ToSize(DisplayMonitor.DevMode mode) =>
            new DisplaySize { Width = (int)mode.PelsWidth, Height = (int)mode.PelsHeight, Fps = (int)mode.DisplayFrequency };

        private static DisplayMonitor.DevMode? Read(string deviceName, int index)
        {
            var mode = new DisplayMonitor.DevMode { Size = (ushort)Marshal.SizeOf(typeof(DisplayMonitor.DevMode)) };
            return DisplayMonitor.EnumDisplaySettings(deviceName, index, ref mode) ? mode : (DisplayMonitor.DevMode?)null;
        }

        private static int Apply(string deviceName, DisplaySize size, uint flags)
        {
            const uint width = 0x80000, height = 0x100000, frequency = 0x400000;
            var mode = new DisplayMonitor.DevMode
            {
                Size = (ushort)Marshal.SizeOf(typeof(DisplayMonitor.DevMode)),
                Fields = width | height | frequency,
                PelsWidth = (uint)size.Width,
                PelsHeight = (uint)size.Height,
                DisplayFrequency = (uint)size.Fps
            };
            return ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, flags, IntPtr.Zero);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")]
        private static extern int ChangeDisplaySettingsEx(string deviceName, ref DisplayMonitor.DevMode mode, IntPtr window, uint flags, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsExW")]
        private static extern int ChangeDisplaySettingsEx(string deviceName, IntPtr mode, IntPtr window, uint flags, IntPtr parameter);
    }
}
