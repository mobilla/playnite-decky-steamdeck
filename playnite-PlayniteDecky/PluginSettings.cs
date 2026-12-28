using Playnite.SDK;
using System;
using System.Collections.Generic;

namespace PlayniteDeckyExtension
{
    public class PluginSettings : ObservableObject, ISettings
    {
        private int _apiPort = 19821;
        private string _bearerToken = Guid.NewGuid().ToString("N");
        private bool _useSsl = false;
        private string _buddyHost = string.Empty;
        private int _buddyPort = 59999;
        private bool _autoStart = true;
        private PluginSettings? _original;

        internal Action? SettingsSaved { get; set; }

        public int ApiPort
        {
            get => _apiPort;
            set => SetValue(ref _apiPort, value);
        }

        public string BearerToken
        {
            get => _bearerToken;
            set => SetValue(ref _bearerToken, value);
        }

        public bool UseSsl
        {
            get => _useSsl;
            set => SetValue(ref _useSsl, value);
        }

        public string BuddyHost
        {
            get => _buddyHost;
            set => SetValue(ref _buddyHost, value);
        }

        public int BuddyPort
        {
            get => _buddyPort;
            set => SetValue(ref _buddyPort, value);
        }

        public bool AutoStart
        {
            get => _autoStart;
            set => SetValue(ref _autoStart, value);
        }

        public void BeginEdit()
        {
            _original = new PluginSettings
            {
                ApiPort = ApiPort,
                BearerToken = BearerToken,
                UseSsl = UseSsl,
                BuddyHost = BuddyHost,
                BuddyPort = BuddyPort,
                AutoStart = AutoStart
            };
        }

        public void CancelEdit()
        {
            if (_original == null) return;
            ApiPort = _original.ApiPort;
            BearerToken = _original.BearerToken;
            UseSsl = _original.UseSsl;
            BuddyHost = _original.BuddyHost;
            BuddyPort = _original.BuddyPort;
            AutoStart = _original.AutoStart;
            _original = null;
        }

        public void EndEdit()
        {
            SettingsSaved?.Invoke();
            _original = null;
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            if (ApiPort < 1 || ApiPort > 65535) errors.Add("API port must be between 1 and 65535.");
            if (BuddyPort < 1 || BuddyPort > 65535) errors.Add("MoonDeckBuddy port must be between 1 and 65535.");
            if (string.IsNullOrWhiteSpace(BearerToken)) errors.Add("Generate a bearer token before saving.");
            return errors.Count == 0;
        }
    }
}
