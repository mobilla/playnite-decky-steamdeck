using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using PlayniteDeckyExtension.Models;
using PlayniteDeckyExtension.Views;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace PlayniteDeckyExtension.Services
{
    /// <summary>What the server runs with, or why it does not. Replaced, never changed.</summary>
    internal class ServerState
    {
        public bool IsRunning { get; set; }
        /// <summary>The one that it uses, or that it could not start with.</summary>
        public int Port { get; set; }
        public string? Problem { get; set; }
    }

    public class ApiServer : IDisposable
    {
        private readonly IPlayniteAPI _playniteApi;
        private readonly PluginSettings _settings;
        private readonly LaunchManager _launcher;
        private readonly PairedDecks _decks;
        private readonly ImageService _images = new ImageService();
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };
        /// <summary>The Deck asks for an update of this extension if it needs a higher one.</summary>
        internal const int Version = 5;
        private readonly KeepAwake _awake = new KeepAwake();
        private readonly PairingManager _pairing = new PairingManager();
        // Held while the server starts or stops. Never notify under it: that waits for the UI thread, which may want it too.
        private readonly object _lifecycle = new object();
        private volatile ServerState _state = new ServerState();
        private HttpListener? _listener;
        private DiscoveryResponder? _discovery;
        private bool _isDisposed;
        private bool _isSettingUp;

        internal ServerState State => _state;

        /// <summary>The state may be different now. Raised on any thread.</summary>
        internal event Action? Changed;

        internal ApiServer(IPlayniteAPI playniteApi, PluginSettings settings, LaunchManager launcher, PairedDecks decks)
        {
            _playniteApi = playniteApi;
            _settings = settings;
            _launcher = launcher;
            _decks = decks;
        }

        /// <summary>Does not throw. The state tells how it went.</summary>
        internal void Start() => Change(() => !_state.IsRunning);

        internal void Restart() => Change(() => true);

        /// <summary>Moves to the port in the settings, unless the server is stopped on purpose.</summary>
        internal void ApplyPort() => Change(() => (_state.IsRunning || _state.Problem != null) && _state.Port != _settings.ApiPort);

        internal void Stop()
        {
            lock (_lifecycle) Close(new ServerState());
            Changed?.Invoke();
        }

        /// <summary>
        /// Prepares Windows for the port in the settings, which asks for an administrator, and starts the server. Returns a text for the user.
        /// </summary>
        internal string SetUpWindows()
        {
            bool wasRunning;
            int port;
            lock (_lifecycle)
            {
                // The settings can be closed and opened again while the script runs.
                if (_isSettingUp) return "The setup is already running. Look for its window.";
                if (_isDisposed) return string.Empty;
                _isSettingUp = true;
                port = _settings.ApiPort;
                wasRunning = _state.IsRunning;
                if (wasRunning) Close(new ServerState());
            }
            if (wasRunning) Changed?.Invoke();
            var succeeded = false;
            try
            {
                var text = WindowsSetup.Run(port, out succeeded);
                return succeeded && _settings.ApiPort != port
                    ? $"Windows is set up for port {port}, but the port was changed to {_settings.ApiPort} meanwhile. Select Set up Windows again for that one."
                    : text;
            }
            finally
            {
                lock (_lifecycle) _isSettingUp = false;
                if (succeeded) Restart();
                else if (wasRunning) Start();
            }
        }

        private void Change(Func<bool> isNeeded)
        {
            string? discoveryProblem;
            lock (_lifecycle)
            {
                // The setup needs the port to itself, and starts the server when it is done.
                if (_isDisposed || _isSettingUp || !isNeeded()) return;
                Close(new ServerState());
                // Read here, so that of several changes at once the last one has the latest value.
                discoveryProblem = Open(_settings.ApiPort);
            }

            const string id = "PlayniteDeckyDiscovery";
            _playniteApi.Notifications.Remove(id);
            if (discoveryProblem != null) _playniteApi.Notifications.Add(new NotificationMessage(id, discoveryProblem, NotificationType.Error));
            Changed?.Invoke();
        }

        /// <summary>Returns what is wrong with discovery, if anything.</summary>
        private string? Open(int port)
        {
            var listener = new HttpListener();
            string fingerprint;
            try
            {
                fingerprint = ServerCertificate.GetFingerprint(port);
                if (fingerprint.Length == 0)
                {
                    listener.Close();
                    _state = new ServerState { Port = port, Problem = $"Port {port} has no HTTPS certificate. Select Set up Windows in the extension's settings." };
                    return null;
                }
                listener.Prefixes.Add($"https://*:{port}/");
                listener.Start();
            }
            catch (Exception ex)
            {
                listener.Close();
                _state = new ServerState { Port = port, Problem = Explain(ex, port) };
                return null;
            }
            _listener = listener;
            _state = new ServerState { IsRunning = true, Port = port };
            _ = Task.Run(() => ListenLoop(listener, fingerprint));

            // Discovery is a convenience, so the API keeps running without it.
            var discovery = new DiscoveryResponder(port, _settings.HostId);
            try
            {
                discovery.Start();
                _discovery = discovery;
                return null;
            }
            catch (Exception ex)
            {
                return $"The Steam Deck cannot find this PC automatically (UDP port {DiscoveryResponder.Port}): {ex.Message}";
            }
        }

        private static string Explain(Exception ex, int port)
        {
            const int accessDenied = 5, inUse = 32, conflict = 183;
            switch ((ex as HttpListenerException)?.ErrorCode)
            {
                case accessDenied:
                    return $"Windows does not let Playnite use port {port} yet. Select Set up Windows in the extension's settings.";
                case inUse:
                    return $"Another program uses port {port}. Close it, or choose another port in the extension's settings.";
                case conflict:
                    // Also if the port is reserved for HTTP but has a certificate, or the other way round.
                    return $"Port {port} is in use, or Windows is not set up for it. Select Set up Windows in the extension's settings, or choose another port.";
                default:
                    return ex.Message;
            }
        }

        private void Close(ServerState state)
        {
            _discovery?.Dispose();
            _discovery = null;
            var listener = _listener;
            _listener = null;
            _state = state;
            // Requests that are being answered lose their connection. The Deck asks again.
            listener?.Close();
        }

        private async Task ListenLoop(HttpListener listener, string fingerprint)
        {
            var problem = "Windows stopped it.";
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequest(context, listener, fingerprint));
                }
                catch (Exception ex)
                {
                    // Expected after a stop. Otherwise there is nobody left to listen.
                    problem = ex.Message;
                    break;
                }
            }

            lock (_lifecycle)
            {
                if (_listener != listener) return;
                Close(new ServerState { Port = _state.Port, Problem = problem });
            }
            Changed?.Invoke();
        }

        private async Task HandleRequest(HttpListenerContext context, HttpListener listener, string fingerprint)
        {
            var request = context.Request;
            var response = context.Response;
            try
            {
                var path = request.Url?.AbsolutePath ?? "/";
                // Pairing is how a client gets the token, and with "identify" it finds out whether this PC is the one that gave it.
                // Browsers send Origin, the Decky backend does not.
                var isOpen = path.StartsWith("/api/v1/pair/", StringComparison.Ordinal) || path == "/api/v1/identify";
                if (isOpen ? request.Headers["Origin"] != null : !IsAuthorized(request))
                {
                    response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    response.AddHeader("WWW-Authenticate", "Bearer");
                    await Write(response, new { error = "Missing or invalid bearer token" });
                    return;
                }

                if (!isOpen) _awake.Touch();
                object content;
                try
                {
                    var body = await RequestBody.Read(request.InputStream, request.ContentLength64,
                        isOpen ? RequestBody.PublicLimit : RequestBody.AuthenticatedLimit);
                    content = await RouteRequest(request, path, fingerprint, body);
                }
                catch (RequestBodyTooLargeException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.RequestEntityTooLarge;
                    response.KeepAlive = false;
                    content = new { error = ex.Message };
                }
                catch (UnknownDeckException)
                {
                    response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    content = new { error = "This Deck is no longer paired. Pair with this PC again." };
                }
                catch (ArgumentException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.BadRequest;
                    content = new { error = ex.Message };
                }
                catch (KeyNotFoundException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    content = new { error = ex.Message };
                }
                catch (ConflictException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.Conflict;
                    content = new { error = ex.Message };
                }
                catch (Exception ex)
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    content = new { error = "Playnite could not complete the request" };
                    _playniteApi.Notifications.Add(new NotificationMessage(
                        "PlayniteDeckyApiError",
                        $"API error: {ex.Message}",
                        NotificationType.Error));
                }

                await Write(response, content);
            }
            catch (Exception ex)
            {
                // A stopped server cannot answer.
                if (listener.IsListening)
                    _playniteApi.Notifications.Add(new NotificationMessage(
                        "PlayniteDeckyApiError",
                        $"Request handling error: {ex.Message}",
                        NotificationType.Error));
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException || ex is InvalidOperationException)
                {
                    // The server has stopped, or the Deck is gone.
                }
            }
        }

        private bool IsAuthorized(HttpListenerRequest request)
        {
            var auth = request.Headers["Authorization"];
            const string bearer = "Bearer ";
            if (auth == null || !auth.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)) return false;

            var token = auth.Substring(bearer.Length).Trim();
            return Handshake.IsHex(token, 64, 64) && _decks.IsAuthorized(request.Headers["X-Playnite-Deck-Id"], token);
        }

        /// <summary>Sends bytes as a JPEG and anything else as JSON.</summary>
        private static Task Write(HttpListenerResponse response, object content)
        {
            var jpeg = content as byte[];
            response.ContentType = jpeg != null ? "image/jpeg" : "application/json";
            var buffer = jpeg ?? Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(content, JsonSettings));
            response.ContentLength64 = buffer.Length;
            return response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        }

        private sealed class UnknownDeckException : Exception { }

        private async Task<object> RouteRequest(HttpListenerRequest request, string path, string fingerprint, byte[] body)
        {
            const string gamePrefix = "/api/v1/games/";
            if (path.StartsWith(gamePrefix))
            {
                var parts = path.Substring(gamePrefix.Length).Split('/');
                var game = FindGame(parts[0]);
                switch ($"{request.HttpMethod} {string.Join("/", parts.Skip(1))}")
                {
                    case "GET ":
                        var details = GameMapper.ToDto(game, withDescription: true);
                        details.RunId = _launcher.GetRunId(game);
                        return details;
                    case "GET image": return await HandleImage(request, game);
                    case "GET actions": return await _launcher.GetActions(game);
                    case "GET windows": return await _launcher.GetWindows(game);
                    case "POST window": return await HandleChooseWindow(ReadBody(body, request.ContentEncoding), game);
                    case "POST quit": return await HandleQuit(ReadBody(body, request.ContentEncoding), game);
                    case "POST install": return HandleInstall(game);
                }
            }

            switch ($"{request.HttpMethod} {path}")
            {
                case "POST /api/v1/pair/request": return HandlePairRequest(ReadBody(body, request.ContentEncoding));
                case "POST /api/v1/pair/confirm": return HandlePairConfirm(ReadBody(body, request.ContentEncoding), fingerprint);
                case "GET /api/v1/pair/status": return HandlePairStatus(request);
                case "POST /api/v1/pair/cancel": return HandlePairCancel(ReadBody(body, request.ContentEncoding));
                case "POST /api/v1/identify": return HandleIdentify(ReadBody(body, request.ContentEncoding), fingerprint);
                case "GET /api/v1/status": return HandleStatus();
                case "GET /api/v1/games": return HandleGames(request);
                case "GET /api/v1/filters": return FilterMapper.GetFilterDefinitions(_playniteApi.Database).ToList();
                case "GET /api/v1/sorts": return GameSorter.Offered.Select(sort => new { id = sort.Order.ToString(), label = sort.Label }).ToList();
                case "GET /api/v1/presets": return await HandlePresets();
                case "GET /api/v1/diagnostics": return new { text = await Task.Run(CreateDiagnostics) };
                case "GET /api/v1/play": return _launcher.GetSession();
                case "POST /api/v1/play": return await HandlePlay(ReadBody(body, request.ContentEncoding));
                case "POST /api/v1/play/stream-now": return _launcher.StreamNow(ReadRequestId(ReadBody(body, request.ContentEncoding, optional: true)));
                case "POST /api/v1/play/cancel": return _launcher.Cancel(ReadRequestId(ReadBody(body, request.ContentEncoding, optional: true)));
                default: throw new KeyNotFoundException($"Endpoint {request.HttpMethod} {path} not found");
            }
        }

        internal string CreateDiagnostics() => Diagnostics.Create(_playniteApi, _settings, _state, _launcher.GetSession().ScreenMode);

        private object HandlePairRequest(JObject body)
        {
            var deviceName = new string((body.GetValue("deviceName")?.ToString() ?? string.Empty)
                .Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();

            // Versions before 4 got the number from the PC, which someone in between could pass on.
            var commitment = body.GetValue("commitment")?.ToString();
            if (!Handshake.IsHex(commitment, 64, 64)) throw new ArgumentException("Update the Playnite plugin on your Steam Deck.");

            var session = _pairing.TryStart(deviceName.Length == 0 ? "Unknown device" : deviceName, commitment!)
                ?? throw new ArgumentException("Pairing is busy. Answer any prompt on your PC or wait 30 seconds and try again.");
            return new { requestId = session.RequestId, nonce = session.Nonce, hostName = HostInfo.Name, hostId = _settings.HostId, apiVersion = Version };
        }

        private object HandlePairConfirm(JObject body, string fingerprint)
        {
            if (!Guid.TryParseExact(body.GetValue("deckId")?.ToString(), "D", out var deckId) || deckId == Guid.Empty)
                throw new ArgumentException("Update the Playnite plugin on your Steam Deck.");
            var session = _pairing.Confirm(
                body.GetValue("requestId")?.ToString() ?? string.Empty, body.GetValue("nonce")?.ToString() ?? string.Empty, fingerprint, deckId)
                ?? throw new ArgumentException("This pairing is not valid anymore. Start again on the Steam Deck.");

            _ = _playniteApi.MainView.UIDispatcher.BeginInvoke(new Action(() =>
            {
                // The Deck may have cancelled by now.
                if (_pairing.IsWaiting(session)) PairingPrompt.Show(_playniteApi, session, approved => _pairing.Answer(session, approved));
            }));
            return new { };
        }

        /// <summary>For a Deck that knows this PC, but not whether this is still its address.</summary>
        private object HandleIdentify(JObject body, string fingerprint)
        {
            var nonce = body.GetValue("nonce")?.ToString();
            if (!Handshake.IsHex(nonce, 32, 128)) throw new ArgumentException("nonce must be 32 to 128 hex characters");
            var hostId = _settings.HostId;
            var proof = _decks.GetProof(body.GetValue("deckId")?.ToString(), nonce!, hostId, fingerprint)
                ?? throw new UnknownDeckException();
            return new { hostId, hostName = HostInfo.Name, proof };
        }

        private object HandlePairStatus(HttpListenerRequest request)
        {
            var state = _pairing.Collect(request.QueryString["requestId"] ?? string.Empty, out var approved);
            if (approved == null) return new { state = state.ToString().ToLowerInvariant() };
            var deck = _decks.Register(approved.DeckId, approved.DeviceName);
            return new { state = "approved", deckId = deck.Id, token = deck.Token };
        }

        private object HandlePairCancel(JObject body)
        {
            _pairing.Cancel(body.GetValue("requestId")?.ToString() ?? string.Empty);
            return new { };
        }

        private object HandleStatus()
        {
            return new
            {
                status = "ok",
                playniteVersion = _playniteApi.ApplicationInfo.ApplicationVersion.ToString(),
                apiVersion = Version,
                hostName = HostInfo.Name,
                hostId = _settings.HostId,
                wake = HostInfo.WakeTargets(),
                sunshine = new SunshineClient(_settings).GetStatus()
            };
        }

        private object HandleGames(HttpListenerRequest request)
        {
            var db = _playniteApi.Database;
            var parameters = request.QueryString;
            var query = parameters["q"];
            var platform = parameters["platform"];
            var page = ReadPositiveInteger(parameters["page"], "page", 1, int.MaxValue);
            var pageSize = ReadPositiveInteger(parameters["pageSize"], "pageSize", 100, 500);
            var installed = ReadBoolean(parameters["installed"], "installed");
            var filter = ReadFilter(parameters["filter"]);
            var preset = FindPreset(parameters["presetId"]);

            IEnumerable<Game> games;
            if (preset != null) games = PresetMapper.GetGames(_playniteApi, preset);
            else if (FilterMapper.HasField(filter, "hidden")) games = db.Games.ToList();
            else games = db.Games.Where(game => !game.Hidden).ToList();

            if (!string.IsNullOrEmpty(query))
                games = games.Where(g => g.Name?.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            if (!string.IsNullOrEmpty(platform))
                games = games.Where(g => g.Platforms?.Any(p => string.Equals(p.Name, platform, StringComparison.OrdinalIgnoreCase)) == true);
            if (installed != null) games = games.Where(g => g.IsInstalled == installed);
            if (filter != null) games = FilterMapper.ApplyFilters(games, filter);

            var sort = PresetMapper.GetSortOrder(preset);
            var sortAscending = PresetMapper.IsAscending(preset);
            if (!string.IsNullOrEmpty(parameters["sort"]))
            {
                if (!GameSorter.TryParse(parameters["sort"], out sort)) throw new ArgumentException("Unknown sort order");
                sortAscending = true;
            }
            sortAscending = ReadBoolean(parameters["sortAscending"], "sortAscending") ?? sortAscending;

            var libraries = sort == SortOrder.Library
                ? _playniteApi.Addons.Plugins.OfType<LibraryPlugin>().ToDictionary(plugin => plugin.Id, plugin => plugin.Name)
                : new Dictionary<Guid, string>();
            var sorted = GameSorter.Sort(games, sort, sortAscending,
                game => libraries.TryGetValue(game.PluginId, out var name) ? name : "Playnite");
            var offset = (int)Math.Min(sorted.Count, (long)(page - 1) * pageSize);
            var items = sorted.Skip(offset).Take(pageSize).Select(game => GameMapper.ToDto(game, withDescription: false)).ToList();

            return new { items, total = sorted.Count, page, pageSize, sort = sort.ToString(), sortAscending };
        }

        private FilterPreset? FindPreset(string? presetId)
        {
            if (string.IsNullOrEmpty(presetId)) return null;
            if (!Guid.TryParse(presetId, out var id)) throw new ArgumentException("Invalid preset ID");
            return _playniteApi.Database.FilterPresets?.Get(id) ?? throw new KeyNotFoundException("Preset not found");
        }

        private Game FindGame(string? gameId)
        {
            if (!Guid.TryParse(gameId, out var id)) throw new ArgumentException("Missing or invalid game ID");
            return _playniteApi.Database.Games.Get(id) ?? throw new KeyNotFoundException("Game not found");
        }

        private static FilterRequestDto? ReadFilter(string? json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                return JsonInput.Deserialize<FilterRequestDto>(json!, DateParseHandling.None)
                    ?? throw new ArgumentException("Invalid filter JSON");
            }
            catch (JsonException)
            {
                throw new ArgumentException("Invalid filter JSON");
            }
        }

        private static bool? ReadBoolean(string? value, string name)
        {
            if (string.IsNullOrEmpty(value)) return null;
            return bool.TryParse(value, out var result) ? result : throw new ArgumentException($"{name} must be true or false");
        }

        private static int ReadPositiveInteger(string? value, string name, int defaultValue, int maximum)
        {
            if (value == null) return defaultValue;
            if (int.TryParse(value, out var result) && result >= 1 && result <= maximum) return result;
            throw new ArgumentException($"{name} must be between 1 and {maximum}");
        }

        private async Task<object> HandleImage(HttpListenerRequest request, Game game)
        {
            var kind = request.QueryString["kind"] ?? "cover";
            if (kind != "cover" && kind != "background") throw new ArgumentException("kind must be cover or background");
            var width = ReadPositiveInteger(request.QueryString["width"], "width", ImageService.MaxWidth, ImageService.MaxWidth);

            var image = kind == "cover" ? game.CoverImage : game.BackgroundImage;
            var jpeg = GameMapper.GetImageId(image) == null
                ? null
                : await _images.GetJpeg(_playniteApi.Database.GetFullFilePath(image), width);
            return jpeg ?? throw new KeyNotFoundException($"This game has no {kind}");
        }

        private async Task<object> HandlePresets()
        {
            var presets = await UiThread.Run(_playniteApi, () => _playniteApi.MainView.GetSortedFilterPresets());
            return presets.Select(preset => PresetMapper.ToDto(_playniteApi, preset)).ToList();
        }

        private async Task<object> HandlePlay(JObject body)
        {
            var game = FindGame(body.GetValue("gameId")?.ToString());
            var requestId = ReadRequestId(body);
            var display = ReadDisplay(body.GetValue("display"));
            var screenMode = ReadScreenMode(body.GetValue("screenMode"));
            var action = body.GetValue("actionIndex");
            if (action == null || action.Type == JTokenType.Null) return await _launcher.Play(game, null, requestId, display, screenMode);
            if (action.Type != JTokenType.Integer || !int.TryParse(action.ToString(), out var index))
                throw new ArgumentException("actionIndex must be a whole number");
            return await _launcher.Play(game, index, requestId, display, screenMode);
        }

        private async Task<object> HandleQuit(JObject body, Game game)
        {
            var force = body.GetValue("force");
            var runId = body.GetValue("runId");
            if (runId?.Type != JTokenType.String) throw new ArgumentException("runId is missing");
            if (force != null && force.Type != JTokenType.Boolean) throw new ArgumentException("force must be true or false");
            await _launcher.Quit(game, runId.ToString(), force != null && (bool)force);
            return new { };
        }

        private async Task<object> HandleChooseWindow(JObject body, Game game)
        {
            var program = body.GetValue("program");
            if (program == null || program.Type == JTokenType.Null) return await _launcher.ChooseWindow(game, null);
            var name = program.Type == JTokenType.String ? program.ToString() : string.Empty;
            if (name.Length == 0 || name.Length > 200 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("program must be the name of a program");
            return await _launcher.ChooseWindow(game, name);
        }

        private object HandleInstall(Game game)
        {
            if (game.IsInstalled) throw new ConflictException($"{game.Name} is already installed.");
            if (game.IsInstalling) throw new ConflictException($"{game.Name} is already being installed.");
            // Not awaited: this can show a dialog on the PC, and returns when the user has closed it.
            _ = _playniteApi.MainView.UIDispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _playniteApi.InstallGame(game.Id);
                }
                catch (Exception ex)
                {
                    _playniteApi.Notifications.Add(new NotificationMessage(
                        "PlayniteDeckyInstall", $"Could not install {game.Name}: {ex.Message}", NotificationType.Error));
                }
            }));
            Diagnostics.Note($"Install {game.Name}");
            return new { };
        }

        private static DisplaySize? ReadDisplay(JToken? value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            int Read(string name, int low, int high)
            {
                var number = (value as JObject)?.GetValue(name);
                return number?.Type == JTokenType.Integer && int.TryParse(number.ToString(), out var result) && result >= low && result <= high
                    ? result
                    : throw new ArgumentException($"display needs a {name} from {low} to {high}");
            }
            return new DisplaySize { Width = Read("width", 640, 7680), Height = Read("height", 360, 4320), Fps = Read("fps", 10, 480) };
        }

        private static string ReadScreenMode(JToken? value)
        {
            if (value == null || value.Type == JTokenType.Null) return ScreenChoice.Resize;
            var mode = value.ToString();
            return mode == ScreenChoice.Resize || mode == ScreenChoice.Leave || mode == ScreenChoice.Virtual
                ? mode
                : throw new ArgumentException("screenMode must be resize, leave or virtual");
        }

        // A cancel or stream-now without a request ID goes for whatever session there is.
        private static string? ReadRequestId(JObject body)
        {
            var value = body.GetValue("requestId");
            if (value == null || value.Type == JTokenType.Null) return null;
            return Guid.TryParse(value.ToString(), out _) ? value.ToString() : throw new ArgumentException("requestId must be a GUID");
        }

        private static JObject ReadBody(byte[] bytes, Encoding encoding, bool optional = false)
        {
            using var reader = new StreamReader(new MemoryStream(bytes), encoding);
            try
            {
                var body = reader.ReadToEnd();
                return optional && string.IsNullOrWhiteSpace(body) ? new JObject() : JsonInput.ReadObject(body);
            }
            catch (JsonException)
            {
                throw new ArgumentException("The request body must be a JSON object");
            }
        }

        public void Dispose()
        {
            lock (_lifecycle)
            {
                _isDisposed = true;
                Close(new ServerState());
            }
            _awake.Dispose();
        }
    }
}
