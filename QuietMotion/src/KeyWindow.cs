using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Playnite.SDK;

namespace QuietMotion
{
    /// The SteamGridDB key card for fullscreen mode. It uses the theme's message box styles, so it fits other themes too.
    public class KeyWindow
    {
        private readonly Window window;
        private readonly PasswordBox box;
        private readonly TextBlock status;
        private readonly Button get, paste, remove, close;
        private int ticket;
        private bool wentForKey;

        public static void Open(IPlayniteAPI api) { new KeyWindow(api).window.ShowDialog(); }

        private KeyWindow(IPlayniteAPI api)
        {
            window = api.Dialogs.CreateWindow(new WindowCreationOptions { ShowMinimizeButton = false, ShowMaximizeButton = false, ShowCloseButton = false });
            window.Owner = api.Dialogs.GetCurrentAppWindow();
            window.ShowInTaskbar = false;
            window.Title = "SteamGridDB key";

            get = Btn("Get a key");
            paste = Btn("Paste");
            remove = Btn("Remove key");
            close = Btn("Close");
            box = new PasswordBox { Width = 540, MinHeight = 52, Template = (ControlTemplate)XamlReader.Parse(Field), FocusVisualStyle = null, CaretBrush = Brushes.White, VerticalContentAlignment = VerticalAlignment.Center };
            box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            box.SetResourceReference(Control.FontSizeProperty, "FontSize");
            status = Text("MessageBoxMessageText", "");
            status.Margin = new Thickness(5, 16, 5, 0);
            status.MinHeight = 34;
            status.Opacity = 0.75;

            var info = Text("MessageBoxMessageText", "Optional and free. With a key, backgrounds and logos come from the most liked SteamGridDB artwork. Without one, Steam's own artwork is used.");
            info.Margin = new Thickness(5, 0, 5, 22);
            info.Opacity = 0.75;
            var title = Text("MessageBoxCaptionText", "SteamGridDB key");
            title.Margin = new Thickness(5, 0, 5, 12);

            var row = new DockPanel();
            DockPanel.SetDock(paste, Dock.Right);
            row.Children.Add(paste);
            row.Children.Add(box);
            box.Margin = new Thickness(5, 5, 8, 5);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(get);
            buttons.Children.Add(remove);
            buttons.Children.Add(close);

            var page = new StackPanel { Margin = new Thickness(30), Width = 740 };
            foreach (var x in new UIElement[] { title, info, row, status, buttons }) page.Children.Add(x);
            KeyboardNavigation.SetDirectionalNavigation(page, KeyboardNavigationMode.Contained);
            var card = new Border { Child = page, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            card.SetResourceReference(FrameworkElement.StyleProperty, "MessageBoxBorder");
            var full = new Grid { Width = 1920, Height = 1080 };
            full.Children.Add(card);
            window.Content = new Viewbox { Child = full };

            get.Click += (s, e) => { wentForKey = true; KeyTools.OpenPage(); Say("Copy the key in your browser, then come back and press Paste."); paste.Focus(); };
            paste.Click += (s, e) =>
            {
                var t = KeyTools.FromClipboard();
                if (t == "") { Say("The clipboard is empty."); return; }
                box.Password = t;
                Use();
            };
            remove.Click += (s, e) => { ticket++; box.Password = ""; QuietMotionPlugin.Art.SetKey(""); Show(); close.Focus(); };
            close.Click += (s, e) => window.Close();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; Use(); } };
            box.PreviewKeyDown += (s, e) => { if (e.Key == Key.Right) { e.Handled = true; paste.Focus(); } };   // a text field would keep the arrow key
            window.KeyDown += (s, e) =>
            {
                if (e.Handled || (e.Key != Key.Escape && e.Key != Key.Back && !IsCancel(e))) return;
                e.Handled = true;
                window.Close();
            };
            window.Activated += (s, e) =>
            {
                if (!wentForKey || !KeyTools.LooksRight(KeyTools.FromClipboard())) return;
                Say("There is a key on the clipboard. Press Paste to use it.");
                paste.Focus();
            };
            window.Loaded += (s, e) => window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => (QuietMotionPlugin.Art.HasKey ? paste : get).Focus()));
            Show();
        }

        private void Show()
        {
            var art = QuietMotionPlugin.Art;
            remove.Visibility = art.HasOwnKey ? Visibility.Visible : Visibility.Collapsed;
            Say(art.HasOwnKey ? "A key is saved. Paste another one to replace it."
                : art.HasKey ? "Using the key from Quiet Motion for Steam. Paste another one to replace it." : "No key yet.");
        }

        private void Say(string text) { status.Text = text; }

        // Checks the key and saves it right away, so there is no extra step.
        private async void Use()
        {
            var key = box.Password.Trim();
            var mine = ++ticket;
            if (!KeyTools.LooksRight(key)) { Say("That does not look like a SteamGridDB key."); return; }
            Say("Checking...");
            var ok = await QuietMotionPlugin.Art.TestKey(key);
            if (mine != ticket || !window.IsVisible) return;
            if (ok == false) { Say("SteamGridDB refused this key."); return; }
            try { QuietMotionPlugin.Art.SetKey(key); }
            catch (Exception e) { QuietMotionPlugin.Log.Error(e, "Could not save the key."); Say("The key could not be saved: " + e.Message); return; }
            box.Password = "";
            Show();
            Say(ok == true ? "Key saved. Your artwork is updating." : "Key saved, but SteamGridDB could not be reached to check it.");
            close.Focus();
        }

        private static TextBlock Text(string style, string text)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(FrameworkElement.StyleProperty, style);
            return t;
        }

        // Playnite's own button also answers to the controller's confirm button.
        private static Button Btn(string text)
        {
            var type = Type.GetType("Playnite.FullscreenApp.Controls.ButtonEx, Playnite.FullscreenApp");
            var b = type == null ? new Button() : (Button)Activator.CreateInstance(type);
            b.Content = text;
            b.SetResourceReference(FrameworkElement.StyleProperty, "MessageBoxButton");
            return b;
        }

        // The controller's back button arrives as a key event of a type that is not in the SDK.
        private static bool IsCancel(KeyEventArgs e)
        {
            var type = e.GetType();
            if (type.Name != "GameControllerInputEventArgs") return false;
            try
            {
                var back = type.Assembly.GetType("Playnite.Input.GameControllerGesture").GetProperty("CancellationBinding").GetValue(null, null);
                return Equals(type.GetProperty("Button").GetValue(e, null), back);
            }
            catch (Exception x) { QuietMotionPlugin.Log.Warn("Controller: " + x.Message); return false; }
        }

        private const string Field = @"<ControlTemplate TargetType='PasswordBox' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
            <Border x:Name='Edge' Background='#1AFFFFFF' BorderBrush='#33FFFFFF' BorderThickness='2' CornerRadius='12' Padding='14,6'>
                <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center' Focusable='False' />
            </Border>
            <ControlTemplate.Triggers><Trigger Property='IsFocused' Value='True'><Setter TargetName='Edge' Property='BorderBrush' Value='White' /></Trigger></ControlTemplate.Triggers>
        </ControlTemplate>";
    }
}
