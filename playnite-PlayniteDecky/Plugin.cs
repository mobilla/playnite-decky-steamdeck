using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;
using PlayniteDeckyExtension.Services;
using System;

namespace PlayniteDeckyExtension
{
    public class Plugin : GenericPlugin
    {
        private readonly PluginSettings _settings;
        private readonly ApiServer _apiServer;

        public override Guid Id => Guid.Parse("8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44");

        public Plugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };
            var saved = LoadPluginSettings<PluginSettings>();
            _settings = saved ?? new PluginSettings();
            if (saved == null) SavePluginSettings(_settings);
            _settings.SettingsSaved = () => SavePluginSettings(_settings);
            _apiServer = new ApiServer(api, _settings);
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs e)
        {
            base.OnApplicationStarted(e);
            if (!_settings.AutoStart) return;

            try
            {
                _apiServer.Start();
            }
            catch (Exception ex)
            {
                PlayniteApi.Notifications.Add(new NotificationMessage(
                    "PlayniteDeckyApiStartup",
                    $"Playnite Decky could not start its API on port {_settings.ApiPort}: {ex.Message}",
                    NotificationType.Error));
            }
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs e)
        {
            _apiServer.Stop();
            base.OnApplicationStopped(e);
        }

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return _settings;
        }

        public override System.Windows.Controls.UserControl GetSettingsView(bool firstRunSettings)
        {
            return new Views.PluginSettingsView(_settings);
        }
    }
}
