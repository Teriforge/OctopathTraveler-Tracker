using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using MiniExcelLibs;
using OctopathTraveler.Properties;

namespace OctopathTraveler
{
    class Info
    {
        public static string LoadedInfoFile { get; set; } = string.Empty;

        private static Info? mThis;
        public List<NameValueInfo> Items { get; private set; } = new List<NameValueInfo>();
        public List<InventoryItemInfo> ItemInventory { get; private set; } = new List<InventoryItemInfo>();
        public List<NameValueInfo> CharaNames { get; private set; } = new List<NameValueInfo>();
        public List<NameValueInfo> Jobs { get; private set; } = new List<NameValueInfo>();
        public List<NameValueInfo> Equipments { get; private set; } = new List<NameValueInfo>();
        public List<NameValueInfo> Countris { get; private set; } = new List<NameValueInfo>();
        public List<PlaceInfo> Places { get; private set; } = new List<PlaceInfo>();
        public List<EnemyInfo> Enemies { get; private set; } = new List<EnemyInfo>();
        public List<TameMonsterInfo> TameMonsters { get; private set; } = new List<TameMonsterInfo>();
        public List<TreasureStateInfo> TreasureStates { get; private set; } = new List<TreasureStateInfo>();

        private Info()
        {
            Init();
        }

        public static Info Instance() => mThis ??= new Info();

        public static void Release()
        {
            mThis = null;
            CompletionData.Release();
        }

        public static string GetNameOrID2Hex<TInfo>(List<TInfo> list, uint id) where TInfo : NameValueInfo, new()
        {
            return id == 0 ? string.Empty : Search(list, id)?.DisplayName ?? $"{id}(0x{id:X})";
        }

        public static TType? Search<TType>(List<TType> list, uint id) where TType : NameValueInfo, new()
        {
            int min = 0;
            int max = list.Count;
            for (; min < max;)
            {
                int mid = (min + max) / 2;
                if (list[mid].Value == id) return list[mid];
                else if (list[mid].Value > id) max = mid;
                else min = mid + 1;
            }
            return null;
        }

        private void Init()
        {
            // The English sheet is always the base: its names are the keys of the reference data (zones, enemies,
            // items); what is shown comes from the game files in the UI language (NameValueInfo.DisplayName).
            byte[]? excel = LoadExcel(false, null);
            excel ??= LoadExcel(true, null);

            if (excel == null || excel.Length <= 0)
            {
                LoadedInfoFile = "Info Excel Path: NotFound";
                return;
            }

            var reader = new ExcelReader(excel);
            reader.AppendListAndOrderByValue("item", Items);
            reader.AppendList("item_inventory", ItemInventory);
            reader.AppendListAndOrderByValue("character", CharaNames);
            reader.AppendListAndOrderByValue("job", Jobs);
            reader.AppendListAndOrderByValue("equipment", Equipments);
            reader.AppendListAndOrderByValue("country", Countris);
            reader.AppendListAndOrderByValue("place", Places);
            reader.AppendListAndOrderByValue("enemy_weakness", Enemies);
            CompletionData.FixSwappedEnemyNames(Enemies);
            reader.AppendListAndOrderByValue("tame_monster", TameMonsters);
            reader.AppendListAndOrderByValue("treasure_states", TreasureStates);

            foreach (var info in Items.Concat(Equipments).Concat(ItemInventory)) info.Kind = InfoNameKind.Item;
            foreach (var info in Enemies) info.Kind = InfoNameKind.Enemy;
            string[] regions = { "Frostlands", "Flatlands", "Coastlands", "Highlands", "Sunlands", "Riverlands", "Cliftlands", "Woodlands" };
            foreach (var country in Countris)
                if (country.Value < regions.Length) country.TextKey = regions[country.Value];
            foreach (var info in CharaNames.Concat(Jobs).Concat(Places).Concat(TreasureStates).Concat(TameMonsters))
                if (info.TextKey == null && CompletionData.Spellings.TryGetValue(info.Name, out var official)) info.TextKey = official;
            LoadFallbackNames();
            FixUnknownItemIds();

            var code = GameNames.CurrentCode;
            LoadedInfoFile = code == null ? string.Empty
                : GameNames.For(code) != null ? Resources.NamesFromGame
                : CompletionData.UseLocalizedNames ? Resources.NamesBuiltIn
                : Resources.NamesNoGame;
        }

        /// <summary>
        /// The sheet has an item without its ID ("Vanessa's Destination (Unknown ID)", 0), which would never be found in
        /// the save: the ID that the game gives to that name.
        /// </summary>
        private void FixUnknownItemIds()
        {
            const string unknown = "(Unknown ID)";
            foreach (var info in ItemInventory.Where(i => i.Value == 0))
            {
                var name = info.Name.Replace(unknown, string.Empty).Trim();
                var key = CompletionData.ItemKey(name);
                var ids = CompletionData.Instance().Items.Where(i => CompletionData.ItemKey(i.Value[0]) == key).Select(i => i.Key).ToList();
                if (ids.Count != 1 || ItemInventory.Any(i => i.Value == ids[0])) continue;
                info.Value = (uint)ids[0];
                info.Name = name;
            }
        }

