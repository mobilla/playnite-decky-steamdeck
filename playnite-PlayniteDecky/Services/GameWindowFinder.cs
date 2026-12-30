using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>Compared as a whole: a change in any part means that the game may still be settling.</summary>
    internal readonly struct GameWindow : IEquatable<GameWindow>
    {
        public string? Monitor { get; }
        public IntPtr Handle { get; }
        /// <summary>Fullscreen or borderless.</summary>
        public bool CoversMonitor { get; }
        /// <summary>Of the program that the user picked for this game.</summary>
        public bool IsChosen { get; }

        public GameWindow(string monitor, IntPtr handle, bool coversMonitor, bool isChosen)
        {
            Monitor = monitor;
            Handle = handle;
            CoversMonitor = coversMonitor;
            IsChosen = isChosen;
        }

        public bool Equals(GameWindow other) =>
            Monitor == other.Monitor && Handle == other.Handle && CoversMonitor == other.CoversMonitor && IsChosen == other.IsChosen;
    }

    /// <summary>Finds a game's main window and the monitor it is on.</summary>
    internal class GameWindowFinder
    {
        // Store clients open windows of their own around a game's start. Shells and consoles only launch things.
        private static readonly HashSet<string> OtherPrograms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Playnite.DesktopApp", "Playnite.FullscreenApp", "Playnite.BrowserProcess", "CefSharp.BrowserSubprocess",
            "explorer", "cmd", "conhost", "powershell", "pwsh", "OpenConsole", "WindowsTerminal", "sunshine",
            "steam", "steamwebhelper", "steamservice", "GameOverlayUI", "GameOverlayUI64", "steamerrorreporter",
            "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping",
            "EADesktop", "EALauncher", "EABackgroundService", "EACefSubProcess", "Origin", "OriginWebHelperService", "Link2EA",
            "upc", "UplayWebCore", "UbisoftConnect", "UbisoftGameLauncher", "UbisoftGameLauncher64", "UplayService",
            "GalaxyClient", "GalaxyClient Helper", "GOG Galaxy Notifications Renderer",
            "Battle.net", "Battle.net Launcher", "Battle.net Helper",
            "UnityCrashHandler32", "UnityCrashHandler64", "CrashReportClient"
        };

        // These only run a script and end with it. Any other listed program is there for more than this game.
        private static readonly HashSet<string> Shells = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd", "conhost", "powershell", "pwsh"
        };

        private readonly string? _installFolder;
        private readonly Func<string?>? _chosenProgram;
        private readonly DateTime _launchedAt;
        private readonly bool _isFamilyShared;
        // Process ID to start time. IDs are reused, so an ID alone does not identify a process.
        private readonly Dictionary<int, DateTime> _family = new Dictionary<int, DateTime>();

        /// <param name="launchedAt">UTC. Only processes started later count when nothing else ties them to the game.</param>
        /// <param name="chosenProgram">Wins over every other program, whatever its window looks like. Asked each time, as the user can change it.</param>
        public GameWindowFinder(string? installDirectory, int processId, DateTime? processStart, DateTime launchedAt, Func<string?>? chosenProgram = null)
        {
            _chosenProgram = chosenProgram;
            _installFolder = GetUsableFolder(installDirectory);
            _launchedAt = launchedAt;
            // Explorer opens links and shortcuts for others, and is the parent of nearly every program.
            if (processId > 0 && processStart != null &&
                !string.Equals(GetProgramName(processId), "explorer", StringComparison.OrdinalIgnoreCase))
            {
                _family[processId] = processStart.Value;
                var root = GetProgramName(processId);
                // One that was open before the game, or a store client, starts other games too.
                _isFamilyShared = processStart < launchedAt || (root != null && OtherPrograms.Contains(root) && !Shells.Contains(root));
            }
        }

        public bool HasChoice => _chosenProgram?.Invoke() != null;

        /// <summary>The game's window with the highest rank. Without a window, the monitor is null.</summary>
        public GameWindow FindWindow() => FindWindow(Array.Empty<IntPtr>());

        /// <summary>All windows that <see cref="FindWindow()"/> chooses from.</summary>
        public List<IntPtr> FindWindows()
        {
            var windows = new List<IntPtr>();
            for (var window = FindWindow(); window.Monitor != null; window = FindWindow(windows)) windows.Add(window.Handle);
            return windows;
        }

        public GameWindow FindWindow(ICollection<IntPtr> except)
        {
            GrowFamily();
            var foreground = GetForegroundWindow();
            var best = default(GameWindow);
            long bestRank = 0;
            EnumWindows((window, _) =>
            {
                if (except.Contains(window) || !IsMainWindowLike(window, out var bounds, out var area)) return true;
                var covers = Covers(bounds, window);
                var isChosen = IsChosen(window);
                var rank = Rank(covers, window == foreground, area) + (isChosen ? 1L << 42 : 0);
                if (rank > bestRank && (isChosen || BelongsToGame(window)))
                {
                    best = new GameWindow(GetMonitor(window).DeviceName, window, covers, isChosen);
                    bestRank = rank;
                }
                return true;
            }, IntPtr.Zero);

            if (best.Monitor != null) return best;
            return foreground != IntPtr.Zero && !except.Contains(foreground) && IsMainWindowLike(foreground, out var foregroundBounds, out _) &&
                Covers(foregroundBounds, foreground) && IsNewProgram(foreground)
                ? new GameWindow(GetMonitor(foreground).DeviceName, foreground, true, false)
                : default;
        }

        /// <summary>The programs that could be the game, each with the title of its largest window.</summary>
        public List<KeyValuePair<string, string>> FindPrograms()
        {
            GrowFamily();
            var found = new List<(string Program, string Title, long Area)>();
            EnumWindows((window, _) =>
            {
                if (!IsTopLevel(window) || (!IsIconic(window) && !IsMainWindowLike(window, out var _, out var _))) return true;
                if (!BelongsToGame(window) && !IsNewProgram(window)) return true;
                GetWindowThreadProcessId(window, out var processId);
                var title = new StringBuilder(200);
                GetWindowText(window, title, title.Capacity);
                GetWindowRect(window, out var bounds);
                if (GetProgramName(processId) is string name)
                    found.Add((name, title.ToString(), (long)(bounds.Right - bounds.Left) * (bounds.Bottom - bounds.Top)));
                return true;
            }, IntPtr.Zero);
            return found.GroupBy(item => item.Program, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Area).First())
                .Select(item => new KeyValuePair<string, string>(item.Program, item.Title))
                .ToList();
        }

        /// <summary>Asks the game's windows to close, like the X in their corner. Returns how many were asked.</summary>
        /// <param name="startedBy">UTC. Leaves out what started later, such as the next run of the same game.</param>
        public int CloseWindows(DateTime startedBy)
        {
            const int close = 0x10;
            GrowFamily();
            var asked = 0;
            EnumWindows((window, _) =>
            {
                if (!IsTopLevel(window)) return true;
                GetWindowThreadProcessId(window, out var processId);
                // Windows does not let us reach a game that runs as administrator.
                if (IsGameProcess(processId, startedBy) && PostMessage(window, close, IntPtr.Zero, IntPtr.Zero)) asked++;
                return true;
            }, IntPtr.Zero);
            return asked;
        }

        /// <summary>Ends the game's processes without asking them. Returns how many were ended, and how many could not be.</summary>
        /// <param name="startedBy">UTC. Leaves out what started later, such as the next run of the same game.</param>
        public (int Ended, int Refused) EndProcesses(DateTime startedBy)
        {
            GrowFamily();
            int ended = 0, refused = 0;
            foreach (var processId in GetParents().Keys.ToList())
            {
                // The ID can pass to another program at any moment. What an open handle stands for cannot change.
                var process = OpenProcess(QueryLimitedInformation | Terminate | Synchronize, false, processId);
                if (process == IntPtr.Zero)
                {
                    if (IsGameProcess(processId, startedBy)) refused++;
                    continue;
                }
                try
                {
                    if (!IsGameProcess(processId, process, startedBy)) continue;
                    if (TerminateProcess(process, 1)) ended++;
                    // One that ends together with another is fine.
                    else if (WaitForSingleObject(process, 0) != 0) refused++;
                }
                finally
                {
                    CloseHandle(process);
                }
            }
            return (ended, refused);
        }

        /// <summary>Stricter than <see cref="BelongsToGame"/>, because what this finds gets closed.</summary>
        private bool IsGameProcess(int processId, DateTime startedBy)
        {
            var process = OpenProcess(QueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero) return false;
            try
            {
                return IsGameProcess(processId, process, startedBy);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        private bool IsGameProcess(int processId, IntPtr process, DateTime startedBy)
        {
            var path = GetPath(process);
            var start = GetStart(process);
            // An install folder can be shared with games or tools that were open before.
            if (path == null || start == null || start < _launchedAt || start > startedBy || processId == OwnProcessId) return false;
            var name = Path.GetFileNameWithoutExtension(path);
            var isFamily = !_isFamilyShared && _family.TryGetValue(processId, out var known) && known == start;
            if (OtherPrograms.Contains(name)) return isFamily && Shells.Contains(name);
            // Not the chosen program by its name alone: another copy of it can be open.
            return isFamily ||
                (_installFolder != null && path.StartsWith(_installFolder, StringComparison.OrdinalIgnoreCase));
        }

        private bool IsChosen(IntPtr window)
        {
            var chosen = _chosenProgram?.Invoke();
            if (chosen == null) return false;
            GetWindowThreadProcessId(window, out var processId);
            return string.Equals(GetProgramName(processId), chosen, StringComparison.OrdinalIgnoreCase) &&
                (GetProcessStart(processId) >= _launchedAt || BelongsToGame(window));
        }

        private static bool IsTopLevel(IntPtr window)
        {
            const int extendedStyle = -20, toolWindow = 0x80, owner = 4;
            return IsWindowVisible(window) && GetWindow(window, owner) == IntPtr.Zero &&
                (GetWindowLong(window, extendedStyle) & toolWindow) == 0;
        }

        /// <summary>A game that asks for exclusive fullscreen while it is in the background can end up minimized.</summary>
        public IntPtr FindMinimized()
        {
            GrowFamily();
            var found = IntPtr.Zero;
            EnumWindows((window, _) =>
            {
                if (!IsIconic(window) || !IsTopLevel(window) || !BelongsToGame(window)) return true;
                found = window;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// Being in front counts most, then covering the monitor, then size. A launcher can cover its monitor behind a
        /// windowed game, and on a large monitor it can be larger than a fullscreen game on a small one.
        /// </summary>
        internal static long Rank(bool coversMonitor, bool isForeground, long area) =>
            area + (isForeground ? 1L << 41 : 0) + (coversMonitor ? 1L << 40 : 0);

        private bool BelongsToGame(IntPtr window)
        {
            GetWindowThreadProcessId(window, out var processId);
            var path = GetProcessPath(processId);
            if (path != null && OtherPrograms.Contains(Path.GetFileNameWithoutExtension(path))) return false;
            if (_family.TryGetValue(processId, out var start) && GetProcessStart(processId) == start) return true;
            return path != null && _installFolder != null && path.StartsWith(_installFolder, StringComparison.OrdinalIgnoreCase);
        }

        private bool IsNewProgram(IntPtr window)
        {
            GetWindowThreadProcessId(window, out var processId);
            var name = GetProgramName(processId);
            return name != null && !OtherPrograms.Contains(name) && GetProcessStart(processId) >= _launchedAt;
        }

        private static bool Covers(Rect bounds, IntPtr window)
        {
            var screen = GetMonitor(window).Bounds;
            return bounds.Left <= screen.Left && bounds.Top <= screen.Top && bounds.Right >= screen.Right && bounds.Bottom >= screen.Bottom;
        }

        private static bool IsMainWindowLike(IntPtr window, out Rect bounds, out long area)
        {
            const int extendedStyle = -20, toolWindow = 0x80, cloakedAttribute = 14;
            area = 0;
            bounds = default;
            if (!IsWindowVisible(window) || IsIconic(window) || (GetWindowLong(window, extendedStyle) & toolWindow) != 0) return false;
            if (DwmGetWindowAttribute(window, cloakedAttribute, out var cloaked, 4) == 0 && cloaked != 0) return false;
            if (!GetWindowRect(window, out bounds)) return false;
            var width = bounds.Right - bounds.Left;
            var height = bounds.Bottom - bounds.Top;
            area = (long)width * height;
            return width >= 320 && height >= 240;
        }

        // Kept between calls, so children stay known after a launcher in the middle has exited.
        private void GrowFamily()
        {
            if (_family.Count == 0) return;
            var parents = GetParents();
            bool grew;
            do
            {
                grew = false;
                foreach (var pair in parents)
                {
                    if (!_family.TryGetValue(pair.Value, out var parentStart)) continue;
                    var start = GetProcessStart(pair.Key);
                    if (start == null || start < parentStart) continue;
                    if (_family.TryGetValue(pair.Key, out var known) && known == start) continue;
                    // Skip children of a newer process that got the parent's old ID.
                    var currentParent = GetProcessStart(pair.Value);
                    if (currentParent != null && currentParent != parentStart && currentParent <= start) continue;
                    _family[pair.Key] = start.Value;
                    grew = true;
                }
            }
            while (grew);
        }

        /// <summary>The folder with a trailing separator, or null if it is too general to identify a game.</summary>
        internal static string? GetUsableFolder(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;
            try
            {
                if (!Path.IsPathRooted(directory)) return null;
                var full = Path.GetFullPath(directory).TrimEnd('\\', '/') + '\\';
                if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)) return null;
                var shared = new[]
                {
                    Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.SystemX86,
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                    Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory,
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData
                }.Select(Environment.GetFolderPath).Concat(new[] { Environment.GetEnvironmentVariable("ProgramW6432") });
                return shared.Any(folder => !string.IsNullOrEmpty(folder) &&
                    (folder!.TrimEnd('\\') + '\\').StartsWith(full, StringComparison.OrdinalIgnoreCase)) ? null : full;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        /// <summary>UTC, or null if the process is gone or protected.</summary>
        internal static DateTime? GetProcessStart(int processId)
        {
            var process = OpenProcess(QueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero) return null;
            try
            {
                return GetStart(process);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        private static DateTime? GetStart(IntPtr process) =>
            GetProcessTimes(process, out var created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created) : (DateTime?)null;

        private static string? GetPath(IntPtr process)
        {
            var path = new StringBuilder(1024);
            var length = path.Capacity;
            return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
        }

        private static string? GetProcessPath(int processId)
        {
            var process = OpenProcess(QueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero) return null;
            try
            {
                return GetPath(process);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        private static string? GetProgramName(int processId) => Path.GetFileNameWithoutExtension(GetProcessPath(processId));

        private static Dictionary<int, int> GetParents()
        {
            var parents = new Dictionary<int, int>();
            var snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) return parents;
            try
            {
                var entry = new ProcessEntry { Size = Marshal.SizeOf(typeof(ProcessEntry)) };
                for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
                    parents[entry.ProcessId] = entry.ParentProcessId;
                return parents;
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        private static MonitorInfo GetMonitor(IntPtr window)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfo(MonitorFromWindow(window, 2), ref info);
            return info;
        }

        private const int QueryLimitedInformation = 0x1000, Terminate = 1, Synchronize = 0x100000;
        private static readonly int OwnProcessId = GetCurrentProcessId();

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect Bounds, WorkArea;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public int Size, Usage, ProcessId;
            public IntPtr DefaultHeap;
            public int Module, Threads, ParentProcessId, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        }

        private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, int relation);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
        [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, int exitCode);
        [DllImport("kernel32.dll")] private static extern int WaitForSingleObject(IntPtr handle, int milliseconds);
        [DllImport("kernel32.dll")] private static extern int GetCurrentProcessId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PostMessageW")] private static extern bool PostMessage(IntPtr window, int message, IntPtr first, IntPtr second);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(int flags, int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    }
}
