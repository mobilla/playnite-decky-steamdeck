using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;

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
            var hash = typeof(WindowsSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "WindowsSetupSha256").Value;
            var encodedPath = Convert.ToBase64String(Encoding.UTF8.GetBytes(script));
            var encodedUser = Convert.ToBase64String(Encoding.UTF8.GetBytes(user));
            var bootstrap = $@"
$ErrorActionPreference = 'Stop'
$path = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedPath}'))
$user = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encodedUser}'))
$bytes = [IO.File]::ReadAllBytes($path)
$sha = [Security.Cryptography.SHA256]::Create()
try {{ $actual = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }}
finally {{ $sha.Dispose() }}
if ($actual -ne '{hash}') {{ throw 'The Windows setup script did not pass its integrity check.' }}
$reader = [IO.StreamReader]::new([IO.MemoryStream]::new($bytes), [Text.Encoding]::UTF8, $true)
try {{ $text = $reader.ReadToEnd() }}
finally {{ $reader.Dispose() }}
& ([scriptblock]::Create($text)) -Port {port} -User $user -FromPlaynite
exit $LASTEXITCODE
";
            var command = Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap));
            var start = new ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {command}")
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
