// Generates OctopathTraveler/Resource/completion_data.json from the community
// "Octopath Traveler Resource" Google Sheet (exported as .xlsx):
// https://docs.google.com/spreadsheets/d/14Kz5mTAYdxqdgjbkbotAMGC2aoiJBbrBUiLeh8Pwu0Q
// In that sheet cells filled in red (#CC0000) are missable / limited content.
//
// Optionally merges game_data.json (tools/PakReader export, read from the player's own game files):
// side quest save slots/rewards, item names by ID and the official English→Spanish names.
//
// Usage: CompletionDataGen <resource.xlsx> <output.json> [game_data.json]
using System.Globalization;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

if (args.Length < 2)
{
    Console.WriteLine("Usage: CompletionDataGen <resource.xlsx> <output.json> [game_data.json]");
    return 1;
}

var workbook = Workbook.Load(args[0]);
var data = new CompletionData
{
    Source = "https://docs.google.com/spreadsheets/d/14Kz5mTAYdxqdgjbkbotAMGC2aoiJBbrBUiLeh8Pwu0Q",
    Zones = ParseChecklist(workbook.Sheets["Checklist"]),
    Enemies = ParseEnemies(workbook.Sheets["Enemies"]),
    MissableInventory = ParseInventory(workbook.Sheets["Inventory"]),
};
MergeZones(data.Zones, ParseNpcItems(workbook.Sheets["NPC"]), (z, list) => z.NpcItems.AddRange(list));
MergeZones(data.Zones, ParseShops(workbook.Sheets["Store"]), (z, list) => z.Shop.AddRange(list));
var sheetQuests = ParseQuests(workbook.Sheets["Quests"]);
if (args.Length > 2)
    MergeGameData(data, JsonNode.Parse(File.ReadAllText(args[2]))!.AsObject(), sheetQuests);
else
    data.Quests = sheetQuests;
Console.WriteLine($"NPC items: {data.Zones.Sum(z => z.NpcItems.Count)}, shop items: {data.Zones.Sum(z => z.Shop.Count)}, " +
    $"quests: {data.Quests.Count} ({data.Quests.Count(q => q.Zone != null)} with zone, {data.Quests.Count(q => q.Slot >= 0)} with save slot), " +
    $"items: {data.Items.Count}, game npcs: {data.GameNpcs.Count}, enemy names: {data.EnemyNames.Count}, translations: {data.Translations.Count}");

var json = JsonSerializer.Serialize(data, new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
});
File.WriteAllText(args[1], json);
Console.WriteLine($"Zones: {data.Zones.Count}, chests: {data.Zones.Sum(z => z.Chests.Count)}, hidden: {data.Zones.Sum(z => z.Hidden.Count)}, " +
    $"npcs: {data.Zones.Sum(z => z.Npcs.Count)}, enemies: {data.Enemies.Count}, missable inventory: {data.MissableInventory.Count}");
return 0;

