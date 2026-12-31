using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// Compact always-on-top tracker (DataContext = ZoneProgress of the current zone). Shows the given
    /// sections stacked, or as tabs; the "one window per section" layout opens one of these per section.
    /// </summary>
    public partial class TrackerWindow : Window
    {
        private readonly bool _tabs;

        /// <summary>Raised by the âš™ button: the main window shows the compact mode settings.</summary>
        public event EventHandler? SettingsRequested;

        public string BoundsKey { get; }

        internal TrackerWindow(IReadOnlyList<TrackerSection> sections, bool tabs, string boundsKey)
        {
            InitializeComponent();
            _tabs = tabs;
            BoundsKey = boundsKey;
            TextBarTitle.Text = sections.Count == 1 && !tabs ? SectionTitle(sections[0]) : TrackerTitle;
            DataContextChanged += (_, _) =>
            {
                TextNoZone.Visibility = DataContext == null ? Visibility.Visible : Visibility.Collapsed;
                // the rows are rebuilt: select the same position again once they exist
                int selected = SelectedIndex();
                ClearSelection();
                if (selected >= 0)
                    Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => { var eyes = VisibleEyes(); if (eyes.Count > 0) Select(eyes[Math.Min(selected, eyes.Count - 1)]); });
                if (DataContext is ZoneProgress zone)
                {
                    // ðŸ”Ž = a zone picked in the main window, not the one the player is in
                    TextBarTitle.Text = (sections.Count == 1 && !tabs ? SectionTitle(sections[0]) + " Â· " : "") + (zone.IsCurrent ? "" : "ðŸ”Ž ") + zone.DisplayName;
                    TextBarTitle.ToolTip = zone.IsCurrent ? null : TrackerBrowsingTip;
                }
            };
            Build(sections);
        }

        internal static string SectionTitle(TrackerSection section) => section switch
        {
            TrackerSection.General => TrackerSecGeneral,
            TrackerSection.Missables => TrackerSecMissables,
            TrackerSection.Weak => TrackerSecWeak,
            TrackerSection.Items => TrackerSecItems,
            TrackerSection.Npcs => TrackerSecNpcs,
            TrackerSection.Quests => TrackerSecQuests,
            TrackerSection.Chests => TrackerSecChests,
            _ => section.ToString(),
        };

        /// <summary>The same content, for the preview of the HUD editor (without a window).</summary>
        internal static FrameworkElement Preview(IReadOnlyList<TrackerSection> sections, bool tabs, ZoneProgress? zone)
        {
            var window = new TrackerWindow(sections, tabs, string.Empty) { DataContext = zone };
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            window.Close(); // never shown, but it counts as an open window
            content.DataContext = zone;
            return content;
        }

        private readonly Dictionary<TrackerSection, FrameworkElement> _sectionElements = new();
        private readonly Dictionary<TrackerSection, TabItem> _sectionTabs = new();

        /// <summary>Raised for a key pressed while a tracker has the focus (the main window maps it to a section).</summary>
        public event EventHandler<KeyEventArgs>? ShortcutKey;

        private void Build(IReadOnlyList<TrackerSection> sections)
        {
            _order.AddRange(sections);
            if (_tabs)
            {
                var tabs = new TabControl { Style = (Style)FindResource("DarkTabs") };
                tabs.SelectionChanged += (_, e) => { if (e.Source == tabs) ClearSelection(); };
                _tabControl = tabs;
                foreach (var section in sections)
                {
                    var tab = new TabItem { Header = SectionTitle(section), Content = Scroll(Section(section)) };
                    _sectionTabs[section] = tab;
                    tabs.Items.Add(tab);
                }
                Body.Content = tabs;
            }
            else
            {
                var panel = new StackPanel();
                foreach (var section in sections)
                    panel.Children.Add(Section(section));
                Body.Content = Scroll(panel);
            }
        }

        /// <summary>Shows a section (shortcut): selects its tab or scrolls to it, without taking the focus from the game.</summary>
        internal bool ShowSection(TrackerSection section)
        {
            if (_sectionTabs.TryGetValue(section, out var tab))
                tab.IsSelected = true;
            else if (_sectionElements.TryGetValue(section, out var element))
                element.BringIntoView(new Rect(0, 0, 1, Math.Max(1, element.ActualHeight)));
            else
                return false;
            _current = _order.IndexOf(section);
            RaiseWithoutFocus();
            return true;
        }

        /// <summary>Brings the window over the others without activating it (the game keeps the focus).</summary>
        internal void RaiseWithoutFocus()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            // back on top of the other windows without activating it
            Topmost = false;
            Topmost = TogglePin.IsChecked == true;
            if (!Topmost) { Topmost = true; Topmost = false; }
        }

        private readonly List<TrackerSection> _order = new();
        private TabControl? _tabControl;
        private int _current;

        /// <summary>Next / previous tab (or section when stacked); false if there is only one.</summary>
        internal bool StepSection(int delta)
        {
            if (_order.Count < 2) return false;
            int current = _tabControl != null ? Math.Max(0, _tabControl.SelectedIndex) : _current;
            ShowSection(_order[((current + delta) % _order.Count + _order.Count) % _order.Count]);
            return true;
        }

        /// <summary>Marks the window that the gamepad acts on (one window per section layout).</summary>
        internal bool IsPadTarget
        {
            set => BorderBrush = value ? (Brush)FindResource("TrackerAccent") : new SolidColorBrush(Color.FromRgb(0x34, 0x34, 0x3F));
        }

        // Gamepad cursor over the ðŸ‘ of the visible section(s) and the ðŸ—º of the chest section
        private FrameworkElement? _selectedEye;
        private Panel? _selectedRow;
        private FrameworkElement? _lastOwnEye;
        private Brush? _selectedRowBackground;

        private List<FrameworkElement> VisibleEyes()
        {
            var eyeStyle = (Style)FindResource("Eye");
            var root = (_tabControl?.SelectedContent ?? Body.Content) as DependencyObject;
            var eyes = new List<FrameworkElement>();
            void Walk(DependencyObject node)
            {
                if (node is TextBlock text && text.Style == eyeStyle && text.IsVisible && text.DataContext is IHasDetail { HasDetail: true })
                    eyes.Add(text);
                else if (node is Button { Tag: "Map" } map && map.IsVisible)
                    eyes.Add(map);
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    Walk(VisualTreeHelper.GetChild(node, i));
            }
            if (root != null) Walk(root);
            // the 👁 of the NPCs of the open story go right after the one of the story
            int open = eyes.FindIndex(eye => eye.DataContext is IHasDetail detail && DetailWindow.IsHudOpenFor(detail));
            eyes.InsertRange(open < 0 ? eyes.Count : open + 1, DetailWindow.HudEyes);
            return eyes;
        }

        private int SelectedIndex() => _selectedEye == null ? -1 : VisibleEyes().IndexOf(_selectedEye);

        internal void MoveSelection(int delta)
        {
            var eyes = VisibleEyes();
            if (eyes.Count == 0)
            {
                ClearSelection();
                return;
            }
            int index = _selectedEye == null ? -1 : eyes.IndexOf(_selectedEye);
            // it was on an NPC of a story that was closed: go on from the story
            if (index < 0 && _selectedEye != null && _lastOwnEye != null && eyes.IndexOf(_lastOwnEye) is >= 0 and var own) index = own;
            index = index < 0 ? (delta > 0 ? 0 : eyes.Count - 1) : ((index + delta) % eyes.Count + eyes.Count) % eyes.Count;
            Select(eyes[index]);
            RaiseWithoutFocus();
        }

        private void Select(FrameworkElement eye)
        {
            ClearSelection();
            _selectedEye = eye;
            if (GetWindow(eye) == this) _lastOwnEye = eye;
            _selectedRow = eye.Parent as Panel;
            FrameworkElement shown = eye;
            if (_selectedRow != null)
            {
                _selectedRowBackground = _selectedRow.Background;
                _selectedRow.Background = new SolidColorBrush(Color.FromArgb(0x66, 0x3B, 0x82, 0xF6));
                shown = _selectedRow;
            }
            shown.BringIntoView();
        }

        private void ClearSelection()
        {
            if (_selectedRow != null) _selectedRow.Background = _selectedRowBackground;
            _selectedEye = null;
            _selectedRow = null;
        }

        /// <summary>Opens the ðŸ‘ under the gamepad cursor, without taking the focus from the game.</summary>
        internal bool OpenSelection()
        {
            if (_selectedEye is Button { Tag: "Map" })
            {
                ChestMapWindow.Toggle(DataContext as ZoneProgress, this);
                return true;
            }
            if (_selectedEye?.DataContext is not IHasDetail { HasDetail: true } detail) return false;
            if (detail is ZoneProgress zone)
                ChestMapWindow.Toggle(zone, this);
            else
                DetailWindow.ToggleHud(detail, activate: false);
            return true;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            ShortcutKey?.Invoke(this, e);
        }

        private FrameworkElement Section(TrackerSection section)
        {
            var content = new ContentControl
            {
                ContentTemplate = (DataTemplate)FindResource("Sec" + section),
                Focusable = false,
                Margin = new Thickness(0, 0, 4, 4),
            };
            content.SetBinding(ContentProperty, new Binding()); // the ZoneProgress
            _sectionElements[section] = content;
            return content;
        }

        private static ScrollViewer Scroll(UIElement content) => new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        private void Detail_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is IHasDetail detail && detail.HasDetail)
            {
                if (detail is ZoneProgress zone)
                    ChestMapWindow.Toggle(zone, this);
                else
                    DetailWindow.ToggleHud(detail);
                e.Handled = true;
            }
        }

        // ðŸ—º of the chest section: the zone's map in its own small window
        private void ShowMap_Click(object sender, RoutedEventArgs e)
        {
            ChestMapWindow.Toggle(DataContext as ZoneProgress, this);
        }

        private void TogglePin_Changed(object sender, RoutedEventArgs e)
        {
            Topmost = TogglePin.IsChecked == true;
        }

        private void ButtonSettings_Click(object sender, RoutedEventArgs e)
        {
            SettingsRequested?.Invoke(this, EventArgs.Empty);
        }

        private void ButtonClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
