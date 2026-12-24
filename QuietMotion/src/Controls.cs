using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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
        /// Starts and ends gently, for crossfades between backgrounds.
        public static DoubleAnimationUsingKeyFrames Blend(double? from, double to, int ms) { return To(from, to, ms, 0, 0.3, 0, 0.3, 1); }
        /// Quick to start, for small things that fade.
        public static DoubleAnimationUsingKeyFrames Soft(double? from, double to, int ms, int delay = 0) { return To(from, to, ms, delay, 0.33, 1, 0.68, 1); }
    }

    /// Art cropped to the part that fills the screen.
    public class ScreenArt
    {
        public BitmapSource Image;
        public Rect Place;  // where it goes, with the screen as 0..1; the crop is in whole pixels, so it is a little larger
        public bool Full;   // nothing sharper to load
    }

    /// Draws the art exactly in its place, so that the preview and the sharp picture cover each other.
    public class ArtImage : FrameworkElement
    {
        private readonly ScreenArt art;

        public ArtImage(ScreenArt art)
        {
            this.art = art;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        }

        public bool Solid { get { return art.Image.Format != PixelFormats.Pbgra32; } }

        protected override void OnRender(DrawingContext dc)
        {
            var p = art.Place;
            dc.DrawImage(art.Image, new Rect(p.X * ActualWidth, p.Y * ActualHeight, p.Width * ActualWidth, p.Height * ActualHeight));
        }
    }

    /// Off-thread decoding with a small most-recently-used cache.
    public static class Images
    {
        private class Entry { public string Key; public object Image; }
        private static readonly LinkedList<Entry> small = new LinkedList<Entry>(), previews = new LinkedList<Entry>(), big = new LinkedList<Entry>();
        private static readonly Dictionary<string, Task<ScreenArt>> loading = new Dictionary<string, Task<ScreenArt>>();
        private const int PreviewWidth = 960;

        private static object Find(LinkedList<Entry> list, string key)
        {
            for (var n = list.First; n != null; n = n.Next)
                if (n.Value.Key == key) { list.Remove(n); list.AddFirst(n); return n.Value.Image; }
            return null;
        }

        private static void Keep(LinkedList<Entry> list, string key, object image, int max)
        {
            list.AddFirst(new Entry { Key = key, Image = image });
            while (list.Count > max) list.RemoveLast();
        }

        public static BitmapSource TryGet(string path, int width) { return (BitmapSource)Find(small, path + "|" + width); }

        /// Call from the UI thread.
        public static async Task<BitmapSource> Load(string path, int width)
        {
            if (path == null) return null;
            var hit = TryGet(path, width);
            if (hit != null) return hit;
            var img = await Task.Run(() => Decode(path, width));
            if (img != null) Keep(small, path + "|" + width, img, 160);
            return img;
        }

        /// Full-screen art, or a small preview of it that is quick to put on the screen. Call from the UI thread.
        public static async Task<ScreenArt> LoadScreen(string path, bool preview)
        {
            if (path == null) return null;
            var list = preview ? previews : big;
            var hit = (ScreenArt)Find(list, path);
            if (hit != null) return hit;
            var key = path + (preview ? "|p" : "|f");
            Task<ScreenArt> task;
            if (loading.TryGetValue(key, out task)) return await task;
            var win = Application.Current.MainWindow;
            var screen = win == null || win.ActualWidth < 1 || win.ActualHeight < 1 ? new Size(16, 9) : new Size(win.ActualWidth, win.ActualHeight);
            loading[key] = task = Task.Run(() => FullScreen(path, screen, preview));
            ScreenArt art;
            try { art = await task; }
            finally { loading.Remove(key); }
            if (art != null) Keep(list, path, art, preview ? 24 : 4);
            return art;
        }

        /// Only the part that shows when it fills the screen, in the format the graphics card uses: less to copy when it appears.
        private static ScreenArt FullScreen(string path, Size screen, bool preview)
        {
            var width = 0;
            var size = PixelSize(path);
            if (size.Width < 1) return null;
            if (preview)
            {
                var shows = Math.Min(size.Width, screen.Width / Math.Max(screen.Width / size.Width, screen.Height / size.Height));
                if (shows > PreviewWidth * 1.4) width = (int)(size.Width * PreviewWidth / shows);
            }
            var img = Decode(path, width);
            if (img == null) return null;
            int w = img.PixelWidth, h = img.PixelHeight;
            var k = Math.Max(screen.Width / w, screen.Height / h);
            int cw = Math.Min(w, (int)Math.Ceiling(screen.Width / k)), ch = Math.Min(h, (int)Math.Ceiling(screen.Height / k));
            int left = (w - cw) / 2, top = (h - ch) / 2;
            // the size of the whole picture on the screen, from the file's own size: a scaled copy is rounded to whole pixels
            var fill = Math.Max(screen.Width / size.Width, screen.Height / size.Height);
            double tw = size.Width * fill / screen.Width, th = size.Height * fill / screen.Height;
            var place = new Rect(0.5 - (tw / 2) + (tw * left / w), 0.5 - (th / 2) + (th * top / h), tw * cw / w, th * ch / h);
            BitmapSource b = new CroppedBitmap(img, new Int32Rect(left, top, cw, ch));
            var raw = new byte[cw * ch * 4];
            new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0).CopyPixels(raw, cw * 4, 0);
            var solid = true;
            for (var i = 3; i < raw.Length && solid; i += 4) solid = raw[i] == 255;
            b = BitmapSource.Create(cw, ch, 96, 96, solid ? PixelFormats.Bgr32 : PixelFormats.Pbgra32, null, raw, cw * 4);
            b.Freeze();
            return new ScreenArt { Image = b, Place = place, Full = width == 0 };
        }

        private static Size PixelSize(string path)
        {
            try
            {
                using (var probe = File.OpenRead(path))
                {
                    var f = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                    return new Size(f.PixelWidth, f.PixelHeight);
                }
            }
            catch (Exception e) { QuietMotionPlugin.Log.Warn("Cannot read " + path + ": " + e.Message); return new Size(0, 0); }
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

    /// The first frame of each video, saved once next to it, so that something can be shown before the video plays.
    public static class Stills
    {
        private static readonly HashSet<string> asked = new HashSet<string>();
        private static readonly Queue<string> queue = new Queue<string>();
        private static bool busy;

        public static string FileFor(string video) { return video + ".jpg"; }

        /// The saved frame, or null after asking for it to be made. Call from the UI thread.
        public static string Get(string video)
        {
            var f = FileFor(video);
            try { if (File.Exists(f) && File.GetLastWriteTimeUtc(f) >= File.GetLastWriteTimeUtc(video)) return f; } catch (IOException) { }
            if (!asked.Add(video)) return null;
            lock (queue)
            {
                queue.Enqueue(video);
                if (busy) return null;
                busy = true;
            }
            var t = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "QuietMotion stills" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return null;
        }

        private static void Work()
        {
            while (true)
            {
                string video;
                lock (queue)
                {
                    if (queue.Count == 0) { busy = false; break; }
                    video = queue.Dequeue();
                }
                try { Grab(video); }
                catch (Exception e) { QuietMotionPlugin.Log.Warn("No still for " + video + ": " + e.Message); }
            }
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        }

        private static void Wait(int ms, Func<bool> done)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            t.Tick += (s, e) => { if (done() || DateTime.UtcNow > until) { t.Stop(); frame.Continue = false; } };
            t.Start();
            Dispatcher.PushFrame(frame);
        }

        private static void Grab(string video)
        {
            var p = new MediaPlayer { IsMuted = true, ScrubbingEnabled = true };
            try
            {
                var failed = false;
                p.MediaFailed += (s, e) => failed = true;
                p.Open(new Uri(video));
                p.Pause();
                p.Position = TimeSpan.Zero;
                Wait(8000, () => failed || p.NaturalVideoHeight > 0);
                if (failed || p.NaturalVideoHeight == 0) return;
                Wait(500, () => false);   // the frame itself comes a little after the size
                var h = Math.Min(600, p.NaturalVideoHeight);
                var w = Math.Max(1, (int)Math.Round((double)h * p.NaturalVideoWidth / p.NaturalVideoHeight));
                var d = new DrawingVisual();
                using (var c = d.RenderOpen()) c.DrawVideo(p, new Rect(0, 0, w, h));
                var shot = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                shot.Render(d);
                var raw = new byte[w * h * 4];
                shot.CopyPixels(raw, w * 4, 0);
                if (raw.Where((b, i) => i % 4 == 3).All(b => b == 0)) return;   // no frame was drawn
                var j = new JpegBitmapEncoder { QualityLevel = 88 };
                j.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(shot, PixelFormats.Bgr32, null, 0)));
                var tmp = FileFor(video) + ".tmp";
                using (var f = File.Create(tmp)) j.Save(f);
                File.Delete(FileFor(video));
                File.Move(tmp, FileFor(video));
            }
            finally { p.Close(); }
        }
    }

    /// Full-screen art: 1.1 s crossfade with a slight settle, animated heroes, zoom on launch.
    /// While games go by it only shows small previews. The sharp picture or the video follows once the row rests.
    public class Backdrop : PluginUserControl
    {
        private const int FadeMs = 1000, SharpenMs = 700, RestMs = 450;
        private static Backdrop current;
        private static bool gameRunning;
        private readonly Grid stage = new Grid();
        private readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        private readonly DispatcherTimer debounce, rest;
        private Game pending;
        private string wanted;        // the art of the game that was asked for last
        private bool resting, previewed, sharp;  // sharp: the final version is there or on its way
        private Grid newest;          // the layer that was added last; layers hold a preview and what replaces it
        private int ticket;
        private bool fading;
        private const string Loading = "loading";

        public Backdrop()
        {
            current = this;
            IsHitTestVisible = false;
            Focusable = false;
            ClipToBounds = true;
            stage.RenderTransformOrigin = new Point(0.5, 0.5);
            stage.RenderTransform = zoom;
            Content = stage;
            debounce = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) };
            debounce.Tick += (s, e) => { debounce.Stop(); Show(pending); };
            rest = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(RestMs) };
            rest.Tick += (s, e) => { rest.Stop(); resting = true; Sharpen(); };
            QuietMotionPlugin.Art.Changed += id => { if (pending != null && pending.Id == id) Show(pending); };
            Application.Current.Activated += (s, e) => PlayVideos();
            Application.Current.Deactivated += (s, e) => PlayVideos();
        }

        public override void GameContextChanged(Game oldContext, Game newContext)
        {
            if (newContext == null) return;   // keep the art while menus rebuild the selection
            pending = newContext;
            debounce.Stop();
            resting = false;
            rest.Stop();
            rest.Start();
            if (wanted == null) Show(newContext); else debounce.Start();
        }

        private async void Show(Game g)
        {
            var art = QuietMotionPlugin.Art;
            var path = art.Hero(g) ?? "";
            var cover = path == "" ? art.CoverFile(g) : null;
            if (cover != null) path = "blur|" + cover;
            if (path == wanted) return;
            var mine = ++ticket;
            wanted = path;
            previewed = false;
            sharp = true;   // until it is known that something better can follow
            if (cover != null || path == "")
            {
                var img = cover == null ? null : await Task.Run(() => Images.Blurred(cover));
                if (mine == ticket) FadeIn(img == null ? Plain() : Still(img));
                return;
            }
            var video = ArtStore.IsVideo(path);
            var first = await Images.LoadScreen(video ? Stills.Get(path) : path, true);
            if (mine != ticket) return;
            previewed = first != null || !video;
            if (first != null) FadeIn(new ArtImage(first));
            else if (!video) FadeIn(Plain());
            sharp = !video && (first == null || first.Full);
            if (resting) Sharpen();
        }

        /// Replaces the preview with the real thing. Not during scrolling: a large picture costs a slow frame, and a video even more.
        private async void Sharpen()
        {
            if (sharp || wanted == null) return;
            sharp = true;
            var mine = ticket;
            if (ArtStore.IsVideo(wanted)) { ShowVideo(pending, wanted, mine); return; }
            var img = await Images.LoadScreen(wanted, false);
            if (mine != ticket) return;
            if (!resting) { sharp = false; return; }   // the next rest tries again
            if (img != null) Refine(new ArtImage(img));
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
                Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, Tag = Loading
            };
            v.MediaEnded += (s, e) => { v.Position = TimeSpan.Zero; v.Play(); };
            v.MediaOpened += (s, e) =>
            {
                if (mine != ticket) { Discard(v); return; }
                if (!resting) { Discard(v); sharp = false; return; }
                stage.Children.Remove(v);
                v.Tag = null;
                if (previewed) Refine(v); else FadeIn(v);
            };
            v.MediaFailed += async (s, e) =>
            {
                QuietMotionPlugin.Log.Warn("Animated art failed: " + e.ErrorException.Message);
                var visible = v.Tag == null && v.Parent != null;
                Discard(v);
                if (visible)
                {
                    Cull(null, null);   // the layers under it may be gone already, so show the theme's background again
                }
                var img = await Images.LoadScreen(QuietMotionPlugin.Art.StillHero(g), false);
                if (mine != ticket) return;
                if (img != null) FadeIn(new ArtImage(img));
                else if (visible) wanted = null;   // nothing on the screen: selecting the game again tries again
            };
            stage.Children.Insert(0, v);   // hidden until the first frame is ready
            v.Source = new Uri(path);
            v.Play();
        }

        private void FadeIn(FrameworkElement picture)
        {
            var settle = new ScaleTransform(1.03, 1.03);
            var layer = newest = new Grid { Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = settle };
            layer.Children.Add(picture);
            stage.Children.Add(layer);
            layer.BeginAnimation(OpacityProperty, Ease.Blend(0, 1, FadeMs));
            if (!fading) { fading = true; CompositionTarget.Rendering += Cull; }
            settle.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Quiet(1.03, 1, 1800, 0));
            settle.BeginAnimation(ScaleTransform.ScaleYProperty, Ease.Quiet(1.03, 1, 1800, 0));
            PlayVideos();
        }

        /// Replaces the preview inside its own layer. On top of it, it would cut the layer's own fade short.
        private void Refine(FrameworkElement picture)
        {
            var layer = newest;
            if (layer == null || !stage.Children.Contains(layer)) { FadeIn(picture); return; }
            var fade = Ease.Blend(0, 1, SharpenMs);
            fade.Completed += (s, e) =>
            {
                var at = layer.Children.IndexOf(picture);
                if (at > 0) layer.Children.RemoveRange(0, at);
            };
            picture.Opacity = 0;
            layer.Children.Add(picture);
            picture.BeginAnimation(OpacityProperty, fade);
            PlayVideos();
        }

        /// Fast scrolling starts a new fade before the last one ends. Drop each layer as soon as the ones above it
        /// hide it completely (less than half a colour step shows through), not when their fades are over.
        private void Cull(object sender, EventArgs e)
        {
            double through = 1;
            bool full = false, any = false, done = true;
            for (var i = stage.Children.Count - 1; i >= 0; i--)
            {
                var layer = (FrameworkElement)stage.Children[i];
                if (Equals(layer.Tag, Loading)) continue;
                if (!any) { any = true; done = layer.Opacity >= 1; }   // the newest one
                if (through < 1.0 / 512) { Discard(layer); continue; }
                through *= 1 - layer.Opacity;
                if (through < 1.0 / 512) full = ((Grid)layer).Children.OfType<ArtImage>().All(p => p.Solid);
            }
            // tells the theme that nothing behind the art can be seen
            var slot = VisualTreeHelper.GetParent(this);
            while (slot != null && !(slot is ContentControl && ((ContentControl)slot).Name == "QuietMotion_Backdrop")) slot = VisualTreeHelper.GetParent(slot);
            if (slot != null && !Equals(((ContentControl)slot).Tag, full ? "full" : null)) ((ContentControl)slot).Tag = full ? "full" : null;
            if (!done) return;
            fading = false;
            CompositionTarget.Rendering -= Cull;
        }

        /// Takes out a layer, or a video together with its layer if nothing else is in it.
        private void Discard(FrameworkElement e)
        {
            var v = e as MediaElement;
            var layer = e as Grid;
            if (v != null) { v.Stop(); v.Close(); v.Source = null; }
            else if (layer != null) foreach (var inside in layer.Children.OfType<MediaElement>().ToList()) Discard(inside);
            var parent = e.Parent as Grid;
            if (parent == null) return;
            parent.Children.Remove(e);
            if (parent != stage && parent.Children.Count == 0) stage.Children.Remove(parent);
        }

        private void PlayVideos()
        {
            var play = !gameRunning && Application.Current.Windows.Cast<Window>().Any(w => w.IsActive);
            foreach (var v in stage.Children.OfType<MediaElement>().Concat(stage.Children.OfType<Grid>().SelectMany(l => l.Children.OfType<MediaElement>())).ToList()) { if (play) v.Play(); else v.Pause(); }
        }

        /// Decode the previews of the neighbours ahead of time so the next move has its art ready.
        public static async void Preload(IEnumerable<Game> games)
        {
            foreach (var g in games)
            {
                var p = QuietMotionPlugin.Art.Hero(g);
                if (ArtStore.IsVideo(p)) p = Stills.Get(p);
                if (p != null) await Images.LoadScreen(p, true);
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
            // cutting the round corners again in every frame is what used to limit the frame rate
            g.SetResourceReference(CacheModeProperty, "QuietCache");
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
