using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;

namespace QuietMotion
{
    /// Playnite port of the Quiet Motion Millennium plugin: artwork, backdrop crossfade and carousel glide.
    public class QuietMotionPlugin : GenericPlugin
    {
        public static readonly ILogger Log = LogManager.GetLogger("QuietMotion");
        public static ArtStore Art;
        private static readonly Guid id = Guid.Parse("7d0c3a52-4b1e-4c57-9a63-51f1d2c4e8b7");
        private readonly KeySettings settings = new KeySettings();
        private RowMotion row;

        public override Guid Id { get { return id; } }

        public QuietMotionPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = true };
            Art = new ArtStore(api, GetPluginUserDataPath());
            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                SourceName = "QuietMotion",
                ElementList = new List<string> { "Backdrop", "Logo", "Cover" }
            });
        }

        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            switch (args.Name)
            {
                case "Backdrop": return new Backdrop();
                case "Logo": return new Logo();
                case "Cover": return new Cover();
                default: return null;
            }
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            if (PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Fullscreen)
            {
                row = new RowMotion();
                row.Start();
                MenuMotion.Start();
            }

            Art.UpdateAll(false);
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args) { Art.Stop(); }
        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args) { Art.UpdateAll(false); }
        public override void OnGameStarting(OnGameStartingEventArgs args) { Backdrop.Launch(true); }
        public override void OnGameStarted(OnGameStartedEventArgs args) { Backdrop.GameRunning(true); }
        public override void OnGameStopped(OnGameStoppedEventArgs args) { Backdrop.GameRunning(false); Backdrop.Launch(false); }
        public override void OnGameStartupCancelled(OnGameStartupCancelledEventArgs args) { Backdrop.GameRunning(false); Backdrop.Launch(false); }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            yield return new GameMenuItem
            {
                Description = "Next artwork",
                MenuSection = "Quiet Motion",
                Action = a => { foreach (var g in a.Games) Art.Shuffle(g); }
            };
        }

        public override ISettings GetSettings(bool firstRunSettings) { return settings; }
        public override UserControl GetSettingsView(bool firstRunView) { return new KeySettingsView(settings); }

        // Playnite has no extension settings in fullscreen mode, so the same steps are menu items there.
        private async void PasteKey()
        {
            var key = KeyTools.FromClipboard();
            if (!KeyTools.LooksRight(key)) { PlayniteApi.Dialogs.ShowMessage("Copy your SteamGridDB key first, then choose this again."); return; }
            var ok = await Art.TestKey(key);
            if (ok == false) { PlayniteApi.Dialogs.ShowMessage("SteamGridDB refused this key."); return; }
            Art.SetKey(key);
            PlayniteApi.Dialogs.ShowMessage(ok == true ? "Key saved. Artwork is updating." : "Key saved, but SteamGridDB could not be reached to check it.");
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            yield return new MainMenuItem
            {
                Description = "Refresh Steam artwork",
                MenuSection = "@Quiet Motion",
                Action = a => Art.UpdateAll(true)
            };
            if (PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Desktop)
            {
                yield return new MainMenuItem { Description = "Settings", MenuSection = "@Quiet Motion", Action = a => OpenSettingsView() };
                yield break;
            }
            yield return new MainMenuItem { Description = "Get a SteamGridDB key", MenuSection = "@Quiet Motion", Action = a => KeyTools.OpenPage() };
            yield return new MainMenuItem { Description = "Paste SteamGridDB key", MenuSection = "@Quiet Motion", Action = a => PasteKey() };
        }
    }
}
