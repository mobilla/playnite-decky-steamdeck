using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace PlayniteDeckyExtension
{
    public class PluginSettings : ObservableObject, ISettings
    {
        private int _apiPort = 19821;
        private string _bearerToken = Guid.NewGuid().ToString("N");
        private string _hostId = string.Empty;
        private bool _autoStart = true;
        private bool _matchMonitor = true;
        private string _sunshineUser = string.Empty;
        private string _protectedSunshinePassword = string.Empty;
        private int _sunshinePort = 47990;
        private string _streamApp = "Desktop";
        private int _windowTimeout = 60;
        private PluginSettings? _original;

        internal Action? SettingsSaved { get; set; }
        internal Action? EditCancelled { get; set; }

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

        /// <summary>Tells this PC from others, whatever its address is. Not secret, and not something to edit.</summary>
        public string HostId
        {
            get => _hostId;
            set => SetValue(ref _hostId, value ?? string.Empty);
        }

        /// <summary>Returns true if there was none yet, so that it has to be saved.</summary>
        internal bool EnsureHostId()
        {
            if (Guid.TryParseExact(HostId, "D", out _)) return false;
            HostId = Guid.NewGuid().ToString("D");
            return true;
        }

        public bool AutoStart
        {
            get => _autoStart;
            set => SetValue(ref _autoStart, value);
        }

        /// <summary>Make Sunshine stream the monitor that the game opens on.</summary>
        public bool MatchMonitor
        {
            get => _matchMonitor;
            set => SetValue(ref _matchMonitor, value);
        }

        public string SunshineUser
        {
            get => _sunshineUser;
            set => SetValue(ref _sunshineUser, value ?? string.Empty);
        }

        /// <summary>Encrypted for this Windows user. This is the form that config.json holds.</summary>
        public string ProtectedSunshinePassword
        {
            get => _protectedSunshinePassword;
            set => SetValue(ref _protectedSunshinePassword, value ?? string.Empty);
        }

        /// <summary>The port of Sunshine's web page.</summary>
        public int SunshinePort
        {
            get => _sunshinePort;
            set => SetValue(ref _sunshinePort, value);
        }

        /// <summary>The Sunshine application that Moonlight opens.</summary>
        public string StreamApp
        {
            get => _streamApp;
            set => SetValue(ref _streamApp, value ?? string.Empty);
        }

        /// <summary>Seconds to wait for a game's window.</summary>
        public int WindowTimeout
        {
            get => _windowTimeout;
            set => SetValue(ref _windowTimeout, value);
        }

        public void SetSunshinePassword(string password) => ProtectedSunshinePassword = password.Length == 0
            ? string.Empty
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));

        /// <summary>Empty if there is none, or if it was saved by another Windows user.</summary>
        public string GetSunshinePassword()
        {
            if (ProtectedSunshinePassword.Length == 0) return string.Empty;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(ProtectedSunshinePassword), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                return string.Empty;
            }
        }

        public void BeginEdit()
        {
            _original = new PluginSettings();
            _original.CopyFrom(this);
        }

        public void CancelEdit()
        {
            if (_original == null) return;
            CopyFrom(_original);
            _original = null;
            EditCancelled?.Invoke();
        }

        public void EndEdit()
        {
            SettingsSaved?.Invoke();
            _original = null;
        }

        // Without the host ID, which stays the same for good.
        private void CopyFrom(PluginSettings other)
        {
            ApiPort = other.ApiPort;
            BearerToken = other.BearerToken;
            AutoStart = other.AutoStart;
            MatchMonitor = other.MatchMonitor;
            SunshineUser = other.SunshineUser;
            ProtectedSunshinePassword = other.ProtectedSunshinePassword;
            SunshinePort = other.SunshinePort;
            StreamApp = other.StreamApp;
            WindowTimeout = other.WindowTimeout;
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            if (ApiPort < 1 || ApiPort > 65535) errors.Add("API port must be between 1 and 65535.");
            if (SunshinePort < 2 || SunshinePort > 65535) errors.Add("Sunshine web port must be between 2 and 65535.");
            if (WindowTimeout < 5 || WindowTimeout > 600) errors.Add("The wait for a game's window must be between 5 and 600 seconds.");
            if (string.IsNullOrWhiteSpace(StreamApp)) errors.Add("Enter the name of a Sunshine application, such as Desktop.");
            if (string.IsNullOrWhiteSpace(BearerToken)) errors.Add("Generate a bearer token before saving.");
            return errors.Count == 0;
        }
    }
}
