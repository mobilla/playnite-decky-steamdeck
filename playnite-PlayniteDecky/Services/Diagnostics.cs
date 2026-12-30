using Microsoft.Win32;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>
    /// What happened during the latest launches, for finding out why one went wrong. Holds game and program names. It adds no
    /// passwords, tokens, user names or addresses.
    /// </summary>
    internal static class Diagnostics
    {
        private const int Capacity = 120;
        private static readonly Queue<string> Events = new Queue<string>();

        public static void Note(string text)
        {
            lock (Events)
            {
                Events.Enqueue($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.f}  {text}");
                while (Events.Count > Capacity) Events.Dequeue();
            }
        }

        public static string Create(IPlayniteAPI api, PluginSettings settings, ServerState server, string? screenMode)
        {
            var text = new StringBuilder();
            void Line(string label, object? value) => text.AppendLine($"{label}: {value}");

            text.AppendLine("Playnite Decky, PC");
            Line("Extension", typeof(Diagnostics).Assembly.GetName().Version);
            Line("API", ApiServer.Version);
            Line("Playnite", $"{api.ApplicationInfo.ApplicationVersion} ({api.ApplicationInfo.Mode})");
            // Environment.OSVersion stops at Windows 8 for programs that do not name newer ones.
            Line("Windows build", Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", "unknown"));
            Line("Time", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Line("Server", server.IsRunning ? "running" : "stopped");
            Line("Server problem", server.Problem ?? "none");
            Line("Encrypted", server.IsEncrypted);
            Line("Start with Playnite", settings.AutoStart);
            Line("Screen mode of the latest launch", screenMode ?? "none");
            Line("Wake on LAN adapters", HostInfo.WakeTargets().Length);

            text.AppendLine().AppendLine("Monitors");
            foreach (var monitor in DisplayMonitor.GetActive())
            {
                text.AppendLine($"  {monitor.DeviceName} {monitor.FriendlyName}, {monitor.Width}x{monitor.Height}" +
                    $"{(monitor.IsPrimary ? ", main" : "")}, Sunshine ID {monitor.SunshineId ?? "unknown"}");
            }

            text.AppendLine().AppendLine("Sunshine");
            var sunshine = new SunshineClient(settings);
            var status = sunshine.GetStatus();
            Line("  Running", sunshine.IsRunning);
            Line("  Login entered", status.Configured);
            Line("  Problem", status.Message ?? "none");
            Line("  Stream the game's monitor", settings.MatchMonitor);
            // The name is free text, so it stays out.
            Line("  Application", settings.StreamApp == "Desktop" ? "Desktop" : "another one");
            foreach (var setting in sunshine.GetDisplaySettings()) Line($"  {setting.Key}", setting.Value);

            text.AppendLine().AppendLine("Latest events");
            string[] events;
            lock (Events) events = Events.ToArray();
            foreach (var item in events.DefaultIfEmpty("none since Playnite started")) text.AppendLine($"  {item}");
            return text.ToString();
        }
    }
}
