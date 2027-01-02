using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using Playnite.SDK.Controls;
using PlayniteDeckyExtension.Services;

namespace PlayniteDeckyExtension.Views
{
    public partial class PluginSettingsView : PluginUserControl
    {
        private const int LabelWidth = 170;
        private readonly PluginSettings _settings;
        private readonly ApiServer _server;
        private readonly PairedDecks _decks;
        private readonly StackPanel _pairedDecks = new StackPanel();
        private readonly TextBlock _serverStatus = new TextBlock { MaxWidth = 390, TextWrapping = TextWrapping.Wrap };
        private readonly Button _restart = new Button();
        private readonly StackPanel _serverActions = new StackPanel();
        private readonly StackPanel _setupActions = new StackPanel();
        private readonly TextBlock _setupNeed = Note("");

        internal PluginSettingsView(PluginSettings settings, ApiServer server, PairedDecks decks)
        {
            _server = server;
            _settings = settings;
            _decks = decks;
            InitializeComponent();
            DataContext = settings;
            ShowServer();
            // Not longer than the page: the server lives on, and would keep it in memory.
            Loaded += (s, e) =>
            {
                _server.Changed -= OnServerChanged;
                _server.Changed += OnServerChanged;
                _decks.Changed -= OnPairedDecksChanged;
                _decks.Changed += OnPairedDecksChanged;
                ShowServer();
                ShowPairedDecks();
            };
            Unloaded += (s, e) =>
            {
                _server.Changed -= OnServerChanged;
                _decks.Changed -= OnPairedDecksChanged;
            };
        }

        private void OnServerChanged() => Dispatcher.BeginInvoke(new Action(ShowServer));
        private void OnPairedDecksChanged() => Dispatcher.BeginInvoke(new Action(ShowPairedDecks));

        private void ShowPairedDecks()
        {
            _pairedDecks.Children.Clear();
            if (_decks.Problem is string problem) _pairedDecks.Children.Add(Note(problem));
            var decks = _decks.List();
            if (decks.Length == 0) _pairedDecks.Children.Add(Note("No Decks paired."));
            foreach (var deck in decks)
            {
                var revoke = new Button { Content = "Revoke", ToolTip = $"Revoke access for {deck.Name}" };
                _pairedDecks.Children.Add(Row($"{deck.Name} ({deck.Id.Substring(0, 8)})", ActionButton(revoke, async () =>
                {
                    await Task.Run(() => _decks.Revoke(deck.Id));
                    return string.Empty;
                })));
            }
        }

        private void ShowServer()
        {
            var state = _server.State;
            _restart.Content = state.IsRunning ? "Restart server" : "Start server";
            if (state.IsRunning)
            {
                var address = HostInfo.Addresses().FirstOrDefault() ?? HostInfo.Name;
                _serverStatus.Text = $"Running at {address}:{state.Port} over HTTPS.";
            }
            else _serverStatus.Text = state.Problem == null ? "Stopped." : $"Not running. {state.Problem}";

            _setupNeed.Text = state.IsRunning
                ? "Windows is set up for the running server. Run setup again if you change the port."
                : "Run Set up Windows once for this port to enable the HTTPS server.";
        }

        /// <summary>For actions on the server, which use the port that is on screen.</summary>
        private async Task<string> WithPort(Func<string> action)
        {
            if (_settings.ApiPort < 1 || _settings.ApiPort > 65535) return "The port must be between 1 and 65535.";
            // One at a time: the setup stops the server for a while.
            _serverActions.IsEnabled = _setupActions.IsEnabled = false;
            try
            {
                return await Task.Run(action);
            }
            finally
            {
                _serverActions.IsEnabled = _setupActions.IsEnabled = true;
            }
        }

        private void InitializeComponent()
        {
            var tabs = new TabControl();
            tabs.Items.Add(SettingsTab("Connection", ConnectionSettings()));
            tabs.Items.Add(SettingsTab("Paired Decks", new StackPanel
            {
                Children =
                {
                    Note("Revoking takes effect immediately. Pair the Deck again to restore access."),
                    _pairedDecks
                }
            }));
            tabs.Items.Add(SettingsTab("Streaming", StreamingSettings()));
            tabs.Items.Add(SettingsTab("Diagnostics", new StackPanel
            {
                Children =
                {
                    Note("Copies the monitors, Sunshine's display settings and the latest launches. It holds the names of your games, " +
                        "but no passwords or tokens."),
                    ActionButton("Copy diagnostics", async () =>
                    {
                        Clipboard.SetText(await Task.Run(_server.CreateDiagnostics));
                        return "Copied.";
                    })
                }
            }));
            tabs.SelectedIndex = 0;
            Content = tabs;
        }

        private TabItem SettingsTab(string header, StackPanel panel)
        {
            // The tab presenter detaches inactive panels. Keep their bindings on the same settings instance.
            panel.DataContext = _settings;
            panel.Margin = new Thickness(10);
            return new TabItem
            {
                Header = header,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            };
        }

