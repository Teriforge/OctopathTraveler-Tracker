using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>Compact mode settings: layout and visible sections.</summary>
    class TrackerSettingsWindow : Window
    {
        private readonly TrackerSettings _settings;
        private readonly Dictionary<TrackerLayout, RadioButton> _layouts = new();
        private readonly Dictionary<TrackerSection, CheckBox> _sections = new();

        public TrackerSettingsWindow(TrackerSettings settings, GamepadReader pad)
        {
            _settings = settings;
            _pad = pad;
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OctopathTraveler-Tracker;component/TrackerTheme.xaml") });
            Title = TrackerSettingsTitle;
            Width = Math.Min(500, SystemParameters.WorkArea.Width);
            MinWidth = 380;
            MinHeight = 240;
            SizeToContent = SizeToContent.Height;
            MaxHeight = SystemParameters.WorkArea.Height; // on a small screen the options scroll
            Responsive.FreeSizeOnceShown(this);
            Topmost = true;
            ShowInTaskbar = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = (Brush)Resources["TrackerBackground"];
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            BorderThickness = new Thickness(1);
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(5), GlassFrameThickness = new Thickness(0) });

            var bar = new Grid { Height = 26, Background = (Brush)Resources["TrackerBar"] };
            bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            bar.Children.Add(new TextBlock { Text = "⚙ " + TrackerSettingsTitle, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold });

            var panel = new StackPanel { Margin = new Thickness(12, 8, 12, 12) };
            panel.Children.Add(Header(TrackerLayoutHeader));
            AddLayout(panel, TrackerLayout.Single, TrackerLayoutSingle);
            AddLayout(panel, TrackerLayout.Separate, TrackerLayoutSeparate);
            AddLayout(panel, TrackerLayout.Tabs, TrackerLayoutTabs);

            panel.Children.Add(Header(TrackerSectionsHeader));
            panel.Children.Add(new TextBlock { Text = TrackerOrderTip, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
            _order = settings.OrderedSections;
            foreach (var section in _order)
            {
                _sections[section] = new CheckBox { Content = TrackerWindow.SectionTitle(section), IsChecked = settings.IsVisible(section), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0) };
                _shortcuts[section] = KeyBox(settings.ShortcutOf(section));
                _padBoxes[section] = PadBoxFor(section.ToString());
            }
            var columns = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            columns.Children.Add(Column("", 50, Dock.Right));
            columns.Children.Add(Column(TrackerColPad, 106, Dock.Right));
            columns.Children.Add(Column(TrackerColKeyboard, 96, Dock.Right));
            columns.Children.Add(new TextBlock());
            panel.Children.Add(columns);
            panel.Children.Add(_rows);
            BuildRows();

            _showDone = new CheckBox { Content = TrackerShowDone, IsChecked = settings.ShowDone, Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(_showDone);
            panel.Children.Add(new TextBlock { Text = TrackerShowDoneTip, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 0, 0, 0) });

            _global = new CheckBox { Content = TrackerShortcutsGlobal, IsChecked = settings.GlobalShortcuts, Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(_global);
            panel.Children.Add(new TextBlock { Text = TrackerShortcutsGlobalTip, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 0, 0, 0) });

            panel.Children.Add(Header(TrackerPadHeader));
            _padUse = new CheckBox { Content = TrackerPadUse, IsChecked = settings.PadEnabled };
            panel.Children.Add(_padUse);
            var status = new TextBlock { Foreground = (Brush)Resources["TrackerGold"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 0, 0, 2) };
            void UpdateStatus() => status.Text = _pad.IsConnected ? string.Format(TrackerPadFound, _pad.DeviceName) : TrackerPadNone;
            UpdateStatus();
            var statusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            statusTimer.Tick += (_, _) => UpdateStatus();
            statusTimer.Start();
            Closed += (_, _) => statusTimer.Stop();
            panel.Children.Add(status);
            panel.Children.Add(new TextBlock { Text = TrackerPadTip, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 0, 0, 4) });
            foreach (var action in Enum.GetValues<TrackerPadAction>())
            {
                var box = PadBoxFor(action.ToString());
                var row = new DockPanel { Margin = new Thickness(20, 1, 56, 1) };
                DockPanel.SetDock(box, Dock.Right);
                row.Children.Add(box);
                if (TrackerSettings.KeyActions.Contains(action))
                {
                    // the map ones also take a key, in the keyboard column
                    var key = KeyBox(settings.ActionShortcutOf(action));
                    _actionKeys[action] = key;
                    DockPanel.SetDock(key, Dock.Right);
                    row.Children.Add(key);
                }
                row.Children.Add(new TextBlock { Text = PadActionTitle(action), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Resources["TrackerText"] });
                panel.Children.Add(row);
            }

            // where every window of the compact mode goes, all at once
            panel.Children.Add(Header(HudHeader));
            var adjust = new Button { Content = HudAdjust, Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
            adjust.Click += (_, _) =>
            {
                var layout = _layouts.First(l => l.Value.IsChecked == true).Key;
                var sections = _order.Where(s => _sections[s].IsChecked == true).ToList();
                if (sections.Count == 0) sections.Add(TrackerSection.General);
                AdjustHud?.Invoke(layout, sections, this);
            };
            panel.Children.Add(adjust);
            panel.Children.Add(new TextBlock { Text = HudTip, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 8, 12, 10) };
            var ok = new Button { Content = TrackerApply, Padding = new Thickness(12, 3, 12, 3), IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
            ok.Click += (_, _) => Apply();
            var cancel = new Button { Content = ItemChoiceCancel, Padding = new Thickness(12, 3, 12, 3), IsCancel = true };
            cancel.Click += (_, _) => { DialogResult = false; };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            DockPanel.SetDock(buttons, Dock.Bottom); // always in sight
            root.Children.Add(buttons);
            root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            Content = root;
        }

        private List<TrackerSection> _order = new();
        private readonly StackPanel _rows = new();
        private readonly Dictionary<TrackerSection, ShortcutBox> _shortcuts = new();
        private CheckBox _showDone = new();
        private CheckBox _global = new();
        private CheckBox _padUse = new();
        private readonly GamepadReader _pad;
        private readonly Dictionary<TrackerSection, PadBox> _padBoxes = new();
        private readonly Dictionary<string, PadBox> _allPadBoxes = new();

        /// <summary>Opens the HUD editor for the chosen layout and sections (the main window does it).</summary>
        public Action<TrackerLayout, List<TrackerSection>, Window>? AdjustHud { get; set; }

        internal static string PadActionTitle(TrackerPadAction action) => action switch
        {
            TrackerPadAction.NextTab => TrackerPadNextTab,
            TrackerPadAction.PrevTab => TrackerPadPrevTab,
            TrackerPadAction.SelectNext => TrackerPadSelectNext,
            TrackerPadAction.SelectPrev => TrackerPadSelectPrev,
            TrackerPadAction.Open => TrackerPadOpen,
            TrackerPadAction.ShowMap => TrackerPadShowMap,
            TrackerPadAction.MapZoom => TrackerPadMapZoom,
            _ => TrackerPadCloseDetails,
        };

        private ShortcutBox KeyBox(Shortcut shortcut) => new()
        {
            Shortcut = shortcut,
            Width = 86,
            Margin = new Thickness(6, 0, 4, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2E)),
            Foreground = (Brush)Resources["TrackerGold"],
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x46)),
            ToolTip = TrackerShortcutTip,
        };

        private readonly Dictionary<TrackerPadAction, ShortcutBox> _actionKeys = new();

        private PadBox PadBoxFor(string name)
        {
            var box = new PadBox(_pad)
            {
                Combo = _settings.PadOf(name),
                Width = 100,
                Margin = new Thickness(2, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x2E)),
                Foreground = (Brush)Resources["TrackerGold"],
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x46)),
                ToolTip = TrackerPadTip,
            };
            _allPadBoxes[name] = box;
            return box;
        }

        private TextBlock Column(string text, double width, Dock dock)
        {
            var column = new TextBlock { Text = text, Width = width, Foreground = (Brush)Resources["TrackerDim"], FontSize = 11, TextAlignment = TextAlignment.Center };
            DockPanel.SetDock(column, dock);
            return column;
        }

        /// <summary>One row per section: position number, visible checkbox, move up / down.</summary>
        private void BuildRows()
        {
            foreach (var check in _sections.Values)
                (check.Parent as Panel)?.Children.Remove(check);
            foreach (var box in _shortcuts.Values)
                (box.Parent as Panel)?.Children.Remove(box);
            foreach (var box in _padBoxes.Values)
                (box.Parent as Panel)?.Children.Remove(box);
            _rows.Children.Clear();
            for (int i = 0; i < _order.Count; i++)
            {
                var section = _order[i];
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var up = new Button { Content = "▲", Style = (Style)Resources["BarButton"], Height = 22, IsEnabled = i > 0 };
                var down = new Button { Content = "▼", Style = (Style)Resources["BarButton"], Height = 22, IsEnabled = i < _order.Count - 1 };
                int index = i;
                up.Click += (_, _) => Move(index, -1);
                down.Click += (_, _) => Move(index, +1);
                DockPanel.SetDock(down, Dock.Right);
                DockPanel.SetDock(up, Dock.Right);
                row.Children.Add(down);
                row.Children.Add(up);
                DockPanel.SetDock(_padBoxes[section], Dock.Right);
                row.Children.Add(_padBoxes[section]);
                DockPanel.SetDock(_shortcuts[section], Dock.Right);
                row.Children.Add(_shortcuts[section]);
                var number = new TextBlock { Text = $"{i + 1}.", Width = 22, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Resources["TrackerAccent"], FontWeight = FontWeights.Bold };
                DockPanel.SetDock(number, Dock.Left);
                row.Children.Add(number);
                row.Children.Add(_sections[section]);
                _rows.Children.Add(row);
            }
        }

        private void Move(int index, int delta)
        {
            int target = index + delta;
            if (target < 0 || target >= _order.Count) return;
            (_order[index], _order[target]) = (_order[target], _order[index]);
            BuildRows();
        }

        private TextBlock Header(string text) => new()
        {
            Text = text,
            Style = (Style)Resources["SectionTitle"],
        };

        private void AddLayout(Panel panel, TrackerLayout layout, string text)
        {
            var radio = new RadioButton { Content = text, GroupName = "layout", IsChecked = _settings.Layout == layout };
            _layouts[layout] = radio;
            panel.Children.Add(radio);
        }

        private void Apply()
        {
            foreach (var (layout, radio) in _layouts)
                if (radio.IsChecked == true) _settings.Layout = layout;
            foreach (var (section, check) in _sections)
                _settings.SetVisible(section, check.IsChecked == true);
            _settings.Order = _order.ToList();
            foreach (var (section, box) in _shortcuts)
                _settings.Shortcuts[section] = box.Text;
            foreach (var (action, box) in _actionKeys)
                _settings.ActionShortcuts[action.ToString()] = box.Text;
            _settings.ShowDone = _showDone.IsChecked == true;
            _settings.GlobalShortcuts = _global.IsChecked == true;
            foreach (var (name, box) in _allPadBoxes)
                _settings.PadShortcuts[name] = box.Combo.ToString();
            _settings.PadEnabled = _padUse.IsChecked == true;
            if (!_settings.Hidden.Count.Equals(Enum.GetValues<TrackerSection>().Length))
            {
                _settings.Save();
                DialogResult = true;
            }
        }
    }
}
