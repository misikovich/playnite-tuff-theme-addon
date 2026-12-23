using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Playnite.SDK.Models;

namespace QuietMotion
{
    /// The Big Picture carousel on top of Playnite's tile panel.
    /// Playnite keeps doing virtualization and focus; its own scroll offset only decides which tiles exist.
    /// What you see is that offset plus a transform, eased with the same frame-rate-independent
    /// exponential glide as the Steam plugin, with a longer tail and a softened start, so it retargets seamlessly mid-move.
    /// Only rows tagged "QuietRow" by the theme are touched.
    public class RowMotion
    {
        public const double TileWidth = 232, TileHeight = 348, Gap = 16, WideWidth = 745, Side = 48;
        private const double Step = TileWidth + Gap, Extra = WideWidth - TileWidth, Lead = 30, Tau = 115;
        private const int Columns = 12, Overscan = 5;
        public static double PixelScale = 1.5;

        private readonly DispatcherTimer finder;
        private ListBox list;
        private Panel panel;
        private IScrollInfo scroll;
        private readonly TranslateTransform shift = new TranslateTransform();
        private double pos, lead, target;
        private int lastIndex = -2, lastCount = -1;
        private bool gliding;
        private TimeSpan lastFrame;

        public RowMotion()
        {
            finder = new DispatcherTimer(DispatcherPriority.Loaded) { Interval = TimeSpan.FromMilliseconds(50) };
            finder.Tick += (s, e) => TryAttach();
        }

        public void Start() { TryAttach(); if (list == null) finder.Start(); }

        private static IEnumerable<DependencyObject> Tree(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                yield return c;
                foreach (var d in Tree(c)) yield return d;
            }
        }

