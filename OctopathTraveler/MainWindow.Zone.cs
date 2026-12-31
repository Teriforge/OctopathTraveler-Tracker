using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// "Current zone" tab: shows what is left in the zone the player is in, and reloads the
    /// save every time the game autosaves (the game writes the save when changing maps).
    /// </summary>
    public partial class MainWindow
    {
        private FileSystemWatcher? _saveWatcher;
        private readonly DispatcherTimer _reloadTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
        private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromSeconds(3) };
        private string? _pendingReloadFile;
        private int _reloadRetries;

        // Live reading of the running game's memory (preferred over the autosave file).
        private readonly GameMemory _gameMemory = new();
        private readonly DispatcherTimer _memoryTimer = new() { Interval = TimeSpan.FromSeconds(2) };
        private bool _memoryBusy;
        private bool _usingMemory;
        private int _lastMemoryHash;
        private readonly List<TrackerWindow> _trackerWindows = new();
        private readonly TrackerSettings _trackerSettings = TrackerSettings.Load();

        private void InitZoneTab()
        {
            _reloadTimer.Tick += ReloadTimer_Tick;
            _memoryTimer.Tick += MemoryTimer_Tick;
            _compassTimer.Tick += CompassTimer_Tick;
            _compassTimer.Start();
            _gameTimer.Tick += (_, _) => UpdateGameStatus();
            _gameTimer.Start();
            UpdateGameStatus();
            RefreshZoneTab(true);
            DataContextChanged += (_, _) => UpdateTrackerWindow();
            Closed += (_, _) =>
            {
                _gameTimer.Stop();
                _reloadTimer.Stop();
                _memoryTimer.Stop();
                _compassTimer.Stop();
                _saveWatcher?.Dispose();
                _gameMemory.Dispose();
                foreach (var window in _trackerWindows.ToList()) window.Close();
                _globalHotkeys?.Dispose();
                _pad.Dispose();
                _padRepeat.Stop();
            };
            _pad.Changed += Pad_Changed;
            _padRepeat.Tick += PadRepeat_Tick;
        }

        // The chest map compass follows the party more often than the save data is polled.
        private readonly DispatcherTimer _compassTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

        private void CompassTimer_Tick(object? sender, EventArgs e)
        {
            bool shown = TabItemChestMap.IsSelected || ChestMapWindow.OpenZone != null;
            if (!shown || !_usingMemory || CheckLiveTracking.IsChecked != true)
            {
                if (CurrentPlayer != null) SetPlayerPosition(null);
                return;
            }
            PlayerPosition? position;
            try
            {
                position = _gameMemory.ReadPlayer();
            }
            catch (Exception)
            {
                position = null;
            }
            SetPlayerPosition(position);
        }

        private async void MemoryTimer_Tick(object? sender, EventArgs e)
        {
            if (_memoryBusy) return;
            _memoryBusy = true;
            GameSnapshot? snapshot;
            try
            {
                // Locating the data object scans the game's heap (~1 s), keep it off the UI thread.
                snapshot = await System.Threading.Tasks.Task.Run(() => _gameMemory.Read());
            }
            catch (Exception)
            {
                snapshot = null;
            }
            finally
            {
                _memoryBusy = false;
            }

            if (CheckLiveTracking.IsChecked != true)
                return;

            if (snapshot == null)
            {
                if (_usingMemory)
                {
                    _usingMemory = false;
                    TextLiveStatus.Text = ZoneMemoryNotFound;
                    UpdateLiveWatcher();
                }
                UpdateGameStatus();
                return;
            }

            bool firstRead = !_usingMemory;
            _usingMemory = true;
            var save = SaveData.Instance();
            if (string.IsNullOrEmpty(save.FileName))
            {
                // The memory values are copied over a save of the same game, as a template.
                var latest = FindLatestSteamSave();
                if (latest == null)
                {
                    TextLiveStatus.Text = ZoneLiveNoSave;
                    return;
                }
                save.Open(latest, backup: false);
            }

            if (!firstRead && save.IsFromGameMemory && snapshot.Hash == _lastMemoryHash)
                return;

            snapshot.ApplyTo(save);
            _lastMemoryHash = snapshot.Hash;
            Init();
            TextLiveStatus.Text = string.Format(ZoneMemoryUpdated, DateTime.Now);
            UpdateGameStatus();
        }

        private void ButtonCompactMode_Click(object sender, RoutedEventArgs e)
        {
            if (_trackerWindows.Count > 0)
            {
                foreach (var window in _trackerWindows) window.Activate();
                return;
            }
            OpenTrackerWindows();
        }

        /// <summary>The compact mode settings (the compact windows have no ⚙ of their own).</summary>
        private void ButtonCompactSettings_Click(object sender, RoutedEventArgs e) => ShowTrackerSettings(this);

        private void OpenTrackerWindows()
        {
            var sections = _trackerSettings.VisibleSections.ToList();
            if (sections.Count == 0) sections.Add(TrackerSection.General);
            var keys = HudLayout.TrackerKeys(_trackerSettings.Layout, sections);
            void Add(TrackerWindow window)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                PlaceInHud(window, keys);
                window.SettingsRequested += (_, _) => ShowTrackerSettings(window);
                window.ShortcutKey += (_, e) =>
                {
                    var key = Shortcut.RealKey(e);
                    var section = _trackerSettings.VisibleSections.FirstOrDefault(s => _trackerSettings.ShortcutOf(s).Matches(Keyboard.Modifiers, key));
                    if (_trackerSettings.ShortcutOf(section).Matches(Keyboard.Modifiers, key))
                    {
                        ShowTrackerSection(section);
                        e.Handled = true;
                    }
                    else if (TrackerSettings.KeyActions.Where(a => _trackerSettings.ActionShortcutOf(a).Matches(Keyboard.Modifiers, key))
                             .Select(a => (TrackerPadAction?)a).FirstOrDefault() is { } action)
                    {
                        RunPadAction(action.ToString());
                        e.Handled = true;
                    }
                };
                window.Closed += (_, _) =>
                {
                    _trackerWindows.Remove(window);
                    if (_trackerWindows.Count == 0)
                    {
                        _globalHotkeys?.Clear(); // compact mode closed: free the keys
                        _pad.Enabled = false;
                        if (!_rebuildingTrackers)
                        {
                            // the pop-ups and the map are parts of the same interface
                            DetailWindow.CloseAll(free: false);
                            ChestMapWindow.CloseIfOpen();
                        }
                    }
                };
                _trackerWindows.Add(window);
                window.Show();
            }

            switch (_trackerSettings.Layout)
            {
                case TrackerLayout.Separate:
                    foreach (var section in sections)
                        Add(new TrackerWindow(new[] { section }, false, HudLayout.SectionKey(section)));
                    break;
                case TrackerLayout.Tabs:
                    Add(new TrackerWindow(sections, true, "Tabs"));
                    break;
                default:
                    Add(new TrackerWindow(sections, false, "Single"));
                    break;
            }
            UpdateTrackerWindow();
            RegisterTrackerHotkeys();
            _padTarget = 0;
            MarkPadTarget();
            _pad.Enabled = _trackerSettings.PadEnabled;
        }

        // Gamepad: section combos and the PadAction combos of the settings, read while compact mode is open.
        private readonly GamepadReader _pad = new();
        private readonly DispatcherTimer _padRepeat = new();
        private PadCombo _padRepeatCombo;
        private string? _padRepeatAction;
        private int _padTarget;
        private bool _trackerSettingsOpen;

        private TrackerWindow? PadTarget => _trackerWindows.Count == 0 ? null : _trackerWindows[Math.Clamp(_padTarget, 0, _trackerWindows.Count - 1)];

        private void MarkPadTarget()
        {
            // only worth showing when there are several windows to choose from
            for (int i = 0; i < _trackerWindows.Count; i++)
                _trackerWindows[i].IsPadTarget = _trackerWindows.Count > 1 && i == _padTarget;
        }

        private void Pad_Changed(PadButtons now, PadButtons previous)
        {
            if (_padRepeatAction != null && (now & _padRepeatCombo.Buttons) != _padRepeatCombo.Buttons)
            {
                _padRepeat.Stop();
                _padRepeatAction = null;
            }
            var pressed = now & ~previous;
            if (pressed == PadButtons.None || _trackerWindows.Count == 0 || _trackerSettingsOpen)
                return;
            // the longest combination that is complete now and was just completed (LS+A wins over A)
            string? best = null;
            PadCombo bestCombo = default;
            foreach (var (name, text) in _trackerSettings.PadShortcuts)
            {
                var combo = PadCombo.Parse(text);
                if (combo.IsEmpty || (now & combo.Buttons) != combo.Buttons || (pressed & combo.Buttons) == 0) continue;
                if (best == null || combo.Count > bestCombo.Count)
                    (best, bestCombo) = (name, combo);
            }
            if (best == null) return;
            RunPadAction(best);
            if (best is nameof(TrackerPadAction.SelectNext) or nameof(TrackerPadAction.SelectPrev))
            {
                // held: keep moving
                _padRepeatAction = best;
                _padRepeatCombo = bestCombo;
                _padRepeat.Interval = TimeSpan.FromMilliseconds(400);
                _padRepeat.Start();
            }
        }

        private void PadRepeat_Tick(object? sender, EventArgs e)
        {
            if (_padRepeatAction == null || (_pad.Current & _padRepeatCombo.Buttons) != _padRepeatCombo.Buttons)
            {
                _padRepeat.Stop();
                return;
            }
            _padRepeat.Interval = TimeSpan.FromMilliseconds(120);
            RunPadAction(_padRepeatAction);
        }

        private void RunPadAction(string name)
        {
            if (Enum.TryParse<TrackerSection>(name, out var section))
            {
                for (int i = 0; i < _trackerWindows.Count; i++)
                    if (_trackerWindows[i].ShowSection(section))
                        _padTarget = i;
                MarkPadTarget();
                return;
            }
            if (!Enum.TryParse<TrackerPadAction>(name, out var action) || PadTarget is not { } target)
                return;
            switch (action)
            {
                case TrackerPadAction.NextTab:
                case TrackerPadAction.PrevTab:
                    int delta = action == TrackerPadAction.NextTab ? 1 : -1;
                    if (_trackerWindows.Count > 1)
                    {
                        // one window per section: move between the windows
                        _padTarget = ((_padTarget + delta) % _trackerWindows.Count + _trackerWindows.Count) % _trackerWindows.Count;
                        MarkPadTarget();
                        PadTarget!.RaiseWithoutFocus();
                    }
                    else
                        target.StepSection(delta);
                    break;
                case TrackerPadAction.SelectNext:
                    target.MoveSelection(1);
                    break;
                case TrackerPadAction.SelectPrev:
                    target.MoveSelection(-1);
                    break;
                case TrackerPadAction.Open:
                    target.OpenSelection();
                    break;
                case TrackerPadAction.CloseDetails:
                    DetailWindow.CloseAll(free: false);
                    ChestMapWindow.CloseIfOpen();
                    break;
                case TrackerPadAction.ShowMap:
                    // the zone's map, like the 👁 of the zone; again closes it. The game keeps the focus.
                    ChestMapWindow.Toggle(target.DataContext as ZoneProgress, target);
                    break;
                case TrackerPadAction.MapZoom:
                    // whole map ⇄ close view following you
                    ChestMapWindow.ToggleCloseUp(target.DataContext as ZoneProgress, target);
                    break;
            }
        }

        private GlobalHotkeys? _globalHotkeys;

        /// <summary>System-wide section shortcuts, so they work while playing (the game keeps the focus).</summary>
        private void RegisterTrackerHotkeys()
        {
            _globalHotkeys ??= new GlobalHotkeys(this);
            _globalHotkeys.Clear();
            if (!_trackerSettings.GlobalShortcuts) return;
            var refused = new List<string>();
            foreach (var section in _trackerSettings.VisibleSections)
            {
                var shortcut = _trackerSettings.ShortcutOf(section);
                if (!shortcut.IsEmpty && !_globalHotkeys.Register(shortcut, () => ShowTrackerSection(section)))
                    refused.Add(shortcut.ToString());
            }
            foreach (var action in TrackerSettings.KeyActions)
            {
                var shortcut = _trackerSettings.ActionShortcutOf(action);
                if (!shortcut.IsEmpty && !_globalHotkeys.Register(shortcut, () => RunPadAction(action.ToString())))
                    refused.Add(shortcut.ToString());
            }
            if (refused.Count > 0)
                TextLiveStatus.Text = string.Format(TrackerShortcutsRefused, string.Join(", ", refused));
        }

        private void ShowTrackerSection(TrackerSection section)
        {
            foreach (var window in _trackerWindows.ToList())
                window.ShowSection(section);
        }

        private void ShowTrackerSettings(Window owner)
        {
            var dialog = new TrackerSettingsWindow(_trackerSettings, _pad) { Owner = owner, AdjustHud = AdjustHud };
            // the pad keeps being read for the recording boxes, without running the actions
            bool padWasOn = _pad.Enabled;
            _pad.Enabled = true;
            _trackerSettingsOpen = true;
            bool applied;
            try
            {
                applied = dialog.ShowDialog() == true;
            }
            finally
            {
                _trackerSettingsOpen = false;
                _pad.Enabled = padWasOn;
            }
            if (!applied || _trackerWindows.Count == 0)
                return;
            // rebuild the open compact windows with the new layout / sections
            DetailWindow.CloseAll(free: false);
            _rebuildingTrackers = true;
            try { foreach (var window in _trackerWindows.ToList()) window.Close(); }
            finally { _rebuildingTrackers = false; }
            OpenTrackerWindows();
        }

        private bool _rebuildingTrackers;

        private void PlaceInHud(TrackerWindow window, IReadOnlyList<string> keys)
        {
            var place = HudLayout.Place(_trackerSettings, window.BoundsKey, keys);
            (window.Left, window.Top, window.Width, window.Height) = (place.Left, place.Top, place.Width, place.Height);
        }

        /// <summary>
        /// The HUD editor over the game: the main window and the open compact windows step aside meanwhile. What is saved
        /// there is kept and applied at once, whatever is done afterwards in the settings.
        /// </summary>
        private void AdjustHud(TrackerLayout layout, List<TrackerSection> sections, Window settings)
        {
            var zone = ShownZone();
            var quests = (DataContext as DataContext)?.Quests;
            // a story with NPCs as the example of the pop-ups, better one of the zone and still to do
            IHasDetail? sample = zone?.PendingQuests.FirstOrDefault(q => q.HasLocations)
                ?? quests?.FirstOrDefault(q => q.HasLocations && !q.IsDone) ?? quests?.FirstOrDefault(q => q.HasLocations);
            var mapZone = ChestMapWindow.OpenZone;
            var trackers = _trackerWindows.ToList();
            var state = WindowState;
            DetailWindow.CloseAll();
            ChestMapWindow.CloseIfOpen();
            foreach (var window in trackers) window.Hide();
            WindowState = WindowState.Minimized;
            try
            {
                var editor = new HudEditorWindow(_trackerSettings, layout, sections, zone, sample);
                if (editor.ShowDialog() == true)
                {
                    foreach (var (key, place) in editor.Places) HudLayout.SetPlace(_trackerSettings, key, place);
                    _trackerSettings.Save();
                }
            }
            finally
            {
                WindowState = state;
                var keys = trackers.Select(w => w.BoundsKey).ToList();
                foreach (var window in trackers)
                {
                    PlaceInHud(window, keys);
                    window.Show();
                }
                if (mapZone != null) ChestMapWindow.ShowFor(mapZone, null, activate: false);
                settings.Activate();
            }
        }

        // 👁 of an NPC of a side story: where they are, in a window of its own
        private void QuestNpc_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: IHasDetail npc } button) DetailWindow.OpenFree(npc, button);
            e.Handled = true;
        }

        /// <summary>The zone selected in the zone list, or the one the player is in.</summary>
        private ZoneProgress? ShownZone()
        {
            var dataContext = DataContext as DataContext;
            return (_browsedZoneKey != null ? dataContext?.Zones.FirstOrDefault(z => z.Key == _browsedZoneKey) : null)
                ?? dataContext?.CurrentZone;
        }

        private void UpdateTrackerWindow()
        {
            var zone = ShownZone();
            foreach (var window in _trackerWindows)
                window.DataContext = zone;
            UpdateChestMap(zone);
        }

        private void RefreshZoneTab(bool selectCurrent)
        {
            if (TextCurrentZone == null)
                return;

            if (DataContext is not DataContext dataContext)
            {
                TextCurrentZone.Text = ZoneUnknown;
                return;
            }

            var current = dataContext.CurrentZone;
            if (current != null)
                TextCurrentZone.Text = current.DisplayName;
            else if (dataContext.CurrentPlaceId != null)
                TextCurrentZone.Text = $"#{dataContext.CurrentPlaceId} {dataContext.CurrentLevelName}";
            else
                TextCurrentZone.Text = ZoneUnknown;

            // While browsing another zone keep it selected across reloads, until the player changes zone.
            bool playerMoved = current?.Key != _lastCurrentZoneKey;
            _lastCurrentZoneKey = current?.Key;
            var browsed = !playerMoved && _browsedZoneKey != null
                ? dataContext.Zones.FirstOrDefault(z => z.Key == _browsedZoneKey) : null;
            if (browsed == null) _browsedZoneKey = null;

            // The list is rebuilt from the new DataContext asynchronously; select once it is.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                var target = browsed ?? (selectCurrent ? current : null);
                if (target != null)
                {
                    SelectZone(target);
                    ZoneList.ScrollIntoView(target);
                }
                else if (ZoneList.SelectedItem == null && ZoneList.Items.Count > 0 && ZoneList.Items[0] is ZoneProgress first)
                {
                    SelectZone(first);
                }
                UpdateTrackerWindow();
            });
        }

        // Zone shown in the compact windows: the one selected in the zone list (the current one by default)
        private string? _lastCurrentZoneKey;
        private string? _browsedZoneKey;
        private bool _selectingZone;

        private void SelectZone(ZoneProgress zone)
        {
            _selectingZone = true;
            try { ZoneList.SelectedItem = zone; }
            finally { _selectingZone = false; }
        }

        private static bool IsGameRunning()
        {
            try
            {
                // Steam: Octopath_Traveler-Win64-Shipping, Xbox/Game Pass: Octopath_Traveler-WinGDK-Shipping
                return Process.GetProcesses().Any(p => p.ProcessName.StartsWith("Octopath_Traveler", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void UpdateGameStatus()
        {
            TextGameStatus.Text = _usingMemory ? ZoneGameMemory : IsGameRunning() ? ZoneGameRunning : ZoneGameNotRunning;
        }

        private void ButtonGoToCurrentZone_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not DataContext { CurrentZone: { } current })
                return;

            if (CheckZonePendingOnly.IsChecked == true || ZoneSearch.Text.Length > 0)
            {
                CheckZonePendingOnly.IsChecked = false;
                ZoneSearch.Text = string.Empty;
            }
            _browsedZoneKey = null;
            SelectZone(current);
            ZoneList.ScrollIntoView(current);
            UpdateTrackerWindow();
        }

        private void ZoneFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyZoneFilter();
        }

        private void ApplyZoneFilter()
        {
            if (ZoneSearch == null || CheckZonePendingOnly == null || DataContext is not DataContext dataContext)
                return;

            bool pendingOnly = CheckZonePendingOnly.IsChecked == true;
            string search = ZoneSearch.Text.Trim();
            var view = CollectionViewSource.GetDefaultView(dataContext.Zones);
            if (!pendingOnly && search.Length == 0)
            {
                view.Filter = null;
                return;
            }
            view.Filter = obj =>
            {
                var zone = (ZoneProgress)obj;
                if (zone.IsCurrent) return true; // always keep the zone you are in
                if (pendingOnly && !zone.HasPending) return false;
                return search.Length == 0
                    || zone.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || zone.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || zone.Enemies.Any(en => en.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || en.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase))
                    || zone.Obtainables.Any(i => i.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || i.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase));
            };
        }

        private void ZoneList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // a click on another zone: show it in the compact windows too
            if (!_selectingZone && ZoneList.SelectedItem is ZoneProgress zone && DataContext is DataContext dataContext)
            {
                _browsedZoneKey = zone == dataContext.CurrentZone ? null : zone.Key;
                UpdateTrackerWindow();
            }
            // the obtainable list gets a new ItemsSource with the selected zone
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ApplyObtainableFilter);
        }

        private void ObtainableFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyObtainableFilter();
        }

        private void ApplyObtainableFilter()
        {
            if (ObtainablesList == null || CheckOnlyMissing == null) return;
            ObtainablesList.Items.Filter = CheckOnlyMissing.IsChecked == true ? obj => ((ObtainableItem)obj).IsGot == false : null;
        }

        private void QuestFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyQuestFilter();
        }

        // 0 all, 1 not completed, 2 not started, 3 in progress, 4 completed
        private void ApplyQuestFilter()
        {
            if (QuestFilter == null || QuestSearch == null || DataContext is not DataContext dataContext)
                return;

            int type = QuestFilter.SelectedIndex;
            string search = QuestSearch.Text.Trim();
            var view = CollectionViewSource.GetDefaultView(dataContext.Quests);
            if (type <= 0 && search.Length == 0)
            {
                view.Filter = null;
                return;
            }
            view.Filter = obj =>
            {
                var q = (QuestProgress)obj;
                bool match = type switch
                {
                    1 => !q.IsDone,
                    2 => q.State == 0,
                    3 => q.IsActive,
                    4 => q.IsDone,
                    _ => true,
                };
                return match && (search.Length == 0
                    || q.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || q.Quest.TitleEn.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || q.Zone.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || q.Npc.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || q.RewardText.Contains(search, StringComparison.OrdinalIgnoreCase));
            };
        }

        private void MissableFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyMissableFilter();
        }

        // Missables tab: only what is left by default, plus the search box
        private void ApplyMissableFilter()
        {
            if (CheckMissablesShowDone == null || CheckMissablesShowLost == null || MissableSearch == null || DataContext is not DataContext dataContext)
                return;

            bool showDone = CheckMissablesShowDone.IsChecked == true;
            bool showLost = CheckMissablesShowLost.IsChecked == true;
            string search = MissableSearch.Text.Trim();
            var view = CollectionViewSource.GetDefaultView(dataContext.Missables);
            if (showDone && showLost && search.Length == 0)
            {
                view.Filter = null;
                return;
            }
            view.Filter = obj =>
            {
                var row = (MissableRow)obj;
                return (showDone || !row.IsDone) && (showLost || !row.IsLost) && (search.Length == 0 || row.Matches(search));
            };
        }

        // Double-click on a missable: show its zone in the zone tab
        private void MissablesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (MissablesList.SelectedItem is not MissableRow row || row.Zones.Count == 0)
                return;
            var zone = row.Zones.FirstOrDefault(z => z.IsCurrent) ?? row.Zones[0];
            if (CheckZonePendingOnly.IsChecked == true || ZoneSearch.Text.Length > 0)
            {
                CheckZonePendingOnly.IsChecked = false;
                ZoneSearch.Text = string.Empty;
            }
            ZoneList.SelectedItem = zone; // like a click: the compact windows follow it too
            ZoneList.ScrollIntoView(zone);
            TabItemZone.IsSelected = true;
        }

        // Let the outer ScrollViewer scroll when the wheel is used over the nested enemy list.
        private void NestedList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled) return;
            e.Handled = true;
            var args = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender };
            ((UIElement)((FrameworkElement)sender).Parent).RaiseEvent(args);
        }

        public static string? FindLatestSteamSave()
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Octopath_Traveler");
            if (!Directory.Exists(root))
                return null;

            return Directory.EnumerateFiles(root, "SaveData*.sav", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault()?.FullName;
        }

        private void ButtonOpenLatestSave_Click(object sender, RoutedEventArgs e)
        {
            var latest = FindLatestSteamSave();
            if (latest == null)
            {
                MessageBox.Show(ZoneLiveNoSave);
                return;
            }

            Open(latest);
        }

        private void CheckLiveTracking_Changed(object sender, RoutedEventArgs e)
        {
            if (CheckLiveTracking.IsChecked == true && string.IsNullOrEmpty(SaveData.Instance().FileName))
            {
                var latest = FindLatestSteamSave();
                if (latest != null)
                {
                    SaveData.Instance().Open(latest, backup: false);
                    Init();
                }
            }
            UpdateLiveWatcher();
            if (CheckLiveTracking.IsChecked == true)
            {
                _lastMemoryHash = 0;
                _memoryTimer.Start();
                MemoryTimer_Tick(null, EventArgs.Empty);
            }
            else
            {
                _memoryTimer.Stop();
                _usingMemory = false;
                UpdateGameStatus();
            }
        }

        private void UpdateLiveWatcher()
        {
            _saveWatcher?.Dispose();
            _saveWatcher = null;
            if (CheckLiveTracking == null || CheckLiveTracking.IsChecked != true)
            {
                TextLiveStatus.Text = string.Empty;
                return;
            }
            if (_usingMemory)
                _lastMemoryHash = 0; // a file was (re)opened: copy the game values over it again

            var folder = Path.GetDirectoryName(SaveData.Instance().FileName);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                TextLiveStatus.Text = ZoneLiveNoSave;
                return;
            }

            _saveWatcher = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            _saveWatcher.Changed += SaveWatcher_Event;
            _saveWatcher.Created += SaveWatcher_Event;
            _saveWatcher.Renamed += SaveWatcher_Event;
            _saveWatcher.EnableRaisingEvents = true;
            TextLiveStatus.Text = string.Format(ZoneLiveWatching, folder);
        }

        private void SaveWatcher_Event(object sender, FileSystemEventArgs e)
        {
            var name = Path.GetFileName(e.FullPath);
            // Only the slot saves (SaveData0 = autosave). SystemData / Steam cloud files are ignored.
            bool isSlotSave = name.StartsWith("SaveData", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("KSSaveData", StringComparison.OrdinalIgnoreCase);
            if (!isSlotSave || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || _usingMemory)
                return; // while the game memory is readable it is always newer than the autosave

            Dispatcher.BeginInvoke(() =>
            {
                _pendingReloadFile = e.FullPath;
                _reloadRetries = 0;
                // Debounce: the game writes the file in several steps.
                _reloadTimer.Stop();
                _reloadTimer.Start();
            });
        }

        private void ReloadTimer_Tick(object? sender, EventArgs e)
        {
            _reloadTimer.Stop();
            var file = _pendingReloadFile;
            if (file == null || !File.Exists(file))
                return;

            try
            {
                SaveData.Instance().Open(file, backup: false);
                Init();
                _pendingReloadFile = null;
                TextLiveStatus.Text = string.Format(ZoneLiveUpdated, DateTime.Now, Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                // The file may be half written; try again shortly.
                if (_reloadRetries++ < 5)
                    _reloadTimer.Start();
                else
                    TextLiveStatus.Text = ex.Message;
            }
        }
    }
}
