using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Playnite.SDK.Models;

namespace QuietMotion
{
    /// Transitions for Playnite's menu windows: side menus slide in as one piece, centred ones appear in place,
    /// the dim behind them fades, and the highlight slides between rows.
    /// Closing is never delayed: the leaving menu is a snapshot drawn on the window below. It starts exactly where
    /// the menu was, also halfway through opening. Menus are opaque at that moment, so the swap cannot be seen.
    public static class MenuMotion
    {
        private enum Kind { Side, Card, Other }
        private static readonly string[] Sides = { "MainMenuBorder", "SettingsMenuBorder", "HelpMenuBorder", "NotificationsMenuBorder" };
        private static readonly string[] Cards = { "GameMenuBorder", "GameClientsBorder", "SoftwareToolsBorder", "ExtensionsBorder", "MessageBoxBorder", "ItemSelectionBorder" };
        private static WeakReference lastButton;
        private static readonly List<Ghost> ghosts = new List<Ghost>();

        public static void Start()
        {
            if (Application.Current.TryFindResource("QuietMenus") == null) return;   // another theme
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindow));
            EventManager.RegisterClassHandler(typeof(ButtonBase), UIElement.GotFocusEvent, new RoutedEventHandler(OnFocus), true);
            SoftDim();
            Safe("Filter panels", FilterPanels);
        }

        private static IEnumerable<DependencyObject> Tree(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                yield return c;
                foreach (var d in Tree(c)) yield return d;
            }
        }

        private static void Safe(string what, Action act)
        {
            try { act(); }
            catch (Exception e) { QuietMotionPlugin.Log.Warn(what + ": " + e.Message); }
        }

        // ---- opening -------------------------------------------------------------------------

        private static void OnWindow(object sender, RoutedEventArgs e)
        {
            var w = sender as Window;
            if (w == null || e.OriginalSource != sender || w == Application.Current.MainWindow || !w.AllowsTransparency) return;
            Safe("Menu transition", () =>
            {
                var kind = Kind.Other;
                FrameworkElement panel = null;
                foreach (var b in Tree(w).OfType<Border>().Where(x => x.Style != null))
                {
                    if (Sides.Any(k => Is(b, k))) kind = Kind.Side;
                    else if (Cards.Any(k => Is(b, k))) kind = Kind.Card;
                    else continue;
                    panel = b;
                    break;
                }
                if (panel == null)
                {
                    var box = w.Content as Viewbox;
                    panel = (box == null ? w.Content : box.Child) as FrameworkElement;
                }
                if (panel == null) return;
                if (kind == Kind.Side) Hairlines(panel);
                HeaderArt(panel);
                var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
                var key = w.GetType().Name;
                Enter(root, panel, kind, 1, key);
                // settings pages open next to the settings menu
                var pageStyle = Application.Current.TryFindResource("SettingsSectionBorder");
                var page = Tree(w).OfType<Border>().FirstOrDefault(x => x.Style != null && x.Style.BasedOn != null && x.Style.BasedOn == pageStyle);
                if (page != null) page.IsVisibleChanged += (s, a) => { if (page.IsVisible) page.BeginAnimation(UIElement.OpacityProperty, Ease.Soft(0, 1, 240)); };
                w.Closing += (s, a) =>
                {
                    if (a.Cancel) return;
                    Safe("Menu close", () => Leave(w, root, panel, page != null && page.IsVisible ? page : null, kind, key));
                };
            });
        }

        private static bool Is(Border b, string key) { return b.Style == Application.Current.TryFindResource(key); }

        /// Side menus slide in from their own edge (side: 1 = right, -1 = left); everything else appears in place.
        private static void Enter(FrameworkElement root, FrameworkElement panel, Kind kind, int side, string key)
        {
            if (kind != Kind.Side) { Appear(panel); return; }
            panel.RenderTransform = null;
            root.UpdateLayout();
            if (panel.ActualWidth < 1) return;
            var rest = panel.TransformToAncestor(root).TransformBounds(new Rect(panel.RenderSize));
            var k = rest.Width / panel.ActualWidth;
            var from = ((side > 0 ? root.ActualWidth - rest.Left : rest.Right) / k) + 24;

            // reopened while its picture is still leaving: carry on from there
            var ghost = ghosts.LastOrDefault(x => x.Key == key);
            if (ghost != null)
            {
                var g = ghost.OnScreen();
                var d = side > 0 ? root.PointFromScreen(g.TopLeft).X - rest.Left : rest.Right - root.PointFromScreen(g.BottomRight).X;
                from = Math.Max(0, Math.Min(from, d / k));
                ghost.Hold();
            }

            var move = new TranslateTransform(from * side, 0);
            panel.RenderTransform = move;
            Steady(2, () =>
            {
                if (ghost != null) ghost.Remove();
                if (panel.RenderTransform == move) Settle(move);   // not closed in the meantime
            });
        }

        private static void Settle(TranslateTransform move)
        {
            move.BeginAnimation(TranslateTransform.XProperty, Ease.Quiet(move.X, 0, 560, 0));
        }

        private static void Appear(FrameworkElement panel)
        {
            var scale = new ScaleTransform(0.92, 0.92);
            panel.RenderTransformOrigin = new Point(0.5, 0.5);
            panel.RenderTransform = scale;
            panel.Opacity = 0;
            Steady(2, () => { if (panel.RenderTransform == scale) Grow(panel, scale); });
        }

        private static void Grow(FrameworkElement panel, ScaleTransform scale)
        {
            panel.BeginAnimation(UIElement.OpacityProperty, Ease.Soft(panel.Opacity, 1, 200));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Quiet(scale.ScaleX, 1, 520, 0));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease.Quiet(scale.ScaleY, 1, 520, 0));
        }

        // Opening or closing a window costs a few frames; start moving once drawing is steady, so nothing skips ahead.
        private static void Steady(int count, Action go)
        {
            EventHandler tick = null;
            tick = (s, e) =>
            {
                if (--count > 0) return;
                CompositionTarget.Rendering -= tick;
                go();
            };
            CompositionTarget.Rendering += tick;
        }

        private static void Run(IAnimatable o, DependencyProperty p, AnimationTimeline a)
        {
            a.Completed += (s, e) => o.BeginAnimation(p, null);
            o.BeginAnimation(p, a);
        }

        // Playnite separates the groups with empty canvases; give each a thin line.
        private static void Hairlines(FrameworkElement panel)
        {
            foreach (var c in Tree(panel).OfType<Canvas>().Where(x => x.Children.Count == 0 && x.Height >= 20).ToList())
            {
                c.Height = 25;
                var line = new Rectangle { Height = 1 };
                line.SetResourceReference(Shape.FillProperty, "MenuLineBrush");
                Canvas.SetLeft(line, 26);
                Canvas.SetTop(line, 12);
                line.SetBinding(FrameworkElement.WidthProperty, new Binding("ActualWidth") { Source = c, Converter = new Inset(), ConverterParameter = 52.0 });
                c.Children.Add(line);
            }
        }

        private class Inset : IValueConverter
        {
            public object Convert(object v, Type t, object p, System.Globalization.CultureInfo c) { return Math.Max(0, (double)v - (double)p); }
            public object ConvertBack(object v, Type t, object p, System.Globalization.CultureInfo c) { return v; }
        }

        private static async void HeaderArt(FrameworkElement panel)
        {
            var slot = Tree(panel).OfType<Border>().FirstOrDefault(x => x.Name == "QuietHeaderArt");
            if (slot == null) return;
            var g = slot.DataContext as Game;
            if (g == null && slot.DataContext != null)
            {
                var prop = slot.DataContext.GetType().GetProperty("Game");
                g = prop == null ? null : prop.GetValue(slot.DataContext, null) as Game;
            }
            var path = g == null ? null : QuietMotionPlugin.Art.Hero(g);
            if (path != null && ArtStore.IsVideo(path)) path = QuietMotionPlugin.Art.StillHero(g);
            if (string.IsNullOrEmpty(path)) return;
            slot.Height = 190;
            var img = await Images.Load(path, 1100);
            if (img == null) return;
            var grey = new FormatConvertedBitmap(img, PixelFormats.Gray8, null, 0);   // menus are black and white
            grey.Freeze();
            var brush = new ImageBrush(grey) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            slot.Background = brush;
            slot.BeginAnimation(UIElement.OpacityProperty, Ease.Soft(0, 1, 420));
        }

        // ---- closing -------------------------------------------------------------------------

        private static void Leave(Window w, FrameworkElement root, FrameworkElement panel, FrameworkElement page, Kind kind, string key)
        {
            var below = w.Owner ?? Application.Current.MainWindow;
            if (below == null || below == w || !below.IsVisible || below.WindowState == WindowState.Minimized) return;
            var content = below.Content as Visual;
            var layer = content == null ? null : AdornerLayer.GetAdornerLayer(content);
            var source = PresentationSource.FromVisual(w);
            if (layer == null || source == null || panel.Opacity < 0.05) return;

            // stop the menu where it is, so the picture and the menu match while both are on screen
            var slide = panel.RenderTransform as TranslateTransform;
            var grown = panel.RenderTransform as ScaleTransform;
            Transform held;
            if (kind == Kind.Side) held = new TranslateTransform(slide == null ? 0 : slide.X, 0);
            else
            {
                held = new ScaleTransform(grown == null ? 1 : grown.ScaleX, grown == null ? 1 : grown.ScaleY);
                // two half-visible copies would flash brighter, so a menu that is still fading in goes solid first
                panel.BeginAnimation(UIElement.OpacityProperty, null);
                panel.Opacity = 1;
            }
            panel.RenderTransform = held;
            root.UpdateLayout();
            var area = panel.TransformToAncestor(root).TransformBounds(new Rect(panel.RenderSize));
            if (page != null) area.Union(page.TransformToAncestor(root).TransformBounds(new Rect(page.RenderSize)));
            area.Intersect(new Rect(root.RenderSize));
            if (area.IsEmpty || area.Width < 1 || area.Height < 1) return;
            var shot = Picture(root, area, source.CompositionTarget.TransformToDevice);
            var at = below.PointFromScreen(root.PointToScreen(area.TopLeft));
            var ghost = new Ghost((UIElement)content, shot, new Rect(((Visual)below).TransformToDescendant(content).Transform(at), area.Size), layer, key);

            // Windows removes the menu window at once, but the copy only appears with the next frame of the window
            // below. Put that frame on screen first, otherwise the menu blinks out for a moment. Then start moving.
            Present(below);
            bool gone = false, closed = false;
            Action go = () =>
            {
                if (gone) return;
                gone = true;
                if (!closed && w.IsVisible)    // something kept it open
                {
                    ghost.Remove();
                    if (kind == Kind.Side) Settle((TranslateTransform)held); else Grow(panel, (ScaleTransform)held);
                    return;
                }
                Steady(2, () => { if (kind == Kind.Side) ghost.Go(1); else ghost.Shrink(); });
            };
            w.Closed += (s, e) => { closed = true; go(); };
            below.Dispatcher.BeginInvoke(DispatcherPriority.Background, go);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        private static MethodInfo render, complete;
        private static object media;

        // While something animates WPF holds a frame back until the next screen refresh, so waiting on the dispatcher
        // is not enough. This draws now and waits until it is on screen, the way WPF itself does when a window is resized.
        private static void Present(Window w)
        {
            try
            {
                if (media == null)
                {
                    var type = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext");
                    var any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                    render = type.GetMethods(any).First(x => x.Name == "Render" && x.GetParameters().Length == 1);
                    complete = type.GetMethod("CompleteRender", any, null, Type.EmptyTypes, null);
                    media = type.GetMethod("From", any).Invoke(null, new object[] { w.Dispatcher });
                }
                // finished frames wait in a short queue before they show, so push a few through
                for (var i = 0; i < 4; i++)
                {
                    w.UpdateLayout();
                    complete.Invoke(media, null);
                    render.Invoke(media, new object[] { null });
                    complete.Invoke(media, null);
                    DwmFlush();
                }
            }
            catch (Exception e)
            {
                QuietMotionPlugin.Log.Warn("Present: " + e.Message);
                w.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            DwmFlush();
        }

        private static BitmapSource Picture(Visual root, Rect area, Matrix m)
        {
            var shot = new RenderTargetBitmap((int)Math.Ceiling(area.Width * m.M11), (int)Math.Ceiling(area.Height * m.M22), 96 * m.M11, 96 * m.M22, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                dc.DrawRectangle(new VisualBrush(root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area, Stretch = Stretch.Fill }, null, new Rect(area.Size));
            shot.Render(dv);
            shot.Freeze();
            return shot;
        }

        // ---- filter panels, which live inside the main window ------------------------------------

        private static void FilterPanels()
        {
            var win = Application.Current.MainWindow;
            var all = Tree(win).OfType<FrameworkElement>().Where(x => x.Name == "PART_ElemFilters" || x.Name == "PART_ElemFiltersAdditional" || x.Name == "PART_ContentFilterItems").ToList();
            FrameworkElement left = null;
            var leftAt = DateTime.MinValue;
            foreach (var f in all)
            {
                var panel = f;
                panel.IsVisibleChanged += (s, e) => Safe("Filter panel", () =>
                {
                    if (panel.IsVisible)
                    {
                        // stepping between filter pages: the panel stays where it is and only its content changes
                        var step = all.Any(x => x != panel && x.IsVisible) || (left != panel && (DateTime.Now - leftAt).TotalMilliseconds < 150);
                        if (step) panel.RenderTransform = null;
                        else Enter((FrameworkElement)win.Content, panel, Kind.Side, -1, panel.Name);
                        return;
                    }
                    left = panel;
                    leftAt = DateTime.Now;
                    if (!win.IsVisible || win.WindowState == WindowState.Minimized) return;
                    var ghost = LeaveInside(win, panel);
                    if (ghost != null)
                        win.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                        {
                            if (all.Any(x => x.IsVisible)) ghost.Fade();
                            else ghost.Go(-1);
                        }));
                });
            }
        }

        // The panel is already collapsed here, but its content is still arranged and can be drawn once more.
        private static Ghost LeaveInside(Window win, FrameworkElement panel)
        {
            if (VisualTreeHelper.GetChildrenCount(panel) == 0) return null;
            var root = VisualTreeHelper.GetChild(panel, 0) as FrameworkElement;
            var content = win.Content as Visual;
            var layer = content == null ? null : AdornerLayer.GetAdornerLayer(content);
            var source = PresentationSource.FromVisual(win);
            if (root == null || layer == null || source == null || root.RenderSize.Width < 1 || root.RenderSize.Height < 1) return null;
            var local = new Rect(root.RenderSize);
            var at = root.TransformToAncestor(content).TransformBounds(local);
            var m = source.CompositionTarget.TransformToDevice;
            m.Scale(at.Width / local.Width, at.Height / local.Height);
            return new Ghost((UIElement)content, Picture(root, local, m), at, layer, panel.Name);
        }

        private class Ghost : Adorner
        {
            private readonly Image image;
            private readonly Rect at;
            private readonly AdornerLayer layer;
            private readonly TranslateTransform move = new TranslateTransform();
            public readonly string Key;
            private bool held;

            public Ghost(UIElement on, BitmapSource shot, Rect at, AdornerLayer layer, string key) : base(on)
            {
                this.layer = layer;
                Key = key;
                this.at = at;
                IsHitTestVisible = false;
                Focusable = false;
                image = new Image { Source = shot, Stretch = Stretch.Fill, RenderTransform = move };
                AddVisualChild(image);
                layer.Add(this);
                ghosts.Add(this);
            }

            protected override int VisualChildrenCount { get { return 1; } }
            protected override Visual GetVisualChild(int index) { return image; }
            protected override Size MeasureOverride(Size s) { image.Measure(at.Size); return AdornedElement.RenderSize; }
            protected override Size ArrangeOverride(Size s) { image.Arrange(at); return s; }

            public Rect OnScreen() { return new Rect(image.PointToScreen(new Point()), image.PointToScreen(new Point(at.Width, at.Height))); }

            /// side: 1 = out to the right, -1 = to the left
            public void Go(int side)
            {
                if (held) return;
                var size = AdornedElement.RenderSize;
                var to = side > 0 ? size.Width - at.Left : -at.Right;
                var a = Ease.Soft(0, to, 380);
                a.Completed += (s, e) => { if (!held) Remove(); };
                move.BeginAnimation(TranslateTransform.XProperty, a);
            }

            public void Shrink()
            {
                var s = new ScaleTransform(1, 1);
                image.RenderTransformOrigin = new Point(0.5, 0.5);
                image.RenderTransform = s;
                s.BeginAnimation(ScaleTransform.ScaleXProperty, Ease.Soft(1, 0.94, 240));
                s.BeginAnimation(ScaleTransform.ScaleYProperty, Ease.Soft(1, 0.94, 240));
                Fade();
            }

            public void Fade()
            {
                if (held) return;
                var a = Ease.Soft(1, 0, 180);
                a.Completed += (s, e) => { if (!held) Remove(); };
                image.BeginAnimation(OpacityProperty, a);
            }

            public void Hold()
            {
                double x = move.X, y = move.Y;
                held = true;
                move.BeginAnimation(TranslateTransform.XProperty, null);
                move.BeginAnimation(TranslateTransform.YProperty, null);
                move.X = x;
                move.Y = y;
            }

            public void Remove() { ghosts.Remove(this); layer.Remove(this); }
        }

        // ---- the dim behind menus --------------------------------------------------------------

        private static readonly DependencyProperty DimmedProperty = DependencyProperty.RegisterAttached("Dimmed", typeof(bool), typeof(MenuMotion),
            new PropertyMetadata(false, (d, e) => ((UIElement)d).BeginAnimation(UIElement.OpacityProperty, Ease.Soft(null, (bool)e.NewValue ? 1 : 0, (bool)e.NewValue ? 460 : 380))));

        private static void SoftDim()
        {
            var win = Application.Current.MainWindow as Control;
            var dim = win == null || win.Template == null ? null : win.Template.FindName("BorderDim", win) as Border;
            if (dim == null) return;
            dim.IsHitTestVisible = false;
            dim.Opacity = 0;
            dim.Visibility = Visibility.Visible;
            dim.SetBinding(DimmedProperty, new Binding("ChildOpened") { Mode = BindingMode.OneWay });
        }

        // ---- sliding highlight -------------------------------------------------------------------

        private static Border Pill(Control b)
        {
            var p = b.Template == null ? null : b.Template.FindName("Pill", b) as Border;
            return p != null && Equals(p.Tag, "glide") ? p : null;
        }

        private static void OnFocus(object sender, RoutedEventArgs e)
        {
            var b = sender as ButtonBase;
            if (b == null || e.OriginalSource != sender) return;
            Safe("Highlight", () =>
            {
                // a menu focuses its first row before the row has its highlight; remember it anyway, the next move starts there
                var old = lastButton == null ? null : lastButton.Target as ButtonBase;
                lastButton = new WeakReference(b);
                if (old != null && old != b && Pill(old) != null) Under(old, 0);
                var pill = Pill(b);
                if (pill == null)
                {
                    b.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (b.IsFocused && Pill(b) != null) Under(b, -1); }));
                    return;
                }
                Under(b, -1);
                if (old == null || old == b) return;
                var from = old.IsVisible ? Pill(old) : null;
                var common = from == null ? null : old.FindCommonVisualAncestor(b) as Visual;
                if (common == null) return;
                var d = from.TransformToAncestor(common).Transform(new Point()) - b.TransformToAncestor(common).Transform(new Point());
                var t = new TranslateTransform();
                pill.RenderTransform = t;
                Run(t, TranslateTransform.XProperty, Ease.Quiet(d.X, 0, 460, 0));
                Run(t, TranslateTransform.YProperty, Ease.Quiet(d.Y, 0, 460, 0));
            });
        }

        // The focused row draws beneath its neighbours, so the moving highlight never covers their text.
        private static void Under(DependencyObject o, int z)
        {
            for (var p = VisualTreeHelper.GetParent(o); p != null; o = p, p = VisualTreeHelper.GetParent(o))
                if (p is Panel && ((Panel)p).Children.Count > 1) { Panel.SetZIndex((UIElement)o, z); return; }
        }
    }
}
