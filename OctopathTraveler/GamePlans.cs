using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OctopathTraveler
{
    /// <summary>A chest (or hidden item) as placed in the game's level data.</summary>
    class GamePlanPoint
    {
        public string Label { get; set; } = string.Empty;
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        /// <summary>ObjectData type: 1/2 = chest, 3 = purple chest (Therion), 4 = hidden item.</summary>
        public int Type { get; set; }
        /// <summary>English item name ("800 leaves" for money).</summary>
        public string Item { get; set; } = string.Empty;
        public bool IsLocked => Type == 3;
    }

    /// <summary>One generated plan image: where it is in the world, so markers and the compass can be placed on it.</summary>
    class GamePlanInfo
    {
        public string Level { get; set; } = string.Empty;
        public string File { get; set; } = string.Empty;
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        /// <summary>Pixels per world unit.</summary>
        public double Scale { get; set; }
        public double Margin { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public List<GamePlanChest> Chests { get; set; } = new();
        public List<GamePlanChest> Hidden { get; set; } = new();
        public List<GamePlanChest> Saves { get; set; } = new();
        /// <summary>Boss battles; Item = the boss's name.</summary>
        public List<GamePlanChest> Bosses { get; set; } = new();
        /// <summary>The ways out to other maps (towns, fields, dungeons); null in a plan cached before they were read.</summary>
        public List<GamePlanExit>? Exits { get; set; }

        /// <summary>World (X forward = up, Y right) → image pixels.</summary>
        public Point ToPixel(double x, double y) => new(Margin + (y - MinY) * Scale, Margin + (MaxX - x) * Scale);
    }

    /// <summary>A way out of a level (its LevelTrigger): where it is and the map it leads to.</summary>
    class GamePlanExit
    {
        public float X { get; set; }
        public float Y { get; set; }
        /// <summary>The place (LevelTable ID) it leads to.</summary>
        public int PlaceId { get; set; }
        /// <summary>The level it leads to ("T_Sea_L_B": T_ town, F_ field, D_ dungeon).</summary>
        public string Level { get; set; } = string.Empty;
    }

    class GamePlanChest
    {
        public string Number { get; set; } = string.Empty;
        /// <summary>"level|label": key of the manual "opened" mark.</summary>
        public string Key { get; set; } = string.Empty;
        public float X { get; set; }
        public float Y { get; set; }
        public bool IsLocked { get; set; }
        public string Item { get; set; } = string.Empty;
    }

    /// <summary>
    /// Chest plans drawn from the user's own game files: the floor of each level seen from above (the map editor's
    /// ground meshes), its walls (collision boxes) and the exact position of every chest and hidden item.
    /// Generated on first use and cached under %LOCALAPPDATA% (only the current version is kept).
    /// </summary>
    static class GamePlans
    {
        private const int CacheVersion = 24;
        /// <summary>Bumped when the index gets new data, so a cached index.json is rebuilt (the plans are kept).</summary>
        private const int IndexVersion = 3;
        private static readonly string AppDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OctopathTraveler-Tracker-Editor");
        private static readonly string CacheDir = Path.Combine(AppDataDir, "plans", "v" + CacheVersion);
        private static bool _cleaned;

        /// <summary>
        /// Deletes what older versions left: plans of other versions (keeping the game location chosen by the user)
        /// and the manual chest marks.
        /// </summary>
        private static void CleanOldData()
        {
            if (_cleaned) return;
            _cleaned = true;
            try
            {
                var plansDir = Path.Combine(AppDataDir, "plans");
                if (Directory.Exists(plansDir))
                {
                    var current = Path.GetFullPath(CacheDir).TrimEnd(Path.DirectorySeparatorChar);
                    var old = Directory.GetDirectories(plansDir)
                        .Where(d => !string.Equals(Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar), current, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (!File.Exists(PakPathFile))
                    {
                        var chosen = old.Select(d => Path.Combine(d, "pak.txt")).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                        if (chosen != null)
                        {
                            Directory.CreateDirectory(CacheDir);
                            File.Copy(chosen, PakPathFile);
                        }
                    }
                    foreach (var d in old)
                        try { Directory.Delete(d, true); } catch (Exception) { /* in use: next time */ }
                }
                TryDelete(Path.Combine(AppDataDir, "chest-marks.json"));
            }
            catch (Exception)
            {
                // cleaning is a convenience
            }
        }
        private static readonly string PakPathFile = Path.Combine(CacheDir, "pak.txt");
        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

        private static GamePak? _pak;
        private static Task<PlanIndex>? _index;
        private static readonly Dictionary<string, Task<GamePlanInfo?>> Plans = new();

        /// <summary>True once the game's .pak has been found.</summary>
        public static bool HasGame => FindPak() != null;

        private static string? FindPak()
        {
            if (_pak != null) return _pak.Path;
            CleanOldData();
            string? remembered = null;
            try
            {
                if (File.Exists(PakPathFile)) remembered = File.ReadAllText(PakPathFile).Trim();
            }
            catch (Exception)
            {
                // ignore
            }
            return GamePak.Locate(remembered);
        }

        /// <summary>The game's .pak (shared with the plans), or null when the game isn't found or can't be read.</summary>
        internal static GamePak? TryOpenPak()
        {
            try
            {
                return FindPak() == null ? null : OpenPak();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static GamePak OpenPak()
        {
            if (_pak != null) return _pak;
            var path = FindPak() ?? throw new FileNotFoundException(Properties.Resources.GamePlanNoGame);
            _pak = GamePak.Open(path);
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.WriteAllText(PakPathFile, path);
            }
            catch (Exception)
            {
                // read-only profile: just don't remember it
            }
            return _pak;
        }

        /// <summary>
        /// The plans of the levels of a zone (its LevelTable / place IDs), with the chests numbered in order.
        /// Null when the game was not found or the zone's levels have no chests.
        /// </summary>
        public static async Task<ZoneMapPage?> LoadAsync(IEnumerable<uint> placeIds, bool refresh)
        {
            if (FindPak() == null) return null;
            var index = await GetIndex().ConfigureAwait(true);
            // every town / field / dungeon level of the zone, also without chests (e.g. the job shrines)
            var levels = placeIds.Select(id => index.LevelByPlace.TryGetValue((int)id, out var l) ? l : null)
                .Where(l => l != null && index.LevelFiles.ContainsKey(l) && System.Text.RegularExpressions.Regex.IsMatch(l, "^[TFD]_"))
                .Select(l => l!).Distinct().ToList();
            if (levels.Count == 0) return null;

            var page = new ZoneMapPage();
            int n = 0;
            foreach (var level in levels)
            {
                foreach (var chest in index.Chests.TryGetValue(level, out var cs) ? cs : new List<GamePlanPoint>())
                {
                    n++;
                    page.Chests.Add(new MapChest { Number = n.ToString(CultureInfo.InvariantCulture), Item = chest.Item + (chest.IsLocked ? " (locked)" : string.Empty), Key = level + "|" + chest.Label });
                }
            }
            n = 0;
            foreach (var level in levels)
            {
                var first = n;
                n += index.Chests.TryGetValue(level, out var cl) ? cl.Count : 0;
                var plan = await GetPlan(level, first, index, refresh).ConfigureAwait(true);
                if (plan == null) continue;
                page.Plans.Add(plan);
                page.MapFiles.Add(plan.File);
            }
            return page;
        }

        /// <summary>Level name of a place ID (save / live LevelID), once the index is loaded; null otherwise.</summary>
        /// <summary>
        /// Where the game keeps whether a chest / hidden item ("level|label") was taken: the maps (place IDs) of the level
        /// and the slot in their treasure array (the level's chests in label order, then its hidden items).
        /// </summary>
        public static (int[] Places, int Slot, bool Hidden, int ChestCount)? TreasureSlot(string? key)
        {
            if (key == null || _index is not { IsCompletedSuccessfully: true } t) return null;
            int bar = key.IndexOf('|');
            if (bar <= 0) return null;
            string level = key[..bar], label = key[(bar + 1)..];
            var index = t.Result;
            var chests = index.Chests.GetValueOrDefault(level) ?? new List<GamePlanPoint>();
            var places = index.LevelByPlace.Where(p => p.Value == level).Select(p => p.Key).ToArray();
            if (places.Length == 0) return null;
            int i = chests.FindIndex(c => c.Label == label);
            if (i >= 0) return (places, i + 1, false, chests.Count);
            int h = (index.Hidden.GetValueOrDefault(level) ?? new List<GamePlanPoint>()).FindIndex(c => c.Label == label);
            return h >= 0 ? (places, h + 1, true, chests.Count) : null;
        }

        public static string? LevelOfPlace(int placeId) =>
            _index is { IsCompletedSuccessfully: true } t && t.Result.LevelByPlace.TryGetValue(placeId, out var level) ? level : null;

        private static bool _enemyIndexStarted;

        /// <summary>
        /// EnemyIDs (= WeaknessOpen_ index) of the random battles of these places, from the game's tables; null while the
        /// index isn't loaded (then <paramref name="loading"/> completes when it is) or without the game.
        /// </summary>
        public static HashSet<int>? EnemyIdsOfPlaces(IEnumerable<uint> placeIds, out Task? loading)
        {
            loading = null;
            if (_index is { IsCompletedSuccessfully: true } t)
                return placeIds.SelectMany(id => t.Result.EnemiesByPlace.GetValueOrDefault((int)id) ?? new List<int>()).ToHashSet();
            if (_index is { IsCompleted: false })
                loading = _index;
            else if (_index == null && !_enemyIndexStarted)
            {
                _enemyIndexStarted = true; // look for the game only once
                if (FindPak() != null) loading = GetIndex();
            }
            return null;
        }

        private static Task<PlanIndex> GetIndex()
        {
            if (_index == null || _index.IsFaulted)
                _index = Task.Run(LoadIndex);
            return _index;
        }

        private static Task<GamePlanInfo?> GetPlan(string level, int firstNumber, PlanIndex index, bool refresh)
        {
            var key = level + "#" + firstNumber;
            if (refresh)
            {
                Plans.Remove(key);
                TryDelete(Path.Combine(CacheDir, $"{level}_{firstNumber}.json"));
            }
            if (!Plans.TryGetValue(key, out var task) || task.IsFaulted)
                Plans[key] = task = MakePlan(level, firstNumber, index);
            return task;
        }

        private static async Task<GamePlanInfo?> MakePlan(string level, int firstNumber, PlanIndex index)
        {
            Directory.CreateDirectory(CacheDir);
            var metaFile = Path.Combine(CacheDir, $"{level}_{firstNumber}.json");
            var pngFile = Path.Combine(CacheDir, $"{level}_{firstNumber}.png");
            if (File.Exists(metaFile) && File.Exists(pngFile))
            {
                try
                {
                    var cached = JsonSerializer.Deserialize<GamePlanInfo>(File.ReadAllText(metaFile));
                    if (cached != null)
                    {
                        if (cached.Exits == null)
                        {
                            // cached before the exits were read: only they are added, the picture stays
                            cached.Exits = await Task.Run(() => ReadExits(OpenPak(), index, level)).ConfigureAwait(true);
                            try { File.WriteAllText(metaFile, JsonSerializer.Serialize(cached, JsonOptions)); }
                            catch (Exception) { /* read next time again */ }
                        }
                        cached.File = pngFile;
                        return cached;
                    }
                }
                catch (Exception)
                {
                    // regenerate
                }
            }
            var geometry = await Task.Run(() => LevelGeometry.Read(OpenPak(), index, level)).ConfigureAwait(true);
            if (geometry == null) return null;
            var plan = await PlanRenderer.RenderAsync(level, geometry, index, firstNumber, pngFile, OpenPak()).ConfigureAwait(true);
            plan.Level = level;
            plan.Exits = await Task.Run(() => ReadExits(OpenPak(), index, level)).ConfigureAwait(true);
            File.WriteAllText(metaFile, JsonSerializer.Serialize(plan, JsonOptions));
            plan.File = pngFile;
            return plan;
        }

        /// <summary>
        /// The ways out of a level to other towns, fields and dungeons: its LevelTriggers (the map they lead to and the
        /// position of their trigger box). Several triggers of one way out (a wide road) give one exit, in their middle.
        /// </summary>
        internal static List<GamePlanExit> ReadExits(GamePak pak, PlanIndex index, string level)
        {
            var exits = new List<GamePlanExit>();
            try
            {
                if (!index.LevelFiles.TryGetValue(level, out var umap)) return exits;
                var asset = pak.TryRead(umap);
                var exp = pak.TryRead(Path.ChangeExtension(umap, ".uexp"));
                if (asset == null || exp == null) return exits;
                var pkg = new UPackage(asset, exp);
                var transforms = new LevelTransform(pkg);
                var found = new List<(double X, double Y, int Place, string Level)>();
                for (int i = 0; i < pkg.Exports.Count; i++)
                {
                    if (!pkg.ClassName(i).StartsWith("LevelTrigger", StringComparison.Ordinal)) continue;
                    try
                    {
                        var actor = pkg.ReadExport(i);
                        var next = actor["strNextMapName"]?.ToString();
                        if (next == null || next == level || !System.Text.RegularExpressions.Regex.IsMatch(next, "^[TFD]_")) continue;
                        int place = actor["m_nNextMapID"] is JsonValue pv && pv.TryGetValue<int>(out var p) ? p : 0;
                        int box = actor["Trigger"] is JsonValue tv && tv.TryGetValue<int>(out var t) && t > 0 ? t
                            : actor["RootComponent"] is JsonValue rv && rv.TryGetValue<int>(out var r) ? r : 0;
                        if (box <= 0) continue;
                        var at = transforms.World(box - 1, pkg.ReadExport(box - 1));
                        found.Add((at.TX, at.TY, place, next));
                    }
                    catch (Exception)
                    {
                        // skip this trigger
                    }
                }
                foreach (var (x, y, place, next) in found)
                {
                    // joined to an exit to the same map close by
                    var near = exits.FirstOrDefault(e => e.Level == next && Math.Abs(e.X - x) + Math.Abs(e.Y - y) < 1500);
                    if (near != null) continue;
                    var group = found.Where(f => f.Level == next && Math.Abs(f.X - x) + Math.Abs(f.Y - y) < 1500).ToList();
                    exits.Add(new GamePlanExit { X = (float)group.Average(g => g.X), Y = (float)group.Average(g => g.Y), PlaceId = place, Level = next });
                }
            }
            catch (Exception)
            {
                // no exits shown
            }
            return exits;
        }

        /// <summary>The place IDs of a level (LevelTable), once the index is loaded.</summary>
        public static IEnumerable<int> PlacesOfLevel(string level) =>
            _index is { IsCompletedSuccessfully: true } t ? t.Result.LevelByPlace.Where(p => p.Value == level).Select(p => p.Key) : Enumerable.Empty<int>();

        private static void TryDelete(string file)
        {
            try
            {
                if (File.Exists(file)) File.Delete(file);
            }
            catch (Exception)
            {
                // ignore
            }
        }

        // ---- index of the game's tables (levels, chests and their items) ----

        internal class PlanIndex
        {
            public Dictionary<int, string> LevelByPlace { get; set; } = new();
            public Dictionary<string, List<GamePlanPoint>> Chests { get; set; } = new();
            public Dictionary<string, List<GamePlanPoint>> Hidden { get; set; } = new();
            /// <summary>Save points (the "NpcCmn_Saveman" NPC) per level.</summary>
            public Dictionary<string, List<GamePlanPoint>> Saves { get; set; } = new();
            /// <summary>Boss battles per level: the trigger / NPC whose event starts a boss battle; Item = boss name.</summary>
            public Dictionary<string, List<GamePlanPoint>> Bosses { get; set; } = new();
            /// <summary>Every placement of a level (NPCs, triggers, objects): places the party can reach, to find the walkable area.</summary>
            public Dictionary<string, List<GamePlanPoint>> Seeds { get; set; } = new();
            public Dictionary<string, string> LevelFiles { get; set; } = new();
            /// <summary>
            /// Enemies of the random battles of each place (LevelTable ID): their EnemyDB EnemyID, which is the index of
            /// their WeaknessOpen_ entry in the save. Tells apart the enemies that share a name (two "Sand Lizardking I").
            /// </summary>
            public Dictionary<int, List<int>> EnemiesByPlace { get; set; } = new();
            /// <summary>Random battle tables of each place (LevelTable ID), with their story stages and odds.</summary>
            public Dictionary<int, List<EncounterVolume>> EncountersByPlace { get; set; } = new();
            /// <summary><see cref="IndexVersion"/> of the code that built the cached index: an older one is rebuilt.</summary>
            public int Version { get; set; }
            public string Pak { get; set; } = string.Empty;
            public long PakSize { get; set; }
        }

        /// <summary>
        /// One random battle table set of a place (EncountVolumeData). It is used while <see cref="StartFlag"/> is set (0 =
        /// always) and <see cref="EndFlag"/> isn't (0 = never ends): event flags of the save's BitFlag.
        /// </summary>
        internal class EncounterVolume
        {
            public int StartFlag { get; set; }
            public int EndFlag { get; set; }
            /// <summary>Stages in story order: the last one whose border the save's MainProgressPoint reached is used.</summary>
            public List<EncounterStage> Stages { get; set; } = new();
        }

        internal class EncounterStage
        {
            public int Border { get; set; }
            /// <summary>EnemyID → % of the random battles of the stage with that enemy.</summary>
            public Dictionary<int, double> Rates { get; set; } = new();
        }

        /// <summary>How far the save is, for the random battle tables: MainProgressPoint and the BitFlag event flags.</summary>
        internal readonly record struct EncounterProgress(int Points, Func<int, bool> Flag);

        /// <summary>Odds of an enemy in a place: now, and the best of the stages still to come (0 = never again).</summary>
        internal readonly record struct EncounterOdds(double Now, double Later);

        /// <summary>Odds of an enemy in the random battles of a place; null when the index isn't loaded.</summary>
        internal static EncounterOdds? OddsAt(int placeId, int enemyId, EncounterProgress progress)
        {
            if (_index is not { IsCompletedSuccessfully: true } t) return null;
            if (!t.Result.EncountersByPlace.TryGetValue(placeId, out var volumes)) return new EncounterOdds(0, 0);
            double now = 0, later = 0;
            foreach (var volume in volumes)
            {
                if (volume.EndFlag > 0 && progress.Flag(volume.EndFlag)) continue; // over for good
                bool started = volume.StartFlag <= 0 || progress.Flag(volume.StartFlag);
                int current = -1;
                if (started)
                    for (int i = 0; i < volume.Stages.Count; i++)
                        if (volume.Stages[i].Border <= progress.Points) current = i;
                for (int i = 0; i < volume.Stages.Count; i++)
                {
                    double rate = volume.Stages[i].Rates.GetValueOrDefault(enemyId);
                    if (i == current) now = Math.Max(now, rate);
                    else if (i > current) later = Math.Max(later, rate);
                }
            }
            return new EncounterOdds(now, later);
        }

        /// <summary>Every place whose random battles have (or had) this enemy; empty when the index isn't loaded.</summary>
        internal static IEnumerable<int> PlacesOfEnemy(int enemyId) =>
            _index is { IsCompletedSuccessfully: true } t
                ? t.Result.EncountersByPlace.Where(p => p.Value.Any(v => v.Stages.Any(s => s.Rates.ContainsKey(enemyId)))).Select(p => p.Key)
                : Enumerable.Empty<int>();

        private static PlanIndex LoadIndex()
        {
            var pak = OpenPak();
            long size = new FileInfo(pak.Path).Length;
            var file = Path.Combine(CacheDir, "index.json");
            try
            {
                if (File.Exists(file))
                {
                    var cached = JsonSerializer.Deserialize<PlanIndex>(File.ReadAllText(file));
                    if (cached != null && cached.PakSize == size && cached.Version == IndexVersion) return cached;
                }
            }
            catch (Exception)
            {
                // rebuild
            }

            const string root = "Octopath_Traveler/Content/";
            Dictionary<string, JsonObject> Table(string rel) => new UPackage(pak.Read(root + rel + ".uasset"), pak.Read(root + rel + ".uexp")).ReadDataTable();
            string? Str(JsonObject row, string field) => UPackage.Field(row, field) is JsonValue v && v.TryGetValue<string>(out var s) && s != "None" ? s : null;
            float Num(JsonObject row, string field)
            {
                if (UPackage.Field(row, field) is not JsonValue v) return 0;
                try
                {
                    return Convert.ToSingle(v.GetValue<object>(), CultureInfo.InvariantCulture);
                }
                catch (Exception)
                {
                    return 0;
                }
            }

            var text = new Dictionary<string, string>();
            foreach (var (label, row) in Table("GameText/Database/GameTextEN"))
                if (Str(row, "Text") is { } t) text[label] = t.Trim();
            var itemNames = new Dictionary<string, string>();
            foreach (var (label, row) in Table("Item/Database/ItemDB"))
                if (Str(row, "ItemNameID") is { } nameId && text.TryGetValue(nameId, out var name) && name.Length > 0)
                    itemNames[label] = name;
            var objects = Table("Object/Database/ObjectData");
            var placement = Table("Character/Database/PlacementInfoData");

            var index = new PlanIndex { Pak = pak.Path, PakSize = size, Version = IndexVersion };
            var levelTable = Table("Level/Database/LevelTable");
            foreach (var (id, row) in levelTable)
                if (int.TryParse(id, out var placeId) && Str(row, "LevelName") is { } levelName)
                    index.LevelByPlace[placeId] = levelName;

            // Boss battles: an event script (Event/json/<label>) whose battle command (600) uses an encounter of a
            // BossBattle enemy group: EVM (encounter volume) → ENC (encounter) → ENG (group) → enemy → name.
            var volumes = Table("Battle/Database/EncountVolumeData");
            var encounters = Table("Battle/Database/BattleEncounterData");
            var groups = Table("Battle/Database/EnemyGroupData");
            var enemies = Table("Character/Database/EnemyDB");
            string? First(JsonObject row, string arrayField, string field) =>
                UPackage.Field(row, arrayField) is JsonArray a && a.FirstOrDefault() is JsonObject o ? Str(o, field) : null;
            string? BossOfVolume(string evm)
            {
                if (!volumes.TryGetValue(evm, out var vol) || First(vol, "EncounterList", "EncounterName") is not { } enc) return null;
                if (!encounters.TryGetValue(enc, out var encRow) || First(encRow, "Group", "GroupID") is not { } grp) return null;
                if (!groups.TryGetValue(grp, out var grpRow)) return null;
                if (!(UPackage.Field(grpRow, "BossBattle") is JsonValue bb && bb.TryGetValue<bool>(out var isBoss) && isBoss)) return null;
                var ids = UPackage.Field(grpRow, "EnemyID") is JsonArray ea ? ea.Select(e => e?.GetValue<string>()).Where(e => e != null && e != "None").ToList() : new();
                foreach (var id in ids)
                    if (enemies.TryGetValue(id!, out var enemy) && Str(enemy, "DisplayNameID") is { } nameId && text.TryGetValue(nameId, out var name) && name.Length > 0)
                        return name;
                return "?";
            }
            // Random battles of each place: LevelTable → EVM (every story stage) → ENC → ENG → enemy → EnemyID
            IEnumerable<string> Strings(JsonObject row, string arrayField, string? field = null) =>
                UPackage.Field(row, arrayField) is JsonArray a
                    ? a.Select(e => field == null ? (e is JsonValue v && v.TryGetValue<string>(out var s) ? s : null) : e is JsonObject o ? Str(o, field) : null)
                        .Where(s => s != null && s != "None").Select(s => s!)
                    : Enumerable.Empty<string>();
            foreach (var (id, row) in levelTable)
            {
                if (!int.TryParse(id, out var placeId)) continue;
                var ids = new SortedSet<int>();
                foreach (var evm in Strings(row, "EncountVolumeNameList"))
                    if (volumes.TryGetValue(evm, out var vol))
                        foreach (var enc in Strings(vol, "EncounterList", "EncounterName"))
                            if (encounters.TryGetValue(enc, out var encRow))
                                foreach (var grp in Strings(encRow, "Group", "GroupID"))
                                    if (groups.TryGetValue(grp, out var grpRow))
                                        foreach (var enemy in Strings(grpRow, "EnemyID"))
                                            if (enemies.TryGetValue(enemy, out var enemyRow) && Num(enemyRow, "EnemyID") is var n && n > 0)
                                                ids.Add((int)n);
                if (ids.Count > 0) index.EnemiesByPlace[placeId] = ids.ToList();

                // the same with the odds: EVM (event flags) → stages (ProgressBorder) → groups (Appearance weight)
                var volumeList = new List<EncounterVolume>();
                foreach (var evm in Strings(row, "EncountVolumeNameList").Distinct())
                {
                    if (!volumes.TryGetValue(evm, out var vol) || UPackage.Field(vol, "EncounterList") is not JsonArray stageList) continue;
                    var volume = new EncounterVolume { StartFlag = (int)Num(vol, "StartFlag"), EndFlag = (int)Num(vol, "EndFlag") };
                    foreach (var stageRow in stageList.OfType<JsonObject>())
                    {
                        if (Str(stageRow, "EncounterName") is not { } enc || !encounters.TryGetValue(enc, out var encRow)
                            || UPackage.Field(encRow, "Group") is not JsonArray groupList) continue;
                        var stage = new EncounterStage { Border = (int)Num(stageRow, "ProgressBorder") };
                        double total = 0;
                        var weights = new Dictionary<int, double>();
                        foreach (var g in groupList.OfType<JsonObject>())
                        {
                            if (Str(g, "GroupID") is not { } grp || !groups.TryGetValue(grp, out var grpRow)) continue;
                            double weight = Num(g, "Appearance");
                            if (weight <= 0) continue;
                            total += weight;
                            foreach (var enemyId in Strings(grpRow, "EnemyID").Distinct())
                                if (enemies.TryGetValue(enemyId, out var enemyRow) && Num(enemyRow, "EnemyID") is var n && n > 0)
                                    weights[(int)n] = weights.GetValueOrDefault((int)n) + weight;
                        }
                        if (total <= 0) continue;
                        foreach (var (enemyId, weight) in weights)
                            stage.Rates[enemyId] = Math.Round(100 * weight / total, 1);
                        volume.Stages.Add(stage);
                    }
                    if (volume.Stages.Count > 0) volumeList.Add(volume);
                }
                if (volumeList.Count > 0) index.EncountersByPlace[placeId] = volumeList;
            }

            var bossOfEvent = new Dictionary<string, string?>();
            string? BossOfEvent(string label)
            {
                if (bossOfEvent.TryGetValue(label, out var known)) return known;
                string? boss = null;
                var json = pak.TryRead(root + "Event/json/" + label);
                if (json != null)
                {
                    var script = System.Text.Encoding.UTF8.GetString(json);
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(script, "\"cmd\":600,[^\\n]*?\"opt\":\\[\"([^\"]+)\""))
                        if ((boss = BossOfVolume(m.Groups[1].Value)) != null) break;
                }
                return bossOfEvent[label] = boss;
            }
            void AddTo(Dictionary<string, List<GamePlanPoint>> dict, string level, GamePlanPoint point)
            {
                if (!dict.TryGetValue(level, out var list)) dict[level] = list = new List<GamePlanPoint>();
                list.Add(point);
            }

            foreach (var (level, row) in Table("Character/Database/PlacementInfoList"))
            {
                if (UPackage.Field(row, "LabelList") is not JsonArray labels) continue;
                foreach (var label in labels.Select(l => l?.GetValue<string>()).Where(l => l != null).Select(l => l!).OrderBy(l => l, StringComparer.Ordinal))
                {
                    bool chest = label.StartsWith("TrsrBx", StringComparison.Ordinal), hidden = label.StartsWith("HdnPnt", StringComparison.Ordinal);
                    if (!chest && !hidden)
                    {
                        if (!placement.TryGetValue(label, out var np)) continue;
                        float x = Num(np, "SpawnPosX"), y = Num(np, "SpawnPosY"), z = Num(np, "SpawnPosZ");
                        if (x == 0 && y == 0) continue;
                        AddTo(index.Seeds, level, new GamePlanPoint { Label = label, X = x, Y = y, Z = z });
                        if (Str(np, "ActionID") == "NpcCmn_Saveman")
                            AddTo(index.Saves, level, new GamePlanPoint { Label = label, X = x, Y = y, Z = z });
                        foreach (var slot in new[] { "A", "B", "C", "D", "E" })
                        {
                            if (Str(np, "EventLabel_" + slot) is not { } ev || BossOfEvent(ev) is not { } boss) continue;
                            // one marker per boss and place (several triggers often start the same fight)
                            if (index.Bosses.TryGetValue(level, out var known) && known.Any(b => b.Item == boss && Math.Abs(b.X - x) + Math.Abs(b.Y - y) < 1500)) break;
                            AddTo(index.Bosses, level, new GamePlanPoint { Label = label, X = x, Y = y, Z = z, Item = boss });
                            break;
                        }
                        continue;
                    }
                    if (!placement.TryGetValue(label, out var p) || !objects.TryGetValue(label, out var o)) continue;
                    int type = (int)Num(o, "ObjectType");
                    bool money = UPackage.Field(o, "IsMoney") is JsonValue mv && mv.TryGetValue<bool>(out var isMoney) && isMoney;
                    int count = (int)Num(o, "HaveItemCnt");
                    var itemLabel = Str(o, "HaveItemLabel");
                    string item = money ? $"{count} leaves"
                        : itemLabel != null && itemNames.TryGetValue(itemLabel, out var nm) ? (count > 1 ? $"{nm} x{count}" : nm) : "?";
                    var point = new GamePlanPoint { Label = label, X = Num(p, "SpawnPosX"), Y = Num(p, "SpawnPosY"), Z = Num(p, "SpawnPosZ"), Type = type, Item = item };
                    var dict = chest ? index.Chests : index.Hidden;
                    if (!dict.TryGetValue(level, out var list)) dict[level] = list = new List<GamePlanPoint>();
                    if (!list.Any(x => x.Label == label)) list.Add(point);
                }
            }

            foreach (var name in pak.Names)
            {
                if (!name.StartsWith(root + "Level/", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)) continue;
                var level = Path.GetFileNameWithoutExtension(name);
                index.LevelFiles.TryAdd(level, name);
            }

            Directory.CreateDirectory(CacheDir);
            File.WriteAllText(file, JsonSerializer.Serialize(index, JsonOptions));
            return index;
        }
    }

    /// <summary>The floor, cliffs and walls of a level, in world coordinates.</summary>
    enum PlanMeshKind { Cliff, Ground, Floor, Prop, Building, Terrain }

    class LevelGeometry
    {
        public readonly List<(float[] Xs, float[] Ys, float[] Zs, int[] Idx, PlanMeshKind Kind)> Meshes = new();
        public readonly List<(float X, float Y, float Z, float EX, float EY, float EZ, float Yaw)> Walls = new();
        /// <summary>Blocking volumes: footprint (convex, world XY) and height range.</summary>
        public readonly List<(Point[] Poly, float ZMin, float ZMax, (double X, double Y, float Z)[] Verts)> Blockers = new();
        /// <summary>The zone exits (level triggers): centre, half sizes and heading.</summary>
        public readonly List<(float X, float Y, float Z, float EX, float EY, float Yaw)> Exits = new();
        /// <summary>The exits that lead to another town, field or dungeon (not the doors inside the level): the playable area ends there.</summary>
        public readonly List<(float X, float Y, float Z, float EX, float EY, float Yaw)> ZoneExits = new();

        /// <summary>Floor meshes (by their Xs array) of collision pieces switched off: walkable, but they cover nothing.</summary>
        public readonly HashSet<float[]> SoftFloors = new();

        public bool HasEditorGround => Meshes.Any(m => m.Kind == PlanMeshKind.Ground);

        private static readonly string[] WalkableCollision = { "Slope", "_F_Chip", "Stairs", "Cover", "Bridge", "Deck", "Terrain", "_Ground", "_Floor" };
        private static readonly string[] WalkablePieces = { "Scaffold", "Bridge", "Ladder", "Deck", "Plank" };
        // pieces laid on the map editor's ground that you walk on: stairs, ramps, floors, roads, piers (not their sides)
        private static readonly string[] WalkableShapes = { "Stair", "Staire", "Slope", "Floor", "Road", "Pier", "_Room", "_1F", "_2F", "Coliseum_In", "Coliseum_Entrance", "Daiseido_Main", "Pub_Desert_MB" };
        private static readonly string[] NotWalkableParts = { "Side", "Wall", "_wall", "Pole", "Fence", "Pillar", "Foot", "Cupboard" };

        private static bool IsWalkablePiece(string name) =>
            WalkablePieces.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))
            || !name.StartsWith("MrmMD_", StringComparison.Ordinal) // the rooms of the houses, placed apart
               && WalkableShapes.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))
               && !NotWalkableParts.Any(w => name.Contains(w, StringComparison.Ordinal)); // "Side", not the "side" of "Residence"

        public static LevelGeometry? Read(GamePak pak, GamePlans.PlanIndex index, string level)
        {
            if (!index.LevelFiles.TryGetValue(level, out var umap)) return null;
            var asset = pak.TryRead(umap);
            var exp = pak.TryRead(Path.ChangeExtension(umap, ".uexp"));
            if (asset == null || exp == null) return null;
            var pkg = new UPackage(asset, exp);
            var geo = new LevelGeometry();
            var meshCache = new Dictionary<string, (float[] Xs, float[] Ys, float[] Zs, int[] Idx)?>();
            var components = new List<(string Name, string Path, JsonObject Props, int Export)>();
            var transforms = new LevelTransform(pkg);
            var splines = new Dictionary<int, SplineShape>();
            var splineTemplates = new Dictionary<string, SplineTemplate?>();

            for (int i = 0; i < pkg.Exports.Count; i++)
            {
                var cls = pkg.ClassName(i);
                if (cls == "StaticMeshComponent")
                {
                    JsonObject p;
                    try { p = pkg.ReadExport(i); }
                    catch (Exception) { continue; }
                    if (p["StaticMesh"] is not JsonValue meshRef) continue;
                    int mi = meshRef.GetValue<int>();
                    var meshName = pkg.RefName(mi);
                    var path = pkg.ImportPackage(mi);
                    if (path == null || !path.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                    components.Add((meshName, path, p, i));
                }
                else if (cls == "SplineMeshComponent")
                {
                    // a mesh bent along a curve: rope bridges laid out by a blueprint, the meshes of landscape splines
                    try { ReadSplineMesh(pak, pkg, i, components, splines, splineTemplates); }
                    catch (Exception) { /* skip this piece */ }
                }
                else if (cls == "BlockingVolume")
                {
                    try { ReadBlocker(pkg, i, geo, transforms); }
                    catch (Exception) { /* skip this volume */ }
                }
                else if (cls == "BoxComponent" && pkg.Exports[i].Outer > 0 && pkg.ClassName(pkg.Exports[i].Outer - 1) == "LevelTrigger_C")
                {
                    try
                    {
                        var p = pkg.ReadExport(i);
                        var at = transforms.World(i, p);
                        float ex = 32, ey = 32;
                        if (p["BoxExtent"] is JsonArray be) { ex = be[0]!.GetValue<float>(); ey = be[1]!.GetValue<float>(); }
                        var exit = ((float)at.TX, (float)at.TY, (float)at.TZ, (float)(ex * at.SX), (float)(ey * at.SY), (float)at.Yaw);
                        geo.Exits.Add(exit);
                        var next = pkg.ReadExport(pkg.Exports[i].Outer - 1)["strNextMapName"]?.ToString();
                        if (next != null && next != level && System.Text.RegularExpressions.Regex.IsMatch(next, "^[TFD]_")) geo.ZoneExits.Add(exit);
                    }
                    catch (Exception)
                    {
                        // skip this exit
                    }
                }
                else if (cls.EndsWith("_Collision_C", StringComparison.Ordinal))
                {
                    var path = pkg.ImportPackage(pkg.Exports[i].Class);
                    if (path == null || !path.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                    var rel = "Octopath_Traveler/Content/" + path[6..];
                    var bpAsset = pak.TryRead(rel + ".uasset");
                    var bpExp = pak.TryRead(rel + ".uexp");
                    if (bpAsset == null || bpExp == null) continue;
                    // the actor's root position (normally the origin)
                    float ox = 0, oy = 0, oz = 0;
                    try
                    {
                        var actor = pkg.ReadExport(i);
                        if (actor["RootComponent"] is JsonValue root && root.GetValue<int>() is int ri && ri > 0)
                        {
                            var (rx, ry, rz, _, _, _) = Transform(pkg.ReadExport(ri - 1));
                            ox = rx; oy = ry; oz = rz;
                        }
                    }
                    catch (Exception)
                    {
                        // keep the origin
                    }
                    var bp = new UPackage(bpAsset, bpExp);
                    for (int b = 0; b < bp.Exports.Count; b++)
                    {
                        if (bp.ClassName(b) != "BoxComponent") continue;
                        JsonObject props;
                        try { props = bp.ReadExport(b); }
                        catch (Exception) { continue; }
                        if (props["RelativeLocation"] == null) continue;
                        var (bx, by, bz, yaw, sx, sy) = Transform(props);
                        float ex = 32, ey = 32, ez = 32, sz = props["RelativeScale3D"] is JsonArray s3 ? s3[2]!.GetValue<float>() : 1;
                        if (props["BoxExtent"] is JsonArray be) { ex = be[0]!.GetValue<float>(); ey = be[1]!.GetValue<float>(); ez = be[2]!.GetValue<float>(); }
                        geo.Walls.Add((ox + bx, oy + by, oz + bz, ex * sx, ey * sy, ez * Math.Abs(sz), yaw));
                    }
                }
            }

            // The map editor's floor (fields, towns, dungeons); interiors are built from individual pieces instead
            bool editorGround = components.Any(p => p.Name.StartsWith("KSMapEditorBP", StringComparison.Ordinal) && p.Name.Contains("_Ground"));
            foreach (var (name, path, p, export) in components)
            {
                PlanMeshKind kind;
                bool softPiece = false;
                if (name.StartsWith("KSMapEditorBP", StringComparison.Ordinal))
                {
                    if (name.Contains("_Ground")) kind = PlanMeshKind.Ground;
                    else if (name.Contains("_Cliff")) kind = PlanMeshKind.Cliff;
                    else continue;
                }
                else if (name.StartsWith("MbdMD_", StringComparison.Ordinal) && !name.Contains("Dodai"))
                    kind = PlanMeshKind.Building;
                else if (name.StartsWith("Co_", StringComparison.Ordinal))
                {
                    // invisible collision pieces of the map editor: slopes / stairs / bridges joining floors, or fences and walls
                    kind = WalkableCollision.Any(w => name.Contains(w, StringComparison.Ordinal)) ? PlanMeshKind.Floor : PlanMeshKind.Prop;
                    // one switched off in the level: a fence is nothing; a floor still tells where the floor is (the visible
                    // piece with the real collision is not read) but it covers nothing under it (the roof of a hidden path)
                    if (p["BodyInstance"] is JsonObject body && (body["CollisionEnabled"]?.ToString() == "ECollisionEnabled::NoCollision"
                        || body["CollisionProfileName"]?.ToString() == "NoCollision"))
                    {
                        if (kind == PlanMeshKind.Prop) continue;
                        softPiece = true;
                    }
                }
                else if (IsWalkablePiece(name) && !(editorGround && name.Contains("_Room", StringComparison.Ordinal))) // a room shell only in an interior
                    kind = PlanMeshKind.Floor; // bridges, scaffolds, ladders, decks, stairs, ramps you walk on
                else if (editorGround)
                    continue;
                else if (name.Contains("Floor") || name.Contains("Carpet") || name.Contains("Ground") || name.Contains("Stair"))
                    kind = PlanMeshKind.Floor;
                else
                    kind = PlanMeshKind.Prop;

                splines.TryGetValue(export, out var spline);
                bool deckPiece = kind == PlanMeshKind.Floor && spline == null && name.Contains("Bridge", StringComparison.OrdinalIgnoreCase);
                var cacheKey = deckPiece ? path + "|deck" : path;
                if (!meshCache.TryGetValue(cacheKey, out var mesh))
                {
                    if (!meshCache.TryGetValue(path, out mesh))
                    {
                        var data = pak.TryRead("Octopath_Traveler/Content/" + path[6..] + ".uexp");
                        meshCache[path] = mesh = data == null ? null : MeshReader.Read(data);
                    }
                    if (deckPiece && mesh != null) meshCache[cacheKey] = mesh = FlattenDeck(mesh.Value);
                }
                if (mesh == null) continue;
                if (spline != null)
                {
                    // a bridge you walk on: its deck as one strip; anything else bent as it is
                    mesh = (kind == PlanMeshKind.Floor ? spline.Deck(mesh.Value) : null) ?? spline.Bend(mesh.Value);
                    if (mesh == null) continue;
                }
                // world placement: pieces laid out by a blueprint (decks, bridges) are relative to the blueprint's root
                var place = transforms.World(export, p);
                var (mx, my, mz, idx) = mesh.Value;
                // tiny props (cups, bottles) only clutter the plan
                if (kind == PlanMeshKind.Prop && (mx.Max() - mx.Min()) * Math.Abs(place.SX) < 60 && (my.Max() - my.Min()) * Math.Abs(place.SY) < 60) continue;
                var xs = new float[mx.Length]; var ys = new float[mx.Length]; var zs = new float[mx.Length];
                for (int v = 0; v < mx.Length; v++)
                {
                    var (x, y, z) = place.Apply(mx[v], my[v], mz[v]);
                    xs[v] = (float)x; ys[v] = (float)y; zs[v] = (float)z;
                }
                geo.Meshes.Add((xs, ys, zs, idx, kind));
                if (softPiece) geo.SoftFloors.Add(xs);
            }
            // the sculpted terrain (the grass of the fields): walkable ground like the map editor's
            foreach (var (xs, ys, zs, idx) in LandscapeReader.Read(pkg, transforms))
                geo.Meshes.Add((xs, ys, zs, idx, PlanMeshKind.Terrain));
            // painted foliage that blocks the way (forest clumps, trees, logs), not the grass and flowers
            foreach (var (name, path, props, instances) in LandscapeReader.ReadFoliage(pkg, transforms))
            {
                if (!FoliageBlocks(name, props)) continue;
                if (!meshCache.TryGetValue(path, out var mesh))
                {
                    var data = pak.TryRead("Octopath_Traveler/Content/" + path[6..] + ".uexp");
                    meshCache[path] = mesh = data == null ? null : MeshReader.Read(data);
                }
                if (mesh == null) continue;
                var (mx, my, mz, idx) = mesh.Value;
                foreach (var place in instances)
                {
                    var xs = new float[mx.Length]; var ys = new float[mx.Length]; var zs = new float[mx.Length];
                    for (int v = 0; v < mx.Length; v++)
                    {
                        var (x, y, z) = place(mx[v], my[v], mz[v]);
                        xs[v] = (float)x; ys[v] = (float)y; zs[v] = (float)z;
                    }
                    geo.Meshes.Add((xs, ys, zs, idx, PlanMeshKind.Prop));
                }
            }
            return geo.Meshes.Any(m => m.Kind is PlanMeshKind.Ground or PlanMeshKind.Floor or PlanMeshKind.Prop or PlanMeshKind.Terrain) ? geo : null;
        }

        /// <summary>The spline mesh template of a blueprint (its mesh and its default properties).</summary>
        private sealed record SplineTemplate(string Name, string? MeshName, string? MeshPath, JsonObject Props);

        /// <summary>
        /// A SplineMeshComponent of the level: its mesh comes from the component or, for one a blueprint's construction
        /// script adds (rope bridges), from the blueprint's template; the curve from both (the level's values win).
        /// </summary>
        private static void ReadSplineMesh(GamePak pak, UPackage pkg, int i, List<(string Name, string Path, JsonObject Props, int Export)> components,
            Dictionary<int, SplineShape> splines, Dictionary<string, SplineTemplate?> templates)
        {
            var p = pkg.ReadExport(i);
            SplineTemplate? template = null;
            int outer = pkg.Exports[i].Outer;
            if (outer > 0 && pkg.ImportPackage(pkg.Exports[outer - 1].Class) is { } classPath && classPath.StartsWith("/Game/", StringComparison.Ordinal))
            {
                var key = classPath + "|" + pkg.Exports[i].Name;
                if (!templates.TryGetValue(key, out template)) templates[key] = template = ReadSplineTemplate(pak, classPath, pkg.Exports[i].Name);
            }
            string? meshName = null, path = null;
            if (p["StaticMesh"] is JsonValue meshRef && meshRef.GetValue<int>() is int mi && mi != 0)
            {
                meshName = pkg.RefName(mi);
                path = pkg.ImportPackage(mi);
            }
            else if (template != null)
            {
                meshName = template.MeshName;
                path = template.MeshPath;
            }
            if (meshName == null || path == null || !path.StartsWith("/Game/", StringComparison.Ordinal)) return;
            if (meshName.StartsWith("Fx", StringComparison.Ordinal)) return; // effects (light paths), not ground
            var shape = SplineShape.From(p, template?.Props);
            // a piece hanging down steeper than you can walk (a broken rope bridge) leads nowhere
            double run = Math.Sqrt(Math.Pow(shape.P1[0] - shape.P0[0], 2) + Math.Pow(shape.P1[1] - shape.P0[1], 2));
            if (Math.Abs(shape.P1[2] - shape.P0[2]) > run) return;
            splines[i] = shape;
            components.Add((meshName, path, p, i));
        }

        private static SplineTemplate? ReadSplineTemplate(GamePak pak, string classPath, string componentName)
        {
            var rel = "Octopath_Traveler/Content/" + classPath[6..];
            var bpAsset = pak.TryRead(rel + ".uasset");
            var bpExp = pak.TryRead(rel + ".uexp");
            if (bpAsset == null || bpExp == null) return null;
            var bp = new UPackage(bpAsset, bpExp);
            var found = new List<SplineTemplate>();
            for (int b = 0; b < bp.Exports.Count; b++)
            {
                if (bp.ClassName(b) != "SplineMeshComponent") continue;
                JsonObject props;
                try { props = bp.ReadExport(b); }
                catch (Exception) { continue; }
                string? meshName = null, meshPath = null;
                if (props["StaticMesh"] is JsonValue mr && mr.GetValue<int>() is int mi && mi != 0)
                {
                    meshName = bp.RefName(mi);
                    meshPath = bp.ImportPackage(mi);
                }
                found.Add(new SplineTemplate(bp.Exports[b].Name, meshName, meshPath, props));
            }
            // the construction script's template is named after the component (SplineMesh1_GEN_VARIABLE)
            return found.FirstOrDefault(t => t.Name.StartsWith(componentName, StringComparison.Ordinal))
                ?? (found.Count == 1 ? found[0] : null);
        }

        /// <summary>
        /// The curve a spline mesh is bent along (UE4's FSplineMeshParams): a cubic Hermite from StartPos to EndPos.
        /// The mesh's extent along the forward axis is mapped onto the curve; its cross-section follows the curve's
        /// heading, the up direction and the roll, scaled.
        /// </summary>
        private sealed class SplineShape
        {
            public double[] P0 = { 0, 0, 0 }, T0 = { 100, 0, 0 }, P1 = { 100, 0, 0 }, T1 = { 100, 0, 0 }, Up = { 0, 0, 1 };
            public double[] S0 = { 1, 1 }, S1 = { 1, 1 };
            public double R0, R1;
            public int Axis; // 0 X, 1 Y, 2 Z

            public static SplineShape From(JsonObject props, JsonObject? template)
            {
                var s = new SplineShape();
                JsonNode? Get(string name) => props[name] ?? template?[name];
                JsonNode? Param(string name) => (props["SplineParams"] as JsonObject)?[name] ?? (template?["SplineParams"] as JsonObject)?[name];
                static double[]? Vec(JsonNode? n, int count) =>
                    n is JsonArray a && a.Count >= count ? Enumerable.Range(0, count).Select(k => (double)a[k]!.GetValue<float>()).ToArray() : null;
                s.P0 = Vec(Param("StartPos"), 3) ?? s.P0;
                s.T0 = Vec(Param("StartTangent"), 3) ?? s.T0;
                s.P1 = Vec(Param("EndPos"), 3) ?? s.P1;
                s.T1 = Vec(Param("EndTangent"), 3) ?? s.T1;
                s.S0 = Vec(Param("StartScale"), 2) ?? s.S0;
                s.S1 = Vec(Param("EndScale"), 2) ?? s.S1;
                if (Param("StartRoll") is JsonValue r0) s.R0 = r0.GetValue<float>();
                if (Param("EndRoll") is JsonValue r1) s.R1 = r1.GetValue<float>();
                s.Up = Vec(Get("SplineUpDir"), 3) ?? s.Up;
                s.Axis = Get("ForwardAxis")?.ToString() switch { "ESplineMeshAxis::Y" => 1, "ESplineMeshAxis::Z" => 2, _ => 0 };
                return s;
            }

            /// <summary>
            /// The curve's frame at <paramref name="t"/> (0..1): its point, and where the mesh's two cross-section axes go
            /// (in UE4's order: the first of X/Y/Z that isn't the forward axis, then the other), scale included.
            /// </summary>
            private (double[] Pos, double[] A, double[] B) Frame(double t)
            {
                double t2 = t * t, t3 = t2 * t;
                double h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
                double d00 = 6 * t2 - 6 * t, d10 = 3 * t2 - 4 * t + 1, d01 = -6 * t2 + 6 * t, d11 = 3 * t2 - 2 * t;
                var pos = new double[3]; var dir = new double[3];
                for (int k = 0; k < 3; k++)
                {
                    pos[k] = h00 * P0[k] + h10 * T0[k] + h01 * P1[k] + h11 * T1[k];
                    dir[k] = d00 * P0[k] + d10 * T0[k] + d01 * P1[k] + d11 * T1[k];
                }
                if (Norm(dir) < 1e-6) dir = new[] { P1[0] - P0[0], P1[1] - P0[1], P1[2] - P0[2] };
                dir = Unit(dir);
                var baseX = Unit(Cross(Up, dir));
                if (Norm(baseX) < 1e-6) baseX = Unit(Cross(new double[] { 0, 1, 0 }, dir));
                var baseY = Unit(Cross(dir, baseX));
                double roll = R0 + (R1 - R0) * t, c = Math.Cos(roll), sn = Math.Sin(roll);
                double scaleX = S0[0] + (S1[0] - S0[0]) * t, scaleY = S0[1] + (S1[1] - S0[1]) * t;
                var xVec = new double[3]; var yVec = new double[3];
                for (int k = 0; k < 3; k++)
                {
                    xVec[k] = (c * baseX[k] - sn * baseY[k]) * scaleX;
                    yVec[k] = (c * baseY[k] + sn * baseX[k]) * scaleY;
                }
                // forward X: Y → X vector, Z → Y vector; forward Y: X → Y vector, Z → X vector; forward Z: X → X vector, Y → Y vector
                return Axis == 1 ? (pos, yVec, xVec) : (pos, xVec, yVec);
            }

            /// <summary>The mesh's axes: along the curve, then the two of the cross-section (the order of <see cref="Frame"/>).</summary>
            private (float[] Along, float[] A, float[] B) Axes(float[] xs, float[] ys, float[] zs) =>
                Axis switch { 1 => (ys, xs, zs), 2 => (zs, xs, ys), _ => (xs, ys, zs) };

            /// <summary>The mesh bent along the curve, in the component's space.</summary>
            public (float[] Xs, float[] Ys, float[] Zs, int[] Idx)? Bend((float[] Xs, float[] Ys, float[] Zs, int[] Idx) mesh)
            {
                var (xs, ys, zs, idx) = mesh;
                if (xs.Length == 0) return null;
                var (along, ca, cb) = Axes(xs, ys, zs);
                float min = along.Min(), max = along.Max();
                if (max - min < 1e-3) return null;
                var ox = new float[xs.Length]; var oy = new float[xs.Length]; var oz = new float[xs.Length];
                for (int v = 0; v < xs.Length; v++)
                {
                    var (pos, ua, ub) = Frame((along[v] - min) / (max - min));
                    ox[v] = (float)(pos[0] + ca[v] * ua[0] + cb[v] * ub[0]);
                    oy[v] = (float)(pos[1] + ca[v] * ua[1] + cb[v] * ub[1]);
                    oz[v] = (float)(pos[2] + ca[v] * ua[2] + cb[v] * ub[2]);
                }
                return (ox, oy, oz, idx);
            }

            /// <summary>
            /// The walking surface of a bent bridge: its planks (separate, with gaps between them, and rails and
            /// posts around them) become one continuous strip at the planks' height and width, bent along the curve.
            /// Null when the mesh has no clear deck.
            /// </summary>
            public (float[] Xs, float[] Ys, float[] Zs, int[] Idx)? Deck((float[] Xs, float[] Ys, float[] Zs, int[] Idx) mesh)
            {
                var (xs, ys, zs, idx) = mesh;
                if (xs.Length == 0) return null;
                var (along, crossA, crossB) = Axes(xs, ys, zs);
                float lo = along.Min(), hi = along.Max();
                if (hi - lo < 1e-3) return null;
                // which cross-section axis ends up upright (half way along the curve)
                var (_, fa, fb) = Frame(0.5);
                bool upIsB = Math.Abs(fb[2]) / (Norm(fb) + 1e-9) > Math.Abs(fa[2]) / (Norm(fa) + 1e-9);
                var height = upIsB ? crossB : crossA;
                var width = upIsB ? crossA : crossB;
                // the planks' height: the upward faces (bins of 10, weighted by area), as for the small bridge pieces
                var bins = new Dictionary<int, double>();
                var faces = new List<(int T, float H, double Area)>();
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                    float ua = along[b] - along[a], uw = width[b] - width[a], uh = height[b] - height[a];
                    float va = along[c] - along[a], vw = width[c] - width[a], vh = height[c] - height[a];
                    float nh = ua * vw - uw * va, na = uw * vh - uh * vw, nw = uh * va - ua * vh;
                    float len = (float)Math.Sqrt(nh * nh + na * na + nw * nw);
                    if (len < 1e-3 || Math.Abs(nh) < 0.6f * len) continue;
                    float hc = (height[a] + height[b] + height[c]) / 3;
                    double area = Math.Abs(nh) / 2;
                    faces.Add((t, hc, area));
                    int bin = (int)Math.Round(hc / 10);
                    bins[bin] = bins.GetValueOrDefault(bin) + area;
                }
                if (faces.Count == 0) return null;
                float mode = bins.OrderByDescending(b => b.Value).First().Key * 10f;
                double sum = 0, weight = 0;
                float wMin = float.MaxValue, wMax = float.MinValue;
                foreach (var (t, h, area) in faces)
                {
                    if (Math.Abs(h - mode) > 30) continue;
                    sum += h * area; weight += area;
                    for (int k = 0; k < 3; k++) { wMin = Math.Min(wMin, width[idx[t + k]]); wMax = Math.Max(wMax, width[idx[t + k]]); }
                }
                if (weight <= 0 || wMax - wMin < 40) return null;
                float deck = (float)(sum / weight);
                // the strip: pairs of vertices every ~50 units along the curve
                int n = Math.Max(4, (int)Math.Ceiling((hi - lo) / 50));
                var sx = new float[2 * (n + 1)]; var sy = new float[sx.Length]; var sz = new float[sx.Length];
                var tri = new List<int>();
                for (int s = 0; s <= n; s++)
                {
                    float f = lo + (hi - lo) * s / n;
                    for (int e = 0; e < 2; e++)
                    {
                        float w = e == 0 ? wMin : wMax;
                        float a = upIsB ? w : deck, b = upIsB ? deck : w;
                        int v = 2 * s + e;
                        (sx[v], sy[v], sz[v]) = Axis switch { 1 => (a, f, b), 2 => (a, b, f), _ => (f, a, b) };
                    }
                    if (s > 0) tri.AddRange(new[] { 2 * s - 2, 2 * s - 1, 2 * s, 2 * s - 1, 2 * s + 1, 2 * s });
                }
                return Bend((sx, sy, sz, tri.ToArray()));
            }

            private static double Norm(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            private static double[] Unit(double[] v) { double n = Norm(v); return n < 1e-9 ? new double[3] : new[] { v[0] / n, v[1] / n, v[2] / n }; }
            private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        /// <summary>Foliage the party can't walk through: it collides, and it isn't grass or flowers.</summary>
        internal static bool FoliageBlocks(string name, JsonObject props)
        {
            if (name.Contains("Grass", StringComparison.OrdinalIgnoreCase) || name.Contains("Flower", StringComparison.OrdinalIgnoreCase)) return false;
            var profile = props["BodyInstance"]?["CollisionProfileName"]?.GetValue<string>();
            return profile is not ("NoCollision" or "OverlapAll" or "OverlapAllDynamic");
        }

        /// <summary>
        /// The planks of a small bridge piece (rope bridges are laid out from many) sit at uneven heights, more than a
        /// step apart: the deck is levelled to the planks' average height so the path can cross it. Large pieces
        /// (arched bridges in one mesh) keep their shape.
        /// </summary>
        private static (float[] Xs, float[] Ys, float[] Zs, int[] Idx) FlattenDeck((float[] Xs, float[] Ys, float[] Zs, int[] Idx) mesh)
        {
            var (xs, ys, zs, idx) = mesh;
            if (xs.Length == 0 || Math.Max(xs.Max() - xs.Min(), ys.Max() - ys.Min()) > 420) return mesh;
            // upward faces by height (bins of 10), weighted by their area seen from above
            var bins = new Dictionary<int, double>();
            var faces = new List<(float Z, double Area)>();
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                float ux = xs[b] - xs[a], uy = ys[b] - ys[a], uz = zs[b] - zs[a];
                float vx = xs[c] - xs[a], vy = ys[c] - ys[a], vz = zs[c] - zs[a];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                float len = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len < 1e-3 || Math.Abs(nz) < 0.6f * len) continue;
                float zc = (zs[a] + zs[b] + zs[c]) / 3;
                double area = Math.Abs(nz) / 2;
                faces.Add((zc, area));
                int bin = (int)Math.Round(zc / 10);
                bins[bin] = bins.GetValueOrDefault(bin) + area;
            }
            if (faces.Count == 0) return mesh;
            float mode = bins.OrderByDescending(b => b.Value).First().Key * 10f;
            float lo = mode - 60, hi = mode + 60;
            double sum = 0, weight = 0;
            foreach (var (z, area) in faces)
                if (z >= lo && z <= hi) { sum += z * area; weight += area; }
            if (weight <= 0) return mesh;
            float deck = (float)(sum / weight);
            var flat = (float[])zs.Clone();
            for (int v = 0; v < flat.Length; v++)
                if (flat[v] >= lo && flat[v] <= hi) flat[v] = deck;
            return (xs, ys, flat, idx);
        }

        /// <summary>A BlockingVolume: its brush component's transform applied to the convex hulls of its body setup.</summary>
        private static void ReadBlocker(UPackage pkg, int i, LevelGeometry geo, LevelTransform transforms)
        {
            var actor = pkg.ReadExport(i);
            if (actor["BrushComponent"] is not JsonValue bc || bc.GetValue<int>() is not (> 0 and var bci)) return;
            var comp = pkg.ReadExport(bci - 1);
            if (comp["BrushBodySetup"] is not JsonValue bs || bs.GetValue<int>() is not (> 0 and var bsi)) return;
            var body = pkg.ReadExport(bsi - 1);
            // the whole rotation: a volume stood on end (pitched 90°) is a wall along a bridge, not a lid over it
            var place = transforms.World(bci - 1, comp);
            if (body["AggGeom"] is not JsonObject agg || agg["ConvexElems"] is not JsonArray elems) return;
            foreach (var elem in elems.OfType<JsonObject>())
            {
                if (elem["VertexData"] is not JsonArray verts || verts.Count < 3) continue;
                var pts = new List<Point>();
                var world = new List<(double X, double Y, float Z)>();
                float zMin = float.MaxValue, zMax = float.MinValue;
                foreach (var v in verts.OfType<JsonArray>())
                {
                    var (wx, wy, wz) = place.Apply(v[0]!.GetValue<float>(), v[1]!.GetValue<float>(), v[2]!.GetValue<float>());
                    float z = (float)wz;
                    var at = new Point(wx, wy);
                    pts.Add(at);
                    world.Add((at.X, at.Y, z));
                    zMin = Math.Min(zMin, z);
                    zMax = Math.Max(zMax, z);
                }
                geo.Blockers.Add((ConvexHull(pts), zMin, zMax, world.Distinct().Take(24).ToArray()));
            }
        }

        private static Point[] ConvexHull(List<Point> points)
        {
            var p = points.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
            if (p.Count < 3) return p.ToArray();
            double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var hull = new List<Point>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                foreach (var q in pass == 0 ? p : Enumerable.Reverse(p))
                {
                    while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], q) <= 0) hull.RemoveAt(hull.Count - 1);
                    hull.Add(q);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull.ToArray();
        }

        private static (float X, float Y, float Z, float Yaw, float SX, float SY) Transform(JsonObject props)
        {
            float x = 0, y = 0, z = 0, yaw = 0, sx = 1, sy = 1;
            if (props["RelativeLocation"] is JsonArray l) { x = l[0]!.GetValue<float>(); y = l[1]!.GetValue<float>(); z = l[2]!.GetValue<float>(); }
            if (props["RelativeRotation"] is JsonArray r) yaw = r[1]!.GetValue<float>();
            if (props["RelativeScale3D"] is JsonArray s) { sx = s[0]!.GetValue<float>(); sy = s[1]!.GetValue<float>(); }
            return (x, y, z, yaw, sx, sy);
        }
    }

    /// <summary>Finds the LOD0 position and index buffers of a cooked static mesh (.uexp).</summary>
    static class MeshReader
    {
        public static (float[] Xs, float[] Ys, float[] Zs, int[] Idx)? Read(byte[] b)
        {
            int I(int o) => BitConverter.ToInt32(b, o);
            for (int o = 0; o + 16 < b.Length; o++)
            {
                // FPositionVertexBuffer: stride 12, count, then the bulk array (element size 12, count)
                if (I(o) != 12 || I(o + 8) != 12 || I(o + 4) != I(o + 12) || I(o + 4) <= 2 || I(o + 4) > 5_000_000) continue;
                int n = I(o + 4), p = o + 16;
                if (p + n * 12 > b.Length) continue;
                var xs = new float[n]; var ys = new float[n]; var zs = new float[n];
                for (int i = 0; i < n; i++)
                {
                    xs[i] = BitConverter.ToSingle(b, p + i * 12);
                    ys[i] = BitConverter.ToSingle(b, p + i * 12 + 4);
                    zs[i] = BitConverter.ToSingle(b, p + i * 12 + 8);
                }
                // FRawStaticIndexBuffer: 32-bit flag, bulk array of bytes
                for (int q = p + n * 12; q + 12 < b.Length; q++)
                {
                    int is32 = I(q), es = I(q + 4), cnt = I(q + 8);
                    if (!((is32 == 0 || is32 == 1) && es == 1 && cnt > 0 && cnt % (is32 == 1 ? 12 : 6) == 0 && q + 12 + cnt <= b.Length)) continue;
                    int stride = is32 == 1 ? 4 : 2, k = cnt / stride, max = 0;
                    var idx = new int[k];
                    bool ok = true;
                    for (int i = 0; i < k && ok; i++)
                    {
                        int x = stride == 4 ? I(q + 12 + i * 4) : BitConverter.ToUInt16(b, q + 12 + i * 2);
                        if (x >= n) ok = false;
                        max = Math.Max(max, x);
                        idx[i] = x;
                    }
                    if (ok && max > n / 2) return (xs, ys, zs, idx);
                }
                return null;
            }
            return null;
        }
    }

    /// <summary>Draws a level plan to a PNG (must run on the UI thread).</summary>
    static class PlanRenderer
    {
        private static Brush Frozen(byte r, byte g, byte b, byte a = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>The detailed top view (floor, buildings, props, walls) around the given points.</summary>
        private static GamePlanInfo RenderDetailed(LevelGeometry geo, List<GamePlanPoint> chests, List<GamePlanPoint> hidden, string pngFile)
        {
            bool IsFloor(PlanMeshKind k) => k is PlanMeshKind.Ground or PlanMeshKind.Floor or PlanMeshKind.Terrain;
            // keep only the walls next to the floor (the collision blueprint also outlines unreachable backdrop areas)
            var groundCells = new HashSet<(int, int)>();
            foreach (var m in geo.Meshes.Where(m => IsFloor(m.Kind)))
                for (int i = 0; i + 2 < m.Idx.Length; i += 3)
                {
                    int a = m.Idx[i], b = m.Idx[i + 1], c = m.Idx[i + 2];
                    float x0 = Math.Min(m.Xs[a], Math.Min(m.Xs[b], m.Xs[c])), x1 = Math.Max(m.Xs[a], Math.Max(m.Xs[b], m.Xs[c]));
                    float y0 = Math.Min(m.Ys[a], Math.Min(m.Ys[b], m.Ys[c])), y1 = Math.Max(m.Ys[a], Math.Max(m.Ys[b], m.Ys[c]));
                    for (int cx = (int)Math.Floor(x0 / 100); cx <= (int)Math.Floor(x1 / 100); cx++)
                    for (int cy = (int)Math.Floor(y0 / 100); cy <= (int)Math.Floor(y1 / 100); cy++)
                        groundCells.Add((cx, cy));
                }
            bool NearGround(float x, float y)
            {
                int cx = (int)Math.Floor(x / 100), cy = (int)Math.Floor(y / 100);
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    if (groundCells.Contains((cx + dx, cy + dy))) return true;
                return false;
            }
            var walls = geo.Walls.Where(w => NearGround(w.X, w.Y)).ToList();

            // the area worth showing: walls + chests + hidden items (the editor's ground includes far backdrop);
            // interiors (no editor ground) show all their floor pieces
            var xsKey = walls.Select(w => w.X).Concat(chests.Select(c => c.X)).Concat(hidden.Select(h => h.X)).ToList();
            var ysKey = walls.Select(w => w.Y).Concat(chests.Select(c => c.Y)).Concat(hidden.Select(h => h.Y)).ToList();
            if (!geo.HasEditorGround)
            {
                foreach (var m in geo.Meshes.Where(m => m.Kind == PlanMeshKind.Floor && NearPoints(m)))
                {
                    xsKey.Add(m.Xs.Min()); xsKey.Add(m.Xs.Max()); ysKey.Add(m.Ys.Min()); ysKey.Add(m.Ys.Max());
                }
            }
            bool NearPoints(in (float[] Xs, float[] Ys, float[] Zs, int[] Idx, PlanMeshKind Kind) m)
            {
                float x0 = m.Xs.Min() - 1500, x1 = m.Xs.Max() + 1500, y0 = m.Ys.Min() - 1500, y1 = m.Ys.Max() + 1500;
                return chests.Concat(hidden).Any(p => p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1);
            }
            if (xsKey.Count == 0)
                foreach (var m in geo.Meshes) { xsKey.Add(m.Xs.Min()); xsKey.Add(m.Xs.Max()); ysKey.Add(m.Ys.Min()); ysKey.Add(m.Ys.Max()); }
            // generous margin: the map can be panned, and entrances / corridors around the chests matter
            float minX = xsKey.Min() - 1500, maxX = xsKey.Max() + 1500, minY = ysKey.Min() - 1500, maxY = ysKey.Max() + 1500;
            // clamp to the floor actually present (when that leaves the chests inside)
            var floors = geo.Meshes.Where(m => IsFloor(m.Kind)).ToList();
            if (floors.Count > 0 && chests.Count > 0)
            {
                float gMinX = floors.Min(m => m.Xs.Min()) - 200, gMaxX = floors.Max(m => m.Xs.Max()) + 200;
                float gMinY = floors.Min(m => m.Ys.Min()) - 200, gMaxY = floors.Max(m => m.Ys.Max()) + 200;
                float cMinX = chests.Min(c => c.X) - 100, cMaxX = chests.Max(c => c.X) + 100, cMinY = chests.Min(c => c.Y) - 100, cMaxY = chests.Max(c => c.Y) + 100;
                minX = Math.Max(minX, Math.Min(gMinX, cMinX)); maxX = Math.Min(maxX, Math.Max(gMaxX, cMaxX));
                minY = Math.Max(minY, Math.Min(gMinY, cMinY)); maxY = Math.Min(maxY, Math.Max(gMaxY, cMaxY));
            }
            if (maxX - minX < 600) { float mid = (minX + maxX) / 2; minX = mid - 300; maxX = mid + 300; }
            if (maxY - minY < 600) { float mid = (minY + maxY) / 2; minY = mid - 300; maxY = mid + 300; }

            double dim = Math.Max(maxX - minX, maxY - minY);
            double scale = Math.Min(0.3, 3000 / dim); // sharp when zoomed in
            const double margin = 24;
            var info = new GamePlanInfo
            {
                MinX = minX, MaxX = maxX, MinY = minY, MaxY = maxY, Scale = scale, Margin = margin,
                Width = (int)Math.Ceiling((maxY - minY) * scale + margin * 2),
                Height = (int)Math.Ceiling((maxX - minX) * scale + margin * 2),
            };

            var floorZ = floors.SelectMany(m => m.Zs).DefaultIfEmpty(0).ToList();
            float zMin = floorZ.Min(), zMax = floorZ.Max();

            var floor = new DrawingVisual();
            RenderOptions.SetEdgeMode(floor, EdgeMode.Aliased);
            using (var dc = floor.RenderOpen())
            {
                dc.DrawRectangle(Frozen(0x22, 0x25, 0x2D), null, new Rect(0, 0, info.Width, info.Height));
                // 12 height bands per kind, one geometry each; drawn bottom to top
                const int bands = 12;
                foreach (var kind in new[] { PlanMeshKind.Terrain, PlanMeshKind.Cliff, PlanMeshKind.Ground, PlanMeshKind.Floor, PlanMeshKind.Prop, PlanMeshKind.Building })
                {
                    var geometries = new StreamGeometry[bands];
                    var contexts = new StreamGeometryContext[bands];
                    for (int k = 0; k < bands; k++) { geometries[k] = new StreamGeometry(); contexts[k] = geometries[k].Open(); }
                    foreach (var m in geo.Meshes.Where(m => m.Kind == kind))
                    {
                        // whole mesh outside the picture: skip
                        if (m.Xs.Max() < minX || m.Xs.Min() > maxX || m.Ys.Max() < minY || m.Ys.Min() > maxY) continue;
                        for (int i = 0; i + 2 < m.Idx.Length; i += 3)
                        {
                            int a = m.Idx[i], b = m.Idx[i + 1], c = m.Idx[i + 2];
                            // top-down: skip vertical faces
                            float cross = (m.Xs[b] - m.Xs[a]) * (m.Ys[c] - m.Ys[a]) - (m.Ys[b] - m.Ys[a]) * (m.Xs[c] - m.Xs[a]);
                            if (Math.Abs(cross) < 1) continue;
                            float z = (m.Zs[a] + m.Zs[b] + m.Zs[c]) / 3;
                            int band = Math.Clamp((int)((z - zMin) / Math.Max(1, zMax - zMin) * bands), 0, bands - 1);
                            var ctx = contexts[band];
                            ctx.BeginFigure(info.ToPixel(m.Xs[a], m.Ys[a]), true, true);
                            ctx.LineTo(info.ToPixel(m.Xs[b], m.Ys[b]), false, false);
                            ctx.LineTo(info.ToPixel(m.Xs[c], m.Ys[c]), false, false);
                        }
                    }
                    for (int k = 0; k < bands; k++)
                    {
                        contexts[k].Close();
                        geometries[k].Freeze();
                        double t = (k + 0.5) / bands;
                        var brush = kind switch
                        {
                            PlanMeshKind.Ground or PlanMeshKind.Floor => Frozen((byte)(150 + t * 95), (byte)(140 + t * 95), (byte)(105 + t * 90)),
                            PlanMeshKind.Terrain => Frozen((byte)(90 + t * 50), (byte)(120 + t * 60), (byte)(70 + t * 35)),
                            PlanMeshKind.Building => Frozen((byte)(120 + t * 40), (byte)(70 + t * 25), (byte)(58 + t * 20)),
                            PlanMeshKind.Prop => Frozen((byte)(96 + t * 30), (byte)(84 + t * 30), (byte)(72 + t * 30)),
                            _ => Frozen((byte)(62 + t * 30), (byte)(66 + t * 30), (byte)(78 + t * 30)),
                        };
                        dc.DrawGeometry(brush, null, geometries[k]);
                    }
                }
                var wallBrush = Frozen(0x5A, 0x46, 0x36);
                var wallGeometry = new StreamGeometry();
                using (var ctx = wallGeometry.Open())
                {
                    foreach (var w in walls)
                    {
                        double ra = w.Yaw * Math.PI / 180, cs = Math.Cos(ra), sn = Math.Sin(ra);
                        var corners = new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) }
                            .Select(c => { double x = c.Item1 * Math.Max(w.EX, 8), y = c.Item2 * Math.Max(w.EY, 8); return info.ToPixel(w.X + x * cs - y * sn, w.Y + x * sn + y * cs); }).ToArray();
                        ctx.BeginFigure(corners[0], true, true);
                        ctx.PolyLineTo(corners.Skip(1).ToList(), false, false);
                    }
                }
                wallGeometry.Freeze();
                dc.DrawGeometry(wallBrush, null, wallGeometry);
            }

            SavePng(floor, info, pngFile);
            return info;
        }

        private static void SavePng(Visual visual, GamePlanInfo info, string pngFile)
        {
            var bitmap = new RenderTargetBitmap(info.Width, info.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(pngFile);
            encoder.Save(stream);
        }

        /// <summary>
        /// The plan of a level: only the area the party can walk (see <see cref="RenderPaths"/>), or the detailed
        /// top view when that can't be worked out (drawn on the calling, UI, thread). The markers are drawn by the
        /// interactive map, not into the picture.
        /// </summary>
        public static async Task<GamePlanInfo> RenderAsync(string level, LevelGeometry geo, GamePlans.PlanIndex index, int firstNumber, string pngFile, GamePak? pak)
        {
            Func<GamePlanInfo, float[], (uint[] Color, float[] Depth, uint[] Floor)?>? aerial = null;
            if (pak != null && index.LevelFiles.TryGetValue(level, out var umap))
                aerial = (info, cap) => AerialView.Render(pak, umap, info, cap);
            List<GamePlanPoint> Get(Dictionary<string, List<GamePlanPoint>> d) => d.TryGetValue(level, out var l) ? l : new List<GamePlanPoint>();
            var chests = Get(index.Chests);
            var hidden = Get(index.Hidden);
            var saves = Get(index.Saves);
            var bosses = Get(index.Bosses);
            var marks = chests.Concat(hidden).Concat(saves).Concat(bosses).ToList();
            var seeds = Get(index.Seeds);
            var info = await Task.Run(() => RenderPaths(geo, marks, seeds, pngFile, aerial)).ConfigureAwait(true)
                ?? RenderDetailed(geo, marks, new List<GamePlanPoint>(), pngFile);

            int n = firstNumber;
            foreach (var chest in chests)
            {
                n++;
                info.Chests.Add(new GamePlanChest { Number = n.ToString(CultureInfo.InvariantCulture), Key = level + "|" + chest.Label, X = chest.X, Y = chest.Y, IsLocked = chest.IsLocked, Item = chest.Item });
            }
            foreach (var h in hidden)
                info.Hidden.Add(new GamePlanChest { Key = level + "|" + h.Label, X = h.X, Y = h.Y, Item = h.Item });
            foreach (var s in saves)
                info.Saves.Add(new GamePlanChest { Key = level + "|" + s.Label, X = s.X, Y = s.Y });
            foreach (var b in bosses)
                info.Bosses.Add(new GamePlanChest { Key = level + "|" + b.Label, X = b.X, Y = b.Y, Item = b.Item });
            return info;
        }

        /// <summary>
        /// Works out where the party can walk on a grid: cells with floor (the top surface of the map editor's ground /
        /// interior floors), not covered by collision walls, blocking volumes or buildings / furniture, reachable from
        /// the level's placements (NPCs, chests, triggers) without a height jump. Draws only those cells, as plain
        /// straight-edged paths. Null when too little is found.
        /// </summary>
        private static GamePlanInfo? RenderPaths(LevelGeometry geo, List<GamePlanPoint> marks, List<GamePlanPoint> seeds, string pngFile,
            Func<GamePlanInfo, float[], (uint[] Color, float[] Depth, uint[] Floor)?>? aerial)
        {
            // the sculpted terrain last, so the layers found only on it are known
            var floors = geo.Meshes.Where(m => m.Kind is PlanMeshKind.Ground or PlanMeshKind.Floor)
                .Concat(geo.Meshes.Where(m => m.Kind == PlanMeshKind.Terrain)).ToList();
            if (floors.Count == 0) return null;
            float fx0 = floors.Min(m => m.Xs.Min()), fx1 = floors.Max(m => m.Xs.Max());
            float fy0 = floors.Min(m => m.Ys.Min()), fy1 = floors.Max(m => m.Ys.Max());
            float cell = (float)Math.Max(25, Math.Ceiling(Math.Max(fx1 - fx0, fy1 - fy0) / 1600));
            int nx = (int)Math.Ceiling((fx1 - fx0) / cell) + 1, ny = (int)Math.Ceiling((fy1 - fy0) / cell) + 1;
            // Every cell keeps the walkable surfaces found over it (ground, floors, slopes, bridges, decks...), lowest
            // first, so a bridge over a river or a floor under a balcony are both there; the flood moves between
            // surfaces of neighbour cells at about the same height.
            const int maxLayers = 8;
            var layers = new float[]?[nx * ny];
            var blockedMask = new byte[nx * ny];

            // the surfaces of the solid floors only, when switched-off pieces add some (they cover nothing, see below)
            var hardLayers = geo.SoftFloors.Count > 0 ? new float[]?[nx * ny] : null;

            void AddSurface(int k, float z) => AddTo(layers, k, z);
            void AddTo(float[]?[] layers, int k, float z)
            {
                var l = layers[k];
                if (l == null) { layers[k] = new[] { z }; return; }
                for (int i = 0; i < l.Length; i++)
                    if (Math.Abs(l[i] - z) < 25) { l[i] = Math.Max(l[i], z); return; }
                if (l.Length >= maxLayers) return;
                var n = new float[l.Length + 1];
                l.CopyTo(n, 0);
                n[^1] = z;
                Array.Sort(n);
                layers[k] = n;
            }

            // Visits the cells whose centre is inside a triangle, with the triangle's height there; triangles seen
            // edge-on (walls) visit the cells along their edges.
            void Raster(float ax, float ay, float az, float bx, float by, float bz, float cx, float cy, float cz, Action<int, float> visit)
            {
                void Visit(float x, float y, float z)
                {
                    int i = (int)((x - fx0) / cell), j = (int)((y - fy0) / cell);
                    if (i >= 0 && i < nx && j >= 0 && j < ny) visit(i * ny + j, z);
                }
                float d = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
                if (Math.Abs(d) < cell * cell * 0.05f)
                {
                    foreach (var (x0, y0, z0, x1, y1, z1) in new[] { (ax, ay, az, bx, by, bz), (bx, by, bz, cx, cy, cz), (cx, cy, cz, ax, ay, az) })
                    {
                        float len = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)), zl = Math.Abs(z1 - z0);
                        int steps = Math.Min(4000, (int)Math.Max(len / (cell * 0.5f), zl / 25) + 1);
                        for (int s = 0; s <= steps; s++)
                        {
                            float t = (float)s / steps;
                            Visit(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, z0 + (z1 - z0) * t);
                        }
                    }
                    return;
                }
                int i0 = Math.Max(0, (int)((Math.Min(ax, Math.Min(bx, cx)) - fx0) / cell)), i1 = Math.Min(nx - 1, (int)((Math.Max(ax, Math.Max(bx, cx)) - fx0) / cell));
                int j0 = Math.Max(0, (int)((Math.Min(ay, Math.Min(by, cy)) - fy0) / cell)), j1 = Math.Min(ny - 1, (int)((Math.Max(ay, Math.Max(by, cy)) - fy0) / cell));
                bool any = false;
                for (int i = i0; i <= i1; i++)
                for (int j = j0; j <= j1; j++)
                {
                    float px = fx0 + (i + 0.5f) * cell, py = fy0 + (j + 0.5f) * cell;
                    float l1 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / d;
                    float l2 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / d;
                    float l3 = 1 - l1 - l2;
                    if (l1 < -1e-4 || l2 < -1e-4 || l3 < -1e-4) continue;
                    visit(i * ny + j, l1 * az + l2 * bz + l3 * cz);
                    any = true;
                }
                if (!any) Visit((ax + bx + cx) / 3, (ay + by + cy) / 3, (az + bz + cz) / 3); // smaller than a cell
            }

            // walkable surfaces: upward-facing, not too steep
            float[]?[]? beforeTerrain = null;
            foreach (var m in floors)
            {
                if (m.Kind == PlanMeshKind.Terrain && beforeTerrain == null) beforeTerrain = layers.Select(l => l?.ToArray()).ToArray();
                Action<int, float> add = hardLayers == null || geo.SoftFloors.Contains(m.Xs) ? AddSurface : (k, z) => { AddSurface(k, z); AddTo(hardLayers, k, z); };
                for (int t = 0; t + 2 < m.Idx.Length; t += 3)
                {
                    int a = m.Idx[t], b = m.Idx[t + 1], c = m.Idx[t + 2];
                    float ux = m.Xs[b] - m.Xs[a], uy = m.Ys[b] - m.Ys[a], uz = m.Zs[b] - m.Zs[a];
                    float vx = m.Xs[c] - m.Xs[a], vy = m.Ys[c] - m.Ys[a], vz = m.Zs[c] - m.Zs[a];
                    float nxx = uy * vz - uz * vy, nyy = uz * vx - ux * vz, nzz = ux * vy - uy * vx;
                    float len = (float)Math.Sqrt(nxx * nxx + nyy * nyy + nzz * nzz);
                    if (len < 1e-3 || Math.Abs(nzz) < 0.6f * len) continue;
                    Raster(m.Xs[a], m.Ys[a], m.Zs[a], m.Xs[b], m.Ys[b], m.Zs[b], m.Xs[c], m.Ys[c], m.Zs[c], add);
                }
            }
            // the layers only the terrain has (grass, not the map editor's paths)
            var terrainMask = new byte[nx * ny];
            if (beforeTerrain != null)
                for (int k = 0; k < layers.Length; k++)
                    if (layers[k] is { } l)
                        for (int i = 0; i < l.Length; i++)
                            if (beforeTerrain[k] is not { } old || !old.Any(z => Math.Abs(z - l[i]) < 25)) terrainMask[k] |= (byte)(1 << i);

            void BlockNear(int k, float z, float above, float below, byte only = 0xFF)
            {
                var l = layers[k];
                if (l == null) return;
                for (int i = 0; i < l.Length; i++)
                    if (z > l[i] + above && z < l[i] + below) blockedMask[k] |= (byte)((1 << i) & only);
            }

            // the cliffs bound the terrain (it goes on under them, to the edge of the level); cliffFace = the surfaces
            // a cliff rises from (at body height), for the walls below
            var cliffFace = new byte[nx * ny];
            foreach (var m in geo.Meshes.Where(m => m.Kind == PlanMeshKind.Cliff))
                for (int t = 0; t + 2 < m.Idx.Length; t += 3)
                {
                    int a = m.Idx[t], b = m.Idx[t + 1], c = m.Idx[t + 2];
                    Raster(m.Xs[a], m.Ys[a], m.Zs[a], m.Xs[b], m.Ys[b], m.Zs[b], m.Xs[c], m.Ys[c], m.Zs[c], (k, z) =>
                    {
                        BlockNear(k, z, 50, 400, terrainMask[k]);
                        if (layers[k] is { } l)
                            for (int i = 0; i < l.Length; i++)
                                if (z > l[i] + 50 && z < l[i] + 300) cliffFace[k] |= (byte)(1 << i);
                    });
                }

            // a surface just above another one (a ledge, a rock, the upper part of a slope) covers it; not one of a
            // collision piece switched off (the cover of a hidden path you walk under)
            for (int k = 0; k < layers.Length; k++)
                if (layers[k] is { Length: > 1 } l && (hardLayers == null ? l : hardLayers[k]) is { } solid)
                    foreach (var z in solid) BlockNear(k, z, 35, 220);

            // buildings, furniture and collision fences at body height
            foreach (var m in geo.Meshes.Where(m => m.Kind is PlanMeshKind.Building or PlanMeshKind.Prop))
                for (int t = 0; t + 2 < m.Idx.Length; t += 3)
                {
                    int a = m.Idx[t], b = m.Idx[t + 1], c = m.Idx[t + 2];
                    Raster(m.Xs[a], m.Ys[a], m.Zs[a], m.Xs[b], m.Ys[b], m.Zs[b], m.Xs[c], m.Ys[c], m.Zs[c], (k, z) => BlockNear(k, z, 50, 250));
                }

            // collision walls (rotated boxes), a little enlarged so thin walls can't be crossed diagonally. A wall well
            // above a surface blocks it only where a cliff rises from it (the wall on the cliff's top edge stands for the
            // cliff face): a wall over a tunnel (a hidden path under the cliff) doesn't close the tunnel. A wall whose
            // top is below the feet (a low step's height at most) doesn't block that surface either: it belongs to a
            // floor further down, e.g. the walls of a corridor that a landing or a bridge crosses over.
            bool CliffRises(int i, int j, float h)
            {
                for (int a = Math.Max(0, i - 1); a <= Math.Min(nx - 1, i + 1); a++)
                for (int b = Math.Max(0, j - 1); b <= Math.Min(ny - 1, j + 1); b++)
                {
                    int q = a * ny + b;
                    if (layers[q] is not { } l || cliffFace[q] == 0) continue;
                    for (int li = 0; li < l.Length; li++)
                        if ((cliffFace[q] & (1 << li)) != 0 && Math.Abs(l[li] - h) < 60) return true;
                }
                return false;
            }
            const float WallMinRise = 40; // about the step the party climbs without a ramp
            foreach (var w in geo.Walls)
            {
                float wz0 = w.Z - w.EZ, wz1 = w.Z + w.EZ;
                double ra = w.Yaw * Math.PI / 180, cs = Math.Cos(ra), sn = Math.Sin(ra);
                double ex = Math.Max(w.EX, 8) + cell * 0.35, ey = Math.Max(w.EY, 8) + cell * 0.35;
                double r = Math.Sqrt(ex * ex + ey * ey);
                int i0 = Math.Max(0, (int)((w.X - r - fx0) / cell)), i1 = Math.Min(nx - 1, (int)((w.X + r - fx0) / cell));
                int j0 = Math.Max(0, (int)((w.Y - r - fy0) / cell)), j1 = Math.Min(ny - 1, (int)((w.Y + r - fy0) / cell));
                for (int i = i0; i <= i1; i++)
                for (int j = j0; j <= j1; j++)
                {
                    double dx = fx0 + (i + 0.5) * cell - w.X, dy = fy0 + (j + 0.5) * cell - w.Y;
                    double lx = dx * cs + dy * sn, ly = -dx * sn + dy * cs;
                    if (Math.Abs(lx) > ex || Math.Abs(ly) > ey) continue;
                    int k = i * ny + j;
                    if (layers[k] is not { } l) continue;
                    for (int li = 0; li < l.Length; li++)
                        if (wz1 >= l[li] + WallMinRise && (wz0 < l[li] + 150 || CliffRises(i, j, l[li]))) blockedMask[k] |= (byte)(1 << li);
                }
            }

            // blocking volumes at the height of a surface (not one whose top is a step above it: the collision a bridge's planks lie on); a sloped one (the collision of a ramp) by the height of its
            // top face there, so the ramp laid on it stays walkable
            foreach (var (poly, zMin, zMax, verts) in geo.Blockers)
            {
                if (poly.Length < 3) continue;
                // a chest or a save point is never inside a wall: around one inside a volume (its hull is too big), the
                // volume doesn't block
                var inside = marks.Where(p => p.Z > zMin - 50 && p.Z < zMax && InConvex(poly, p.X, p.Y)).ToList();
                bool flatTop = verts.Count(v => v.Z > zMax - 1) >= verts.Length / 2;
                int i0 = Math.Max(0, (int)((poly.Min(p => p.X) - fx0) / cell)), i1 = Math.Min(nx - 1, (int)((poly.Max(p => p.X) - fx0) / cell));
                int j0 = Math.Max(0, (int)((poly.Min(p => p.Y) - fy0) / cell)), j1 = Math.Min(ny - 1, (int)((poly.Max(p => p.Y) - fy0) / cell));
                for (int i = i0; i <= i1; i++)
                for (int j = j0; j <= j1; j++)
                {
                    int k = i * ny + j;
                    double cx = fx0 + (i + 0.5) * cell, cy = fy0 + (j + 0.5) * cell;
                    if (layers[k] is not { } l || !InConvex(poly, cx, cy)) continue;
                    if (inside.Any(p => (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy) < 200 * 200)) continue;
                    float roof = flatTop ? zMax : TopOf(verts, cx, cy, zMax);
                    for (int li = 0; li < l.Length; li++)
                        if (roof >= l[li] + WallMinRise && zMin < l[li] + 180) blockedMask[k] |= (byte)(1 << li);
                }
            }

            float step = Math.Max(30, cell * 1.2f);
            var dirs = new[] { (1, 0), (-1, 0), (0, 1), (0, -1) };

            // Flood from the given points over the surfaces not in `closed` (per cell, one bit per layer).
            byte[] Flood(IEnumerable<GamePlanPoint> from, byte[] closed)
            {
                var reachedMask = new byte[nx * ny];
                var queue = new Queue<int>();
                foreach (var s in from)
                {
                    int si = (int)((s.X - fx0) / cell), sj = (int)((s.Y - fy0) / cell);
                    int best = -1;
                    double bestD = double.MaxValue;
                    for (int i = si - 6; i <= si + 6; i++)
                    for (int j = sj - 6; j <= sj + 6; j++)
                    {
                        if (i < 0 || j < 0 || i >= nx || j >= ny) continue;
                        int k = i * ny + j;
                        if (layers[k] is not { } l) continue;
                        for (int li = 0; li < l.Length; li++)
                        {
                            float dz = l[li] - s.Z;
                            if ((closed[k] & (1 << li)) != 0 || Math.Abs(dz) > 200) continue;
                            double dd = ((i - si) * (i - si) + (j - sj) * (j - sj)) * (double)cell * cell + dz * dz;
                            if (dd < bestD) { bestD = dd; best = k * maxLayers + li; }
                        }
                    }
                    if (best >= 0 && (reachedMask[best / maxLayers] & (1 << (best % maxLayers))) == 0)
                    {
                        reachedMask[best / maxLayers] |= (byte)(1 << (best % maxLayers));
                        queue.Enqueue(best);
                    }
                }
                while (queue.Count > 0)
                {
                    int node = queue.Dequeue(), k = node / maxLayers, i = k / ny, j = k % ny;
                    float h = layers[k]![node % maxLayers];
                    foreach (var (di, dj) in dirs)
                    {
                        int a = i + di, b = j + dj;
                        if (a < 0 || b < 0 || a >= nx || b >= ny) continue;
                        int q = a * ny + b;
                        if (layers[q] is not { } l) continue;
                        for (int li = 0; li < l.Length; li++)
                        {
                            int bit = 1 << li;
                            if ((reachedMask[q] & bit) != 0 || (closed[q] & bit) != 0 || Math.Abs(l[li] - h) > step) continue;
                            reachedMask[q] |= (byte)bit;
                            queue.Enqueue(q * maxLayers + li);
                        }
                    }
                }
                return reachedMask;
            }

            // the paths: flood from the placements (NPCs, chests, triggers... stand where the party can walk), off the terrain
            var pathsClosed = new byte[nx * ny];
            for (int k = 0; k < pathsClosed.Length; k++) pathsClosed[k] = (byte)(blockedMask[k] | terrainMask[k]);
            // ...and from the zone exits: a stretch of path with nothing placed on it, entered from the next zone, is walked too
            var exitSeeds = geo.Exits.Select(e => new GamePlanPoint { X = e.X, Y = e.Y, Z = e.Z });
            var reachedMask = Flood(seeds.Concat(marks).Concat(exitSeeds), pathsClosed);
            // Gaps of up to 50 between two walls: the grid gets through them, the party doesn't.
            var narrow = new bool[nx * ny];
            int gap = Math.Max(1, (int)Math.Round(60 / cell));
            for (int i = 1; i < nx - 1; i++)
            for (int j = 1; j < ny - 1; j++)
            {
                int k = i * ny + j;
                if (reachedMask[k] == 0) continue;
                bool Tight(int d)
                {
                    int run = 1;
                    for (int q = k + d; run <= gap && q >= 0 && q < reachedMask.Length && reachedMask[q] != 0; q += d) run++;
                    for (int q = k - d; run <= gap && q >= 0 && q < reachedMask.Length && reachedMask[q] != 0; q -= d) run++;
                    return run <= gap;
                }
                narrow[k] = Tight(1) || Tight(ny);
            }
            var trimmed = new bool[nx * ny]; // left out below: not walked again from the terrain either
            TrimUnreachable();
            if (geo.ZoneExits.Count > 0 && marks.Count > 0)
            {
                TrimOutside(false);
                TrimOutside(true);
            }

            // An open plain (a square of 16 m fits in it, give or take some bushes), not a room, a street or a cave:
            // scenery around the level.
            bool IsPlain(List<int> part)
            {
                int side = (int)(1600 / cell);
                if (part.Count < side * side * 0.9) return false;
                int i0 = part.Min(k => k / ny), i1 = part.Max(k => k / ny), j0 = part.Min(k => k % ny), j1 = part.Max(k => k % ny);
                int w = i1 - i0 + 2, h = j1 - j0 + 2;
                if (w <= side || h <= side) return false;
                var sum = new int[w * h]; // cells of the part before (i, j)
                foreach (var k in part) sum[(k / ny - i0 + 1) * h + k % ny - j0 + 1] = 1;
                for (int i = 1; i < w; i++)
                for (int j = 1; j < h; j++)
                    sum[i * h + j] += sum[(i - 1) * h + j] + sum[i * h + j - 1] - sum[(i - 1) * h + j - 1];
                for (int i = side; i < w; i++)
                for (int j = side; j < h; j++)
                    if (sum[i * h + j] - sum[(i - side) * h + j] - sum[i * h + j - side] + sum[(i - side) * h + j - side] >= side * side * 0.9) return true;
                return false;
            }
            // A plain with nothing placed on it that is only reached through such gaps is scenery: nobody can walk there.
            void TrimUnreachable()
            {
                var closed = (byte[])pathsClosed.Clone();
                for (int k = 0; k < closed.Length; k++) if (narrow[k]) closed[k] = 0xFF;
                var walked = Flood(seeds.Concat(marks).Concat(exitSeeds), closed);
                var done = new bool[nx * ny];
                var part = new List<int>();
                for (int start = 0; start < reachedMask.Length; start++)
                {
                    if (done[start] || reachedMask[start] == 0 || walked[start] != 0 || narrow[start]) continue;
                    part.Clear();
                    part.Add(start);
                    done[start] = true;
                    for (int n = 0; n < part.Count; n++)
                    {
                        int i = part[n] / ny, j = part[n] % ny;
                        foreach (var (di, dj) in dirs)
                        {
                            int a = i + di, b = j + dj, q = a * ny + b;
                            if (a < 0 || b < 0 || a >= nx || b >= ny || done[q] || reachedMask[q] == 0 || walked[q] != 0 || narrow[q]) continue;
                            done[q] = true;
                            part.Add(q);
                        }
                    }
                    if (IsPlain(part))
                        foreach (var k in part) { reachedMask[k] = 0; trimmed[k] = true; }
                }
            }

            // The floor goes on past many zone exits too (the plain around a town...). A stretch without chests, save points...
            // on the other side of an exit that the playable area reaches is outside: it is left out, up to the exit itself.
            // Second time (throughGaps) also the plains that the playable area reaches around the exit, through a gap.
            void TrimOutside(bool throughGaps)
            {
                var exitOf = new int[nx * ny]; // 1 + the zone exit over the cell
                for (int n = 0; n < geo.ZoneExits.Count; n++)
                {
                    var e = geo.ZoneExits[n];
                    double ra = e.Yaw * Math.PI / 180, cs = Math.Cos(ra), sn = Math.Sin(ra);
                    double ex = Math.Max(e.EX, 8) + cell * 1.5, ey = Math.Max(e.EY, 8) + cell * 2, r = Math.Sqrt(ex * ex + ey * ey);
                    int i0 = Math.Max(0, (int)((e.X - r - fx0) / cell)), i1 = Math.Min(nx - 1, (int)((e.X + r - fx0) / cell));
                    int j0 = Math.Max(0, (int)((e.Y - r - fy0) / cell)), j1 = Math.Min(ny - 1, (int)((e.Y + r - fy0) / cell));
                    for (int i = i0; i <= i1; i++)
                    for (int j = j0; j <= j1; j++)
                    {
                        double dx = fx0 + (i + 0.5) * cell - e.X, dy = fy0 + (j + 0.5) * cell - e.Y;
                        if (Math.Abs(dx * cs + dy * sn) <= ex && Math.Abs(-dx * sn + dy * cs) <= ey) exitOf[i * ny + j] = n + 1;
                    }
                }
                var closed = (byte[])blockedMask.Clone();
                for (int k = 0; k < closed.Length; k++) if (exitOf[k] != 0 || throughGaps && narrow[k] || reachedMask[k] == 0 && terrainMask[k] == 0) closed[k] = 0xFF;
                var inside = Flood(marks, closed);

                IEnumerable<int> Around(int k)
                {
                    int i = k / ny, j = k % ny;
                    if (i > 0) yield return k - ny;
                    if (i < nx - 1) yield return k + ny;
                    if (j > 0) yield return k - 1;
                    if (j < ny - 1) yield return k + 1;
                }
                var used = new bool[geo.ZoneExits.Count + 1]; // exits the playable area reaches
                for (int k = 0; k < inside.Length; k++)
                    if (inside[k] != 0)
                        foreach (var q in Around(k)) used[exitOf[q]] = true;
                used[0] = false;

                var done = new bool[nx * ny];
                var part = new List<int>();
                for (int start = 0; start < reachedMask.Length; start++)
                {
                    if (done[start] || reachedMask[start] == 0 || inside[start] != 0 || exitOf[start] != 0) continue;
                    part.Clear();
                    part.Add(start);
                    done[start] = true;
                    bool outside = false;
                    for (int n = 0; n < part.Count; n++)
                        foreach (var q in Around(part[n]))
                        {
                            if (exitOf[q] != 0) { outside |= used[exitOf[q]]; continue; }
                            if (done[q] || reachedMask[q] == 0 || inside[q] != 0) continue;
                            done[q] = true;
                            part.Add(q);
                        }
                    if (outside && (!throughGaps || IsPlain(part)))
                        foreach (var k in part) { reachedMask[k] = 0; trimmed[k] = true; }
                }
            }

            // The terrain goes on past the playable area: out through the zone exits, and under scenery placements. It is
            // reached from the chests, save points... (always in the playable area), never through an exit.
            if (terrainMask.Any(m => m != 0))
            {
                var terrainClosed = (byte[])blockedMask.Clone();
                for (int k = 0; k < terrainClosed.Length; k++) if (trimmed[k]) terrainClosed[k] |= (byte)(0xFF ^ terrainMask[k]);
                foreach (var e in geo.Exits)
                {
                    // the trigger box, a little thicker and wider so the flood can't slip past its ends
                    double ra = e.Yaw * Math.PI / 180, cs = Math.Cos(ra), sn = Math.Sin(ra);
                    double ex = Math.Max(e.EX, 8) + cell * 1.5, ey = Math.Max(e.EY, 8) + cell * 2;
                    double r = Math.Sqrt(ex * ex + ey * ey);
                    int i0 = Math.Max(0, (int)((e.X - r - fx0) / cell)), i1 = Math.Min(nx - 1, (int)((e.X + r - fx0) / cell));
                    int j0 = Math.Max(0, (int)((e.Y - r - fy0) / cell)), j1 = Math.Min(ny - 1, (int)((e.Y + r - fy0) / cell));
                    for (int i = i0; i <= i1; i++)
                    for (int j = j0; j <= j1; j++)
                    {
                        double dx = fx0 + (i + 0.5) * cell - e.X, dy = fy0 + (j + 0.5) * cell - e.Y;
                        double lx = dx * cs + dy * sn, ly = -dx * sn + dy * cs;
                        if (Math.Abs(lx) <= ex && Math.Abs(ly) <= ey) terrainClosed[i * ny + j] = 0xFF;
                    }
                }
                var grass = Flood(marks, terrainClosed);
                // Reaching the edge of the terrain, it has slipped out between two walls (nothing playable goes that far):
                // tried again with the gaps closed, wider ones each time, until it stays in. Kept as it was when that
                // hardly changes it (a field whose own path ends at the edge).
                var land = geo.Meshes.Where(m => m.Kind == PlanMeshKind.Terrain).ToList();
                int ti0 = (int)((land.Min(m => m.Xs.Min()) - fx0) / cell) + 2, ti1 = (int)((land.Max(m => m.Xs.Max()) - fx0) / cell) - 2;
                int tj0 = (int)((land.Min(m => m.Ys.Min()) - fy0) / cell) + 2, tj1 = (int)((land.Max(m => m.Ys.Max()) - fy0) / cell) - 2;
                bool AtEdge(byte[] mask)
                {
                    for (int k = 0; k < mask.Length; k++)
                        if ((mask[k] & terrainMask[k]) != 0 && (k / ny <= ti0 || k / ny >= ti1 || k % ny <= tj0 || k % ny >= tj1)) return true;
                    return false;
                }
                if (AtEdge(grass))
                {
                    int all = grass.Count(m => m != 0);
                    for (int gapWidth = 50; gapWidth <= 400; gapWidth += 50)
                    {
                        int most = Math.Max(1, (int)(gapWidth / cell));
                        var closed = (byte[])terrainClosed.Clone();
                        void CloseRuns(int lines, int length, Func<int, int, int> at)
                        {
                            for (int line = 0; line < lines; line++)
                                for (int from = 0; from < length;)
                                {
                                    int to = from;
                                    while (to < length && grass[at(line, to)] != 0) to++;
                                    if (to > from && to - from <= most)
                                        for (int n = from; n < to; n++) closed[at(line, n)] = 0xFF;
                                    from = to + 1;
                                }
                        }
                        CloseRuns(nx, ny, (i, j) => i * ny + j);
                        CloseRuns(ny, nx, (j, i) => i * ny + j);
                        var kept = Flood(marks, closed);
                        if (AtEdge(kept)) continue;
                        if (kept.Count(m => m != 0) < all * 0.6) grass = kept;
                        break;
                    }
                }
                for (int k = 0; k < reachedMask.Length; k++) reachedMask[k] |= grass[k];
            }


            // crumbs: a few cells on their own, without a chest or anything, are not a place
            {
                var done = new bool[nx * ny];
                var part = new List<int>();
                for (int start = 0; start < reachedMask.Length; start++)
                {
                    if (done[start] || reachedMask[start] == 0) continue;
                    part.Clear();
                    part.Add(start);
                    done[start] = true;
                    for (int n = 0; n < part.Count; n++)
                    {
                        int i = part[n] / ny, j = part[n] % ny;
                        foreach (var (di, dj) in dirs)
                        {
                            int a = i + di, b = j + dj, q = a * ny + b;
                            if (a < 0 || b < 0 || a >= nx || b >= ny || done[q] || reachedMask[q] == 0) continue;
                            done[q] = true;
                            part.Add(q);
                        }
                    }
                    if (part.Count * (double)cell * cell > 200 * 200) continue;
                    if (marks.Any(m => part.Any(k => Math.Abs(fx0 + (k / ny + 0.5f) * cell - m.X) < 200 && Math.Abs(fy0 + (k % ny + 0.5f) * cell - m.Y) < 200))) continue;
                    foreach (var k in part) reachedMask[k] = 0;
                }
            }

            // per cell: walked or not, and the height of the highest walked surface (for the tones)
            var reached = new bool[nx * ny];
            var height = new float[nx * ny];
            for (int k = 0; k < reached.Length; k++)
            {
                if (reachedMask[k] == 0) continue;
                reached[k] = true;
                var l = layers[k]!;
                for (int li = l.Length - 1; li >= 0; li--)
                    if ((reachedMask[k] & (1 << li)) != 0) { height[k] = l[li]; break; }
            }
            // small holes (a pillar, a rock, a gap in the floor pieces) are filled: only the paths' outline matters
            var seen = new bool[nx * ny];
            var component = new List<int>();
            for (int start = 0; start < reached.Length; start++)
            {
                if (reached[start] || seen[start]) continue;
                component.Clear();
                bool border = false;
                var stack = new Stack<int>();
                stack.Push(start);
                seen[start] = true;
                while (stack.Count > 0)
                {
                    int k = stack.Pop(), i = k / ny, j = k % ny;
                    if (component.Count <= 40) component.Add(k);
                    foreach (var (di, dj) in dirs)
                    {
                        int a = i + di, b = j + dj;
                        if (a < 0 || b < 0 || a >= nx || b >= ny) { border = true; continue; }
                        int q = a * ny + b;
                        if (reached[q] || seen[q]) continue;
                        seen[q] = true;
                        stack.Push(q);
                    }
                }
                if (border || component.Count > 40) continue;
                foreach (var k in component)
                {
                    reached[k] = true;
                    int i = k / ny, j = k % ny;
                    foreach (var (di, dj) in dirs)
                    {
                        int q = (i + di) * ny + j + dj;
                        if (q >= 0 && q < reached.Length && reachedMask[q] != 0) { height[k] = height[q]; break; }
                    }
                }
            }

            int count = reached.Count(r => r);
            if (count < 40) return null;

            // picture bounds: the walkable cells and the markers
            int ri0 = nx, ri1 = -1, rj0 = ny, rj1 = -1;
            for (int k = 0; k < reached.Length; k++)
            {
                if (!reached[k]) continue;
                int i = k / ny, j = k % ny;
                ri0 = Math.Min(ri0, i); ri1 = Math.Max(ri1, i); rj0 = Math.Min(rj0, j); rj1 = Math.Max(rj1, j);
            }
            float minX = Math.Min(fx0 + ri0 * cell, marks.Count > 0 ? marks.Min(p => p.X) : float.MaxValue) - 250;
            float maxX = Math.Max(fx0 + (ri1 + 1) * cell, marks.Count > 0 ? marks.Max(p => p.X) : float.MinValue) + 250;
            float minY = Math.Min(fy0 + rj0 * cell, marks.Count > 0 ? marks.Min(p => p.Y) : float.MaxValue) - 250;
            float maxY = Math.Max(fy0 + (rj1 + 1) * cell, marks.Count > 0 ? marks.Max(p => p.Y) : float.MinValue) + 250;
            double dim = Math.Max(maxX - minX, maxY - minY);
            double scale = Math.Min(0.3, 3000 / dim);
            const double margin = 24;
            var info = new GamePlanInfo
            {
                MinX = minX, MaxX = maxX, MinY = minY, MaxY = maxY, Scale = scale, Margin = margin,
                Width = (int)Math.Ceiling((maxY - minY) * scale + margin * 2),
                Height = (int)Math.Ceiling((maxX - minX) * scale + margin * 2),
            };

            // a few tones by height, so floors / ledges read apart
            var zs = Enumerable.Range(0, reached.Length).Where(k => reached[k]).Select(k => height[k]).OrderBy(z => z).ToList();
            float zLow = zs[(int)(zs.Count * 0.02)], zHigh = zs[(int)(zs.Count * 0.98)];
            const int bands = 4;
            int Band(int k) => zHigh - zLow < 50 ? bands - 1 : Math.Clamp((int)((height[k] - zLow) / (zHigh - zLow) * bands), 0, bands - 1);
            var tones = new uint[] { 0xFFB9AA86, 0xFFCBBD98, 0xFFDCCFAB, 0xFFEADFBE };
            const uint background = 0xFF1C1E24; // = the map's background

            // the walkable area, per pixel (no seams between cells); the corners of the cell steps are cut / filled
            // at 45°, so the edges read as straight lines and diagonals instead of stairs. cellOf = walked cell or -1.
            bool R(int i, int j) => i >= 0 && j >= 0 && i < nx && j < ny && reached[i * ny + j];
            var corners = new[] { (-1, -1), (-1, 1), (1, -1), (1, 1) };
            int width = info.Width, heightPx = info.Height;
            var cellOf = new int[width * heightPx];
            // how much floor there is around each cell: its 50 % line is the smooth outline; one cell wide paths and gaps
            // (thin), which that line would lose, keep the outline of their cells
            var field = new float[nx * ny];
            var thin = new bool[nx * ny];
            for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                int f = 0;
                for (int di = -1; di <= 1; di++)
                for (int dj = -1; dj <= 1; dj++)
                    if (R(i + di, j + dj)) f += (di == 0 ? 2 : 1) * (dj == 0 ? 2 : 1);
                field[i * ny + j] = f / 16f;
                thin[i * ny + j] = reached[i * ny + j] ? f <= 8 : f >= 8;
            }
            float Field(int i, int j) => i < 0 || j < 0 || i >= nx || j >= ny ? 0 : field[i * ny + j];
            System.Threading.Tasks.Parallel.For(0, heightPx, py =>
            {
                double fi = (maxX - (py + 0.5 - margin) / scale - fx0) / cell;
                int i = (int)Math.Floor(fi);
                double fv = fi - i;
                for (int px = 0; px < width; px++)
                {
                    double fj = (minY + (px + 0.5 - margin) / scale - fy0) / cell;
                    int j = (int)Math.Floor(fj);
                    double fu = fj - j;
                    int at = -1;
                    if (i >= 0 && j >= 0 && i < nx && j < ny && !thin[i * ny + j])
                    {
                        int ia = fv < 0.5 ? i - 1 : i, ja = fu < 0.5 ? j - 1 : j;
                        double ti = fi - 0.5 - ia, tj = fj - 0.5 - ja;
                        double f = (Field(ia, ja) * (1 - tj) + Field(ia, ja + 1) * tj) * (1 - ti) + (Field(ia + 1, ja) * (1 - tj) + Field(ia + 1, ja + 1) * tj) * ti;
                        if (f > 0.5)
                        {
                            if (R(i, j)) at = i * ny + j;
                            else
                            {
                                // the floor of the nearest walked cell
                                double bestD = double.MaxValue;
                                for (int di = -1; di <= 1; di++)
                                for (int dj = -1; dj <= 1; dj++)
                                {
                                    if (!R(i + di, j + dj)) continue;
                                    double d2 = (fi - (i + di + 0.5)) * (fi - (i + di + 0.5)) + (fj - (j + dj + 0.5)) * (fj - (j + dj + 0.5));
                                    if (d2 < bestD) { bestD = d2; at = (i + di) * ny + j + dj; }
                                }
                            }
                        }
                    }
                    else if (R(i, j))
                    {
                        at = i * ny + j;
                        foreach (var (di, dj) in corners)
                        {
                            if (R(i + di, j) || R(i, j + dj) || R(i + di, j + dj)) continue;
                            if ((di > 0 ? fv : 1 - fv) + (dj > 0 ? fu : 1 - fu) > 1.5) { at = -1; break; }
                        }
                    }
                    else
                    {
                        foreach (var (di, dj) in corners)
                        {
                            if (!R(i + di, j) || !R(i, j + dj)) continue;
                            if ((di > 0 ? fv : 1 - fv) + (dj > 0 ? fu : 1 - fu) > 1.5) { at = (i + di) * ny + j; break; }
                        }
                    }
                    cellOf[py * width + px] = at;
                }
            });

            var pixels = new uint[width * heightPx];
            // the floor under roofs, trees and ledges: the highest surface a little above the walked height
            var cap = new float[width * heightPx];
            for (int k = 0; k < cap.Length; k++)
                cap[k] = cellOf[k] >= 0 ? height[cellOf[k]] + 110 : float.MinValue;
            var top = aerial?.Invoke(info, cap);
            if (top is { } view)
                ComposeAerial(view.Color, view.Depth, view.Floor, cellOf, height, info, cell, fx0, fy0, nx, ny, pixels);
            else
                for (int k = 0; k < pixels.Length; k++)
                    pixels[k] = cellOf[k] >= 0 ? tones[Band(cellOf[k])] : background;

            static uint Blend(uint a, uint b, double t) =>
                0xFF000000 | ((uint)(((a >> 16) & 255) * (1 - t) + ((b >> 16) & 255) * t) << 16) | ((uint)(((a >> 8) & 255) * (1 - t) + ((b >> 8) & 255) * t) << 8) | (uint)((a & 255) * (1 - t) + (b & 255) * t);

            // Two walked cells side by side with no way between them (a ledge, the side of a bridge): the higher one ends in
            // a dark line and throws a shadow on the lower one, so they don't read as one path.
            bool Drops(int from, int to) // from the lower cell to the higher one
            {
                if (height[to] - height[from] <= Math.Max(step, 60)) return false;
                byte a = reachedMask[from], b = reachedMask[to];
                if (a == 0 || b == 0) return false;
                var la = layers[from]!;
                var lb = layers[to]!;
                for (int x = 0; x < la.Length; x++)
                    if ((a & (1 << x)) != 0)
                        for (int y = 0; y < lb.Length; y++)
                            if ((b & (1 << y)) != 0 && Math.Abs(la[x] - lb[y]) <= step) return false;
                return true;
            }
            // middle height of the drop at each lower cell next to a higher one (NaN = none); short bits (a stone) are left out
            var ledge = new float[nx * ny];
            Array.Fill(ledge, float.NaN);
            for (int k = 0; k < ledge.Length; k++)
            {
                if (!reached[k]) continue;
                int i = k / ny, j = k % ny;
                foreach (var (di, dj) in dirs)
                {
                    int a = i + di, b = j + dj;
                    if (a >= 0 && b >= 0 && a < nx && b < ny && reached[a * ny + b] && Drops(k, a * ny + b)) { ledge[k] = (height[k] + height[a * ny + b]) / 2; break; }
                }
            }
            {
                var done = new bool[nx * ny];
                var part = new List<int>();
                for (int start = 0; start < ledge.Length; start++)
                {
                    if (done[start] || float.IsNaN(ledge[start])) continue;
                    part.Clear();
                    part.Add(start);
                    done[start] = true;
                    for (int n = 0; n < part.Count; n++)
                        for (int di = -1; di <= 1; di++)
                        for (int dj = -1; dj <= 1; dj++)
                        {
                            int a = part[n] / ny + di, b = part[n] % ny + dj, q = a * ny + b;
                            if (a < 0 || b < 0 || a >= nx || b >= ny || done[q] || float.IsNaN(ledge[q])) continue;
                            done[q] = true;
                            part.Add(q);
                        }
                    if (part.Count < 6)
                        foreach (var k in part) ledge[k] = float.NaN;
                }
            }
            double cellPx = cell * scale;
            const uint ledgeLine = 0xFF3A2C20;
            // How much of the floor around a point (cells) is on the higher side of a drop: 0.5 on its (smoothed) line,
            // about 0.75 less per cell away from it on the lower side. -1 = no drop here.
            double Higher(double fi, double fj)
            {
                int i = (int)Math.Floor(fi), j = (int)Math.Floor(fj);
                double middle = double.NaN, bestD = double.MaxValue;
                for (int a = Math.Max(0, i - 1); a <= Math.Min(nx - 1, i + 1); a++)
                for (int b = Math.Max(0, j - 1); b <= Math.Min(ny - 1, j + 1); b++)
                {
                    float m = ledge[a * ny + b];
                    if (float.IsNaN(m)) continue;
                    double d2 = (fi - a - 0.5) * (fi - a - 0.5) + (fj - b - 0.5) * (fj - b - 0.5);
                    if (d2 < bestD) { bestD = d2; middle = m; }
                }
                if (double.IsNaN(middle)) return -1;
                static double Weight(double x) => (x = Math.Abs(x)) < 0.5 ? 0.75 - x * x : x < 1.5 ? 0.5 * (1.5 - x) * (1.5 - x) : 0;
                double sum = 0, high = 0;
                for (int a = Math.Max(0, i - 1); a <= Math.Min(nx - 1, i + 1); a++)
                for (int b = Math.Max(0, j - 1); b <= Math.Min(ny - 1, j + 1); b++)
                {
                    if (!reached[a * ny + b]) continue;
                    double w = Weight(fi - a - 0.5) * Weight(fj - b - 0.5);
                    sum += w;
                    if (height[a * ny + b] > middle) high += w;
                }
                return sum > 0 ? high / sum : -1;
            }
            // a line along the edge of the paths, outside them
            uint edge = top != null ? 0xFFF4EBCB : 0xFF8C7752;
            var outline = (uint[])pixels.Clone();
            const int thick = 2;
            System.Threading.Tasks.Parallel.For(0, heightPx, py =>
            {
                for (int px = 0; px < width; px++)
                {
                    int p = py * width + px, at = cellOf[p];
                    if (at >= 0)
                    {
                        double up = Higher((maxX - (py + 0.5 - margin) / scale - fx0) / cell, (minY + (px + 0.5 - margin) / scale - fy0) / cell);
                        if (up <= 0) continue;
                        double d = (0.5 - up) / 0.75 * cellPx; // px from the line, positive on the lower side
                        double line = Math.Clamp(1.7 - Math.Abs(d), 0, 1), shadow = d > 0 ? 0.45 * Math.Clamp(1 - d / (cellPx * 0.67), 0, 1) : 0;
                        double dark = Math.Max(line * 0.9, shadow);
                        if (dark > 0) outline[p] = Blend(pixels[p], ledgeLine, dark);
                        continue;
                    }                    int best = int.MaxValue;
                    for (int dy = -thick - 1; dy <= thick + 1; dy++)
                    for (int dx = -thick - 1; dx <= thick + 1; dx++)
                    {
                        int x = px + dx, y = py + dy, dd = dx * dx + dy * dy;
                        if (dd < best && x >= 0 && y >= 0 && x < width && y < heightPx && cellOf[y * width + x] >= 0) best = dd;
                    }
                    if (best == int.MaxValue) continue;
                    double cover = Math.Clamp(thick + 0.7 - Math.Sqrt(best), 0, 1); // soft outer side
                    if (cover > 0) outline[p] = Blend(pixels[p], edge, cover);
                }
            });
            var picture = BitmapSource.Create(width, heightPx, 96, 96, PixelFormats.Bgra32, null, outline, width * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var stream = File.Create(pngFile))
                encoder.Save(stream);
            return info;
        }

        /// <summary>
        /// The game's own top view under the paths: walked parts bright, the rest dimmed, and the walkable parts that
        /// can't be seen from above (under a ledge or a roof, behind the scenery, no visible floor) as hidden paths:
        /// gold stripes.
        /// </summary>
        private static void ComposeAerial(uint[] color, float[] depth, uint[] floor, int[] cellOf, float[] height, GamePlanInfo info, float cell, float fx0, float fy0, int nx, int ny, uint[] pixels)
        {
            int width = info.Width, heightPx = info.Height;
            static int Lum(uint c) => (int)((((c >> 16) & 255) * 3 + ((c >> 8) & 255) * 6 + (c & 255)) / 10);

            // a cell is hidden when most of the pixels around its centre show something far above or below its floor
            var hiddenCell = new bool[nx * ny];
            var cells = cellOf.Where(c => c >= 0).Distinct().ToList();
            foreach (var k in cells)
            {
                int i = k / ny, j = k % ny;
                var centre = info.ToPixel(fx0 + (i + 0.5) * cell, fy0 + (j + 0.5) * cell);
                int r = Math.Max(1, (int)(cell * info.Scale / 3)), seen = 0, total = 0;
                for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = (int)centre.X + dx, y = (int)centre.Y + dy;
                    if (x < 0 || y < 0 || x >= width || y >= heightPx) continue;
                    total++;
                    float d = depth[y * width + x];
                    if (color[y * width + x] != AerialView.Empty && d < height[k] + 110 && d > height[k] - 150) seen++;
                }
                hiddenCell[k] = total > 0 && seen * 2 < total;
            }
            // specks (grass, a lamp, a sign over the path) are not hidden paths
            var visited = new bool[nx * ny];
            var group = new List<int>();
            foreach (var start in cells)
            {
                if (!hiddenCell[start] || visited[start]) continue;
                group.Clear();
                var stack = new Stack<int>();
                stack.Push(start);
                visited[start] = true;
                while (stack.Count > 0)
                {
                    int k = stack.Pop();
                    group.Add(k);
                    int i = k / ny, j = k % ny;
                    foreach (var q in new[] { i > 0 ? k - ny : -1, i < nx - 1 ? k + ny : -1, j > 0 ? k - 1 : -1, j < ny - 1 ? k + 1 : -1 })
                        if (q >= 0 && hiddenCell[q] && !visited[q]) { visited[q] = true; stack.Push(q); }
                }
                if (group.Count < 6)
                    foreach (var k in group) hiddenCell[k] = false;
            }
            CleanHidden(hiddenCell, cells, nx, ny, (25 / cell) * (25 / cell));

            // brightness: the paths' bright tones → near white (caves are dark)
            var lum = new List<int>();
            for (int k = 0; k < color.Length; k += 5)
                if (cellOf[k] >= 0 && color[k] != AerialView.Empty) lum.Add(Lum(color[k]));
            lum.Sort();
            double gain = lum.Count > 0 ? Math.Clamp(225.0 / Math.Max(25, lum[(int)(lum.Count * 0.92)]), 1, 4) : 1;            uint Adjust(uint c, double factor)
            {
                double Channel(uint v)
                {
                    // brighten, then roll off softly towards white instead of clipping
                    double x = Math.Pow(v * gain / 255.0, 0.85);
                    double y = x < 0.75 ? x : 0.75 + 0.25 * (1 - Math.Exp(-(x - 0.75) * 4));
                    return 255 * Math.Min(1, y) * factor;
                }
                return 0xFF000000 | ((uint)Channel((c >> 16) & 255) << 16) | ((uint)Channel((c >> 8) & 255) << 8) | (uint)Channel(c & 255);
            }
            static uint Mix(uint a, uint b, double t) =>
                0xFF000000 | ((uint)(((a >> 16) & 255) * (1 - t) + ((b >> 16) & 255) * t) << 16) | ((uint)(((a >> 8) & 255) * (1 - t) + ((b >> 8) & 255) * t) << 8) | (uint)((a & 255) * (1 - t) + (b & 255) * t);

            // the paths in greys, so the hidden ones (yellow) stand out
            static uint Gray(uint c)
            {
                // softened texture, so the path reads as one light area
                uint l = (uint)Math.Clamp(190 + (Lum(c) - 190) * 0.55, 0, 255);
                return 0xFF000000 | (l << 16) | (l << 8) | l;
            }

            // bridges, piers and wooden decks: the same light tone, in wood brown
            static uint Brown(uint gray)
            {
                double l = gray & 255;
                return 0xFF000000 | ((uint)Math.Min(255, l * 0.86) << 16) | ((uint)Math.Min(255, l * 0.62) << 8) | (uint)Math.Min(255, l * 0.38);
            }

            // the sculpted terrain (grass, sand, snow off the paths): the same light tone, in the terrain's hue
            static uint Tint(uint gray, uint hue)
            {
                double l = gray & 255, f = l / Math.Max(1, Lum(hue));
                uint tinted = 0xFF000000 | ((uint)Math.Min(255, ((hue >> 16) & 255) * f) << 16) | ((uint)Math.Min(255, ((hue >> 8) & 255) * f) << 8) | (uint)Math.Min(255, (hue & 255) * f);
                return Mix(gray, tinted, 0.55);
            }

            var walkedCell = new bool[nx * ny];
            foreach (var k in cells) walkedCell[k] = true;
            // ramps the game shows as stairs but whose visible mesh isn't in the level (a plain tone here): a line at every
            // rise of 25, across the slope, so they read as steps. 1 = no line.
            double Steps(int k, int at)
            {
                double fi = (info.MaxX - (k / width + 0.5 - info.Margin) / info.Scale - fx0) / cell - 0.5, fj = (info.MinY + (k % width + 0.5 - info.Margin) / info.Scale - fy0) / cell - 0.5;
                int i = (int)Math.Floor(fi), j = (int)Math.Floor(fj);
                double ti = fi - i, tj = fj - j, own = height[at];
                double H(int a, int b) => a >= 0 && b >= 0 && a < nx && b < ny && walkedCell[a * ny + b] && Math.Abs(height[a * ny + b] - own) < 2.5 * cell ? height[a * ny + b] : double.NaN;
                double h00 = H(i, j), h01 = H(i, j + 1), h10 = H(i + 1, j), h11 = H(i + 1, j + 1);
                double di = (h10 + h11 - h00 - h01) / 2, dj = (h01 + h11 - h00 - h10) / 2; // rise per cell
                double slope = Math.Sqrt(di * di + dj * dj);
                if (double.IsNaN(slope) || slope < 0.15 * cell) return 1;
                double h = (h00 * (1 - tj) + h01 * tj) * (1 - ti) + (h10 * (1 - tj) + h11 * tj) * ti;
                double phase = h / 25 - Math.Floor(h / 25), wide = 1.6 * slope / (cell * info.Scale) / 25; // 1.6 px
                return phase < wide ? 0.72 : 1;
            }

            const uint background = 0xFF1C1E24, gold = 0xFFF2C13C; // background = the map's
            System.Threading.Tasks.Parallel.For(0, heightPx, row =>
            {
            for (int k = row * width; k < (row + 1) * width; k++)
            {
                uint c = color[k];
                int at = cellOf[k];
                if (at < 0)
                    // scenery, dimmed; the terrain past the playable area left out
                    pixels[k] = c == AerialView.Empty || AerialView.IsTerrainPixel(c) ? background : Mix(background, Adjust(c, 1), 0.35);
                else if (!hiddenCell[at])
                {
                    uint source = floor[k] != AerialView.Empty ? floor[k] : c;
                    uint gray = Gray(source == AerialView.Empty ? Adjust(0xFF8A8478, 1) : Adjust(source, 1));
                    if (AerialView.IsPlainPixel(source) && Steps(k, at) is < 1 and var dark) gray = Mix(0xFF000000, gray, dark);
                    pixels[k] = AerialView.IsBridgePixel(source) ? Brown(gray)
                        : AerialView.IsTerrainPixel(source) ? Tint(gray, source)
                        : gray;
                }
                else
                {
                    int x = k % width, y = k / width;
                    // the floor tinted yellow, with stripes
                    bool stripe = (x + y) % 9 < 3;
                    uint under = floor[k] != AerialView.Empty ? Gray(Adjust(floor[k], 0.9)) : 0xFF2A2B30;
                    pixels[k] = Mix(under, gold, stripe ? 0.85 : 0.55);
                }
            }
            });
        }

        /// <summary>
        /// Leaves only real hidden paths: the strips and spots that something leaning over a visible path covers (a beam,
        /// a wall's top, a railing, a table) aren't, and the gaps in a covered room (holes in its roof) are part of it.
        /// </summary>
        private static void CleanHidden(bool[] hidden, List<int> walked, int nx, int ny, double areaScale)
        {
            var isWalked = new bool[nx * ny];
            foreach (var k in walked) isWalked[k] = true;
            int[] Around(int k)
            {
                int i = k / ny, j = k % ny;
                return new[] { i > 0 ? k - ny : -1, i < nx - 1 ? k + ny : -1, j > 0 ? k - 1 : -1, j < ny - 1 ? k + 1 : -1 };
            }
            // Groups of the walked cells that `member` takes, with how much of their edge is walked cells it doesn't take.
            void Groups(Func<int, bool> member, Action<List<int>, double> visit)
            {
                var seen = new bool[nx * ny];
                foreach (var start in walked)
                {
                    if (seen[start] || !member(start)) continue;
                    var group = new List<int> { start };
                    seen[start] = true;
                    int open = 0, closed = 0;
                    for (int n = 0; n < group.Count; n++)
                        foreach (var q in Around(group[n]))
                        {
                            if (q < 0 || !isWalked[q]) closed++;
                            else if (!member(q)) open++;
                            else if (!seen[q]) { seen[q] = true; group.Add(q); }
                        }
                    visit(group, (double)open / Math.Max(1, open + closed));
                }
            }

            // holes in a covered place
            var fill = new List<int>();
            Groups(k => !hidden[k], (group, open) => { if (group.Count <= 40 * areaScale && open > 0.7) fill.AddRange(group); });
            foreach (var k in fill) hidden[k] = true;

            // what a 4 x 4 cell square (about 1 m, a passage) doesn't fit in is a strip
            var wide = new bool[nx * ny];
            foreach (var k in walked)
            {
                int i = k / ny, j = k % ny;
                if (i + 3 >= nx || j + 3 >= ny) continue;
                bool all = true;
                for (int a = 0; a < 4 && all; a++)
                for (int b = 0; b < 4 && all; b++)
                    all = hidden[k + a * ny + b];
                if (!all) continue;
                for (int a = 0; a < 4; a++)
                for (int b = 0; b < 4; b++)
                    wide[k + a * ny + b] = true;
            }
            var clear = new List<int>();
            // (a narrow passage between walls stays: it hardly touches the visible path)
            Groups(k => hidden[k] && !wide[k], (group, open) =>
            {
                int visible = 0, all = 0;
                foreach (var k in group)
                    foreach (var q in Around(k))
                    {
                        if (q >= 0 && isWalked[q] && hidden[q]) continue;
                        all++;
                        if (q >= 0 && isWalked[q]) visible++;
                    }
                if (visible > all * 0.3) clear.AddRange(group);
            });
            foreach (var k in clear) hidden[k] = false;
            // small spots in the open: a table, a stall
            clear.Clear();
            Groups(k => hidden[k], (group, open) => { if (group.Count < 6 || group.Count < 80 * areaScale && open > 0.45) clear.AddRange(group); });
            foreach (var k in clear) hidden[k] = false;
        }

        /// <summary>
        /// Height of the top face of a convex volume over a point: the highest point over it of the triangles between
        /// its corners (all inside the volume, and the top face is made of some of them).
        /// </summary>
        private static float TopOf((double X, double Y, float Z)[] v, double x, double y, float fallback)
        {
            double best = double.MinValue;
            for (int a = 0; a < v.Length; a++)
            for (int b = a + 1; b < v.Length; b++)
            for (int c = b + 1; c < v.Length; c++)
            {
                double d = (v[b].Y - v[c].Y) * (v[a].X - v[c].X) + (v[c].X - v[b].X) * (v[a].Y - v[c].Y);
                if (Math.Abs(d) < 1e-6) continue;
                double l1 = ((v[b].Y - v[c].Y) * (x - v[c].X) + (v[c].X - v[b].X) * (y - v[c].Y)) / d;
                double l2 = ((v[c].Y - v[a].Y) * (x - v[c].X) + (v[a].X - v[c].X) * (y - v[c].Y)) / d;
                double l3 = 1 - l1 - l2;
                if (l1 < -1e-6 || l2 < -1e-6 || l3 < -1e-6) continue;
                best = Math.Max(best, l1 * v[a].Z + l2 * v[b].Z + l3 * v[c].Z);
            }
            return best == double.MinValue ? fallback : (float)best;
        }

        private static bool InConvex(Point[] poly, double x, double y)
        {
            int sign = 0;
            for (int i = 0; i < poly.Length; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % poly.Length];
                double cross = (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
                int s = Math.Sign(cross);
                if (s == 0) continue;
                if (sign == 0) sign = s;
                else if (s != sign) return false;
            }
            return true;
        }
    }
}
