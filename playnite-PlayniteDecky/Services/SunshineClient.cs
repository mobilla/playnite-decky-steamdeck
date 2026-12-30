using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PlayniteDeckyExtension.Services
{
    internal class SunshineStatus
    {
        public bool Configured { get; set; }
        public bool Reachable { get; set; }
        public string? Message { get; set; }
    }

    internal class MonitorMatch
    {
        public const string Matched = "matched", NotConfigured = "notConfigured", NotFound = "notFound", Busy = "busy", Failed = "failed";

        public string Result { get; }
        public string? Message { get; }
        /// <summary>There is nothing to stream from.</summary>
        public bool IsSunshineDown { get; set; }

        public MonitorMatch(string result, string? message = null)
        {
            Result = result;
            Message = message;
        }
    }

    internal class SunshineException : Exception
    {
        /// <summary>Null if Sunshine did not answer.</summary>
        public HttpStatusCode? Status { get; }

        public SunshineException(HttpStatusCode? status) : base("Sunshine request failed") => Status = status;
    }

    /// <summary>What Sunshine's log says about the running process. Sunshine starts a new log with each start.</summary>
    internal class SunshineLog
    {
        /// <summary>False if Sunshine is set to log warnings and errors only. The rest is unknown then.</summary>
        public bool HasDetails { get; private set; }
        public string OutputName { get; private set; } = string.Empty;
        /// <summary>Streams that run, or that have started and still wait for their client.</summary>
        public int Streams { get; private set; }
        /// <summary>Clients that asked for a stream while none was running, so far.</summary>
        public int Launches { get; private set; }
        /// <summary>The PC's time at the last step of a launch whose stream has not started, if any.</summary>
        public DateTime? LaunchingAt { get; private set; }
        /// <summary>A launch waits for a command that runs before its app. That can take any time.</summary>
        public bool IsPreparingApp { get; private set; }
        /// <summary>A launch starts its app. From a slow drive that can take a while.</summary>
        public bool IsOpeningApp { get; private set; }
        /// <summary>As the running process uses it, or null for its default.</summary>
        public string? PingTimeout { get; private set; }

        public static SunshineLog Read(TextReader reader)
        {
            const string output = "config: 'output_name' = ", pingTimeout = "config: 'ping_timeout' = ", started = "]: Info: New streaming session started";
            var log = new SunshineLog();
            var countsStarts = false;
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                // Sunshine prepares the display before it accepts a client, and logs one of these for it.
                if (line.Contains("]: Info: Scheduling display device configuration") ||
                    line.Contains("]: Info: Display device configuration is disabled") ||
                    line.Contains("]: Error: Failed to parse display device configuration"))
                {
                    log.Launches++;
                    log.SetLaunching(line);
                }
                else if (line.Contains("]: Info: Executing Do Cmd: [")) log.SetLaunching(line, isPreparingApp: true);
                else if (line.Contains("]: Info: Executing: [")) log.SetLaunching(line, isOpeningApp: true);
                else if (line.Contains("]: Info: Executing [Desktop]")) log.SetLaunching(line);
                // The command or the app failed or has ended.
                else if (line.Contains("]: Error: Couldn't run [") || line.Contains("]: Warning: Couldn't run [") ||
                    line.Contains("]: Info: App exited with code [")) log.IsPreparingApp = log.IsOpeningApp = false;
                else if (line.Contains("]: Error: [") && (line.Contains("] exited with code [") || line.Contains("] wait failed with error code [")))
                    log.IsPreparingApp = false;
                // Of two threads that wait for a client's first packet, each can log this for the same stream.
                if (log.Streams == 1 && line.EndsWith("]: Error: Initial Ping Timeout", StringComparison.Ordinal)) log.Streams = 0;
                if (!line.Contains("]: Info: ")) continue;
                log.HasDetails = true;
                var index = line.IndexOf(output, StringComparison.Ordinal);
                if (index >= 0)
                {
                    log.OutputName = line.Substring(index + output.Length).Trim();
                }
                else if ((index = line.IndexOf(pingTimeout, StringComparison.Ordinal)) >= 0)
                {
                    log.PingTimeout = line.Substring(index + pingTimeout.Length).Trim();
                }
                else if (line.Contains(started))
                {
                    log.SetLaunched();
                    // Sunshine adds its own count, which corrects streams that ended without a line.
                    countsStarts = true;
                    var count = Regex.Match(line, @"\[active sessions: (\d+)\]$");
                    log.Streams = count.Success ? int.Parse(count.Groups[1].Value) : log.Streams + 1;
                }
                else if (line.EndsWith("]: Info: CLIENT CONNECTED", StringComparison.Ordinal))
                {
                    log.SetLaunched();
                    log.Streams = countsStarts ? Math.Max(log.Streams, 1) : log.Streams + 1;
                }
                // A client that times out, such as a Deck that went to sleep, gets no "disconnected" line.
                else if (log.Streams > 0 && (line.EndsWith("]: Info: CLIENT DISCONNECTED", StringComparison.Ordinal) ||
                    line.EndsWith(": Ping Timeout", StringComparison.Ordinal)))
                {
                    log.Streams--;
                }
            }
            return log;
        }

        private void SetLaunching(string line, bool isPreparingApp = false, bool isOpeningApp = false)
        {
            // Such as [2026-01-31 12:34:56.789]. A time that cannot be read counts as now.
            var time = Regex.Match(line, @"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)");
            LaunchingAt = time.Success && DateTime.TryParseExact(time.Groups[1].Value, "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : DateTime.Now;
            IsPreparingApp = isPreparingApp;
            IsOpeningApp = isOpeningApp;
        }

        private void SetLaunched()
        {
            LaunchingAt = null;
            IsPreparingApp = IsOpeningApp = false;
        }
    }

    internal enum StreamActivity
    {
        None,
        /// <summary>No app is open, but a client has asked for one a moment ago.</summary>
        Launching,
        /// <summary>An app is open. A client may be about to connect to it, or it was left open after a stream.</summary>
        AppOnly,
        /// <summary>Also if in doubt.</summary>
        Stream
    }

    /// <summary>Talks to Sunshine's web API on this PC. Messages never contain the password.</summary>
    internal class SunshineClient
    {
        internal static TimeSpan RestartTimeout = TimeSpan.FromSeconds(60);
        // How long Sunshine may take to set up the display and the encoder for a client, before it opens the app.
        private static readonly TimeSpan SetupTime = TimeSpan.FromSeconds(12);
        // Whoever sets a longer ping_timeout keeps the monitor if an app is open.
        private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);
        private readonly int _webPort;
        private readonly string _user;
        private readonly string _password;

        public SunshineClient(PluginSettings settings)
        {
            _webPort = settings.SunshinePort;
            _user = settings.SunshineUser;
            _password = settings.GetSunshinePassword();
        }

        /// <summary>True if its game stream server answers.</summary>
        public bool IsRunning => GetServerInfo() != null;

        /// <summary>No app is open in Sunshine, not even for a client that has lost its connection.</summary>
        public bool IsFree
        {
            get
            {
                // A failed request alone says nothing: Windows takes longer to refuse a connection than we wait for an answer.
                return GetServerInfo()?.Contains("SUNSHINE_SERVER_FREE") ?? !IsPortOpen(_webPort - 1);
            }
        }

        public bool IsConfigured => _user.Length > 0 && _password.Length > 0;

        public SunshineStatus GetStatus()
        {
            if (!IsConfigured)
            {
                return new SunshineStatus
                {
                    Reachable = IsRunning,
                    Message = "Enter the Sunshine user name and password in the extension's settings in Playnite."
                };
            }

            try
            {
                ReadConfig();
                return new SunshineStatus { Configured = true, Reachable = true };
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return new SunshineStatus
                {
                    Configured = true,
                    Reachable = !(ex is SunshineException { Status: null }),
                    Message = Explain(ex)
                };
            }
        }

        /// <summary>The settings that decide which monitor is streamed and in which mode. Empty without a login.</summary>
        public Dictionary<string, string> GetDisplaySettings()
        {
            var found = new Dictionary<string, string>();
            if (!IsConfigured) return found;
            try
            {
                foreach (var setting in ReadConfig())
                {
                    if (setting.Key == "output_name" || setting.Key == "adapter_name" || setting.Key.StartsWith("dd_"))
                        found[setting.Key] = setting.Value?.ToString() ?? string.Empty;
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
            }
            return found;
        }

        /// <summary>Makes Sunshine capture the monitor. It reads that setting only when it starts, so this can restart it.</summary>
        /// <param name="backupFolder">Gets Sunshine's settings from before the first change and before the latest one.</param>
        /// <param name="isUrgent">Asked while waiting. If true, the monitor stays as it is.</param>
        public MonitorMatch StreamMonitor(string outputId, bool mayRestart, string backupFolder, Func<bool> isUrgent, CancellationToken cancellation)
        {
            const string busy = "Sunshine cannot switch to the game's monitor during a stream.";
            try
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var config = ReadConfig();
                    var saved = config["output_name"]?.ToString() ?? string.Empty;
                    var log = TryReadLog();
                    // The file can be ahead of the running process.
                    if (IsSame(log?.HasDetails == true ? log.OutputName : saved, outputId)) return new MonitorMatch(MonitorMatch.Matched);
                    if (log == null)
                        return new MonitorMatch(MonitorMatch.Busy, "Could not tell whether Sunshine is streaming, so its monitor was left as it is.");
                    if (!mayRestart) return new MonitorMatch(MonitorMatch.Busy, busy);
                    // Here too, the file can be ahead.
                    var lifetime = GetLaunchLifetime(log.HasDetails ? log.PingTimeout : config["ping_timeout"]?.ToString());
                    var activity = WaitForClients(log.Launches, lifetime, isUrgent, cancellation);
                    if (activity == StreamActivity.Stream) return new MonitorMatch(MonitorMatch.Busy, busy);

                    if (!IsSame(saved, outputId))
                    {
                        if (!TryBackUp(config, backupFolder))
                            return new MonitorMatch(MonitorMatch.Failed, "Could not back up Sunshine's settings, so its monitor was left as it is.");
                        if (HasNewClient(log.Launches, lifetime, activity)) return new MonitorMatch(MonitorMatch.Busy, busy);
                        // Someone may be saving settings on Sunshine's web page.
                        if (!JToken.DeepEquals(ReadConfig(), config)) continue;

                        cancellation.ThrowIfCancellationRequested();
                        Send("POST", "/api/config", SetOutput(config, outputId), 10000, ReadStatus);
                        config["output_name"] = outputId;
                        if (!JToken.DeepEquals(ReadConfig(), config))
                            return new MonitorMatch(MonitorMatch.Failed, "Sunshine did not save its settings as expected, so it was not restarted.");
                    }

                    // Sunshine cannot refuse new streams, so one that starts between this check and the restart is lost.
                    if (HasNewClient(log.Launches, lifetime, activity))
                        return new MonitorMatch(MonitorMatch.Busy, "A stream has just started. Sunshine switches to the game's monitor at its next restart.");
                    cancellation.ThrowIfCancellationRequested();
                    Restart();
                    return WaitForRestart(outputId);
                }
                return new MonitorMatch(MonitorMatch.Failed, "Sunshine's settings were being changed, so its monitor was left as it is.");
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return new MonitorMatch(MonitorMatch.Failed, Explain(ex));
            }
        }

        private static bool TryBackUp(JObject config, string folder)
        {
            try
            {
                var json = config.ToString(Formatting.Indented);
                Directory.CreateDirectory(folder);
                var original = Path.Combine(folder, "sunshine-settings-original.json");
                if (!File.Exists(original)) File.WriteAllText(original, json);
                File.WriteAllText(Path.Combine(folder, "sunshine-settings-latest.json"), json);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        // Sunshine replaces its whole file with what it gets, so every other setting is sent back as it came.
        internal static string SetOutput(JObject config, string outputId)
        {
            var body = (JObject)config.DeepClone();
            // Facts about Sunshine that it adds to its answer.
            foreach (var name in new[] { "status", "platform", "version" }) body.Remove(name);
            body["output_name"] = outputId;
            return body.ToString(Formatting.None);
        }

        internal static JObject ParseConfig(string json)
        {
            // Json.NET would otherwise rewrite values that look like dates.
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        private JObject ReadConfig() => Send("GET", "/api/config", null, 4000, ReadStatus);

        private SunshineLog ReadLog() => Send("GET", "/api/logs", null, 10000, SunshineLog.Read);

        private SunshineLog? TryReadLog()
        {
            try
            {
                return ReadLog();
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return null;
            }
        }

        private static JObject ReadStatus(TextReader reader)
        {
            var answer = ParseConfig(reader.ReadToEnd());
            if (answer["status"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) != true)
                throw new IOException("Sunshine refused the request");
            return answer;
        }

        /// <param name="launches">How many launches are known. One more is a client on its way.</param>
        private StreamActivity GetActivity(int launches, TimeSpan launchLifetime)
        {
            // In this order, a client that comes in between shows up in the log.
            var info = GetServerInfo();
            var log = TryReadLog();
            if (log == null || log.Launches > launches || log.IsPreparingApp) return StreamActivity.Stream;
            // Free means that no app runs, and a stream needs one. A launch opens its app only after some preparations.
            if (info != null && info.Contains("SUNSHINE_SERVER_FREE"))
            {
                var lifetime = launchLifetime > SetupTime ? launchLifetime : SetupTime;
                var age = DateTime.Now - log.LaunchingAt;
                // Not for ever: Sunshine logs nothing if the client closes the app before its stream starts.
                if (log.IsOpeningApp && age < LongestWait) return StreamActivity.Stream;
                return age < lifetime ? StreamActivity.Launching : StreamActivity.None;
            }
            return !log.HasDetails || log.Streams > 0 ? StreamActivity.Stream : StreamActivity.AppOnly;
        }

        /// <summary>
        /// Watches a launch until its app is open or its time is up. If an app is open, watches for as long as a client
        /// that Sunshine has accepted may take to connect.
        /// </summary>
        private StreamActivity WaitForClients(int launches, TimeSpan launchLifetime, Func<bool> isUrgent, CancellationToken cancellation)
        {
            var giveUpAt = DateTime.UtcNow + LongestWait;
            DateTime? end = null;
            while (true)
            {
                var now = DateTime.UtcNow;
                var activity = GetActivity(launches, launchLifetime);
                if (activity == StreamActivity.None || activity == StreamActivity.Stream) return activity;
                if (activity == StreamActivity.AppOnly)
                {
                    if (now >= end) return activity;
                    // From when the app was first seen, which may be after a launch.
                    end = end ?? now + launchLifetime;
                }
                if (now >= giveUpAt || end > giveUpAt) return StreamActivity.Stream;
                if (isUrgent()) return StreamActivity.Stream;
                if (cancellation.WaitHandle.WaitOne(500)) throw new OperationCanceledException(cancellation);
            }
        }

        /// <param name="before">What <see cref="WaitForClients"/> found. An app that has opened since then has a client.</param>
        private bool HasNewClient(int launches, TimeSpan launchLifetime, StreamActivity before) =>
            GetActivity(launches, launchLifetime) > before;

        // Sunshine drops an accepted client that has not connected after ping_timeout. The rest is for its own preparations.
        internal static TimeSpan GetLaunchLifetime(string? pingTimeout)
        {
            var isSet = int.TryParse(pingTimeout, out var timeout) && timeout >= 0;
            return TimeSpan.FromMilliseconds((isSet ? timeout : 10000) + 2000.0);
        }

        private void Restart()
        {
            try
            {
                Send("POST", "/api/restart", string.Empty, 5000, reader => reader.ReadToEnd());
            }
            catch (Exception ex) when (IsExpected(ex) && (ex as SunshineException)?.Status == null)
            {
                // Sunshine usually exits without an answer, or in the middle of one.
            }
        }

        // Not cancellable: whoever comes next needs Sunshine too.
        private MonitorMatch WaitForRestart(string outputId)
        {
            var deadline = DateTime.UtcNow + RestartTimeout;
            var wentDown = false;
            var isUp = false;
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(250);
                isUp = IsRunning;
                if (!isUp)
                {
                    wentDown = true;
                    continue;
                }
                // Only the new process logs the new monitor. Without that line, it must have been seen to go down.
                var log = TryReadLog();
                if (log != null && (log.HasDetails ? IsSame(log.OutputName, outputId) : wentDown)) return new MonitorMatch(MonitorMatch.Matched);
            }
            return isUp
                ? new MonitorMatch(MonitorMatch.Failed, "Sunshine did not switch to the game's monitor.")
                : new MonitorMatch(MonitorMatch.Failed, "Sunshine did not come back after switching to the game's monitor. The game is still running.") { IsSunshineDown = true };
        }

        /// <summary>The game stream server's public answer, or null if it is not running.</summary>
        private string? GetServerInfo()
        {
            try
            {
                // The web UI port is always one above the game stream port.
                var request = CreateRequest($"http://127.0.0.1:{_webPort - 1}/serverinfo", 2000);
                using (var response = GetResponse(request))
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return null;
            }
        }

        private static bool IsPortOpen(int port) =>
            IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port);

        private T Send<T>(string method, string path, string? body, int timeout, Func<TextReader, T> read)
        {
            var request = CreateRequest($"https://127.0.0.1:{_webPort}{path}", timeout);
            request.Method = method;
            // Sunshine signs its own certificate. This request only ever goes to this PC.
            request.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => request.RequestUri.IsLoopback;
            request.Headers[HttpRequestHeader.Authorization] =
                "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_user}:{_password}"));
            if (body != null)
            {
                var bytes = Encoding.UTF8.GetBytes(body);
                request.ContentType = "application/json";
                request.ContentLength = bytes.Length;
                using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
            }

            using (var response = GetResponse(request))
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8)) return read(reader);
        }

        private static HttpWebResponse GetResponse(HttpWebRequest request)
        {
            HttpWebResponse? response;
            try
            {
                response = (HttpWebResponse)request.GetResponse();
            }
            catch (WebException ex)
            {
                response = ex.Response as HttpWebResponse;
            }
            if (response?.StatusCode == HttpStatusCode.OK) return response;
            var status = response?.StatusCode;
            response?.Dispose();
            throw new SunshineException(status);
        }

        private static HttpWebRequest CreateRequest(string url, int timeout)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Timeout = timeout;
            request.ReadWriteTimeout = timeout;
            request.Proxy = null;
            // Pooled connections would not survive a restart of Sunshine.
            request.KeepAlive = false;
            request.AllowAutoRedirect = false;
            request.ServicePoint.Expect100Continue = false;
            return request;
        }

        private string Explain(Exception ex)
        {
            if (ex is WebException || ex is SunshineException { Status: null })
                return $"Could not reach Sunshine on port {_webPort}. Check that it is running and that the port is right.";
            switch ((ex as SunshineException)?.Status)
            {
                case null:
                    return "Sunshine gave an unexpected answer.";
                case HttpStatusCode.Unauthorized:
                    return "Sunshine did not accept the user name or password.";
                case HttpStatusCode.TemporaryRedirect: // To its welcome page.
                    return "Sunshine has no user name yet. Open its web page on this PC and create one.";
                default:
                    return "Sunshine refused the request.";
            }
        }

        private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool IsExpected(Exception ex) =>
            ex is SunshineException || ex is WebException || ex is IOException || ex is JsonException;
    }
}
