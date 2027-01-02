using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;
using PlayniteDeckyExtension.Services;
using System;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension
{
    public class Plugin : GenericPlugin
    {
        private readonly PluginSettings _settings;
        private readonly PairedDecks _decks;
        private readonly LaunchManager _launcher;
        private readonly ApiServer _apiServer;

        public override Guid Id => Guid.Parse("8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44");

        public Plugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };
            var saved = LoadPluginSettings<PluginSettings>();
            _settings = saved ?? new PluginSettings();
            if (_settings.EnsureHostId() || saved == null || _settings.HadLegacyToken) SavePluginSettings(_settings);
            var dataPath = GetPluginUserDataPath();
            _decks = new PairedDecks(dataPath);
            _launcher = new LaunchManager(api, _settings, dataPath);
            _apiServer = new ApiServer(api, _settings, _launcher, _decks);
            _apiServer.Changed += ReportServer;
            _settings.SettingsSaved = () =>
            {
                SavePluginSettings(_settings);
                Task.Run(_apiServer.ApplyPort);
            };
            // The server may have been restarted with a port that was only on screen.
            _settings.EditCancelled = () => Task.Run(_apiServer.ApplyPort);
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs e)
        {
            base.OnApplicationStarted(e);
            if (_decks.Problem is string problem)
                PlayniteApi.Notifications.Add(new NotificationMessage("PlayniteDeckyPairedDecks", problem, NotificationType.Error));
            if (_settings.AutoStart) _apiServer.Start();
        }

        private void ReportServer()
        {
            const string id = "PlayniteDeckyApiStartup";
            PlayniteApi.Notifications.Remove(id);
            if (_apiServer.State.Problem is string problem)
                PlayniteApi.Notifications.Add(new NotificationMessage(id, $"The Playnite Decky server is not running. {problem}", NotificationType.Error));
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs e)
        {
            _apiServer.Dispose();
            _launcher.Dispose();
            base.OnApplicationStopped(e);
        }

        public override void OnGameStarting(OnGameStartingEventArgs args) => _launcher.OnGameStarting(args.Game);

        public override void OnGameStarted(OnGameStartedEventArgs args) => _launcher.OnGameStarted(args.Game, args.StartedProcessId);

        public override void OnGameStopped(OnGameStoppedEventArgs args) => _launcher.OnGameStopped(args.Game);

        public override void OnGameStartupCancelled(OnGameStartupCancelledEventArgs args) => _launcher.OnGameStartupCancelled(args.Game);

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return _settings;
        }

        public override System.Windows.Controls.UserControl GetSettingsView(bool firstRunSettings)
        {
            return new Views.PluginSettingsView(_settings, _apiServer, _decks);
        }
    }
}
