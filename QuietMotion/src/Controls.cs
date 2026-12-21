using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Playnite.SDK.Controls;
using Playnite.SDK.Models;

namespace QuietMotion
{
    public static class Ease
    {
        /// CSS-style cubic-bezier animation; from == null starts at the current value.
        public static DoubleAnimationUsingKeyFrames To(double? from, double to, int ms, int delay, double x1, double y1, double x2, double y2)
        {
            var a = new DoubleAnimationUsingKeyFrames();
            if (from.HasValue) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from.Value, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            if (delay > 0 && from.HasValue) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from.Value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms + delay)), new KeySpline(x1, y1, x2, y2)));
            return a;
        }

        /// The theme's --qc-ease.
        public static DoubleAnimationUsingKeyFrames Quiet(double? from, double to, int ms, int delay) { return To(from, to, ms, delay, 0.16, 1, 0.3, 1); }
        /// The backdrop crossfade curve.
        public static DoubleAnimationUsingKeyFrames Soft(double? from, double to, int ms, int delay = 0) { return To(from, to, ms, delay, 0.33, 1, 0.68, 1); }
    }

    /// Off-thread decoding with a small most-recently-used cache.
    public static class Images
    {
        private class Entry { public string Key; public BitmapSource Image; }
        private static readonly LinkedList<Entry> big = new LinkedList<Entry>(), small = new LinkedList<Entry>();

        public static BitmapSource TryGet(string path, int width)
        {
            var key = path + "|" + width;
            var list = width == 0 ? big : small;
            for (var n = list.First; n != null; n = n.Next)
                if (n.Value.Key == key) { list.Remove(n); list.AddFirst(n); return n.Value.Image; }
            return null;
        }

        /// width 0 = full-screen art. Call from the UI thread.
        public static async Task<BitmapSource> Load(string path, int width)
        {
            if (path == null) return null;
            var hit = TryGet(path, width);
            if (hit != null) return hit;
            var img = await Task.Run(() => Decode(path, width));
            if (img == null) return null;
            var list = width == 0 ? big : small;
            list.AddFirst(new Entry { Key = path + "|" + width, Image = img });
            while (list.Count > (width == 0 ? 6 : 160)) list.RemoveLast();
            return img;
        }

        /// A small, strongly blurred and slightly darkened copy that is stretched over the screen for games without a background.
        public static BitmapSource Blurred(string path)
        {
            var img = Decode(path, 96);
            if (img == null) return null;
            var src = new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var raw = new byte[w * h * 4];
            src.CopyPixels(raw, w * 4, 0);
            var a = raw.Select(b => (double)b).ToArray();
            var r = Math.Max(2, w / 14);
            for (var pass = 0; pass < 3; pass++)   // three box blurs are close to a gaussian
            {
                a = Box(a, w, h, 4, w * 4, r);
                a = Box(a, h, w, w * 4, 4, r);
            }
            for (var i = 0; i < raw.Length; i++) raw[i] = (byte)(a[i] * 0.72 + 0.5);
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, raw, w * 4);
            result.Freeze();
            return result;
        }

        private static double[] Box(double[] a, int length, int lines, int step, int line, int r)
        {
            var to = new double[a.Length];
            for (var l = 0; l < lines; l++)
                for (var c = 0; c < 3; c++)
                {
                    var at = (l * line) + c;
                    double sum = 0;
                    for (var i = -r; i <= r; i++) sum += a[at + (Math.Max(0, Math.Min(length - 1, i)) * step)];
                    for (var i = 0; i < length; i++)
                    {
                        to[at + (i * step)] = sum / ((2 * r) + 1);
                        sum += a[at + (Math.Min(length - 1, i + r + 1) * step)] - a[at + (Math.Max(0, i - r) * step)];
                    }
                }
            return to;
        }

        private static BitmapSource Decode(string path, int width)
        {
            try
            {
                int srcW;
                using (var probe = File.OpenRead(path))
                    srcW = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0].PixelWidth;
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                var limit = width == 0 ? 3840 : width;
                if (srcW > limit) b.DecodePixelWidth = limit;
                b.UriSource = new Uri(path);
                b.EndInit();
                b.Freeze();
                return b;
            }
            catch (Exception e) { QuietMotionPlugin.Log.Warn("Cannot decode " + path + ": " + e.Message); return null; }
        }
    }

    /// Full-screen art: 1.1 s crossfade with a slight settle, animated heroes, zoom on launch.
    public class Backdrop : PluginUserControl
    {
        private const int FadeMs = 1100;
        private static Backdrop current;
        private static bool gameRunning;
        private readonly Grid stage = new Grid();
        private readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        private readonly DispatcherTimer debounce;
        private Game pending;
        private string shown;
        private int ticket;

        public Backdrop()
        {
            current = this;
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
            stage.RenderTransformOrigin = new Point(0.5, 0.5);
            stage.RenderTransform = zoom;
            Content = stage;
            debounce = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(110) };
            debounce.Tick += (s, e) => { debounce.Stop(); Show(pending); };
            QuietMotionPlugin.Art.Changed += id => { if (pending != null && pending.Id == id) Show(pending); };
            Application.Current.Activated += (s, e) => PlayVideos();
            Application.Current.Deactivated += (s, e) => PlayVideos();
        }

        public override void GameContextChanged(Game oldContext, Game newContext)
        {
            if (newContext == null) return;   // keep the art while menus rebuild the selection
            pending = newContext;
            debounce.Stop();
            if (shown == null) Show(newContext); else debounce.Start();
        }

        private async void Show(Game g)
        {
            var art = QuietMotionPlugin.Art;
            var path = art.Hero(g) ?? "";
            var cover = path == "" ? art.CoverFile(g) : null;
            if (cover != null) path = "blur|" + cover;
            if (path == shown) return;
            var mine = ++ticket;
            if (ArtStore.IsVideo(path)) { ShowVideo(g, path, mine); return; }
            var img = cover != null ? await Task.Run(() => Images.Blurred(cover)) : path == "" ? null : await Images.Load(path, 0);
            if (mine != ticket) return;
            shown = path;
            FadeIn(img == null ? Plain() : Still(img));
        }

        // No art and no cover: a solid layer in the theme's background colour, so the old picture fades away under it.
        private static FrameworkElement Plain()
        {
            var b = new Border { Background = Brushes.Black };
            b.SetResourceReference(Border.BackgroundProperty, "MainBackgourndBrush");
            return b;
        }

        private static Image Still(BitmapSource img)
        {
            var i = new Image { Source = img, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.Linear);
            return i;
        }

        private void ShowVideo(Game g, string path, int mine)
        {
            var v = new MediaElement
            {
                LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, IsMuted = true, ScrubbingEnabled = true,
                Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0
            };
            v.MediaEnded += (s, e) => { v.Position = TimeSpan.Zero; v.Play(); };
            v.MediaOpened += (s, e) =>
            {
                if (mine != ticket) { Discard(v); return; }
                shown = path;
                stage.Children.Remove(v);
                FadeIn(v);
            };
            v.MediaFailed += async (s, e) =>
            {
                QuietMotionPlugin.Log.Warn("Animated art failed: " + e.ErrorException.Message);
                Discard(v);
                var img = await Images.Load(QuietMotionPlugin.Art.StillHero(g), 0);
                if (mine != ticket || img == null) return;
                shown = path;
                FadeIn(Still(img));
            };
            stage.Children.Insert(0, v);   // hidden until the first frame is ready
            v.Source = new Uri(path);
            v.Play();
        }

        private void FadeIn(FrameworkElement layer)
        {
            var settle = new ScaleTransform(1.03, 1.03);
            layer.RenderTransformOrigin = new Point(0.5, 0.5);
            layer.RenderTransform = settle;
            layer.Opacity = 0;
            stage.Children.Add(layer);
            var fade = Ease.Soft(0, 1, FadeMs);
            fade.Completed += (s, e) =>
            {
                var i = stage.Children.IndexOf(layer);
                if (i <= 0) return;
                foreach (var old in stage.Children.Cast<UIElement>().Take(i).ToList()) Discard(old);
            };
            layer.BeginAnimation(OpacityProperty, fade);
            settle.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Quiet(1.03, 1, 1800, 0));
            settle.BeginAnimation(ScaleTransform.ScaleYProperty, Ease.Quiet(1.03, 1, 1800, 0));
            PlayVideos();
        }

        private void Discard(UIElement e)
        {
            var v = e as MediaElement;
            if (v != null) { v.Stop(); v.Close(); v.Source = null; }
            stage.Children.Remove(e);
        }

        private void PlayVideos()
        {
            var play = !gameRunning && Application.Current.Windows.Cast<Window>().Any(w => w.IsActive);
            foreach (var v in stage.Children.OfType<MediaElement>()) { if (play) v.Play(); else v.Pause(); }
        }

        /// Decode the neighbours ahead of time so the next move has its art ready.
        public static async void Preload(IEnumerable<Game> games)
        {
            foreach (var g in games)
            {
                var p = QuietMotionPlugin.Art.Hero(g);
                if (p != null && !ArtStore.IsVideo(p)) await Images.Load(p, 0);
            }
        }

        public static void Launch(bool starting) { OnUi(b =>
        {
            var to = starting ? 1.07 : 1.0;
            var ms = starting ? 1600 : 700;
            b.zoom.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Quiet(null, to, ms, 0));
            b.zoom.BeginAnimation(ScaleTransform.ScaleYProperty, Ease.Quiet(null, to, ms, 0));
        }); }

        public static void GameRunning(bool on) { gameRunning = on; OnUi(b => b.PlayVideos()); }

        private static void OnUi(Action<Backdrop> act)
        {
            var b = current;
            if (b != null) b.Dispatcher.BeginInvoke(new Action(() => act(b)));
        }
    }

    /// The game's logo, or its name when there is none.
    public class Logo : PluginUserControl
    {
        private readonly Grid host = new Grid();
        private readonly TranslateTransform shift = new TranslateTransform();
        private Game game;
        private int ticket;

        public Logo()
        {
            IsHitTestVisible = false;
            Focusable = false;
            host.RenderTransform = shift;
            Content = host;
            IsVisibleChanged += (s, e) => { if (IsVisible) Enter(60); };
            QuietMotionPlugin.Art.Changed += id => { if (game != null && game.Id == id) Show(); };
        }

        public override void GameContextChanged(Game oldContext, Game newContext)
        {
            if (newContext == null) return;
            game = newContext;
            Show();
        }

        private async void Show()
        {
            var g = game;
            var mine = ++ticket;
            var img = await Images.Load(QuietMotionPlugin.Art.LogoFile(g), 1000);
            if (mine != ticket) return;
            FrameworkElement el;
            if (img != null)
            {
                el = new Image { Source = img, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both };
                RenderOptions.SetBitmapScalingMode(el, BitmapScalingMode.HighQuality);
            }
            else
            {
                var t = new TextBlock
                {
                    Text = g.Name, FontSize = 68, FontWeight = FontWeights.Light, Foreground = Brushes.White, TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
                };
                t.SetResourceReference(TextBlock.FontFamilyProperty, "QuietFont");
                el = t;
            }
            el.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 3, Direction = 270, Color = Colors.Black, Opacity = 0.45 };
            host.Children.Clear();
            host.Children.Add(el);
            if (IsVisible) Enter(0);
        }

        private void Enter(int delay)
        {
            host.BeginAnimation(OpacityProperty, Ease.Quiet(0, 1, 820, delay));
            shift.BeginAnimation(TranslateTransform.YProperty, Ease.Quiet(30, 0, 1050, delay));
        }
    }

    /// Tile art, decoded at the exact on-screen size. The first tile in the row uses the wide capsule.
    public class Cover : PluginUserControl
    {
        private static readonly Brush Empty = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0x16, 0x26)));
        private readonly Border tile = new Border { CornerRadius = new CornerRadius(14), Background = Empty };
        private readonly Border art = new Border { CornerRadius = new CornerRadius(14) };
        private readonly TextBlock name = new TextBlock
        {
            FontSize = 22, Foreground = Brushes.White, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16), Visibility = Visibility.Collapsed
        };
        private Game game;
        private bool wide;
        private string shown;
        private int ticket;

        private static Brush Freeze(Brush b) { b.Freeze(); return b; }

        public Cover()
        {
            Focusable = false;
            name.SetResourceReference(TextBlock.FontFamilyProperty, "QuietFont");
            var g = new Grid();
            g.Children.Add(tile);
            g.Children.Add(name);
            g.Children.Add(art);
            Content = g;
            Action<Guid> onArt = id => { if (game != null && game.Id == id) Show(); };
            Loaded += (s, e) => { QuietMotionPlugin.Art.Changed -= onArt; QuietMotionPlugin.Art.Changed += onArt; Show(); };
            Unloaded += (s, e) => QuietMotionPlugin.Art.Changed -= onArt;
        }

        /// What the tile shows right now, for the tab transition.
        public Brush Picture { get { return art.Background ?? tile.Background; } }

        public bool Wide
        {
            get { return wide; }
            set { if (wide != value) { wide = value; Show(); } }
        }

        public override void GameContextChanged(Game oldContext, Game newContext) { game = newContext; Show(); }

        private async void Show()
        {
            var g = game;
            if (g == null) { shown = null; art.Background = null; return; }
            var path = wide ? QuietMotionPlugin.Art.WideFile(g) : QuietMotionPlugin.Art.CoverFile(g);
            var key = (path ?? "none") + (wide ? "|w" : "|n") + g.Id;
            if (key == shown) return;
            shown = key;
            var mine = ++ticket;
            var px = (int)Math.Ceiling((wide ? RowMotion.WideWidth : RowMotion.TileWidth) * RowMotion.PixelScale);
            name.Text = g.Name;
            name.Visibility = path == null ? Visibility.Visible : Visibility.Collapsed;
            if (path == null) { art.Background = null; return; }
            // a 2:3 tile crops wider covers, so give those a little more resolution
            var img = Images.TryGet(path, px);
            if (img != null) { art.BeginAnimation(OpacityProperty, null); art.Opacity = 1; Paint(img); return; }
            art.Background = null;
            img = await Images.Load(path, px);
            if (mine != ticket || img == null) return;
            Paint(img);
            art.BeginAnimation(OpacityProperty, Ease.Quiet(0, 1, 320, 0));
        }

        private void Paint(BitmapSource img)
        {
            var b = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.Linear);
            b.Freeze();
            art.Background = b;
        }
    }
}