static List<Zone> ParseChecklist(Sheet sheet)
{
    var zones = new Dictionary<string, Zone>();
    Zone Get(string name)
    {
        if (!zones.TryGetValue(name, out var zone))
            zones.Add(name, zone = new Zone { Name = name });
        return zone;
    }

    var chestHeader = new Regex(@"^(.+?)\s*\((\d+)\s*Chests?\)\s*$");
    Zone? chestZone = null, hiddenZone = null, npcZone = null;
    string? chestNote = null;
    for (int row = 5; row <= sheet.MaxRow; row++)
    {
        // Treasure chests: header in column O ("Zone (N Chest)"), contents in column P.
        var o = sheet.Get(row, "O");
        if (o != null && !o.IsCheckbox)
        {
            var m = chestHeader.Match(o.Text);
            if (m.Success)
            {
                chestZone = Get(Clean(m.Groups[1].Value));
                chestZone.ChestCount = int.Parse(m.Groups[2].Value);
                chestNote = null;
            }
            else
            {
                // A story-chapter sub header: the following chests belong to the same zone
                // but are reached during that chapter.
                chestNote = Clean(o.Text);
            }
        }
        var p = sheet.Get(row, "P");
        if (p != null && chestZone != null && (o == null || o.IsCheckbox))
            chestZone.Chests.Add(new Entry { Item = FormatItem(p.Text), Missable = p.IsRed, Note = chestNote });

        // Hidden items: header in column T, contents in column U, notes in column W.
        var t = sheet.Get(row, "T");
        if (t != null && !t.IsCheckbox && row > 2)
            hiddenZone = IsSectionTitle(t.Text) ? null : Get(Clean(t.Text));
        var u = sheet.Get(row, "U");
        if (u != null && hiddenZone != null && t != null && t.IsCheckbox)
            hiddenZone.Hidden.Add(new Entry { Item = FormatItem(u.Text), Missable = u.IsRed, Note = sheet.Get(row, "W")?.Text });

        // Notable NPCs (missable/limited items): header in column X, NPC in Y, note in Z.
        var x = sheet.Get(row, "X");
        if (x != null && !x.IsCheckbox && row > 2)
            npcZone = x.Text.StartsWith("Other Missable") ? null : Get(Clean(x.Text)); // story-chapter headers are kept as pseudo zones
        var y = sheet.Get(row, "Y");
        if (y != null && npcZone != null && x != null && x.IsCheckbox)
            npcZone.Npcs.Add(new Entry { Item = y.Text.Trim(), Missable = y.IsRed, Note = sheet.Get(row, "Z")?.Text });
    }
    return zones.Values.Where(z => z.Chests.Count + z.Hidden.Count + z.Npcs.Count > 0).ToList();
}

static void MergeZones<T>(List<Zone> zones, Dictionary<string, List<T>> byZone, Action<Zone, List<T>> add)
{
    foreach (var (name, list) in byZone)
    {
        var zone = zones.FirstOrDefault(z => z.Name == name);
        if (zone == null)
        {
            Console.WriteLine($"  new zone from {typeof(T).Name}: {name}");
            zones.Add(zone = new Zone { Name = name });
        }
        add(zone, list);
    }
}

// NPC sheet: town header in B, NPC name in B (+ checkbox in C), items to purchase/steal in D,
// Scrutinize/Inquire in F (hidden items), Challenge/Provoke drop in O, conditions in V.
static Dictionary<string, List<NpcItem>> ParseNpcItems(Sheet sheet)
{
    var result = new Dictionary<string, List<NpcItem>>();
    string? town = null, npc = null, note = null;
    for (int row = 3; row <= sheet.MaxRow; row++)
    {
        var a = sheet.Get(row, "A");
        var b = sheet.Get(row, "B");
        var c = sheet.Get(row, "C");
        if (a != null && !a.IsCheckbox) { town = null; npc = null; continue; }
        if (b != null && !b.IsCheckbox && b.IsDark && !b.IsRed)
        {
            // town (or tier / section) header: dark background, NPC rows are light
            if (!b.Text.StartsWith("Tier", StringComparison.OrdinalIgnoreCase))
                town = Regex.Replace(Clean(b.Text), @"\s*\([^)]{12,}\)?.*$", "");
            npc = null;
            continue;
        }
        if (town == null) continue;
        if (b != null && !b.IsCheckbox)
        {
            npc = Clean(b.Text);
            note = sheet.Get(row, "V")?.Text;
        }
        if (npc == null) continue;
        if (!result.TryGetValue(town, out var list)) result[town] = list = new List<NpcItem>();
        void Add(string method, Cell? cell)
        {
            if (cell == null || cell.IsCheckbox) return;
            var text = cell.Text.Trim();
            if (text.Length == 0 || text is "None" or "X" or "-") return;
            if (method == "inquire")
            {
                // "A Hidden Item\n<item>" is a hidden item; anything else is a piece of knowledge ("info")
                var m = Regex.Match(text, @"^A Hidden Item\s*(?:\\n|\n)\s*(.+)$", RegexOptions.Singleline);
                if (m.Success)
                    text = m.Groups[1].Value.Trim();
                else
                    method = "info";
            }
            list.Add(new NpcItem { Npc = npc!, Method = method, Item = FormatItem(text), Missable = cell.IsRed || (b?.IsRed ?? false), Note = note });
        }
        Add("purchase", sheet.Get(row, "D"));
        if (b != null) { Add("inquire", sheet.Get(row, "F")); Add("challenge", sheet.Get(row, "O")); }
    }
    return result;
}

