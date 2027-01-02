using Playnite.SDK;
using PlayniteDeckyExtension.Services;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PlayniteDeckyExtension.Views
{
    /// <summary>
    /// A topmost window, so the prompt is seen even when Playnite is minimized. Playnite creates it,
    /// because themes restyle buttons and a plain WPF window can leave them invisible.
    /// </summary>
    internal static class PairingPrompt
    {
        public static void Show(IPlayniteAPI api, PairingSession session, Action<bool> answer)
        {
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false
            });
            window.Title = "Playnite Decky pairing";
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.ResizeMode = ResizeMode.NoResize;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.Topmost = true;

            var root = new StackPanel { Margin = new Thickness(24), Width = 320 };
            root.Children.Add(Themed(new TextBlock
            {
                Text = $"\"{session.DeviceName}\" wants to access your Playnite library. Allow it only if it shows this number:",
                TextWrapping = TextWrapping.Wrap
            }));
            root.Children.Add(Themed(new TextBlock
            {
                Text = session.Code,
                FontSize = 48,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 16)
            }));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var deny = new Button { Content = "Deny", IsCancel = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            var allow = new Button { Content = "Numbers match", MinWidth = 120 };
            buttons.Children.Add(deny);
            buttons.Children.Add(allow);
            root.Children.Add(buttons);
            window.Content = root;

            var answered = false;
            var timeLeft = session.ExpiresAt - DateTime.UtcNow;
            var timer = new DispatcherTimer { Interval = timeLeft > TimeSpan.Zero ? timeLeft : TimeSpan.Zero };
            timer.Tick += (s, e) => window.Close();
            Action cancel = () => window.Dispatcher.BeginInvoke(new Action(window.Close));
            session.Closed += cancel;

            allow.Click += (s, e) => { answered = true; answer(true); window.Close(); };
            deny.Click += (s, e) => window.Close();
            window.Closed += (s, e) =>
            {
                timer.Stop();
                session.Closed -= cancel;
                if (!answered) answer(false);
            };

            // The Deck may have cancelled while the window was being made.
            if (session.IsClosed)
            {
                window.Close();
                return;
            }
            timer.Start();
            window.Show();
            window.Activate();
        }

        private static TextBlock Themed(TextBlock text)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            return text;
        }
    }
}