        private void TryAttach()
        {
            var win = Application.Current == null ? null : Application.Current.MainWindow;
            if (win == null) return;
            var l = Tree(win).OfType<ListBox>().FirstOrDefault(x => x.Name == "PART_ListGameItems");
            if (l == null) return;
            if (!Equals(l.Tag, "QuietRow")) { finder.Stop(); return; }   // another theme
            var p = Tree(l).OfType<Panel>().FirstOrDefault(x => x is IScrollInfo && x.GetType().Name == "FullscreenTilePanel");
            if (p == null) return;
            finder.Stop();
            list = l; panel = p; scroll = (IScrollInfo)p;

            var top = PresentationSource.FromVisual(win);
            var unit = l.TransformToAncestor(win).TransformBounds(new Rect(0, 0, 100, 100)).Width / 100;
            if (top != null && unit > 0) PixelScale = unit * top.CompositionTarget.TransformToDevice.M11;
            SetCache("QuietCache", unit);
            SetCache("QuietFineCache", unit * 2);

            Configure();
            ((FrameworkElement)VisualTreeHelper.GetParent(panel)).RenderTransform = shift;
            list.SelectionChanged += (s, e) => Retarget();
            list.LayoutUpdated += (s, e) => Sync();
            list.IsVisibleChanged += (s, e) => { if (list.IsVisible) Enter(); };
            WatchTabs(win);
            Retarget();
            Snap();
            list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Enter));
            QuietMotionPlugin.Log.Info("Row attached, pixel scale " + PixelScale.ToString("0.###"));
        }

        // Caches at exactly the screen's scale look the same as drawing directly. WPF adds the Windows display scale itself.
        private static void SetCache(string key, double scale)
        {
            if (scale <= 0) return;
            var c = new BitmapCache(scale);
            c.Freeze();
            Application.Current.Resources[key] = c;
        }

        private void SetPanel(string name, object value)
        {
            var f = panel.GetType().GetField(name + "Property", BindingFlags.Public | BindingFlags.Static);
            if (f != null) panel.SetValue((DependencyProperty)f.GetValue(null), value);
        }

        private void Configure()
        {
            var ratio = panel.GetType().GetField("ItemAspectRatioProperty", BindingFlags.Public | BindingFlags.Static);
            if (ratio != null)
            {
                var dp = (DependencyProperty)ratio.GetValue(null);
                var ctor = dp.PropertyType.GetConstructors().First(c => c.GetParameters().Length == 2);
                var args = ctor.GetParameters().Select((x, i) => Convert.ChangeType(i == 0 ? Step : TileHeight + Gap, x.ParameterType)).ToArray();
                panel.SetValue(dp, ctor.Invoke(args));
            }
            SetPanel("Rows", 1);
            SetPanel("Columns", Columns);
            SetPanel("UseHorizontalLayout", true);
            SetPanel("SmoothScrollEnabled", false);
            list.Width = Step * (Columns + 0.5);     // makes the panel compute exactly Step per tile
            list.UpdateLayout();
        }

        private static double Left(int i) { return Side + (i * Step) + (i > 0 ? Extra : 0); }
        private static double WidthOf(int i) { return i == 0 ? WideWidth : TileWidth; }

        // Big Picture keeps the focused tile centred, except at the ends of the row.
        private void Retarget()
        {
            var i = list.SelectedIndex;
            var n = list.Items.Count;
            var reset = n != lastCount;
            lastIndex = i; lastCount = n;
            if (n == 0) return;
            if (i < 0) i = 0;
            var host = VisualTreeHelper.GetParent(list) as FrameworkElement;
            var view = host == null || host.ActualWidth == 0 ? 1920 : host.ActualWidth;
            var end = Math.Max(0, Left(n - 1) + WidthOf(n - 1) + Side - view);
            target = Math.Max(0, Math.Min(end, Left(i) + (WidthOf(i) / 2) - (view / 2)));
            if (reset || !list.IsVisible) Snap();
            else if (!gliding && Math.Abs(target - pos) > 0.3)
            {
                gliding = true;
                lastFrame = TimeSpan.MinValue;
                CompositionTarget.Rendering += Frame;
            }
            Sync();
            if (!gliding) PreloadAround();
        }

        private void Snap() { pos = lead = target; Sync(); }

        private void Frame(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == lastFrame) return;
            var dt = lastFrame == TimeSpan.MinValue ? 8 : Math.Min(24, Math.Max(1, (now - lastFrame).TotalMilliseconds));
            lastFrame = now;
            // a slow frame moves less instead of jumping; the lead gives the start a short ramp
            lead += (target - lead) * (1 - Math.Exp(-dt / Lead));
            pos += (lead - pos) * (1 - Math.Exp(-dt / Tau));
            if (Math.Abs(target - pos) < 0.15 && Math.Abs(target - lead) < 0.15)
            {
                pos = lead = target;
                gliding = false;
                CompositionTarget.Rendering -= Frame;
                PreloadAround();
            }
            shift.X = Shift();
        }

        // The panel puts tile 0 at a quarter step; the tile itself has half a gap of margin.
        private double Shift() { return scroll.HorizontalOffset - pos + Side - (Step * 0.25) - (Gap / 2); }

        private void Sync()
        {
            if (list.SelectedIndex != lastIndex || list.Items.Count != lastCount) { Retarget(); return; }
            var max = Math.Max(0, scroll.ExtentWidth - scroll.ViewportWidth);
            var want = Math.Max(0, Math.Min(max, (Math.Max(0, lastIndex) - Overscan) * Step));
            if (Math.Abs(scroll.HorizontalOffset - want) > 0.5) scroll.SetHorizontalOffset(want);
            shift.X = Shift();
            foreach (UIElement child in panel.Children) Dress(child as ListBoxItem);
        }

        private void Dress(ListBoxItem item)
        {
            if (item == null) return;
            var i = list.ItemContainerGenerator.IndexFromContainer(item);
            if (i < 0) return;
            var t = item.RenderTransform as TranslateTransform;
            if (t == null || t.IsFrozen) item.RenderTransform = t = new TranslateTransform();
            var x = i > 0 ? Extra : 0;
            if (t.X != x) t.X = x;
            var tag = i == 0 ? "wide" : null;
            if (!Equals(item.Tag, tag)) item.Tag = tag;
            var cover = item.Resources["qm"] as Cover;
            if (cover == null)
            {
                cover = Tree(item).OfType<Cover>().FirstOrDefault();
                if (cover == null) return;
                item.Resources["qm"] = cover;
            }
            cover.Wide = i == 0;
        }

        /// Tiles rise into place one after another when the row appears.
        private void Enter() { Enter(0); }

        /// from: 1 = tiles come in from the right, -1 = from the left, 0 = from below
        private void Enter(int from)
        {
            Retarget();
            Snap();
            list.UpdateLayout();
            foreach (var item in panel.Children.OfType<ListBoxItem>())
            {
                var i = list.ItemContainerGenerator.IndexFromContainer(item);
                var x = Left(i) - pos;
                if (i < 0 || x > 2600 || x < -WideWidth) continue;
                var delay = (int)(Math.Max(0, x) / Step * 48);
                item.BeginAnimation(UIElement.OpacityProperty, Release(item, UIElement.OpacityProperty, Ease.Quiet(0, 1, 720, delay)));
                var t = item.RenderTransform as TranslateTransform;
                if (t == null) continue;
                if (from == 0) t.BeginAnimation(TranslateTransform.YProperty, Release(t, TranslateTransform.YProperty, Ease.Quiet(44, 0, 1000, delay)));
                else
                {
                    var home = i > 0 ? Extra : 0;
                    t.BeginAnimation(TranslateTransform.XProperty, Release(t, TranslateTransform.XProperty, Ease.Quiet(home + (from * 260), home, 1000, delay)));
                }
            }
        }

        // ---- switching between All, Favorites, Most Played... ---------------------------------------

        private INotifyPropertyChanged model;
        private object lastTab;
        private Canvas before, leaving;
        private DateTime beforeAt;
        private FrameworkElement lastLine;

        private object Model(string name)
        {
            var p = model == null ? null : model.GetType().GetProperty(name);
            return p == null ? null : p.GetValue(model, null);
        }

        private void WatchTabs(Window win)
        {
            model = win.DataContext as INotifyPropertyChanged;
            if (model == null) return;
            lastTab = Model("ActiveFilterPreset");
            var view = list.ItemsSource as ICollectionView ?? CollectionViewSource.GetDefaultView(list.ItemsSource);
            // a refresh announces itself with an event that cannot be cancelled, while the old tiles are still there
            if (view != null) view.CurrentChanging += (s, e) => { if (!e.IsCancelable) Remember(); };
            model.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "ActiveFilterPreset") list.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(TabChanged));
            };
            list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => lastLine = Line(win)));
        }

        // Light copies of the visible tiles that share their pictures, so nothing has to be rendered.
        private void Remember()
        {
            if (before != null && (DateTime.UtcNow - beforeAt).TotalMilliseconds < 400) return;
            before = null;
            var host = VisualTreeHelper.GetParent(list) as Grid;
            if (host == null || !list.IsVisible) return;
            var c = new Canvas { IsHitTestVisible = false };
            foreach (var item in panel.Children.OfType<ListBoxItem>())
            {
                var cover = item.Resources["qm"] as Cover;
                if (cover == null || cover.ActualWidth < 1) continue;
                var r = cover.TransformToAncestor(host).TransformBounds(new Rect(cover.RenderSize));
                if (r.Right < 0 || r.Left > host.ActualWidth) continue;
                var b = new Border { Width = r.Width, Height = r.Height, CornerRadius = new CornerRadius(14), Background = cover.Picture };
                Canvas.SetLeft(b, r.Left);
                Canvas.SetTop(b, r.Top);
                c.Children.Add(b);
            }
            if (c.Children.Count == 0) return;
            before = c;
            beforeAt = DateTime.UtcNow;
        }

        private void TabChanged()
        {
            var tab = Model("ActiveFilterPreset");
            var old = before;
            before = null;
            if (tab == lastTab) return;
            var tabs = Model("SortedFilterFullscreenPresets") as System.Collections.IEnumerable;
            var order = tabs == null ? new List<object>() : tabs.Cast<object>().ToList();
            var dir = order.IndexOf(tab) >= order.IndexOf(lastTab) ? 1 : -1;
            lastTab = tab;
            var host = VisualTreeHelper.GetParent(list) as Grid;
            if (host == null || !list.IsVisible) return;

            if (leaving != null) host.Children.Remove(leaving);
            leaving = null;
            if (old != null && (DateTime.UtcNow - beforeAt).TotalMilliseconds < 1000)
            {
                leaving = old;
                var move = new TranslateTransform();
                old.RenderTransform = move;
                host.Children.Insert(host.Children.IndexOf(list), old);
                var fade = Ease.Soft(1, 0, 320);
                fade.Completed += (s, e) => { host.Children.Remove(old); if (leaving == old) leaving = null; };
                old.BeginAnimation(UIElement.OpacityProperty, fade);
                move.BeginAnimation(TranslateTransform.XProperty, Ease.Quiet(0, dir * -220, 620, 0));
            }
            list.UpdateLayout();
            Enter(dir);
            SlideLine();
        }

        private static FrameworkElement Line(Window win)
        {
            foreach (var c in Tree(win).OfType<CheckBox>())
            {
                if (c.IsChecked != true || c.Template == null) continue;
                var line = c.Template.FindName("TabLine", c) as FrameworkElement;
                if (line != null) return line;
            }
            return null;
        }

        private void SlideLine()
        {
            var line = Line(Window.GetWindow(list));
            var old = lastLine;
            lastLine = line;
            if (line == null || old == null || line == old || !old.IsLoaded || line.ActualWidth < 1) return;
            var common = old.FindCommonVisualAncestor(line) as Visual;
            if (common == null) return;
            line.RenderTransform = null;
            var dx = old.TransformToAncestor(common).Transform(new Point()).X - line.TransformToAncestor(common).Transform(new Point()).X;
            var scale = new ScaleTransform(1, 1);
            var move = new TranslateTransform();
            var g = new TransformGroup();
            g.Children.Add(scale);
            g.Children.Add(move);
            line.RenderTransform = g;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Quiet(old.ActualWidth / line.ActualWidth, 1, 620, 0));
            move.BeginAnimation(TranslateTransform.XProperty, Ease.Quiet(dx, 0, 620, 0));
        }

        // Clear finished animations so recycled containers start clean.
        private static AnimationTimeline Release(IAnimatable o, DependencyProperty p, AnimationTimeline a)
        {
            a.Completed += (s, e) => o.BeginAnimation(p, null);
            return a;
        }

        private void PreloadAround()
        {
            var games = new List<Game>();
            foreach (var i in new[] { lastIndex + 1, lastIndex - 1, lastIndex + 2 })
            {
                if (i < 0 || i >= list.Items.Count) continue;
                var prop = list.Items[i].GetType().GetProperty("Game");
                var g = prop == null ? null : prop.GetValue(list.Items[i], null) as Game;
                if (g != null) games.Add(g);
            }
            Backdrop.Preload(games);
        }
    }
}