        /// <summary>
        /// The names of the translated sheet of the UI language (info_zh_cn.xlsx), by ID: shown when the game files
        /// don't give a name in that language (game not found).
        /// </summary>
        private void LoadFallbackNames()
        {
            var culture = Resources.Culture ?? CultureInfo.CurrentUICulture;
            if (culture.Name.StartsWith("en", System.StringComparison.OrdinalIgnoreCase)) return;
            var excel = LoadExcel(false, culture) ?? LoadExcel(true, culture);
            if (excel == null || excel.Length == 0) return;
            try
            {
                var reader = new ExcelReader(excel);
                void Fill<T>(string sheet, List<T> target) where T : NameValueInfo, new()
                {
                    var names = new List<T>();
                    reader.AppendList(sheet, names);
                    var byId = new Dictionary<uint, string>();
                    foreach (var n in names) byId.TryAdd(n.Value, n.Name);
                    foreach (var info in target)
                        if (byId.TryGetValue(info.Value, out var name) && name != info.Name) info.FallbackName = name;
                }
                Fill("item", Items);
                Fill("item_inventory", ItemInventory);
                Fill("character", CharaNames);
                Fill("job", Jobs);
                Fill("equipment", Equipments);
                Fill("country", Countris);
                Fill("place", Places);
                Fill("enemy_weakness", Enemies);
                Fill("tame_monster", TameMonsters);
                Fill("treasure_states", TreasureStates);
            }
            catch (System.Exception ex)
            {
                Trace.WriteLine("Translated info sheet not loaded: " + ex.Message);
            }
        }

        private static byte[]? LoadExcel(bool embedded, CultureInfo? culture)
        {
            bool isSpecificCulture = culture != null && !culture.Name.StartsWith("en", System.StringComparison.OrdinalIgnoreCase);
            if (embedded)
            {
                ResourceSet? resourceSet;
                if (isSpecificCulture && culture != null)
                {
                    resourceSet = Resources.ResourceManager.GetResourceSet(culture, true, false);
                    LoadedInfoFile = $"Info Excel: Embedded Resource, Language: {culture.Name}";
                }
                else
                {
                    resourceSet = Resources.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
                    LoadedInfoFile = "Info Excel: Embedded Resource, Language: English [Default]";
                }
                return resourceSet == null ? null : resourceSet.GetObject("InfoExcel") as byte[];
            }
            else if (isSpecificCulture && culture != null)
            {
                string file = $"info_{culture.Name.ToLower().Replace("-", "_")}.xlsx";
                if (File.Exists(file))
                {
                    LoadedInfoFile = "Info Excel Path: " + file.Replace("_", "__");
                    return File.ReadAllBytes(file);
                }
            }
            else if (File.Exists("info.xlsx"))
            {
                LoadedInfoFile = "Info Excel Path: info.xlsx";
                return File.ReadAllBytes("info.xlsx");
            }
            return null;
        }

        public static bool TryGetEmbeddedInfoExcel(out (string, byte[])[] excels)
        {
            var culture = Resources.Culture ?? CultureInfo.CurrentUICulture;
            var invariantExcel = Resources.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)?.GetObject("InfoExcel") as byte[];
            if (culture.Name.StartsWith("en", System.StringComparison.OrdinalIgnoreCase))
            {
                excels = new[] { ("info.xlsx", invariantExcel) };
                return true;
            }
            var cultureExcel = Resources.ResourceManager.GetResourceSet(culture, true, false)?.GetObject("InfoExcel") as byte[];
            if (invariantExcel != null && cultureExcel != null)
            {
                excels = new[]
                {
                    ($"info_{culture.Name.ToLower().Replace("-", "_")}.xlsx", cultureExcel),
                    ("info.xlsx", invariantExcel)
                };
                return true;
            }

            if (invariantExcel == null && cultureExcel == null)
            {
                excels = null;
                return false;
            }

            if (cultureExcel != null)
            {
                excels = new[] { ($"info_{culture.Name.ToLower().Replace("-", "_")}.xlsx", cultureExcel) };
                return true;
            }
            excels = new[] { ($"info.xlsx", cultureExcel) };
            return true;
        }

        private class ExcelReader
        {
            private readonly MemoryStream _stream;
            private readonly HashSet<string> _sheets;

            public ExcelReader(byte[] excel)
            {
                _stream = new MemoryStream(excel, false);
                _sheets = new HashSet<string>(MiniExcel.GetSheetNames(_stream));
            }

            public void AppendListAndOrderByValue<TInfo>(string sheet, List<TInfo> list) where TInfo : NameValueInfo, new()
            {
                AppendList(sheet, list);
                list.Sort((x, y) => x.Value.CompareTo(y.Value));
            }

            public void AppendList<TRowParser>(string sheet, List<TRowParser> list) where TRowParser : IRowParser, new()
            {
                if (!_sheets.Contains(sheet))
                    return;

                bool checkHeaderRow = true;
                var rows = MiniExcel.Query(_stream, sheetName: sheet);
                var invaildRows = new List<int>();
                int rowIndex = 0;
                foreach (var row in rows)
                {
                    rowIndex++;
                    if (checkHeaderRow)
                    {
                        if (!new TRowParser().CheckHeaderRow(row))
                            break;

                        checkHeaderRow = false;
                        continue;
                    }

                    var parser = new TRowParser();
                    if (parser.Parse(row))
                    {
                        list.Add(parser);
                    }
                    else
                    {
                        invaildRows.Add(rowIndex);
                    }
                }
                if (invaildRows.Count > 0)
                    Trace.WriteLine($"Invaild Row Count: {invaildRows.Count}, sheet: {sheet}, rows: {string.Join(", ", invaildRows)}");
            }
        }
    }
}
