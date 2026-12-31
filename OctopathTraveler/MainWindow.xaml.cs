using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// MainWindow.xaml の相互作用ロジック
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            MenuItemLanguage.Items.Clear();
            foreach (var lang in App.SupportedLanguage)
            {
                bool isCurrent = Culture == lang;
                var item = new MenuItem
                {
                    Header = App.GetScriptCulture(lang).NativeName,
                    IsCheckable = true,
                    IsChecked = isCurrent,
                    DataContext = lang
                };

                item.Click += MenuItemLanguageOption_Click;
                MenuItemLanguage.Items.Add(item);
            }
            Responsive.FitToScreen(this);
            InitZoneTab();

            // Allow "Open with..." / dropping a save onto the exe.
            var args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && File.Exists(args[1]))
                Loaded += (_, _) => Open(args[1]);
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            e.Handled = e.Data.GetDataPresent(DataFormats.FileDrop);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
            if (files.Length == 0 || !File.Exists(files[0])) return;

            Open(files[0]);
        }

        private void MenuItemFileOpen_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog();
            if (!dlg.ShowDialog().GetValueOrDefault()) return;

            Open(dlg.FileName);
        }

        private void MenuItemExportInfoExcel_Click(object sender, RoutedEventArgs e)
        {
            if (!Info.TryGetEmbeddedInfoExcel(out var excels))
            {
                MessageBox.Show(MeaageSaveFail);
                return;
            }

            bool isSaveAny = false;
            foreach ((var fileName, var bytes) in excels)
            {
                string ext = Path.GetExtension(fileName);
                string v = $"Excel files (*{ext})|*{ext}|All files (*.*)|*.*";
                var dialog = new SaveFileDialog
                {
                    InitialDirectory = Directory.GetCurrentDirectory(),
                    FileName = fileName,
                    Filter = v
                };
                if (dialog.ShowDialog() == false)
                    continue;

                File.WriteAllBytes(dialog.FileName, bytes);
                isSaveAny = true;
            }

            MessageBox.Show(isSaveAny ? MessageSaveSuccess : MeaageSaveFail);
        }

        private void MenuItemExit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void MenuItemAbout_Click(object sender, RoutedEventArgs e)
        {
            new AboutWindow().ShowDialog();
        }

        private void MenuItemLanguageOption_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem clickedItem) return;
            if (clickedItem.DataContext is not CultureInfo cultureInfo) return;

            if (cultureInfo == Culture)
            {
                clickedItem.IsChecked = true;
                return;
            }
            App.SetLanguage(cultureInfo);
            var oldDataContext = DataContext;
            var newWindow = new MainWindow();
            if (oldDataContext is not null)
            {
                Info.Release();
                newWindow.Init();
            }
            newWindow.Show();
            Close();
        }

        private void Init()
        {
            DataContext = new DataContext();
            ApplyFilters();
            RefreshZoneTab(true);
        }

        private void ApplyFilters()
        {
            ApplyWeakFilter();
            SetTreasureStateFilter(_treasureStateFilter);
            ApplyItemInventoryFilter();
            ApplyZoneFilter();
            ApplyQuestFilter();
            ApplyMissableFilter();
        }

        private void Open(string fileName)
        {
            SaveData.Instance().Open(fileName);
            Init();
            UpdateLiveWatcher();
            string backupFile = SaveData.Instance().BackupFileName;
            if (!string.IsNullOrEmpty(backupFile) && File.Exists(backupFile))
            {
                MessageBox.Show(Properties.Resources.MessageBackup + "\n" + backupFile, MessageLoadSuccess);
            }
            else
            {
                MessageBox.Show(Properties.Resources.MessageNoBackup, MessageLoadSuccess);
            }
        }

        private void ButtonGotoItemInventory_Click(object sender, RoutedEventArgs e)
        {
            TabItemItemInventory.IsSelected = true;
        }

        private void MenuItemWeakProgress_Click(object sender, RoutedEventArgs e)
        {
            string text = $"{FilterCompleted} : 0/0";
            if (DataContext != null)
            {
                var enermies = ((DataContext)DataContext)?.EnemyWeaknesses;
                if (enermies != null)
                {
                    int count = 0;

                    var builder = new StringBuilder(256);
                    foreach (var item in enermies)
                    {
                        if (item.IsBreakAll)
                            count++;
                    }

                    static void AppendNum(StringBuilder builder, string des, int completed, int total)
                    {
                        builder.Append(des);
                        builder.Append(" : ");
                        builder.Append(completed);
                        builder.Append('/');
                        builder.Append(total);
                        builder.AppendLine();
                    }

                    AppendNum(builder, FilterCompleted, count, enermies.Count);
                    int uncompletedCount = enermies.Count - count;
                    if (uncompletedCount > 0)
                    {
                        AppendNum(builder, FilterUncompleted, uncompletedCount, enermies.Count);
                    }
                    text = builder.ToString();
                }
            }

            MessageBox.Show(text, ProgressTitle);
        }

        private void MenuItemWeakAll_Click(object sender, RoutedEventArgs e)
        {
            SetWeakFilter(0);
        }

        private void MenuItemWeakCompleted_Click(object sender, RoutedEventArgs e)
        {
            SetWeakFilter(1);
        }

        private void MenuItemWeakUncompleted_Click(object sender, RoutedEventArgs e)
        {
            SetWeakFilter(-1);
        }

        private void SetWeakFilter(int type)
        {
            WeakFilter.SelectedIndex = type > 0 ? 1 : type < 0 ? 2 : 0;
        }

        private void WeakFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyWeakFilter();
        }

        // 0 all, 1 completed, 2 uncompleted, 3 missable, 4 missable & uncompleted
        private void ApplyWeakFilter()
        {
            if (WeakFilter == null || WeakSearch == null || MenuItemWeakAll == null)
                return;

            int type = WeakFilter.SelectedIndex;
            MenuItemWeakAll.IsChecked = type == 0;
            MenuItemWeakCompleted.IsChecked = type == 1;
            MenuItemWeakUncompleted.IsChecked = type == 2;
            if (DataContext is not DataContext dataContext)
                return;

            string search = WeakSearch.Text.Trim();
            var collectionView = CollectionViewSource.GetDefaultView(dataContext.EnemyWeaknesses);
            if (type <= 0 && search.Length == 0)
            {
                collectionView.Filter = null;
                return;
            }
            collectionView.Filter = obj =>
            {
                var weak = (EnemyWeakness)obj;
                bool match = type switch
                {
                    1 => weak.IsBreakAll,
                    2 => !weak.IsBreakAll,
                    3 => weak.Info.IsMissable,
                    4 => weak.Info.IsMissable && !weak.IsBreakAll,
                    _ => true,
                };
                return match && (search.Length == 0
                    || weak.Info.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || weak.Info.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || weak.Info.LocationText.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || weak.Info.DisplayLocationText.Contains(search, StringComparison.OrdinalIgnoreCase));
            };
        }

        // 📍 of an item of the Collector list: everywhere it can be obtained, in a window of its own
        private void ItemWhere_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ItemInventoryState item } button && DataContext is DataContext dataContext)
                DetailWindow.OpenFree(new ItemSources(item, dataContext), button);
            e.Handled = true;
        }

        private void ItemInventoryFilter_Changed(object sender, RoutedEventArgs e)
        {
            ApplyItemInventoryFilter();
        }

        // 0 all, 1 got, 2 not got, 3 missable, 4 missable & not got
        private void ApplyItemInventoryFilter()
        {
            if (ItemInventoryFilter == null || ItemInventoryTypeFilter == null || ItemInventorySearch == null || DataContext is not DataContext dataContext)
                return;

            if (ItemInventoryTypeFilter.Items.Count == 1) // only "All" yet: the types, in the order of the sheet
                foreach (var state in dataContext.BasicData.ItemInventoryStates.Where(s => s.HasType).GroupBy(s => s.TypeName).Select(g => g.First()))
                    ItemInventoryTypeFilter.Items.Add(new ComboBoxItem { Content = state.TypeDisplay, Tag = state.TypeName });

            int type = ItemInventoryFilter.SelectedIndex;
            var itemType = (ItemInventoryTypeFilter.SelectedItem as ComboBoxItem)?.Tag as string; // null = all
            string search = ItemInventorySearch.Text.Trim();
            var collectionView = CollectionViewSource.GetDefaultView(dataContext.BasicData.ItemInventoryStates);
            if (type <= 0 && itemType == null && search.Length == 0)
            {
                collectionView.Filter = null;
                return;
            }
            collectionView.Filter = obj =>
            {
                var state = (ItemInventoryState)obj;
                bool match = type switch
                {
                    1 => state.IsGot,
                    2 => !state.IsGot && !state.IsNotNeeded,
                    3 => state.IsMissable,
                    4 => state.IsMissable && !state.IsGot && !state.IsNotNeeded,
                    _ => true,
                };
                return match && (itemType == null || state.TypeName == itemType)
                    && (search.Length == 0 || state.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || state.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase));
            };
        }

        private void MenuItemTreasureStateProgress_Click(object sender, EventArgs e)
        {
            string text = $"{FilterCompleted} : 0/0";
            if (DataContext != null)
            {
                var treasureStates = ((DataContext)DataContext)?.TreasureStates;
                if (treasureStates != null)
                {
                    uint completedChest = 0;
                    uint completedHiddenItem = 0;
                    uint totalChest = 0;
                    uint totalHiddenItem = 0;
                    uint completedCount = 0;

                    var builder = new StringBuilder(256);
                    foreach (var item in treasureStates)
                    {
                        var info = item.Info;

                        totalChest += info.Chest;
                        totalHiddenItem += info.HiddenItem;
                        completedChest += item.Chest;
                        completedHiddenItem += item.HiddenItem;
                        if (item.IsCollectAll)
                            completedCount++;
                    }

                    static void AppendNum(StringBuilder builder, string des, uint completed, uint total)
                    {
                        builder.Append(des);
                        builder.Append(" : ");
                        builder.Append(completed);
                        builder.Append('/');
                        builder.Append(total);
                        builder.AppendLine();
                    }

                    AppendNum(builder, FilterCompleted, completedCount, (uint)treasureStates.Count);
                    uint uncompletedCount = (uint)treasureStates.Count - completedCount;
                    if (uncompletedCount > 0)
                    {
                        AppendNum(builder, FilterUncompleted, uncompletedCount, (uint)treasureStates.Count);
                    }
                    AppendNum(builder, TreasureStatesSummation, completedChest + completedHiddenItem, totalChest + totalHiddenItem);
                    AppendNum(builder, TreasureStatesChest, completedChest, totalChest);
                    AppendNum(builder, TreasureStatesHiddenItem, completedHiddenItem, totalHiddenItem);
                    text = builder.ToString();
                }
            }

            MessageBox.Show(text, ProgressTitle);
        }

        private void MenuItemTreasureStateAll_Click(object sender, RoutedEventArgs e)
        {
            SetTreasureStateFilter(0);
        }

        private void MenuItemTreasureStateCompleted_Click(object sender, RoutedEventArgs e)
        {
            SetTreasureStateFilter(1);
        }

        private void MenuItemTreasureStateUncompleted_Click(object sender, RoutedEventArgs e)
        {
            SetTreasureStateFilter(-1);
        }

        private void MenuItemTreasureStateMissable_Click(object sender, RoutedEventArgs e)
        {
            SetTreasureStateFilter(2);
        }

        private int _treasureStateFilter;

        // 0 all, 1 completed, -1 uncompleted, 2 zones with missable content
        private void SetTreasureStateFilter(int type)
        {
            _treasureStateFilter = type;
            MenuItemTreasureStateAll.IsChecked = type == 0;
            MenuItemTreasureStateCompleted.IsChecked = type == 1;
            MenuItemTreasureStateUncompleted.IsChecked = type < 0;
            MenuItemTreasureStateMissable.IsChecked = type == 2;
            if (DataContext is not DataContext dataContext)
                return;

            var collectionView = CollectionViewSource.GetDefaultView(dataContext.TreasureStates);
            if (type == 2)
                collectionView.Filter = obj => ((TreasureState)obj).HasMissable;
            else if (type > 0)
                collectionView.Filter = obj => ((TreasureState)obj).IsCollectAll;
            else if (type < 0)
                collectionView.Filter = obj => !((TreasureState)obj).IsCollectAll;
            else
                collectionView.Filter = null;
        }
    }
}
