using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// Minimap: a small always-on-top window with the plan of the compact mode's zone (the 🗺 of the chest section and the
    /// 👁 of the zone open and close it). It follows the zone and your position, marks the ways out to the next places and
    /// takes no clicks (they go to the game). It goes in its place of the HUD (see HudLayout).
    /// </summary>
    class ChestMapWindow : Window
    {
        public const double MinimumWidth = 240, MinimumHeight = 200;

        private static ChestMapWindow? _open;

        private ZoneProgress? _zone;
        private readonly InteractiveMap _map = new(minimap: true);
        private readonly TextBlock _title;
        private readonly TextBlock _status;
        private string _baseStatus = string.Empty;

        public static void ShowFor(ZoneProgress? zone, Window? owner, bool activate = true)
        {
            if (_open == null)
            {
                _open = new ChestMapWindow { ShowActivated = activate };
                _open._map.CloseUp = TrackerSettings.Current.MapCloseUp;
                _open.PlaceInHud();
                _open.Show();
            }
            _open.SetZone(zone);
            _open.Topmost = false; _open.Topmost = true; // over the others, the game keeps the focus
        }

        /// <summary>Opens the minimap, or closes it when it is open (it has no button of its own).</summary>
        public static void Toggle(ZoneProgress? zone, Window? owner)
        {
            if (_open != null) _open.Close();
            else ShowFor(zone, owner, activate: false);
        }

        /// <summary>
        /// Switches the minimap between the whole map and the close view that follows you (kept for the next time);
        /// when it is closed, opens it in the new view.
        /// </summary>
        public static void ToggleCloseUp(ZoneProgress? zone, Window? owner)
        {
            var settings = TrackerSettings.Current;
            settings.MapCloseUp = !settings.MapCloseUp;
            settings.Save();
            if (_open == null) ShowFor(zone, owner, activate: false);
            else _open._map.CloseUp = settings.MapCloseUp;
        }

        private void PlaceInHud()
        {
            var place = HudLayout.Place(TrackerSettings.Current, HudLayout.Map, Array.Empty<string>());
            (Left, Top, Width, Height) = (place.Left, place.Top, place.Width, place.Height);
        }

        public static void UpdateIfOpen(ZoneProgress? zone) => _open?.SetZone(zone);

        public static void CloseIfOpen() => _open?.Close();

        /// <summary>Zone shown by the open window, if any.</summary>
        public static ZoneProgress? OpenZone => _open?._zone;

        public static void UpdateCompassIfOpen() => _open?._map.SetPlayer(MainWindow.CurrentPlayer);

        private void ShowStatus()
        {
            var compass = _map.CompassText;
            _status.Text = _baseStatus + (compass.Length > 0 ? (_baseStatus.Length > 0 ? "\n" : string.Empty) + compass : string.Empty);
        }

        private ChestMapWindow()
        {
            Title = TabItemChestMap;
            MinWidth = MinimumWidth;
            MinHeight = MinimumHeight;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x24));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xEF, 0xEF));

            _title = new TextBlock { FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(8, 4, 8, 0), Foreground = Foreground, TextWrapping = TextWrapping.Wrap };
            _status = new TextBlock { Margin = new Thickness(8, 0, 8, 4), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA5, 0xB1)) };
            _map.CompassTextChanged += _ => ShowStatus();

            // a minimap: no frame and no buttons, the mouse goes through it to the game. It opens and closes from the
            // tracker (🗺, the zone's 👁, the gamepad); its place and size are set in the settings.
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true; // a layered window, so the clicks can go through
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x34, 0x3F));
            BorderThickness = new Thickness(1);
            var top = new StackPanel();
            var dock = new DockPanel();
            var bar = new Border { Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x34)), Child = _title };
            _title.Margin = new Thickness(6, 2, 6, 2);
            _title.FontSize = 13;
            _title.TextWrapping = TextWrapping.NoWrap;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _title.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(bar);
            _status.Margin = new Thickness(8, 2, 8, 4);
            top.Children.Add(_status);
            // only the map: no bar with the zone's name and no status lines above it
            dock.Children.Add(_map);
            Content = dock;

            Closed += (_, _) =>
            {
                if (_zone != null) _zone.PropertyChanged -= Zone_PropertyChanged;
                if (ReferenceEquals(_open, this)) _open = null;
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            // clicks go through to the window below (the game); never takes the focus; not in Alt+Tab
            const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private void SetZone(ZoneProgress? zone)
        {
            if (!ReferenceEquals(zone, _zone))
            {
                if (_zone != null) _zone.PropertyChanged -= Zone_PropertyChanged;
                _zone = zone;
                if (zone != null) zone.PropertyChanged += Zone_PropertyChanged;
            }
            Refresh();
        }

        private void Zone_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ZoneProgress.ChestRows)) Refresh();
        }

        private void Refresh()
        {
            var zone = _zone;
            _title.Text = "🗺 " + (zone?.DisplayName ?? ZoneUnknown);
            if (zone != null) _ = zone.ChestRows; // starts the download the first time
            _baseStatus = zone == null ? string.Empty : zone.ChestSummaryText + (zone.ChestListStatus.Length > 0 ? "\n" + zone.ChestListStatus : string.Empty);
            _status.Visibility = _baseStatus.Length > 0 || _map.CompassText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _map.SetZone(zone);
            _map.SetPlayer(MainWindow.CurrentPlayer);
            ShowStatus();
        }
    }
}
