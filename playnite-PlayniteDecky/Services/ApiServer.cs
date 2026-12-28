using Playnite.SDK;
using Playnite.SDK.Models;
using PlayniteDeckyExtension.Models;
using PlayniteDeckyExtension.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace PlayniteDeckyExtension.Services
{
    public class ApiServer : IDisposable
    {
        private readonly IPlayniteAPI _playniteApi;
        private readonly PluginSettings _settings;
        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        };
        private readonly PairingManager _pairing = new PairingManager();
        private HttpListener? _listener;
        private DiscoveryResponder? _discovery;

        public bool IsRunning => _listener != null && _listener.IsListening;

        public ApiServer(IPlayniteAPI playniteApi, PluginSettings settings)
        {
            _playniteApi = playniteApi;
            _settings = settings;
        }

        public void Start()
        {
            if (IsRunning) return;

            var listener = new HttpListener();
            var scheme = _settings.UseSsl ? "https" : "http";
            try
            {
                listener.Prefixes.Add($"{scheme}://*:{_settings.ApiPort}/");
                listener.Start();
            }
            catch
            {
                listener.Close();
                throw;
            }
            _listener = listener;
            _ = Task.Run(() => ListenLoop(listener));
            StartDiscovery();
        }

        // Discovery is a convenience, so the API keeps running without it.
        private void StartDiscovery()
        {
            var discovery = new DiscoveryResponder(_settings);
            try
            {
                discovery.Start();
                _discovery = discovery;
            }
            catch (Exception ex)
            {
                _playniteApi.Notifications.Add(new NotificationMessage(
                    "PlayniteDeckyDiscovery",
                    $"The Steam Deck cannot find this PC automatically (UDP port {DiscoveryResponder.Port}): {ex.Message}",
                    NotificationType.Error));
            }
        }

        public void Stop()
        {
            _discovery?.Dispose();
            _discovery = null;
            _listener?.Close();
            _listener = null;
        }

        private async Task ListenLoop(HttpListener listener)
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequest(context));
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _playniteApi.Notifications.Add(new NotificationMessage(
                        "PlayniteDeckyApiError",
                        $"API Server error: {ex.Message}",
                        NotificationType.Error));
                }
            }
        }

        private async Task HandleRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            try
            {
                response.ContentType = "application/json";
                var path = request.Url?.AbsolutePath ?? "/";
                // Pairing is how a client gets the token. Browsers send Origin, the Decky backend does not.
                var isPairing = path.StartsWith("/api/v1/pair/") && request.Headers["Origin"] == null;
                if (!isPairing && !IsAuthorized(request))
                {
                    response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    response.AddHeader("WWW-Authenticate", "Bearer");
                    await WriteJson(response, Serialize(new { error = "Missing or invalid bearer token" }));
                    return;
                }

                var responseContent = string.Empty;

                try
                {
                    responseContent = await RouteRequest(request, path);
                    response.StatusCode = (int)HttpStatusCode.OK;
                }
                catch (ArgumentException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.BadRequest;
                    responseContent = Serialize(new { error = ex.Message });
                }
                catch (KeyNotFoundException ex)
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    responseContent = Serialize(new { error = ex.Message });
                }
                catch (NotImplementedException)
                {
                    response.StatusCode = (int)HttpStatusCode.NotImplemented;
                    responseContent = Serialize(new { error = "Not implemented in this version" });
                }
                catch (Exception ex)
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    responseContent = Serialize(new { error = "Playnite could not complete the request" });
                    _playniteApi.Notifications.Add(new NotificationMessage(
                        "PlayniteDeckyApiError",
                        $"API error: {ex.Message}",
                        NotificationType.Error));
                }

                await WriteJson(response, responseContent);
            }
            catch (Exception ex)
            {
                _playniteApi.Notifications.Add(new NotificationMessage(
                    "PlayniteDeckyApiError",
                    $"Request handling error: {ex.Message}",
                    NotificationType.Error));
            }
            finally
            {
                response.Close();
            }
        }

        private bool IsAuthorized(HttpListenerRequest request)
        {
            var auth = request.Headers["Authorization"];
            const string bearer = "Bearer ";
            if (auth == null || !auth.StartsWith(bearer, StringComparison.OrdinalIgnoreCase)) return false;

            var token = auth.Substring(bearer.Length).Trim();
            return token.Length > 0 && token == _settings.BearerToken;
        }

        private static Task WriteJson(HttpListenerResponse response, string content)
        {
            var buffer = Encoding.UTF8.GetBytes(content);
            response.ContentLength64 = buffer.Length;
            return response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        }

        private async Task<string> RouteRequest(HttpListenerRequest request, string path)
        {
            if (path == "/api/v1/pair/request" && request.HttpMethod == "POST")
            {
                return await HandlePairRequest(request);
            }

            if (path == "/api/v1/pair/status" && request.HttpMethod == "GET")
            {
                return HandlePairStatus(request);
            }

            if (path == "/api/v1/pair/cancel" && request.HttpMethod == "POST")
            {
                var body = await ReadBody(request);
                _pairing.Cancel(body.GetValue("requestId")?.ToString() ?? string.Empty);
                return Serialize(new { });
            }

            if (path == "/api/v1/status" && request.HttpMethod == "GET")
            {
                return await HandleStatus(request);
            }

            if (path == "/api/v1/games" && request.HttpMethod == "GET")
            {
                return await HandleGames(request);
            }

            if (path.StartsWith("/api/v1/games/") && request.HttpMethod == "GET")
            {
                var id = path.Substring("/api/v1/games/".Length);
                return await HandleGameById(request, id);
            }

            if (path == "/api/v1/platforms" && request.HttpMethod == "GET")
            {
                return await HandlePlatforms();
            }

            if (path == "/api/v1/launchers" && request.HttpMethod == "GET")
            {
                return await HandleLaunchers(request);
            }

            if (path == "/api/v1/commands/install" && request.HttpMethod == "POST")
            {
                return await HandleInstallCommand(request);
            }

            if (path == "/api/v1/commands/launch" && request.HttpMethod == "POST")
            {
                return await HandleLaunchCommand(request);
            }

            if (path == "/api/v1/stream/launch" && request.HttpMethod == "POST")
            {
                return await HandleStreamLaunch(request);
            }

            if (path == "/api/v1/filters" && request.HttpMethod == "GET")
            {
                return await HandleFilters();
            }

            if (path == "/api/v1/presets" && request.HttpMethod == "GET")
            {
                return await HandlePresets();
            }

            if (path == "/api/v1/presets" && request.HttpMethod == "POST")
            {
                return await HandleSavePreset(request);
            }

            if (path == "/api/v1/settings" && request.HttpMethod == "GET")
            {
                return await HandleSettings();
            }

            throw new KeyNotFoundException($"Endpoint {request.HttpMethod} {path} not found");
        }

        private async Task<string> HandlePairRequest(HttpListenerRequest request)
        {
            var body = await ReadBody(request);
            var deviceName = new string((body.GetValue("deviceName")?.ToString() ?? string.Empty)
                .Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();

            var session = _pairing.TryStart(deviceName.Length == 0 ? "Unknown device" : deviceName)
                ?? throw new ArgumentException("Another pairing is waiting. Answer the prompt on your PC first.");

            _ = _playniteApi.MainView.UIDispatcher.BeginInvoke(new Action(() =>
                PairingPrompt.Show(_playniteApi, session, approved => _pairing.Answer(session, approved))));

            return Serialize(new { requestId = session.RequestId, code = session.Code, hostName = HostInfo.Name });
        }

        private string HandlePairStatus(HttpListenerRequest request)
        {
            var state = _pairing.Collect(request.QueryString["requestId"] ?? string.Empty);
            return Serialize(new
            {
                state = state.ToString().ToLowerInvariant(),
                token = state == PairingState.Approved ? _settings.BearerToken : null
            });
        }

        private async Task<string> HandleStatus(HttpListenerRequest request)
        {
            var version = _playniteApi.ApplicationInfo.ApplicationVersion.ToString();
            await Task.CompletedTask;
            return Serialize(new { status = "ok", playniteVersion = version });
        }

        private async Task<string> HandleGames(HttpListenerRequest request)
        {
            var db = _playniteApi.Database;
            var query = request.QueryString["q"];
            var platform = request.QueryString["platform"];
            var installed = request.QueryString["installed"];
            var page = ReadPositiveInteger(request.QueryString["page"], "page", 1, int.MaxValue);
            var pageSize = ReadPositiveInteger(request.QueryString["pageSize"], "pageSize", 100, 500);
            var filterJson = request.QueryString["filter"];
            var presetId = request.QueryString["presetId"];

            IEnumerable<Game> games = db.Games;
            if (!string.IsNullOrEmpty(presetId))
            {
                if (!Guid.TryParse(presetId, out var presetGuid))
                {
                    throw new ArgumentException("Invalid preset ID");
                }
                var preset = db.FilterPresets?.FirstOrDefault(p => p.Id == presetGuid)
                    ?? throw new KeyNotFoundException("Preset not found");
                games = db.GetFilteredGames(preset.Settings);
            }

            if (!string.IsNullOrEmpty(query))
            {
                games = games.Where(g => g.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            if (!string.IsNullOrEmpty(platform))
            {
                games = games.Where(g => g.Platforms?.Any(p => string.Equals(p.Name, platform, StringComparison.OrdinalIgnoreCase)) == true);
            }

            if (!string.IsNullOrEmpty(installed))
            {
                if (!bool.TryParse(installed, out var isInstalled))
                {
                    throw new ArgumentException("installed must be true or false");
                }
                games = games.Where(g => g.IsInstalled == isInstalled);
            }

            var sortAscending = true;
            if (!string.IsNullOrEmpty(filterJson))
            {
                try
                {
                    var filterRequest = JsonConvert.DeserializeObject<FilterRequestDto>(filterJson)
                        ?? throw new ArgumentException("Invalid filter JSON");
                    games = FilterMapper.ApplyFilters(games, filterRequest);
                    sortAscending = filterRequest.SortAscending;
                }
                catch (JsonException)
                {
                    throw new ArgumentException("Invalid filter JSON");
                }
            }

            var ordered = sortAscending
                ? games.OrderBy(GameMapper.GetSortName, StringComparer.OrdinalIgnoreCase)
                : games.OrderByDescending(GameMapper.GetSortName, StringComparer.OrdinalIgnoreCase);
            var sorted = ordered.ThenBy(game => game.Id).ToList();
            var offset = (int)Math.Min(sorted.Count, (long)(page - 1) * pageSize);
            var items = sorted.Skip(offset).Take(pageSize).Select(GameMapper.ToDto).ToList();

            await Task.CompletedTask;
            return Serialize(new { items, total = sorted.Count, page, pageSize });
        }

        private static int ReadPositiveInteger(string? value, string name, int defaultValue, int maximum)
        {
            if (value == null) return defaultValue;
            if (int.TryParse(value, out var result) && result >= 1 && result <= maximum) return result;
            throw new ArgumentException($"{name} must be between 1 and {maximum}");
        }

        private async Task<string> HandleGameById(HttpListenerRequest request, string id)
        {
            if (!Guid.TryParse(id, out var gameId))
            {
                throw new ArgumentException("Invalid game ID");
            }

            var game = _playniteApi.Database.Games.FirstOrDefault(g => g.Id == gameId);
            if (game == null)
            {
                throw new KeyNotFoundException("Game not found");
            }

            await Task.CompletedTask;
            return Serialize(GameMapper.ToDto(game));
        }

        private async Task<string> HandlePlatforms()
        {
            var platforms = _playniteApi.Database.Platforms.Select(p => new PlatformDto
            {
                Id = p.Id.ToString(),
                Name = p.Name
            }).ToList();

            await Task.CompletedTask;
            return Serialize(platforms);
        }

        private async Task<string> HandleLaunchers(HttpListenerRequest request)
        {
            var gameId = request.QueryString["gameId"];
            IEnumerable<Game> games = _playniteApi.Database.Games;

            if (!string.IsNullOrEmpty(gameId) && Guid.TryParse(gameId, out var id))
            {
                games = games.Where(g => g.Id == id);
            }

            var launchers = new List<object>();

            await Task.CompletedTask;
            return Serialize(launchers);
        }

        private async Task<string> HandleInstallCommand(HttpListenerRequest request)
        {
            var body = await ReadBody(request);
            var gameId = body.GetValue("gameId")?.ToString();
            if (string.IsNullOrEmpty(gameId) || !Guid.TryParse(gameId, out var id))
            {
                throw new ArgumentException("Missing or invalid gameId");
            }

            var game = _playniteApi.Database.Games.FirstOrDefault(g => g.Id == id);
            if (game == null)
            {
                throw new KeyNotFoundException("Game not found");
            }

            await Task.CompletedTask;
            return Serialize(new
            {
                gameId = game.Id.ToString(),
                name = game.Name,
                installDirectory = game.InstallDirectory,
                launchers = Array.Empty<object>()
            });
        }

        private async Task<string> HandleLaunchCommand(HttpListenerRequest request)
        {
            var body = await ReadBody(request);
            var gameId = body.GetValue("gameId")?.ToString();
            if (string.IsNullOrEmpty(gameId) || !Guid.TryParse(gameId, out var id))
            {
                throw new ArgumentException("Missing or invalid gameId");
            }

            var game = _playniteApi.Database.Games.FirstOrDefault(g => g.Id == id);
            if (game == null)
            {
                throw new KeyNotFoundException("Game not found");
            }

            throw new NotImplementedException("Playnite 6.16 does not expose plugin launchers through the SDK Game model.");
        }

        private async Task<string> HandleStreamLaunch(HttpListenerRequest request)
        {
            var body = await ReadBody(request);
            var gameId = body.GetValue("gameId")?.ToString();
            if (string.IsNullOrEmpty(gameId) || !Guid.TryParse(gameId, out var id))
            {
                throw new ArgumentException("Missing or invalid gameId");
            }

            var game = _playniteApi.Database.Games.FirstOrDefault(g => g.Id == id);
            if (game == null)
            {
                throw new KeyNotFoundException("Game not found");
            }

            var buddyResult = await ProxyToBuddy(game);
            if (buddyResult.Success)
            {
                return Serialize(buddyResult);
            }

            return Serialize(new
            {
                success = false,
                error = "MoonDeckBuddy unreachable",
                fallback = "sunshine"
            });
        }

        private async Task<(bool Success, object? Data)> ProxyToBuddy(Game game)
        {
            try
            {
                if (string.IsNullOrEmpty(_settings.BuddyHost))
                {
                    return (false, null);
                }

                using var client = new HttpClient();
                var url = $"https://{_settings.BuddyHost}:{_settings.BuddyPort}/api/launch";
                var payload = new { gameId = game.GameId, name = game.Name };

                var content = new StringContent(
                    JsonConvert.SerializeObject(payload),
                    Encoding.UTF8,
                    "application/json");

                var response = await client.PostAsync(url, content);
                if (!response.IsSuccessStatusCode) return (false, null);

                var json = await response.Content.ReadAsStringAsync();
                return (true, json);
            }
            catch
            {
                return (false, null);
            }
        }

        private async Task<string> HandleFilters()
        {
            var fields = FilterMapper.GetFilterDefinitions(_playniteApi.Database).ToList();
            await Task.CompletedTask;
            return Serialize(fields);
        }

        private async Task<string> HandlePresets()
        {
            var presets = PresetMapper.ToDtos(_playniteApi.Database).ToList();
            await Task.CompletedTask;
            return Serialize(presets);
        }

        private async Task<string> HandleSavePreset(HttpListenerRequest request)
        {
            throw new NotImplementedException("Preset mutation is deferred to Phase 4");
        }

        private async Task<string> HandleSettings()
        {
            await Task.CompletedTask;
            return Serialize(new
            {
                apiPort = _settings.ApiPort,
                useSsl = _settings.UseSsl,
                autoStart = _settings.AutoStart,
                buddyHost = _settings.BuddyHost,
                buddyPort = _settings.BuddyPort
            });
        }

        private async Task<Newtonsoft.Json.Linq.JObject> ReadBody(HttpListenerRequest request)
        {
            using var reader = new System.IO.StreamReader(request.InputStream, request.ContentEncoding);
            var body = await reader.ReadToEndAsync();
            return Newtonsoft.Json.Linq.JObject.Parse(body);
        }

        private string Serialize(object obj)
        {
            return JsonConvert.SerializeObject(obj, JsonSettings);
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
