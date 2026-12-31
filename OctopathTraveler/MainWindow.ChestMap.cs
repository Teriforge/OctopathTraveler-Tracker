using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// "Chest map" tab: the plan drawn from the game's files of the zone shown in the zone tab (the one you are in by default),
    /// with the zone's chests, hidden items, save points and bosses, and whether you already have each item.
    /// The save only records how many chests of a zone were opened, not which ones.
    /// </summary>
    public partial class MainWindow
    {
        private ZoneProgress? _mapZone;
        private string? _shownMapFiles;

        /// <summary>Called whenever the shown zone may have changed (zone list click, zone change, save reload).</summary>
        private void UpdateChestMap(ZoneProgress? zone)
        {
            if (TextMapZone == null)
                return;

            ChestMapWindow.UpdateIfOpen(zone);

            if (!ReferenceEquals(zone, _mapZone))
            {
                if (_mapZone != null) _mapZone.PropertyChanged -= MapZone_PropertyChanged;
                _mapZone = zone;
                if (zone != null) zone.PropertyChanged += MapZone_PropertyChanged;
            }
            TextMapZone.Text = zone?.DisplayName ?? ZoneUnknown;
            RunMapHidden.Text = zone?.HiddenText ?? string.Empty;

            // Only downloaded while the tab is open; when it opens this is called again.
            if (!TabItemChestMap.IsSelected)
            {
                RunMapChests.Text = zone?.ChestText ?? string.Empty;
                return;
            }
            RefreshMapFromZone();
        }

        private void MapZone_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender == _mapZone && e.PropertyName == nameof(ZoneProgress.ChestRows) && TabItemChestMap.IsSelected)
                RefreshMapFromZone();
        }

        private void RefreshMapFromZone()
        {
            var zone = _mapZone;
            if (zone == null)
            {
                ChestMapList.ItemsSource = null;
                ChestMapView.SetZone(null);
                _shownMapFiles = null;
                TextMapStatus.Text = string.Empty;
                RunMapChests.Text = string.Empty;
                UpdateMapCompass();
                return;
            }
            ChestMapList.ItemsSource = zone.ChestRows; // starts the download the first time
            RunMapChests.Text = zone.ChestSummaryText;
            TextMapStatus.Text = zone.ChestListStatus;

            if (_shownMapFiles == null) ChestMapView.SetZone(null); // reload / source change: pictures again
            _shownMapFiles = "shown";
            ChestMapView.SetZone(zone); // reloads the pictures only when they change
            UpdateMapCompass();
        }

        private bool _mapViewWired;

        private void WireMapView()
        {
            if (_mapViewWired) return;
            _mapViewWired = true;
            ChestMapView.ChestSelected += number =>
            {
                var row = (ChestMapList.ItemsSource as IEnumerable<ChestMapRow>)?.FirstOrDefault(r => r.Number == number);
                _syncingMapSelection = true;
                ChestMapList.SelectedItem = row;
                if (row != null) ChestMapList.ScrollIntoView(row);
                _syncingMapSelection = false;
            };
        }

        private bool _syncingMapSelection;

        private void ChestMapList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_syncingMapSelection || ChestMapList.SelectedItem is not ChestMapRow row || row.Number.Length == 0) return;
            ChestMapView.FocusChest(row.Number);
        }

        /// <summary>Last position read from the game (null when unknown).</summary>
        internal static PlayerPosition? CurrentPlayer { get; private set; }

        /// <summary>Redraws the compass layer of the map tab and of the 🗺 window.</summary>
        private void UpdateMapCompass()
        {
            if (ChestMapView == null) return;
            WireMapView();
            ChestMapView.SetPlayer(TabItemChestMap.IsSelected ? CurrentPlayer : null);
            ChestMapWindow.UpdateCompassIfOpen();
        }

        internal void SetPlayerPosition(PlayerPosition? position)
        {
            if (position == CurrentPlayer) return;
            CurrentPlayer = position;
            UpdateMapCompass();
        }

        internal static List<BitmapImage> LoadMapImages(IEnumerable<string> files)
        {
            var images = new List<BitmapImage>();
            foreach (var file in files)
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
                    bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bitmap.UriSource = new Uri(file);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    images.Add(bitmap);
                }
                catch (Exception)
                {
                    // corrupt download: "Reload" fetches it again
                }
            }
            return images;
        }

        private void TabItemChestMap_Selected(object sender, RoutedEventArgs e)
        {
            // Selected also bubbles up from the ListView items inside the tab
            if (e.OriginalSource == TabItemChestMap)
                UpdateChestMap(ShownZone());
        }

        private void ButtonMapCurrentZone_Click(object sender, RoutedEventArgs e)
        {
            ButtonGoToCurrentZone_Click(sender, e);
            UpdateChestMap(ShownZone());
        }

        private void ButtonMapReload_Click(object sender, RoutedEventArgs e)
        {
            _shownMapFiles = null;
            _mapZone?.ReloadChests();
        }
    }
}
