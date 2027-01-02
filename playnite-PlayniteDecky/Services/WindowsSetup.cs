using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
        private const int ScriptVerificationFailed = 3;

        internal static string ScriptHash => typeof(WindowsSetup).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "WindowsSetupSha256").Value;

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
                $"-NoProfile -EncodedCommand {EncodeCommand(script, port, user, ScriptHash)}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.SystemDirectory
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
                    if (process.ExitCode == ScriptVerificationFailed)
                        return "Windows setup could not verify the installed script. Reinstall the extension before running it again.";
                    return succeeded ? "Windows is set up." : "The setup did not finish.";
                }
            }
            catch (Win32Exception ex)
            {
                const int cancelled = 1223;
                return ex.NativeErrorCode == cancelled ? "Nothing was changed, because the Windows prompt was declined." : $"The setup could not start: {ex.Message}";
            }
        }

        internal static string EncodeCommand(string scriptPath, int port, string user, string expectedHash)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            if (!Handshake.IsHex(expectedHash, 64, 64)) throw new ArgumentException("Invalid setup script hash.", nameof(expectedHash));

            // Only base64 data, a hex digest and an integer are substituted into the bootstrap.
            var script = $@"
$path = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Encode(scriptPath)}'))
$user = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Encode(user)}'))
try {{
    $bytes = [IO.File]::ReadAllBytes($path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {{ $digest = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '') }}
    finally {{ $sha.Dispose() }}
    if ($digest -ne '{expectedHash}') {{ exit {ScriptVerificationFailed} }}
    $reader = [IO.StreamReader]::new([IO.MemoryStream]::new($bytes))
    try {{ $text = $reader.ReadToEnd() }} finally {{ $reader.Dispose() }}
}} catch {{ exit {ScriptVerificationFailed} }}
$env:Path = [Environment]::SystemDirectory
$env:PSModulePath = [IO.Path]::Combine($PSHOME, 'Modules')
& ([scriptblock]::Create($text)) -Port {port.ToString(CultureInfo.InvariantCulture)} -User $user -FromPlaynite
exit 0
";
            return Encode(script);
        }

        private static string Encode(string value) => Convert.ToBase64String(Encoding.Unicode.GetBytes(value));
    }
}