        private StackPanel ConnectionSettings()
        {
            var root = new StackPanel();

            root.Children.Add(Heading("This PC (enter one of these on the Steam Deck)"));
            var addresses = HostInfo.Addresses();
            root.Children.Add(Row("Name:", ReadOnlyText(HostInfo.Name)));
            root.Children.Add(Row("IP address:", ReadOnlyText(addresses.Length > 0 ? string.Join(", ", addresses) : "No network connection")));

            root.Children.Add(Heading("Server"));
            root.Children.Add(Row("Status:", _serverStatus));
            root.Children.Add(Row("Port:", BoundText(nameof(PluginSettings.ApiPort), 80)));
            root.Children.Add(Row("Start with Playnite:", BoundCheck(nameof(PluginSettings.AutoStart))));
            _serverActions.Children.Add(Row("", ActionButton(_restart, () => WithPort(() =>
            {
                _server.Restart();
                return string.Empty;
            }))));
            root.Children.Add(_serverActions);

            root.Children.Add(Heading("Windows setup"));
            root.Children.Add(_setupNeed);
            root.Children.Add(Note("Set up Windows runs a script that makes three changes for the port above:\n" +
                "\u2022 Creates a certificate for this PC, which encrypts the connection.\n" +
                "\u2022 Lets your Windows account accept connections on this port, so Playnite itself does not need administrator rights.\n" +
                "\u2022 Lets devices on your local network through the Windows firewall, for this port and for finding this PC (UDP 19821). " +
                "This applies only to networks that are set to Private."));
            root.Children.Add(Note("Windows asks for permission because only an administrator can change these. The prompt names Windows PowerShell, " +
                "which runs the script. If you decline, nothing is changed. The server stops until the setup ends."));
            root.Children.Add(ScriptLink());
            _setupActions.Children.Add(Row("", ActionButton("Set up Windows", () => WithPort(_server.SetUpWindows))));
            root.Children.Add(_setupActions);
            return root;
        }

        private StackPanel StreamingSettings()
        {
            var root = new StackPanel();
            root.Children.Add(Row("Stream the game's monitor:", BoundCheck(nameof(PluginSettings.MatchMonitor))));
            root.Children.Add(Note("Sunshine streams one monitor and changes it only by restarting. If a game opens on another monitor, " +
                "the extension saves that monitor in Sunshine's settings and restarts Sunshine before the stream starts. " +
                "This needs the user name and password of Sunshine's web page."));
            root.Children.Add(Row("User name:", BoundText(nameof(PluginSettings.SunshineUser), 200)));
            var password = new PasswordBox { Width = 200, Password = _settings.GetSunshinePassword() };
            password.PasswordChanged += (s, e) => _settings.SetSunshinePassword(password.Password);
            root.Children.Add(Row("Password:", password));
            root.Children.Add(Row("Web page port:", BoundText(nameof(PluginSettings.SunshinePort), 80)));
            root.Children.Add(Row("", TestButton()));
            root.Children.Add(Row("Sunshine application:", BoundText(nameof(PluginSettings.StreamApp), 200)));
            root.Children.Add(Row("Wait for a game window (s):", BoundText(nameof(PluginSettings.WindowTimeout), 80)));
            return root;
        }

        /// <summary>Opens the installed script, so that what the user reads is what runs.</summary>
        private static UIElement ScriptLink()
        {
            var link = new Hyperlink(new Run("Read the script before you run it")) { ToolTip = WindowsSetup.ScriptPath };
            var problem = new Run();
            link.Click += (s, e) =>
            {
                try
                {
                    if (!File.Exists(WindowsSetup.ScriptPath)) throw new FileNotFoundException("setup-windows.ps1 is missing. Install the extension again.");
                    // Not opened by its type, which could run it.
                    Process.Start(Path.Combine(Environment.SystemDirectory, "notepad.exe"), $"\"{WindowsSetup.ScriptPath}\"")?.Dispose();
                    problem.Text = "";
                }
                catch (Exception ex)
                {
                    problem.Text = $"  That failed: {ex.Message}";
                }
            };
            var text = Note("");
            text.Inlines.Add(link);
            text.Inlines.Add(problem);
            return text;
        }

        private UIElement TestButton() => ActionButton("Test connection", async () =>
        {
            var client = new SunshineClient(_settings);
            var status = await Task.Run(client.GetStatus);
            return status.Message ?? "Connected to Sunshine.";
        });

        /// <summary>A button with the action's result next to it.</summary>
        private static UIElement ActionButton(string text, Func<Task<string>> action) => ActionButton(new Button { Content = text }, action);

        private static UIElement ActionButton(Button button, Func<Task<string>> action)
        {
            var result = new TextBlock { MaxWidth = 350, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            button.Click += async (s, e) =>
            {
                button.IsEnabled = false;
                result.Text = "One moment…";
                try
                {
                    result.Text = await action();
                }
                catch (Exception ex)
                {
                    result.Text = $"That failed: {ex.Message}";
                }
                button.IsEnabled = true;
            };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(button);
            panel.Children.Add(result);
            return panel;
        }

        private static TextBlock Heading(string text) =>
            new TextBlock { Text = text, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 10) };

        private static TextBlock Note(string text) =>
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };

        private static StackPanel Row(string label, UIElement value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            row.Children.Add(new TextBlock { Text = label, Width = LabelWidth, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(value);
            return row;
        }

        // Read-only text boxes, so the values can be selected and copied.
        private static TextBox ReadOnlyText(string value) => new TextBox { Text = value, MinWidth = 200, IsReadOnly = true };

        // Updated while typing, so the connection test uses what is on screen.
        private static TextBox BoundText(string property, int width)
        {
            var box = new TextBox { Width = width };
            box.SetBinding(TextBox.TextProperty, new Binding(property) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            return box;
        }

        private static CheckBox BoundCheck(string property)
        {
            var box = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
            box.SetBinding(CheckBox.IsCheckedProperty, new Binding(property));
            return box;
        }
    }
}
