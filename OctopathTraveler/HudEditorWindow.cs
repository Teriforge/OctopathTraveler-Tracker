using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// "Adjust the interface": the whole screen darkened, with every window of the compact mode (tracker, map and the pop-ups
    /// of the 👁) shown at once in its place with an example of its content. Drag to move, drag the edges to resize; they
    /// snap to each other and to the edges of the screen. Save keeps all the places.
    /// </summary>
    class HudEditorWindow : Window
    {
        private static readonly Color Gold = Color.FromRgb(0xF2, 0xC1, 0x3C);

        private sealed class Item
        {
            public string Key = string.Empty;
            public Grid View = null!;
            public Border Edge = null!;
            public TextBlock Size = null!;
            public Rect Place;
            public Size Min;
        }

        private readonly List<Item> _items = new();
        private readonly Canvas _canvas = new();
        private readonly Rect _screen = HudLayout.Screen;
        private readonly List<string> _trackerKeys;
        private int _top = 1;
        private Func<Point> _pointer;

        /// <summary>The places when it was saved.</summary>
        public IReadOnlyDictionary<string, Rect> Places => _items.ToDictionary(i => i.Key, i => i.Place);

        /// <param name="sample">An entry (better a story with NPCs) for the examples of the pop-ups.</param>
        public HudEditorWindow(TrackerSettings settings, TrackerLayout layout, IReadOnlyList<TrackerSection> sections, ZoneProgress? zone, IHasDetail? sample)
        {
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OctopathTraveler-Tracker;component/TrackerTheme.xaml") });
            _trackerKeys = HudLayout.TrackerKeys(layout, sections);
            _pointer = () => Mouse.GetPosition(_canvas);
            Title = HudTitle;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            (Left, Top, Width, Height) = (_screen.Left, _screen.Top, _screen.Width, _screen.Height);
            Background = new SolidColorBrush(Color.FromArgb(0x8C, 0x0A, 0x0A, 0x0E)); // the game is seen behind
            Foreground = (Brush)Resources["TrackerText"];
            FontSize = 12;

            foreach (var key in HudLayout.Keys(layout, sections))
                Add(key, HudLayout.Place(settings, key, _trackerKeys), Preview(key, layout, sections, zone, sample));
            _canvas.Children.Add(Panel());
            Content = _canvas;
        }

        private FrameworkElement? Preview(string key, TrackerLayout layout, IReadOnlyList<TrackerSection> sections, ZoneProgress? zone, IHasDetail? sample)
        {
            switch (key)
            {
                case HudLayout.Map:
                    if (zone == null) return null;
                    _ = zone.ChestRows; // starts the download the first time
                    var map = new InteractiveMap(minimap: true);
                    map.SetZone(zone);
                    return map;
                case HudLayout.Detail:
                    return sample == null ? null : DetailWindow.Preview(sample, Resources);
                case HudLayout.Npc:
                    return sample is { DetailLinks: { Count: > 0 } npcs } ? DetailWindow.Preview(npcs[0], Resources) : null;
                default:
                    var shown = layout == TrackerLayout.Separate ? sections.Where(s => HudLayout.SectionKey(s) == key).ToList() : sections;
                    return TrackerWindow.Preview(shown, layout == TrackerLayout.Tabs, zone);
            }
        }

        private void Add(string key, Rect place, FrameworkElement? preview)
        {
            var item = new Item { Key = key, Place = place, Min = HudLayout.MinSize(key) };
            var view = item.View = new Grid { Background = (Brush)Resources["TrackerBackground"] };
            if (preview != null)
            {
                preview.IsHitTestVisible = false;
                view.Children.Add(new Border { Child = preview, ClipToBounds = true, IsHitTestVisible = false });
            }
            // the name and the size over the example; the cover takes the mouse
            item.Size = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Gold), HorizontalAlignment = HorizontalAlignment.Center };
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x14, 0x14, 0x1A)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(10),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = HudLayout.Title(key), FontWeight = FontWeights.Bold, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                        item.Size,
                    },
                },
            };
            var mover = new Thumb { Cursor = Cursors.SizeAll, Template = Blank(Color.FromArgb(0x24, Gold.R, Gold.G, Gold.B)) };
            mover.DragStarted += (_, _) => Select(item);
            Drag(mover, item, 0, 0);
            view.Children.Add(mover);
            label.IsHitTestVisible = false;
            view.Children.Add(label);
            item.Edge = new Border { BorderBrush = new SolidColorBrush(Gold), BorderThickness = new Thickness(2), IsHitTestVisible = false };
            view.Children.Add(item.Edge);
            foreach (int h in new[] { -1, 0, 1 })
                foreach (int v in new[] { -1, 0, 1 })
                    if (h != 0 || v != 0) view.Children.Add(Handle(item, h, v));
            _items.Add(item);
            _canvas.Children.Add(view);
            Show(item);
        }

        /// <summary>An edge (one direction) or a corner (both) that changes the size.</summary>
        private Thumb Handle(Item item, int h, int v)
        {
            bool corner = h != 0 && v != 0;
            var handle = new Thumb
            {
                Template = Blank(corner ? Gold : Colors.Transparent),
                HorizontalAlignment = h < 0 ? HorizontalAlignment.Left : h > 0 ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                VerticalAlignment = v < 0 ? VerticalAlignment.Top : v > 0 ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
                Cursor = corner ? (h == v ? Cursors.SizeNWSE : Cursors.SizeNESW) : h != 0 ? Cursors.SizeWE : Cursors.SizeNS,
            };
            if (h != 0) handle.Width = corner ? 12 : 9;
            if (v != 0) handle.Height = corner ? 12 : 9;
            handle.DragStarted += (_, _) => Select(item);
            Drag(handle, item, h, v);
            return handle;
        }

        private static ControlTemplate Blank(Color color)
        {
            var fill = new FrameworkElementFactory(typeof(Border));
            fill.SetValue(Border.BackgroundProperty, new SolidColorBrush(color));
            return new ControlTemplate(typeof(Thumb)) { VisualTree = fill };
        }

        private void Drag(Thumb thumb, Item item, int h, int v)
        {
            Rect start = default;
            Point from = default;
            thumb.DragStarted += (_, _) => { start = item.Place; from = _pointer(); };
            thumb.DragDelta += (_, _) =>
            {
                // from the start of the drag, so that snapping does not add up
                var by = _pointer() - from;
                item.Place = h == 0 && v == 0 ? Move(item, start, by) : Resize(item, start, by, h, v);
                Show(item);
            };
        }

        private const double SnapDistance = 9;

        /// <summary>The edges to snap to: the screen (whole and without the taskbar) and the other windows, touching or with a gap.</summary>
        private IEnumerable<double> Edges(Item item, bool horizontal)
        {
            var work = SystemParameters.WorkArea;
            foreach (var r in new[] { _screen, work, new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight) })
            {
                yield return horizontal ? r.Left : r.Top;
                yield return horizontal ? r.Right : r.Bottom;
            }
            foreach (var other in _items)
            {
                if (other == item) continue;
                double near = horizontal ? other.Place.Left : other.Place.Top, far = horizontal ? other.Place.Right : other.Place.Bottom;
                yield return near;
                yield return near - 8;
                yield return far;
                yield return far + 8;
            }
        }

        /// <summary>How much to add to <paramref name="positions"/> so that one of them reaches the closest edge.</summary>
        private double Snap(Item item, bool horizontal, params double[] positions)
        {
            double best = SnapDistance + 1;
            foreach (var edge in Edges(item, horizontal))
                foreach (var position in positions)
                    if (Math.Abs(edge - position) < Math.Abs(best)) best = edge - position;
            return Math.Abs(best) <= SnapDistance ? best : 0;
        }

        private Rect Move(Item item, Rect start, Vector by)
        {
            var place = start;
            place.Offset(by);
            place.Offset(Snap(item, true, place.Left, place.Right), Snap(item, false, place.Top, place.Bottom));
            return Inside(place);
        }

        private Rect Inside(Rect r) => new(
            Math.Max(_screen.Left, Math.Min(r.Left, _screen.Right - r.Width)),
            Math.Max(_screen.Top, Math.Min(r.Top, _screen.Bottom - r.Height)), r.Width, r.Height);

        private Rect Resize(Item item, Rect start, Vector by, int h, int v)
        {
            double left = start.Left, right = start.Right, top = start.Top, bottom = start.Bottom;
            if (h < 0) { left += by.X; left += Snap(item, true, left); left = Math.Max(_screen.Left, Math.Min(left, right - item.Min.Width)); }
            if (h > 0) { right += by.X; right += Snap(item, true, right); right = Math.Min(_screen.Right, Math.Max(right, left + item.Min.Width)); }
            if (v < 0) { top += by.Y; top += Snap(item, false, top); top = Math.Max(_screen.Top, Math.Min(top, bottom - item.Min.Height)); }
            if (v > 0) { bottom += by.Y; bottom += Snap(item, false, bottom); bottom = Math.Min(_screen.Bottom, Math.Max(bottom, top + item.Min.Height)); }
            return new Rect(left, top, Math.Max(item.Min.Width, right - left), Math.Max(item.Min.Height, bottom - top));
        }

        private void Select(Item item)
        {
            Canvas.SetZIndex(item.View, ++_top);
            foreach (var other in _items)
                other.Edge.BorderBrush = new SolidColorBrush(other == item ? Color.FromRgb(0x3B, 0x82, 0xF6) : Gold);
        }

        private void Show(Item item)
        {
            Canvas.SetLeft(item.View, item.Place.Left - _screen.Left);
            Canvas.SetTop(item.View, item.Place.Top - _screen.Top);
            item.View.Width = item.Place.Width;
            item.View.Height = item.Place.Height;
            item.Size.Text = $"{item.Place.Left:0}, {item.Place.Top:0} · {item.Place.Width:0} × {item.Place.Height:0}";
        }

        /// <summary>The help and the buttons, in the middle of the main screen and over everything; it can be dragged away.</summary>
        private FrameworkElement Panel()
        {
            Button NewButton(string text, Action click)
            {
                var button = new Button { Content = text, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(4, 0, 4, 0), FontSize = 13 };
                button.Click += (_, _) => click();
                return button;
            }
            var save = NewButton(HudSave, () => DialogResult = true);
            save.IsDefault = true;
            save.FontWeight = FontWeights.Bold;
            var cancel = NewButton(ItemChoiceCancel, () => DialogResult = false);
            cancel.IsCancel = true;
            var reset = NewButton(HudReset, () =>
            {
                foreach (var item in _items)
                {
                    item.Place = HudLayout.Base(item.Key, _trackerKeys);
                    Show(item);
                }
            });
            reset.ToolTip = HudResetTip;
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            buttons.Children.Add(save);
            buttons.Children.Add(reset);
            buttons.Children.Add(cancel);
            var panel = new Border
            {
                Width = 440,
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x15, 0x15, 0x1A)),
                BorderBrush = (Brush)Resources["TrackerAccent"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 16, 14),
                Cursor = Cursors.SizeAll,
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = HudTitle, FontSize = 17, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = HudHelp, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0), Foreground = (Brush)Resources["TrackerDim"] },
                        buttons,
                    },
                },
            };
            buttons.Cursor = Cursors.Arrow;
            Canvas.SetZIndex(panel, int.MaxValue);
            panel.Loaded += (_, _) =>
            {
                Canvas.SetLeft(panel, (SystemParameters.PrimaryScreenWidth - panel.ActualWidth) / 2 - _screen.Left);
                Canvas.SetTop(panel, (SystemParameters.PrimaryScreenHeight - panel.ActualHeight) / 2 - _screen.Top);
            };
            Point? grip = null;
            panel.MouseLeftButtonDown += (_, e) => { grip = e.GetPosition(panel); panel.CaptureMouse(); };
            panel.MouseMove += (_, e) =>
            {
                if (grip is not Point g) return;
                var at = e.GetPosition(_canvas);
                Canvas.SetLeft(panel, at.X - g.X);
                Canvas.SetTop(panel, at.Y - g.Y);
            };
            panel.MouseLeftButtonUp += (_, _) => { grip = null; panel.ReleaseMouseCapture(); };
            return panel;
        }
    }
}