// Store sheet: header rows with town names at B, D, F...; below them item / price pairs.
static Dictionary<string, List<Entry>> ParseShops(Sheet sheet)
{
    var result = new Dictionary<string, List<Entry>>();
    var towns = new Dictionary<int, string>();
    for (int row = 2; row <= sheet.MaxRow; row++)
    {
        var cells = Enumerable.Range(2, 30).Select(col => sheet.Get(row, Sheet.ColumnName(col))).Where(c => c != null).ToList();
        if (cells.Count == 0) continue;
        bool header = cells.All(c => !double.TryParse(c!.Text.Replace(" ", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out _)) && cells.Count >= 2;
        if (header)
        {
            towns.Clear();
            foreach (var c in cells) towns[c!.Col] = Clean(c.Text);
            continue;
        }
        foreach (var (col, town) in towns)
        {
            var item = sheet.Get(row, Sheet.ColumnName(col));
            var price = sheet.Get(row, Sheet.ColumnName(col + 1));
            if (item == null || string.IsNullOrWhiteSpace(item.Text)) continue;
            bool later = item.Text.StartsWith("(*)");
            var name = item.Text.Replace("(*)", "").Trim();
            var p = price?.Text.Replace(" ", "") ?? "";
            if (double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) p = ((int)v).ToString();
            if (!result.TryGetValue(town, out var list)) result[town] = list = new List<Entry>();
            list.Add(new Entry { Item = name, Note = p, Missable = later });
        }
    }
    return result;
}

// Quests sheet: town header in B, quest rows: checkbox B, name C, NPC D, requirements E, reward F.
static List<Quest> ParseQuests(Sheet sheet)
{
    var quests = new List<Quest>();
    string? town = null;
    for (int row = 3; row <= sheet.MaxRow; row++)
    {
        var b = sheet.Get(row, "B");
        var c = sheet.Get(row, "C");
        if (b != null && !b.IsCheckbox) { town = Clean(b.Text); continue; }
        if (c == null || town == null) continue;
        quests.Add(new Quest
        {
            TitleEn = c.Text.Trim(),
            Zone = town == "Outside Starting Town" ? null : town,
            Npc = sheet.Get(row, "D")?.Text.Trim(),
            Requirements = sheet.Get(row, "E")?.Text.Trim(),
            Reward = sheet.Get(row, "F")?.Text.Trim(),
        });
    }
    return quests;
}

static void MergeGameData(CompletionData data, JsonObject game, List<Quest> sheetQuests)
{
    foreach (var (id, names) in game["items"]!.AsObject())
        data.Items[int.Parse(id)] = names!.AsArray().Select(n => (string)n!).ToArray();
    if (game["npcs"] is JsonArray gameNpcs)
        data.GameNpcs = JsonSerializer.Deserialize<List<GameNpc>>(gameNpcs.ToJsonString(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
    if (game["enemies"] is JsonObject enemyNames)
        foreach (var (id, names) in enemyNames)
            data.EnemyNames[int.Parse(id)] = names!.AsArray().Select(n => (string)n!).ToArray();
    foreach (var (en, es) in game["translations"]!.AsObject())
        data.Translations[en] = (string)es!;

    // tolerant of small wording differences ("Mother of Dragon" / "Mother of Dragons")
    string Key(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant(), @"s\b", ""), "[^a-z0-9]", "");
    var bySheet = sheetQuests.GroupBy(q => Key(q.TitleEn)).ToDictionary(g => g.Key, g => g.First());
    foreach (var q in game["quests"]!.AsArray())
    {
        var o = q!.AsObject();
        var title = (string)o["titleEn"]!;
        bySheet.TryGetValue(Key(title), out var s);
        // rows that are not in the community list (and no 100% save has completed) are unused content
        if (s == null && title != "Kit, the Traveler")
        {
            Console.WriteLine($"  skipped unused quest: {title}");
            continue;
        }
        data.Quests.Add(new Quest
        {
            TitleEn = title,
            TitleEs = (string?)o["titleEs"],
            Area = (int)o["area"]!,
            Slot = (int)o["slot"]!,
            Zone = s?.Zone,
            Npc = s?.Npc ?? (string?)o["npcEn"],
            Requirements = s?.Requirements,
            Reward = s?.Reward,
            Money = (int)o["money"]!,
            RewardItems = o["rewards"]!.AsArray().Select(r => (int)r!["itemId"]!).ToList(),
            Solutions = (int)o["solutions"]!,
        });
    }
    var unmatched = sheetQuests.Where(sq => !data.Quests.Any(q => Key(q.TitleEn) == Key(sq.TitleEn))).Select(sq => sq.TitleEn).ToList();
    if (unmatched.Count > 0) Console.WriteLine("Sheet quests not found in game data: " + string.Join(" | ", unmatched));
}

static List<Enemy> ParseEnemies(Sheet sheet)
{
    var enemies = new List<Enemy>();
    var kind = "normal";
    var location = new Regex(@"\s*([^,()]+?)\s*(?:\(([^)]*)\)|(?=,|$))");
    for (int row = 5; row <= sheet.MaxRow; row++)
    {
        var a = sheet.Get(row, "A")?.Text;
        if (a == "Mini Boss") kind = "miniboss";
        else if (a != null && a.StartsWith("Bosses")) kind = "boss";

        var name = sheet.Get(row, "C");
        if (name == null || string.IsNullOrWhiteSpace(name.Text) || name.Text == "Name")
            continue;

        var enemy = new Enemy
        {
            Name = name.Text.Trim(),
            Kind = kind,
            Missable = name.IsRed,
            Steal = sheet.Get(row, "J")?.Text.Trim(),
            StealMissable = sheet.Get(row, "J")?.IsRed ?? false,
            Chapter = sheet.Get(row, "Q")?.Text.Trim(),
            Note = sheet.Get(row, "R")?.Text.Trim().TrimStart('*').Trim(),
        };
        var locations = (sheet.Get(row, "P")?.Text ?? string.Empty).Replace("\"", "");
        // Most entries are "Zone (levels)", sometimes without the separating comma.
        var matches = location.Matches(locations).Where(m => m.Groups[2].Success).ToList();
        if (matches.Count == 0)
            matches = location.Matches(locations).ToList();
        foreach (Match m in matches)
        {
            var zone = Clean(m.Groups[1].Value).Replace("Northen Flamegrace", "Northern Flamesgrace");
            if (zone.Length > 0)
                enemy.Locations.Add(new Location { Zone = zone, Levels = m.Groups[2].Success ? m.Groups[2].Value.Trim() : null });
        }
        enemies.Add(enemy);
    }
    return enemies;
}

static List<Entry> ParseInventory(Sheet sheet)
{
    var list = new List<Entry>();
    foreach (var cell in sheet.Cells.Values.Where(c => c.IsRed && c.Row > 2))
    {
        // Columns C/F/I hold Items/Valuables/Knowledge names; the note is two columns to the right.
        var note = sheet.Get(cell.Row, Sheet.ColumnName(cell.Col + 1))?.Text;
        if (cell.Text.Length > 60) continue; // free-text remarks, not item names
        list.Add(new Entry { Item = cell.Text.Trim(), Missable = true, Note = note });
    }
    // Plain items flagged as missable only in the note column (e.g. Fish Tooth).
    foreach (var cell in sheet.Cells.Values.Where(c => c.Text.StartsWith("Missable", StringComparison.OrdinalIgnoreCase)))
    {
        var item = Enumerable.Range(1, cell.Col - 1).Reverse().Select(col => sheet.Get(cell.Row, Sheet.ColumnName(col)))
            .FirstOrDefault(c => c != null && !double.TryParse(c.Text, out _));
        if (item != null)
            list.Add(new Entry { Item = item.Text.Trim(), Missable = true, Note = cell.Text });
    }
    return list;
}

static bool IsSectionTitle(string text) =>
    text.Contains("Chapter", StringComparison.OrdinalIgnoreCase) || text.Contains("Hidden items", StringComparison.OrdinalIgnoreCase)
    || text.StartsWith("Other Missable", StringComparison.OrdinalIgnoreCase) || text.Contains("Woodlands") && text.Length < 12;

static string Clean(string s) => Regex.Replace(s.Replace("\\n", " "), @"\s+", " ").Trim().TrimEnd(',').Trim();

static string FormatItem(string text)
{
    text = text.Trim();
    var money = text.Replace(" ", "").Replace("$", "");
    if (double.TryParse(money, NumberStyles.Float, CultureInfo.InvariantCulture, out var leaves))
        return $"{leaves:0} leaves";
    return text.Replace(" $", " leaves").Replace("$", " leaves");
}

class CompletionData
{
    public string Source { get; set; } = "";
    public List<Zone> Zones { get; set; } = new();
    public List<Enemy> Enemies { get; set; } = new();
    public List<Entry> MissableInventory { get; set; } = new();
    public List<Quest> Quests { get; set; } = new();
    /// <summary>Item ID → [English, Spanish] (official names).</summary>
    public SortedDictionary<int, string[]> Items { get; set; } = new();
    /// <summary>Enemy ID (save EnemyInfoData index) → [English, Spanish] official names.</summary>
    public SortedDictionary<int, string[]> EnemyNames { get; set; } = new();
    /// <summary>NPCs with path actions from the game files (index = save NPCEventList entry).</summary>
    public List<GameNpc> GameNpcs { get; set; } = new();
    /// <summary>Official English → Spanish names (items, enemies, places, NPCs, quests).</summary>
    public SortedDictionary<string, string> Translations { get; set; } = new(StringComparer.Ordinal);
}

class Zone
{
    public string Name { get; set; } = "";
    public int ChestCount { get; set; }
    public List<Entry> Chests { get; set; } = new();
    public List<Entry> Hidden { get; set; } = new();
    public List<Entry> Npcs { get; set; } = new();
    /// <summary>Items of the town's NPCs (purchase/steal, hidden items via inquire, challenge drops).</summary>
    public List<NpcItem> NpcItems { get; set; } = new();
    /// <summary>Shop items: Note = price, Missable = only after the "new weapons for sale" update (*).</summary>
    public List<Entry> Shop { get; set; } = new();
}

class GameNpc
{
    public int Uid { get; set; }
    public string? NameEn { get; set; }
    public string? NameEs { get; set; }
    public List<int> Levels { get; set; } = new();
    public List<GameNpcShopItem>? Shop { get; set; }
    public List<int>? Hear { get; set; }
    public int? Battle { get; set; }
}

class GameNpcShopItem
{
    public int ItemId { get; set; }
    public int Price { get; set; }
}

class NpcItem
{
    public string Npc { get; set; } = "";
    /// <summary>purchase (buy or steal), inquire (hidden item), info (knowledge via scrutinize / inquire), challenge (battle drop).</summary>
    public string Method { get; set; } = "";
    public string Item { get; set; } = "";
    public bool Missable { get; set; }
    public string? Note { get; set; }
}

class Quest
{
    public string TitleEn { get; set; } = "";
    public string? TitleEs { get; set; }
    /// <summary>Region (0 Frostlands ... 7 Woodlands) and slot in the save's MissionState_/ClearIndex_ arrays; -1 if unknown.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public int Area { get; set; } = -1;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.Never)]
    public int Slot { get; set; } = -1;
    public string? Zone { get; set; }
    public string? Npc { get; set; }
    public string? Requirements { get; set; }
    public string? Reward { get; set; }
    public int Money { get; set; }
    public List<int> RewardItems { get; set; } = new();
    public int Solutions { get; set; }
}

class Entry
{
    public string Item { get; set; } = "";
    public bool Missable { get; set; }
    public string? Note { get; set; }
}

class Enemy
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Missable { get; set; }
    public string? Steal { get; set; }
    public bool StealMissable { get; set; }
    public string? Chapter { get; set; }
    public string? Note { get; set; }
    public List<Location> Locations { get; set; } = new();
}

class Location
{
    public string Zone { get; set; } = "";
    public string? Levels { get; set; }
}

class Cell
{
    public int Row { get; init; }
    public int Col { get; init; }
    public string Text { get; init; } = "";
    public string Fill { get; init; } = "";
    public bool IsRed => Fill == "FFCC0000";
    public bool IsDark => Fill.Length == 8
        && (0.299 * Convert.ToInt32(Fill[2..4], 16) + 0.587 * Convert.ToInt32(Fill[4..6], 16) + 0.114 * Convert.ToInt32(Fill[6..8], 16)) < 140;
    // Checkbox cells are exported as TRUE/FALSE (boolean) values.
    public bool IsCheckbox { get; init; }
}

class Sheet
{
    public Dictionary<(int, int), Cell> Cells { get; } = new();
    public int MaxRow { get; set; }

    public Cell? Get(int row, string col) => Cells.TryGetValue((row, ColumnIndex(col)), out var c) ? c : null;

    public static int ColumnIndex(string col) => col.Aggregate(0, (n, ch) => n * 26 + (ch - 'A' + 1));

    public static string ColumnName(int index)
    {
        var name = "";
        for (; index > 0; index = (index - 1) / 26)
            name = (char)('A' + (index - 1) % 26) + name;
        return name;
    }
}

class Workbook
{
    static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public Dictionary<string, Sheet> Sheets { get; } = new();

    public static Workbook Load(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        XDocument Load(string n) => XDocument.Load(zip.GetEntry(n)!.Open());
        var shared = zip.GetEntry("xl/sharedStrings.xml") is { } e
            ? XDocument.Load(e.Open()).Root!.Elements(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList()
            : new List<string>();
        var styles = Load("xl/styles.xml").Root!;
        var fills = styles.Element(S + "fills")!.Elements(S + "fill")
            .Select(f => f.Descendants(S + "fgColor").FirstOrDefault()?.Attribute("rgb")?.Value ?? "").ToList();
        var xfFills = styles.Element(S + "cellXfs")!.Elements(S + "xf").Select(x => (int?)x.Attribute("fillId") ?? 0).ToList();

        var book = new Workbook();
        var rels = Load("xl/_rels/workbook.xml.rels").Root!.Elements()
            .ToDictionary(r => r.Attribute("Id")!.Value, r => r.Attribute("Target")!.Value);
        foreach (var sh in Load("xl/workbook.xml").Root!.Element(S + "sheets")!.Elements(S + "sheet"))
        {
            var target = rels[sh.Attribute(R + "id")!.Value].TrimStart('/');
            if (!target.StartsWith("xl/")) target = "xl/" + target;
            var sheet = new Sheet();
            foreach (var c in Load(target).Descendants(S + "c"))
            {
                var type = (string?)c.Attribute("t");
                var v = c.Element(S + "v")?.Value ?? string.Concat(c.Descendants(S + "t").Select(t => t.Value));
                if (string.IsNullOrEmpty(v)) continue;
                if (type == "s") v = shared[int.Parse(v)];
                var m = Regex.Match(c.Attribute("r")!.Value, @"^([A-Z]+)(\d+)$");
                var cell = new Cell
                {
                    Row = int.Parse(m.Groups[2].Value),
                    Col = Sheet.ColumnIndex(m.Groups[1].Value),
                    Text = v.Replace("\r", ""),
                    Fill = fills[xfFills[(int?)c.Attribute("s") ?? 0]],
                    IsCheckbox = type == "b",
                };
                sheet.Cells[(cell.Row, cell.Col)] = cell;
                sheet.MaxRow = Math.Max(sheet.MaxRow, cell.Row);
            }
            book.Sheets[sh.Attribute("name")!.Value] = sheet;
        }
        return book;
    }
}
