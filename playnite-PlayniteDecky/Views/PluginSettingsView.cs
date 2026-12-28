using System.Windows;
using System.Windows.Controls;
using System;
using Playnite.SDK;
using Playnite.SDK.Controls;
using PlayniteDeckyExtension;
using PlayniteDeckyExtension.Services;

namespace PlayniteDeckyExtension.Views
{
    public partial class PluginSettingsView : PluginUserControl
    {
        public PluginSettingsView(PluginSettings settings)
        {
            InitializeComponent();
            DataContext = settings;
        }

        private void InitializeComponent()
        {
            var root = new StackPanel { Margin = new Thickness(10) };

            root.Children.Add(new TextBlock { Text = "This PC (enter one of these on the Steam Deck)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });
            var addresses = HostInfo.Addresses();
            root.Children.Add(InfoRow("Name:", HostInfo.Name));
            root.Children.Add(InfoRow("IP address:", addresses.Length > 0 ? string.Join(", ", addresses) : "No network connection"));

            root.Children.Add(new TextBlock { Text = "API Server", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });

            var portPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            portPanel.Children.Add(new TextBlock { Text = "Port:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var portBox = new TextBox { Width = 80 };
            portBox.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(PluginSettings.ApiPort)));
            portPanel.Children.Add(portBox);
            root.Children.Add(portPanel);

            var sslPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            sslPanel.Children.Add(new TextBlock { Text = "Use SSL:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var sslCheck = new CheckBox();
            sslCheck.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(nameof(PluginSettings.UseSsl)));
            sslPanel.Children.Add(sslCheck);
            root.Children.Add(sslPanel);

            var autoPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            autoPanel.Children.Add(new TextBlock { Text = "Auto-start:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var autoCheck = new CheckBox();
            autoCheck.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding(nameof(PluginSettings.AutoStart)));
            autoPanel.Children.Add(autoCheck);
            root.Children.Add(autoPanel);

            root.Children.Add(new TextBlock { Text = "MoonDeckBuddy", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 10) });

            var buddyHostPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            buddyHostPanel.Children.Add(new TextBlock { Text = "Buddy Host:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var buddyHostBox = new TextBox { Width = 200 };
            buddyHostBox.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(PluginSettings.BuddyHost)));
            buddyHostPanel.Children.Add(buddyHostBox);
            root.Children.Add(buddyHostPanel);

            var buddyPortPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            buddyPortPanel.Children.Add(new TextBlock { Text = "Buddy Port:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var buddyPortBox = new TextBox { Width = 80 };
            buddyPortBox.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(PluginSettings.BuddyPort)));
            buddyPortPanel.Children.Add(buddyPortBox);
            root.Children.Add(buddyPortPanel);

            root.Children.Add(new TextBlock { Text = "Authentication", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 10) });

            var tokenPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            tokenPanel.Children.Add(new TextBlock { Text = "Bearer Token:", Width = 80, VerticalAlignment = VerticalAlignment.Center });
            var tokenBox = new TextBox { Width = 300, IsReadOnly = true };
            tokenBox.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(nameof(PluginSettings.BearerToken)));
            tokenPanel.Children.Add(tokenBox);
            root.Children.Add(tokenPanel);

            var regenBtn = new Button { Content = "Regenerate Token", Margin = new Thickness(80, 5, 0, 0) };
            regenBtn.Click += (s, e) => ((PluginSettings)DataContext).BearerToken = Guid.NewGuid().ToString("N");
            root.Children.Add(regenBtn);

            Content = root;
        }

        // Read-only text boxes, so the values can be selected and copied.
        private static StackPanel InfoRow(string label, string value)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            row.Children.Add(new TextBlock { Text = label, Width = 80, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBox { Text = value, MinWidth = 200, IsReadOnly = true });
            return row;
        }
    }
}
