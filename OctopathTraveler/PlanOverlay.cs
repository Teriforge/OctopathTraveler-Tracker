using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>Where the party is in the running game: the live map (place ID), the world position and the heading walked.</summary>
    readonly record struct PlayerPosition(int LevelId, float X, float Y, float Z, float? Yaw);

    /// <summary>
    /// Interactive map of one zone, in the style of the web "interactive maps": drag to move, wheel to zoom at the
    /// cursor, one marker per chest / hidden item (click: details and "mark as opened"; right-click: toggle the mark),
    /// save points and bosses, layer filters, a selector when the zone has several maps (floors, areas) and, with the
    /// game open, your position.
    /// </summary>
    sealed class InteractiveMap : Grid
    {
        private static readonly Brush Ink = Frozen(0xEF, 0xEF, 0xEF);
        private static readonly Brush Dim = Frozen(0x9A, 0xA5, 0xB1);
        private static readonly Brush BarBack = Frozen(0x2A, 0x2D, 0x35);
        private static readonly Brush MapBack = Frozen(0x1C, 0x1E, 0x24);
        private static readonly Brush ChestFill = Frozen(0xB4, 0x5E, 0x28);
        private static readonly Brush LockedFill = Frozen(0x7E, 0x48, 0xC8);
        private static readonly Brush DoneFill = Frozen(0x4F, 0x7F, 0x56);
        private static readonly Brush HiddenFill = Frozen(0xF2, 0xC1, 0x3C);
        private static readonly Brush HiddenDone = Frozen(0x8A, 0x86, 0x70);
        private static readonly Brush Accent = Frozen(0x4F, 0xE3, 0xFF);
        private static readonly Brush PlayerFill = Frozen(0x2E, 0x9B, 0xFF);
        private static readonly Brush CardBack = Frozen(0xEE, 0x16, 0x19, 0x20);
        private static readonly Brush SaveFill = Frozen(0x3F, 0xC8, 0xF0);
        private static readonly Brush BossFill = Frozen(0xC8, 0x2C, 0x2C);
        private static readonly Brush ExitBack = Frozen(0xF0, 0x16, 0x19, 0x20);
        private static readonly Brush TownEdge = Frozen(0xF2, 0xC1, 0x3C);
        private static readonly Brush FieldEdge = Frozen(0x7C, 0xD3, 0x8A);
        private static readonly Brush DungeonEdge = Frozen(0xC0, 0x9A, 0xF0);
        // the kind of place a way out leads to: a house (town), a tree (field, road), an arch (dungeon, cave)
        private static readonly Geometry TownIcon = Geometry.Parse("M0,5.5 L6,0 L12,5.5 L10.5,5.5 L10.5,12 L7.5,12 L7.5,8 L4.5,8 L4.5,12 L1.5,12 L1.5,5.5 Z");
        private static readonly Geometry FieldIcon = Geometry.Parse("M6,0 L11,6.5 L8.5,6.5 L12,10 L7,10 L7,12 L5,12 L5,10 L0,10 L3.5,6.5 L1,6.5 Z");
        private static readonly Geometry DungeonIcon = Geometry.Parse("M0,12 L0,6 A6,6 0 0 1 12,6 L12,12 L8.5,12 L8.5,7.5 A2.5,2.5 0 0 0 3.5,7.5 L3.5,12 Z");

        private enum MarkerKind { Chest, Hidden, Save, Boss }

        private sealed class Marker
        {
            public GamePlanChest Point { get; init; } = new();
            public MarkerKind Kind { get; init; }
            public bool IsHidden => Kind == MarkerKind.Hidden;
            /// <summary>Save point or boss: shown, never "opened".</summary>
            public bool IsLandmark => Kind is MarkerKind.Save or MarkerKind.Boss;
            public ChestMapRow? Row { get; init; }
            public Point Pixel { get; init; }
            /// <summary>Hidden item already found (the map's treasure array of the save / live game).</summary>
            public bool? Found { get; init; }
            /// <summary>Chest already opened / hidden item already found (read from the save, nothing to mark by hand).</summary>
            public bool IsDone => Kind == MarkerKind.Chest ? Row?.IsDone == true : Kind == MarkerKind.Hidden && Found == true;
            public bool IsLocked => Row?.IsLocked ?? Point.IsLocked;
            public FrameworkElement? Element { get; set; }
        }

        private readonly List<(BitmapSource Image, GamePlanInfo? Plan, string Label)> _maps = new();
        private readonly List<Marker> _markers = new();
        private readonly List<(Point Pixel, FrameworkElement Element)> _exitMarks = new();
        private int _current = -1;
        private string? _mapsKey;
        private ZoneProgress? _zone;
        private PlayerPosition? _player;
        private string? _playerLevel;
        private string? _lastAutoLevel;
        private string? _selected; // key of the selected marker

        private double _scale = 1, _ox, _oy;
        private bool _userMoved, _follow;
        private Point? _dragStart;
        private Point _dragOrigin;
        private bool _dragged;

        private readonly Canvas _viewport;
        private readonly Image _image;
        private readonly Canvas _markerLayer;
        private readonly Canvas _compassLayer;
        private readonly Canvas _exitLayer;
        private readonly bool _minimap;
        private readonly StackPanel _planBar;
        private readonly ToggleButton _followButton;
        private readonly Border _card;

        /// <summary>A chest marker was clicked (its number), to select it in a list.</summary>
        public event Action<string>? ChestSelected;

        /// <summary>The position line changed (why there is no position, or empty).</summary>
        public event Action<string>? CompassTextChanged;

        public string CompassText { get; private set; } = string.Empty;

        public InteractiveMap() : this(false)
        {
        }

        /// <param name="minimap">
        /// Minimap: no bar and nothing to click or drag; it shows the map you are on, follows you and marks the ways out.
        /// </param>
        public InteractiveMap(bool minimap)
        {
            _minimap = minimap;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Background = MapBack;
            if (minimap) { IsHitTestVisible = false; _follow = true; }

            // ---- toolbar: maps of the zone on the left, layers and view buttons on the right
            _planBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _followButton = new ToggleButton { Content = "◎ " + MapFollow, ToolTip = MapFollowTip, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(4, 0, 0, 0) };
            _followButton.Click += (_, _) =>
            {
                _follow = _followButton.IsChecked == true;
                if (_follow) { ShowPlayerMap(); CenterOnPlayer(); }
            };
            var fit = new Button { Content = "⤢ " + MapFit, ToolTip = MapFitTip, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(4, 0, 0, 0) };
            fit.Click += (_, _) => { _userMoved = false; SetFollow(false); Fit(); };
            var zoomIn = new Button { Content = "+", Width = 24, Margin = new Thickness(4, 0, 0, 0) };
            zoomIn.Click += (_, _) => ZoomAt(new Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2), 1.4);
            var zoomOut = new Button { Content = "−", Width = 24, Margin = new Thickness(2, 0, 0, 0) };
            zoomOut.Click += (_, _) => ZoomAt(new Point(_viewport.ActualWidth / 2, _viewport.ActualHeight / 2), 1 / 1.4);

            var right = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            foreach (var c in new UIElement[] { _followButton, fit, zoomIn, zoomOut }) right.Children.Add(c);
            var bar = new DockPanel { Background = BarBack, LastChildFill = true };
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Add(right);
            bar.Children.Add(new ScrollViewer { Content = _planBar, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(4, 3, 4, 3) });
            if (!minimap) Children.Add(bar);

            // ---- the map
            _viewport = new Canvas { ClipToBounds = true, Background = MapBack, Cursor = minimap ? null : Cursors.SizeAll, Focusable = !minimap };
            _image = new Image { Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            _markerLayer = new Canvas();
            _compassLayer = new Canvas { IsHitTestVisible = false };
            _exitLayer = new Canvas { IsHitTestVisible = !minimap }; // on the big map: the name under the mouse
            _viewport.Children.Add(_image);
            _viewport.Children.Add(_exitLayer);
            _viewport.Children.Add(_markerLayer);
            _viewport.Children.Add(_compassLayer); // you, over everything
            _viewport.MouseLeftButtonDown += Viewport_MouseLeftButtonDown;
            _viewport.MouseMove += Viewport_MouseMove;
            _viewport.MouseLeftButtonUp += Viewport_MouseLeftButtonUp;
            _viewport.MouseWheel += (_, e) => { ZoomAt(e.GetPosition(_viewport), Math.Pow(1.2, e.Delta / 120.0)); e.Handled = true; };
            _viewport.SizeChanged += (_, _) => { if (_minimap) MinimapView(); else if (!_userMoved) Fit(); else Reposition(); };

            _card = new Border
            {
                Background = CardBack, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(8),
                MaxWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed, BorderBrush = Accent, BorderThickness = new Thickness(1),
            };
            foreach (var e in new UIElement[] { _viewport, _card }) { SetRow(e, minimap ? 0 : 1); SetRowSpan(e, minimap ? 2 : 1); Children.Add(e); }
        }

        // ================= data =================

        /// <summary>Shows the maps of a zone (reloads the pictures only when they change) and the state of its chests.</summary>
        public void SetZone(ZoneProgress? zone) => SetPage(zone, zone?.MapPage);

        internal void SetPage(ZoneProgress? zone, ZoneMapPage? page)
        {
            _zone = zone;
            var files = page?.MapFiles ?? new List<string>();
            var key = string.Join("|", files);
            if (key != _mapsKey)
            {
                _mapsKey = key;
                _maps.Clear();
                var images = MainWindow.LoadMapImages(files);
                for (int i = 0; i < images.Count; i++)
                {
                    var file = images[i].UriSource?.LocalPath;
                    var plan = page?.Plans.FirstOrDefault(p => string.Equals(p.File, file, StringComparison.OrdinalIgnoreCase));
                    string label = string.Format(CultureInfo.CurrentCulture, MapPlan, i + 1);
                    if (plan?.Chests.Count > 0)
                        label += plan.Chests.Count == 1 ? $" ({string.Format(CultureInfo.CurrentCulture, MapPlanChest, plan.Chests[0].Number)})" : $" ({plan.Chests[0].Number}–{plan.Chests[^1].Number})";
                    _maps.Add((images[i], plan, label));
                }
                _current = -1;
                _selected = null;
                _lastAutoLevel = null;
                ShowMap(_maps.Count > 0 ? 0 : -1);
                ShowPlayerMap();
            }
            else
            {
                BuildMarkers();
            }
            UpdateCompass();
        }

        public void SetPlayer(PlayerPosition? player)
        {
            _player = player;
            _playerLevel = player is { } p ? GamePlans.LevelOfPlace(p.LevelId) : null;
            // entering another map of the zone: show it (once, so you can still look at the others)
            if (_playerLevel != null && (_playerLevel != _lastAutoLevel || _minimap))
            {
                _lastAutoLevel = _playerLevel;
                ShowPlayerMap();
            }
            if (_minimap) MinimapView();
            else if (_follow) CenterOnPlayer();
            UpdateCompass();
        }

        /// <summary>Shows a chest of the list on the map and opens its card.</summary>
        public void FocusChest(string number)
        {
            int index = _maps.FindIndex(m => m.Plan?.Chests.Any(c => c.Number == number) == true);
            if (index < 0) return;
            if (index != _current) ShowMap(index);
            var marker = _markers.FirstOrDefault(m => !m.IsHidden && m.Point.Number == number);
            if (marker == null) return;
            SetFollow(false);
            double fitScale = FitScale();
            _scale = Math.Max(_scale, fitScale * 2);
            _ox = _viewport.ActualWidth / 2 - marker.Pixel.X * _scale;
            _oy = _viewport.ActualHeight / 2 - marker.Pixel.Y * _scale;
            _userMoved = true;
            Select(marker, notify: false);
        }

        private void ShowPlayerMap()
        {
            if (_playerLevel == null) return;
            int index = _maps.FindIndex(m => m.Plan?.Level == _playerLevel);
            if (index >= 0 && index != _current) ShowMap(index);
        }

        private void ShowMap(int index)
        {
            _current = index;
            _image.Source = index >= 0 ? _maps[index].Image : null;
            _planBar.Children.Clear();
            if (_maps.Count > 1)
            {
                for (int i = 0; i < _maps.Count; i++)
                {
                    int n = i;
                    bool here = _playerLevel != null && _maps[i].Plan?.Level == _playerLevel;
                    var button = new ToggleButton
                    {
                        Content = (here ? "📍 " : string.Empty) + _maps[i].Label, IsChecked = i == index,
                        Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 4, 0),
                    };
                    button.Click += (_, _) => { ShowMap(n); };
                    _planBar.Children.Add(button);
                }
            }
            _selected = null;
            _card.Visibility = Visibility.Collapsed;
            _userMoved = false;
            BuildMarkers();
            if (_minimap) MinimapView(); else Fit();
        }

        // ================= markers =================

        private void BuildMarkers()
        {
            _markers.Clear();
            _markerLayer.Children.Clear();
            var plan = _current >= 0 ? _maps[_current].Plan : null;
            BuildExits(plan);
            bool hasPlan = plan != null;
            _followButton.Visibility = hasPlan ? Visibility.Visible : Visibility.Collapsed;
            if (plan == null) { Reposition(); return; }

            var rows = _zone?.ChestRows ?? new List<ChestMapRow>();
            // everything is shown: save points, bosses, hidden items and chests (✔ = item already got)
            foreach (var s in plan.Saves)
                _markers.Add(new Marker { Point = s, Kind = MarkerKind.Save, Pixel = plan.ToPixel(s.X, s.Y) });
            foreach (var b in plan.Bosses)
                _markers.Add(new Marker { Point = b, Kind = MarkerKind.Boss, Pixel = plan.ToPixel(b.X, b.Y) });
            foreach (var h in plan.Hidden)
                _markers.Add(new Marker { Point = h, Kind = MarkerKind.Hidden, Pixel = plan.ToPixel(h.X, h.Y), Found = _zone?.IsTreasureTaken(h.Key) });
            foreach (var c in plan.Chests)
                _markers.Add(new Marker { Point = c, Row = rows.FirstOrDefault(r => r.Number == c.Number), Pixel = plan.ToPixel(c.X, c.Y) });

            foreach (var m in _markers)
            {
                m.Element = MakeMarker(m);
                _markerLayer.Children.Add(m.Element);
            }
            var selected = _markers.FirstOrDefault(m => m.Point.Key == _selected);
            if (selected != null) ShowCard(selected);
            else _card.Visibility = Visibility.Collapsed;
            Reposition();
        }

        private FrameworkElement MakeMarker(Marker m)
        {
            bool selected = m.Point.Key == _selected;
            bool done = m.IsDone;
            FrameworkElement element;
            if (m.Kind == MarkerKind.Save)
            {
                // a crystal, like the game's save points
                double s = selected ? 26 : 21;
                var grid = new Grid { Width = s * 0.75, Height = s };
                grid.Children.Add(new Polygon
                {
                    Points = new PointCollection { new(s * 0.375, 0), new(s * 0.75, s * 0.4), new(s * 0.375, s), new(0, s * 0.4) },
                    Fill = SaveFill, Stroke = selected ? Accent : Brushes.White, StrokeThickness = selected ? 2.5 : 1.5,
                });
                grid.Children.Add(new Polyline { Points = new PointCollection { new(0, s * 0.4), new(s * 0.375, s * 0.52), new(s * 0.75, s * 0.4) }, Stroke = Brushes.White, StrokeThickness = 1, Opacity = 0.8 });
                element = grid;
            }
            else if (m.Kind == MarkerKind.Boss)
            {
                double s = selected ? 32 : 27;
                var grid = new Grid { Width = s, Height = s };
                grid.Children.Add(new Ellipse { Fill = Frozen(0x55, 0, 0, 0), Margin = new Thickness(1.5, 2.5, -1.5, -2.5) });
                grid.Children.Add(new Ellipse { Fill = BossFill, Stroke = selected ? Accent : Frozen(0xFF, 0xD8, 0x70), StrokeThickness = selected ? 3 : 2 });
                grid.Children.Add(new TextBlock { Text = "☠", Foreground = Brushes.White, FontSize = s * 0.55, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, s * 0.06) });
                element = grid;
            }
            else if (m.IsHidden)
            {
                double s = selected ? 22 : 17;
                var diamond = new Polygon
                {
                    Points = new PointCollection { new(s / 2, 0), new(s, s / 2), new(s / 2, s), new(0, s / 2) },
                    Fill = done ? HiddenDone : HiddenFill, Stroke = selected ? Accent : Frozen(0x30, 0x24, 0x10),
                    StrokeThickness = selected ? 2.5 : 1.2, Width = s, Height = s,
                };
                var grid = new Grid { Width = s, Height = s };
                grid.Children.Add(diamond);
                if (done) grid.Children.Add(new TextBlock { Text = "✔", FontSize = s * 0.55, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                element = grid;
            }
            else
            {
                double s = selected ? 32 : 26;
                var grid = new Grid { Width = s, Height = s };
                grid.Children.Add(new Ellipse { Fill = Frozen(0x55, 0, 0, 0), Margin = new Thickness(1.5, 2.5, -1.5, -2.5) });
                grid.Children.Add(new Ellipse
                {
                    Fill = done ? DoneFill : m.IsLocked ? LockedFill : ChestFill,
                    Stroke = selected ? Accent : Brushes.White, StrokeThickness = selected ? 3 : 2,
                });
                grid.Children.Add(new TextBlock
                {
                    Text = done ? "✔" : m.Point.Number, Foreground = Brushes.White, FontWeight = FontWeights.Bold,
                    FontSize = m.Point.Number.Length > 2 ? s * 0.38 : s * 0.48, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                });
                if (done) grid.Opacity = 0.8;
                element = grid;
            }
            element.Cursor = Cursors.Hand;
            element.ToolTip = TipOf(m);
            element.MouseLeftButtonDown += (_, e) => { e.Handled = true; Select(m, notify: true); };
            return element;
        }

        // ================= ways out =================

        /// <summary>
        /// One icon per way out of the map, right where it is: the kind of place it leads to (a house: town; a tree:
        /// field; an arch: dungeon, cave). On the big map its name shows under the mouse.
        /// </summary>
        private void BuildExits(GamePlanInfo? plan)
        {
            _exitMarks.Clear();
            _exitLayer.Children.Clear();
            if (plan?.Exits == null) return;
            foreach (var e in plan.Exits)
            {
                char kind = e.Level.Length > 0 ? e.Level[0] : 'F';
                var (icon, color) = kind == 'T' ? (TownIcon, TownEdge) : kind == 'D' ? (DungeonIcon, DungeonEdge) : (FieldIcon, FieldEdge);
                const double s = 22;
                var badge = new Grid { Width = s, Height = s };
                badge.Children.Add(new Ellipse { Fill = Frozen(0x55, 0, 0, 0), Margin = new Thickness(1.5, 2.5, -1.5, -2.5) });
                badge.Children.Add(new Ellipse { Fill = ExitBack, Stroke = color, StrokeThickness = 2 });
                badge.Children.Add(new Path { Data = icon, Fill = color, Width = 12, Height = 12, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                if (!_minimap) badge.ToolTip = ExitName(e);
                _exitLayer.Children.Add(badge);
                _exitMarks.Add((plan.ToPixel(e.X, e.Y), badge));
            }
        }

        /// <summary>The name of the map a way out leads to, in the UI language (its number only within the same zone).</summary>
        private string ExitName(GamePlanExit e)
        {
            var places = Info.Instance().Places;
            var place = places.FirstOrDefault(p => e.PlaceId > 0 && p.Value == (uint)e.PlaceId)
                ?? GamePlans.PlacesOfLevel(e.Level).Select(id => places.FirstOrDefault(p => p.Value == (uint)id)).FirstOrDefault(p => p != null);
            if (place == null) return e.Level;
            var name = place.DisplayName;
            var stem = ZoneProgress.StripCircledNumbers(name);
            return _zone != null && string.Equals(stem, _zone.DisplayName, StringComparison.CurrentCultureIgnoreCase) ? name : stem;
        }

        /// <summary>The icons on their way out.</summary>
        private void PlaceExits()
        {
            foreach (var (pixel, element) in _exitMarks)
            {
                var s = ToScreen(pixel);
                Canvas.SetLeft(element, s.X - element.Width / 2);
                Canvas.SetTop(element, s.Y - element.Height / 2);
            }
        }

        private static string TitleOf(Marker m) => m.Kind switch
        {
            MarkerKind.Save => MapSavePoint,
            MarkerKind.Boss => MapBoss,
            MarkerKind.Hidden => MapHiddenItem,
            _ => string.Format(CultureInfo.CurrentCulture, MapChestNumber, m.Point.Number),
        };

        private static string ItemOf(Marker m)
        {
            if (m.Kind == MarkerKind.Save) return string.Empty;
            if (m.Kind == MarkerKind.Boss) return CompletionData.Tr(m.Point.Item);
            if (m.Row != null) return m.Row.Item;
            var (item, _) = ChestMapRow.Normalize(m.Point.Item);
            return CompletionData.Tr(item);
        }

        private static string StatusOf(Marker m) =>
            m.IsLandmark ? string.Empty
            : m.IsHidden ? (m.Found is { } found ? (found ? HiddenFound : HiddenNotFound) : string.Empty)
            : m.Row?.StatusText ?? string.Empty;

        private static string TipOf(Marker m)
        {
            var status = StatusOf(m);
            var item = ItemOf(m);
            return TitleOf(m) + (m.Kind == MarkerKind.Chest && m.IsLocked ? " · " + ChestLockedTherion : string.Empty)
                + (item.Length > 0 ? "\n" + item : string.Empty) + (status.Length > 0 ? "\n" + status : string.Empty);
        }

        private void Select(Marker m, bool notify)
        {
            _selected = m.Point.Key;
            BuildMarkers();
            if (notify && m.Kind == MarkerKind.Chest) ChestSelected?.Invoke(m.Point.Number);
        }

        private void ShowCard(Marker m)
        {
            var panel = new StackPanel();
            var head = new DockPanel();
            var close = new Button { Content = "✕", Padding = new Thickness(5, 0, 5, 0), Background = Brushes.Transparent, Foreground = Dim, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            close.Click += (_, _) => { _selected = null; BuildMarkers(); };
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            if (m.Kind == MarkerKind.Chest) title.Children.Add(new ChestIcon { IsLocked = m.IsLocked, Margin = new Thickness(0, 0, 6, 0) });
            title.Children.Add(new TextBlock { Text = TitleOf(m), Foreground = Ink, FontWeight = FontWeights.Bold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(title);
            panel.Children.Add(head);
            if (m.IsLandmark)
            {
                var name = ItemOf(m);
                if (name.Length > 0)
                {
                    panel.Children.Add(new TextBlock { Text = name, Foreground = Ink, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                    if (!string.Equals(name, m.Point.Item, StringComparison.OrdinalIgnoreCase))
                        panel.Children.Add(new TextBlock { Text = m.Point.Item, Foreground = Dim, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                }
                _card.Child = panel;
                _card.Visibility = Visibility.Visible;
                return;
            }
            if (m.IsLocked && !m.IsHidden)
                panel.Children.Add(new TextBlock { Text = "🔒 " + ChestLockedTherion, Foreground = Frozen(0xC0, 0x9A, 0xF0), Margin = new Thickness(0, 2, 0, 0) });
            var item = ItemOf(m);
            panel.Children.Add(new TextBlock { Text = item, Foreground = Ink, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            var status = StatusOf(m);
            if (status.Length > 0)
                panel.Children.Add(new TextBlock { Text = status, Foreground = m.IsDone ? Frozen(0x7C, 0xD3, 0x8A) : Frozen(0xF0, 0x9A, 0x8A), Margin = new Thickness(0, 4, 0, 0) });
            _card.Child = panel;
            _card.Visibility = Visibility.Visible;
        }

        // ================= view (pan / zoom) =================

        private double FitScale()
        {
            if (_current < 0 || _viewport.ActualWidth <= 0) return 1;
            var img = _maps[_current].Image;
            return Math.Min(_viewport.ActualWidth / img.PixelWidth, _viewport.ActualHeight / img.PixelHeight) * 0.96;
        }

        private void Fit()
        {
            if (_current < 0 || _viewport.ActualWidth <= 0) { Reposition(); return; }
            var img = _maps[_current].Image;
            _scale = FitScale();
            _ox = (_viewport.ActualWidth - img.PixelWidth * _scale) / 2;
            _oy = (_viewport.ActualHeight - img.PixelHeight * _scale) / 2;
            Reposition();
        }

        private void ZoomAt(Point at, double factor)
        {
            if (_current < 0) return;
            double fit = FitScale();
            double scale = Math.Clamp(_scale * factor, fit * 0.5, Math.Max(4, fit * 10));
            double px = (at.X - _ox) / _scale, py = (at.Y - _oy) / _scale;
            _scale = scale;
            _ox = at.X - px * scale;
            _oy = at.Y - py * scale;
            _userMoved = true;
            if (_follow) CenterOnPlayer(); else Reposition();
        }

        private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _viewport.Focus();
            if (e.ClickCount == 2) { ZoomAt(e.GetPosition(_viewport), 1.6); return; }
            _dragStart = e.GetPosition(_viewport);
            _dragOrigin = new Point(_ox, _oy);
            _dragged = false;
            _viewport.CaptureMouse();
        }

        private void Viewport_MouseMove(object sender, MouseEventArgs e)
        {
            if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(_viewport);
            if (!_dragged && (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y)) < 4) return;
            _dragged = true;
            _userMoved = true;
            SetFollow(false);
            _ox = _dragOrigin.X + p.X - start.X;
            _oy = _dragOrigin.Y + p.Y - start.Y;
            Reposition();
        }

        private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragStart == null) return;
            _dragStart = null;
            _viewport.ReleaseMouseCapture();
            if (!_dragged && _selected != null) { _selected = null; BuildMarkers(); } // click on the map: close the card
        }

        private void SetFollow(bool follow)
        {
            _follow = follow;
            _followButton.IsChecked = follow;
        }

        private void CenterOnPlayer()
        {
            var plan = _current >= 0 ? _maps[_current].Plan : null;
            if (_player is { } p && plan != null && plan.Level == _playerLevel)
            {
                if (!_userMoved) _scale = Math.Max(_scale, FitScale() * 2.5);
                var at = plan.ToPixel(p.X, p.Y);
                _ox = _viewport.ActualWidth / 2 - at.X * _scale;
                _oy = _viewport.ActualHeight / 2 - at.Y * _scale;
                _userMoved = true;
            }
            Reposition();
        }

        private Point ToScreen(Point pixel) => new(_ox + pixel.X * _scale, _oy + pixel.Y * _scale);

        private void Reposition()
        {
            if (_current >= 0)
            {
                var img = _maps[_current].Image;
                _image.Width = img.PixelWidth * _scale;
                _image.Height = img.PixelHeight * _scale;
                Canvas.SetLeft(_image, _ox);
                Canvas.SetTop(_image, _oy);
            }
            foreach (var m in _markers)
            {
                if (m.Element == null) continue;
                var s = ToScreen(m.Pixel);
                Canvas.SetLeft(m.Element, s.X - m.Element.Width / 2);
                Canvas.SetTop(m.Element, s.Y - m.Element.Height / 2);
            }
            PlaceExits();
            DrawCompass();
        }

        /// <summary>
        /// Minimap: the whole map you are on, fitted to the window (you move on it, the ways out are where they are);
        /// in <see cref="CloseUp"/>, the area around you, following you.
        /// </summary>
        private void MinimapView()
        {
            if (!_closeUp || !CloseUpOnPlayer()) Fit();
        }

        private bool _closeUp;

        /// <summary>Minimap: a close view that follows you instead of the whole map (when your position is known).</summary>
        public bool CloseUp
        {
            get => _closeUp;
            set
            {
                if (_closeUp == value) return;
                _closeUp = value;
                if (_minimap) MinimapView();
            }
        }

        /// <summary>World units shown across the short side of the minimap in the close view.</summary>
        private const double CloseUpSpan = 4500;

        private bool CloseUpOnPlayer()
        {
            var plan = _current >= 0 ? _maps[_current].Plan : null;
            double vw = _viewport.ActualWidth, vh = _viewport.ActualHeight;
            if (_player is not { } p || plan == null || plan.Level != _playerLevel || vw <= 0 || vh <= 0 || plan.Scale <= 0)
                return false;
            var img = _maps[_current].Image;
            double fit = FitScale();
            _scale = Math.Clamp(Math.Min(vw, vh) / (CloseUpSpan * plan.Scale), fit, fit * 8);
            var at = plan.ToPixel(p.X, p.Y);
            double w = img.PixelWidth * _scale, h = img.PixelHeight * _scale;
            // you in the middle, but no empty band past the edges of the map
            _ox = w > vw ? Math.Clamp(vw / 2 - at.X * _scale, vw - w, 0) : (vw - w) / 2;
            _oy = h > vh ? Math.Clamp(vh / 2 - at.Y * _scale, vh - h, 0) : (vh - h) / 2;
            Reposition();
            return true;
        }

        // ================= your position =================

        private void UpdateCompass()
        {
            bool anyPlan = _maps.Any(m => m.Plan != null);
            string text = anyPlan && _player == null ? GamePlanNoPosition : string.Empty;
            if (text != CompassText)
            {
                CompassText = text;
                CompassTextChanged?.Invoke(text);
            }
            // the "you are here" pin of the map buttons
            if (_maps.Count > 1)
                for (int i = 0; i < _planBar.Children.Count && i < _maps.Count; i++)
                    if (_planBar.Children[i] is ToggleButton b)
                        b.Content = (_playerLevel != null && _maps[i].Plan?.Level == _playerLevel ? "📍 " : string.Empty) + _maps[i].Label;
            DrawCompass();
        }

        private void DrawCompass()
        {
            _compassLayer.Children.Clear();
            var plan = _current >= 0 ? _maps[_current].Plan : null;
            if (plan == null) return;
            double w = _viewport.ActualWidth, h = _viewport.ActualHeight;
            if (_player is not { } p || plan.Level != _playerLevel) return;
            var at = ToScreen(plan.ToPixel(p.X, p.Y));
            // off screen: keep the dot at the edge
            at = new Point(Math.Clamp(at.X, 14, Math.Max(14, w - 14)), Math.Clamp(at.Y, 14, Math.Max(14, h - 14)));
            if (p.Yaw is float yaw)
            {
                double a = yaw * Math.PI / 180; // 0 = +X = up, 90 = +Y = right
                Point P(double angle, double r) => new(at.X + Math.Sin(angle) * r, at.Y - Math.Cos(angle) * r);
                _compassLayer.Children.Add(new Polygon { Points = new PointCollection { P(a, 24), P(a - 2.3, 10), P(a + 2.3, 10) }, Fill = PlayerFill, Stroke = Brushes.White, StrokeThickness = 1.5 });
            }
            AddCircle(at, 10, PlayerFill, Brushes.White, 3);
        }

        private void AddCircle(Point c, double r, Brush? fill, Brush? stroke, double thickness)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = fill, Stroke = stroke, StrokeThickness = thickness };
            Canvas.SetLeft(e, c.X - r);
            Canvas.SetTop(e, c.Y - r);
            _compassLayer.Children.Add(e);
        }

        // ================= helpers =================

        private static double Sq(double v) => v * v;

        private static Brush Frozen(byte r, byte g, byte b) => Frozen(0xFF, r, g, b);

        private static Brush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}