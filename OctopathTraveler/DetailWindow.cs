using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;

namespace OctopathTraveler
{
    /// <summary>
    /// Small dark always-on-top window with the extra information of an entry (the 👁). In compact mode it is a part of the
    /// HUD: one for the story / entry and one for the place of an NPC, each in its place of <see cref="HudLayout"/>. From the
    /// main window it is a free window next to what was clicked, and several can be open.
    /// </summary>
    class DetailWindow : Window
    {
        /// <summary>The open windows, by HUD place or (the free ones) by their text.</summary>
        private static readonly Dictionary<string, DetailWindow> _open = new();

        private readonly IHasDetail _detail;
        private readonly StackPanel _body;

        private static string KeyOf(IHasDetail detail) => detail.DetailTitle + "\n" + detail.DetailText;

        /// <summary>
        /// Opens the entry in its HUD place, in the place of the one that was there; the same entry again closes it.
        /// The story's window takes the one of its NPC with it.
        /// </summary>
        /// <param name="activate">false from the gamepad: show it without taking the focus from the game.</param>
        public static void ToggleHud(IHasDetail detail, bool activate = true)
        {
            string slot = detail is QuestNpcLocation ? HudLayout.Npc : HudLayout.Detail;
            if (_open.TryGetValue(slot, out var existing))
            {
                bool same = KeyOf(existing._detail) == KeyOf(detail);
                existing.Close();
                if (same) return;
            }
            var window = new DetailWindow(detail, hud: true) { ShowActivated = activate };
            window.PlaceInHud(slot);
            _open[slot] = window;
            window.Closed += (_, _) =>
            {
                _open.Remove(slot);
                if (slot == HudLayout.Detail && _open.TryGetValue(HudLayout.Npc, out var npc)) npc.Close();
            };
            window.Show();
        }

        /// <summary>Opens the entry in a free window by the clicked element (main window).</summary>
        public static void OpenFree(IHasDetail detail, FrameworkElement anchor)
        {
            var key = "Free\n" + KeyOf(detail);
            if (_open.TryGetValue(key, out var existing))
            {
                existing.Activate();
                return;
            }
            var window = new DetailWindow(detail, hud: false);
            var corner = anchor.PointToScreen(new Point(0, anchor.ActualHeight + 4));
            if (PresentationSource.FromVisual(anchor)?.CompositionTarget is { } target) corner = target.TransformFromDevice.Transform(corner);
            var screen = HudLayout.Screen;
            window.Left = Math.Max(screen.Left, Math.Min(corner.X, screen.Right - window.Width));
            window.Top = corner.Y;
            window.ContentRendered += (_, _) => window.Top = Math.Max(screen.Top, Math.Min(window.Top, screen.Bottom - window.ActualHeight));
            _open[key] = window;
            window.Closed += (_, _) => _open.Remove(key);
            window.Show();
        }

        /// <summary>Closes the HUD ones (and with <paramref name="free"/> also those of the main window).</summary>
        public static void CloseAll(bool free = true)
        {
            foreach (var (key, window) in _open.ToList())
                if (_open.ContainsKey(key) && (free || window._hud)) window.Close();
        }

        /// <summary>The 👁 of the NPCs in the open HUD window, for the gamepad cursor, and whether they belong to that entry.</summary>
        public static IEnumerable<FrameworkElement> HudEyes =>
            _open.TryGetValue(HudLayout.Detail, out var window) ? window._eyes : Enumerable.Empty<FrameworkElement>();

        public static bool IsHudOpenFor(IHasDetail detail) =>
            _open.TryGetValue(HudLayout.Detail, out var window) && window._detail.DetailTitle == detail.DetailTitle;

        private readonly bool _hud;
        private readonly List<FrameworkElement> _eyes = new();

        private DetailWindow(IHasDetail detail, bool hud)
        {
            _detail = detail;
            _hud = hud;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OctopathTraveler-Tracker;component/TrackerTheme.xaml") });
            Title = detail.DetailTitle;
            Width = 340;
            SizeToContent = SizeToContent.Height;
            MaxHeight = Math.Min(520, SystemParameters.WorkArea.Height);
            MinHeight = 80;
            MinWidth = 200;
            Topmost = true;
            ShowInTaskbar = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = hud ? ResizeMode.NoResize : ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = (Brush)Resources["TrackerBackground"];
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            BorderThickness = new Thickness(1);
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(hud ? 0 : 5), GlassFrameThickness = new Thickness(0) });

