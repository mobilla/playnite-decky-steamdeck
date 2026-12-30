using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>Runs setup-windows.ps1, which comes with this extension, as administrator.</summary>
    internal static class WindowsSetup
    {
        // As in the script.
        private const int Done = 0, DoneOnPublicNetwork = 2;

        /// <summary>The file that runs as administrator. The settings page shows it to the user.</summary>
        public static string ScriptPath => Path.Combine(Path.GetDirectoryName(typeof(WindowsSetup).Assembly.Location), "setup-windows.ps1");

        /// <summary>Returns once the script has ended, with a text for the user.</summary>
        public static string Run(int port, out bool succeeded)
        {
            succeeded = false;
            var script = ScriptPath;
            if (!File.Exists(script)) return "setup-windows.ps1 is missing from the extension's folder. Install the extension again.";

            string user;
            // Named here, because another account may approve the prompt.
            using (var identity = WindowsIdentity.GetCurrent()) user = identity.Name;
            var start = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Port {port} -User \"{user}\" -FromPlaynite")
            {
                UseShellExecute = true,
                Verb = "runas"
            };
            try
            {
                using (var process = Process.Start(start))
                {
                    if (process == null) return "Windows did not start the setup.";
                    process.WaitForExit();
                    succeeded = process.ExitCode == Done || process.ExitCode == DoneOnPublicNetwork;
                    if (process.ExitCode == DoneOnPublicNetwork)
                        return "Windows is set up, but a network of this PC is set to Public. The Steam Deck can only connect over a Private one.";
                    return succeeded ? "Windows is set up." : "The setup did not finish.";
                }
            }
            catch (Win32Exception ex)
            {
                const int cancelled = 1223;
                return ex.NativeErrorCode == cancelled ? "Nothing was changed, because the Windows prompt was declined." : $"The setup could not start: {ex.Message}";
            }
        }
    }
}
