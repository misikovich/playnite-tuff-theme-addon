using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Playnite.SDK;

namespace QuietMotion
{
    /// The SteamGridDB key: where to get it, and how it is checked and stored.
    public static class KeyTools
    {
        public const string Page = "https://www.steamgriddb.com/profile/preferences/api";

        public static void OpenPage() { Process.Start(new ProcessStartInfo(Page) { UseShellExecute = true }); }

        public static string FromClipboard()
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; }
            catch (Exception e) { QuietMotionPlugin.Log.Warn("Clipboard: " + e.Message); return ""; }
        }

        public static bool LooksRight(string key) { return key.Length >= 16 && key.Length <= 128 && key.All(char.IsLetterOrDigit); }
    }

    public class KeySettings : ISettings
    {
        /// null = unchanged
        public string Edited;

        public void BeginEdit() { Edited = null; }
        public void CancelEdit() { Edited = null; }
        public void EndEdit() { if (Edited != null) QuietMotionPlugin.Art.SetKey(Edited); Edited = null; }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            if (!string.IsNullOrEmpty(Edited) && !KeyTools.LooksRight(Edited)) errors.Add("That does not look like a SteamGridDB key.");
            return errors.Count == 0;
        }
    }

    public class KeySettingsView : UserControl
    {
        private readonly KeySettings settings;
        private readonly PasswordBox box = new PasswordBox { MinWidth = 340, Padding = new Thickness(8, 6, 8, 6), VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Opacity = 0.8 };
        private int ticket;

        public KeySettingsView(KeySettings settings)
        {
            this.settings = settings;
            var get = new Button { Content = "Get a key", Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 12) };
            get.Click += (s, e) => KeyTools.OpenPage();
            var paste = new Button { Content = "Paste", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0) };
            paste.Click += (s, e) => { var t = KeyTools.FromClipboard(); if (t == "") Say("The clipboard is empty."); else box.Password = t; };
            box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
            box.SetResourceReference(Control.BackgroundProperty, "ControlBackgroundBrush");
            box.SetResourceReference(Control.BorderBrushProperty, "NormalBorderBrush");
            box.PasswordChanged += (s, e) => Check();

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(box);
            row.Children.Add(paste);
            var page = new StackPanel { Margin = new Thickness(20), MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
            page.Children.Add(new TextBlock { Text = "SteamGridDB key", FontSize = 20 });
            page.Children.Add(new TextBlock
            {
                Text = "Optional and free. With a key, backgrounds and logos come from the most liked SteamGridDB artwork. Without one, Steam's own artwork is used.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Opacity = 0.8
            });
            page.Children.Add(get);
            page.Children.Add(row);
            page.Children.Add(status);
            Content = page;
            Say(QuietMotionPlugin.Art.HasOwnKey ? "A key is saved. Paste another one to replace it."
                : QuietMotionPlugin.Art.HasKey ? "Using the key from your Millennium Quiet Motion config." : "No key yet.");
            if (QuietMotionPlugin.Art.HasOwnKey)
            {
                var remove = new Button { Content = "Remove key", Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
                remove.Click += (s, e) => { box.Password = ""; settings.Edited = ""; Say("The key is removed when you save."); };
                page.Children.Add(remove);
            }
        }

        private void Say(string text) { status.Text = text; }

        private async void Check()
        {
            var key = box.Password.Trim();
            var mine = ++ticket;
            settings.Edited = key == "" ? null : key;
            if (key == "") return;
            if (!KeyTools.LooksRight(key)) { Say("That does not look like a SteamGridDB key."); return; }
            Say("Checking...");
            var ok = await QuietMotionPlugin.Art.TestKey(key);
            if (mine != ticket) return;
            Say(ok == true ? "This key works. Save to use it." : ok == false ? "SteamGridDB refused this key." : "Could not reach SteamGridDB to check the key. You can still save it.");
        }
    }
}