            var close = new Button { Content = "✕", Style = (Style)Resources["BarButton"] };
            close.Click += (_, _) => Close();
            var bar = Bar(detail, close);
            if (!hud) bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            _body = Body(detail, Resources, (npc, row) =>
            {
                if (_hud) ToggleHud(npc);
                else OpenFree(npc, row);
            }, _eyes);
            Content = Frame(bar, _body);
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            if (!hud) Responsive.FreeSizeOnceShown(this); // the height limit is only for opening it
        }

        /// <summary>
        /// The width of its place, and as tall as the text needs up to the height of the place; in the lower half of the
        /// screen it grows upwards from the bottom edge.
        /// </summary>
        private void PlaceInHud(string slot)
        {
            var place = HudLayout.Place(TrackerSettings.Current, slot, Array.Empty<string>());
            MinWidth = MinHeight = 0;
            (Left, Top, Width, MaxHeight) = (place.Left, place.Top, place.Width, place.Height);
            var screen = SystemParameters.WorkArea;
            if (place.Top + place.Height / 2 > screen.Top + screen.Height / 2)
                SizeChanged += (_, _) => Top = place.Bottom - ActualHeight;
        }

        /// <summary>The same content for the preview of the HUD editor.</summary>
        public static FrameworkElement Preview(IHasDetail detail, ResourceDictionary theme) =>
            Frame(Bar(detail, null), Body(detail, theme, null, null));

        private static FrameworkElement Frame(UIElement bar, UIElement body)
        {
            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            // the texts are text boxes, which keep the wheel to themselves
            scroll.PreviewMouseWheel += (_, e) => { scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta / 2.0); e.Handled = true; };
            root.Children.Add(scroll);
            return root;
        }

        private static Grid Bar(IHasDetail detail, Button? close)
        {
            var bar = new Grid { Height = 26, Background = new SolidColorBrush(Color.FromRgb(0x15, 0x15, 0x1A)) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.Children.Add(new TextBlock
            {
                Text = (detail is QuestNpcLocation or ItemSources ? "📍 " : "👁 ") + detail.DetailTitle,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = detail.DetailTitle,
            });
            if (close != null)
            {
                Grid.SetColumn(close, 1);
                bar.Children.Add(close);
            }
            return bar;
        }

        /// <summary>The text, a row per NPC (name and 👁, which opens where they are) and the text that goes after them.</summary>
        private static StackPanel Body(IHasDetail detail, ResourceDictionary theme, Action<IHasDetail, FrameworkElement>? open, List<FrameworkElement>? eyes)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
            void AddText(string text)
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                panel.Children.Add(new TextBlock
                {
                    Text = text.Trim(),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)theme["TrackerText"],
                    Padding = new Thickness(8, 6, 8, 4),
                    FontSize = 12,
                });
            }
            AddText(detail.DetailText);
            if (detail.DetailLinks.Count > 0)
            {
                panel.Children.Add(new TextBlock { Text = "📍 " + detail.DetailLinksTitle, Foreground = (Brush)theme["TrackerHeader"], FontWeight = FontWeights.Bold, FontSize = 12, Margin = new Thickness(10, 4, 8, 2), TextWrapping = TextWrapping.Wrap });
                foreach (var link in detail.DetailLinks)
                {
                    var row = new DockPanel { DataContext = link, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(8, 0, 8, 0), ToolTip = Properties.Resources.DetailTip };
                    var eye = new TextBlock { Style = (Style)theme["Eye"], FontSize = 14, Margin = new Thickness(6, 2, 4, 2) };
                    DockPanel.SetDock(eye, Dock.Right);
                    row.Children.Add(eye);
                    row.Children.Add(new TextBlock { Text = link.DetailTitle, Foreground = (Brush)theme["TrackerText"], FontWeight = FontWeights.Bold, FontSize = 12, Margin = new Thickness(6, 2, 0, 2), TextWrapping = TextWrapping.Wrap });
                    if (open != null) row.MouseLeftButtonUp += (_, e) => { open(link, row); e.Handled = true; };
                    eyes?.Add(eye);
                    panel.Children.Add(row);
                }
            }
            AddText(detail.DetailTextAfter);
            return panel;
        }
    }
}