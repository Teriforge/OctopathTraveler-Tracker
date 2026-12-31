using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// What is left to do in one zone for 100% completion: chests, hidden items,
    /// enemy weaknesses and missable content.
    /// </summary>
    class ZoneProgress : INotifyPropertyChanged, IHasDetail
    {
        // the 👁 of the zone section opens the zone's map (ChestMapWindow) instead of a text window
        string IHasDetail.DetailTitle => DisplayName;
        string IHasDetail.DetailText => string.Empty;
        bool IHasDetail.HasDetail => true;

        public event PropertyChangedEventHandler? PropertyChanged;

        private bool _isCurrent;
        private List<ZoneEnemyProgress>? _enemies;
        private List<ObtainableItem>? _obtainables;
        private readonly CompletionContext _context;

        public ZoneProgress(string key, IEnumerable<Place> places, IEnumerable<TreasureState> treasures, CompletionContext context)
        {
            Key = key;
            Places = places.ToList();
            Treasures = treasures.ToList();
            _context = context;

            var first = Places[0].Info;
            Name = StripCircledNumbers(first.Name);
            DisplayName = CompletionData.Tr(Name);
            NameColor = first.NameColor;
            BgColor = first.BgColor;

            var data = CompletionData.Instance();
            Data = data.FindZone(Name);
            if (Data == null)
            {
                Data = data.FindParentZone(Name);
                if (Data != null)
                    DataNote = string.Format(ZoneDataFromParent, CompletionData.Tr(Data.Name));
            }
        }

        public string Key { get; }
        /// <summary>English name (used to match the reference data).</summary>
        public string Name { get; }
        /// <summary>Name shown to the user (official Spanish name when the UI is in Spanish).</summary>
        public string DisplayName { get; }
        public string NameColor { get; }
        public string BgColor { get; }
        public List<Place> Places { get; }
        public List<TreasureState> Treasures { get; }
        public CompletionZone? Data { get; }
        public string DataNote { get; } = string.Empty;

        public IEnumerable<uint> PlaceIds => Places.Select(p => p.Info.Value);

        public bool IsVisited => Places.Any(p => p.Visit);

        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent == value) return;
                _isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
            }
        }

        public uint ChestGot => (uint)Treasures.Sum(t => t.Chest);
        public uint ChestTotal => (uint)Treasures.Sum(t => t.Info.Chest);
        public uint HiddenGot => (uint)Treasures.Sum(t => t.HiddenItem);
        public uint HiddenTotal => (uint)Treasures.Sum(t => t.Info.HiddenItem);
        public uint ChestMissing => ChestTotal - ChestGot;
        public uint HiddenMissing => HiddenTotal - HiddenGot;

        public string ChestText => ChestTotal == 0 ? ZoneNone : $"{ChestGot}/{ChestTotal}" + (ChestMissing > 0 ? "  " + string.Format(ZoneMissingCount, ChestMissing) : "  ✔");
        public string HiddenText => HiddenTotal == 0 ? ZoneNone : $"{HiddenGot}/{HiddenTotal}" + (HiddenMissing > 0 ? "  " + string.Format(ZoneMissingCount, HiddenMissing) : "  ✔");

        public List<ZoneEnemyProgress> Enemies => _enemies ??= BuildEnemies();

        /// <summary>Collector flag of an item by English name (null when it is not tracked, e.g. leaves).</summary>
        public bool? IsItemGot(string name) => _context.IsItemGot(name);

        /// <summary>
        /// Whether this very chest / hidden item ("level|label" of the game plans) was taken, from the map's treasure
        /// array in the save (or the live game). Null when unknown.
        /// </summary>
        public bool? IsTreasureTaken(string? key)
        {
            if (GamePlans.TreasureSlot(key) is not { } s) return null;
            var treasure = Treasures.FirstOrDefault(t => s.Places.Contains(t.PlaceId));
            if (treasure == null) return null;
            if (!s.Hidden)
                return s.Slot <= treasure.Info.Chest ? treasure.Slot(s.Slot) : null;
            return s.Slot <= treasure.Info.HiddenItem ? treasure.Slot((int)treasure.Info.Chest + s.Slot) : null;
        }

        // ---- Chest list: the plan drawn from the game's files (numbered chests), or the community sheet without numbers ----

        private List<ChestMapRow>? _chestRows;
        private bool _chestLoadStarted;

        /// <summary>The zone's map once drawn (null while loading, without the game, or not looked up yet).</summary>
        public ZoneMapPage? MapPage { get; private set; }

        public string ChestListStatus { get; private set; } = string.Empty;

        /// <summary>The zone's chests; reading it starts drawing the map the first time.</summary>
        public List<ChestMapRow> ChestRows
        {
            get
            {
                if (!_chestLoadStarted || _chestSource != ChestSourceVersion) LoadChests(false);
                return _chestRows ?? new List<ChestMapRow>();
            }
        }

        public bool HasChestRows => ChestRows.Count > 0;

        public int LockedChestCount => ChestRows.Count(r => r.IsLocked);

        public string ChestSummaryText => LockedChestCount == 0 ? ChestText : $"{ChestText}  ·  {string.Format(ChestLockedCount, LockedChestCount)}";

        public void ReloadChests() => LoadChests(true);

        /// <summary>Rebuilds the chest rows from the loaded map (after a manual "opened" mark changed).</summary>
        public void RebuildChestRows()
        {
            if (_chestRows == null) return;
            _chestRows = ChestMapRow.Build(this, MapPage);
            NotifyChests();
        }

        /// <summary>Bumped when the map source options change (prefer the game plan, game folder): zones reload their map.</summary>
        public static int ChestSourceVersion { get; private set; }

        private int _chestSource;

        public static void ChestSourceChanged() => ChestSourceVersion++;

        private async void LoadChests(bool refresh)
        {
            _chestLoadStarted = true;
            _chestSource = ChestSourceVersion;
            if (refresh) MapPage = null;

            // the plan drawn from the game's files; the community sheet's list meanwhile
            _chestRows ??= ChestMapRow.Build(this, null);
            ChestListStatus = GamePlanLoading;
            NotifyChests();

            ZoneMapPage? plan = null;
            string? planError = null;
            try
            {
                plan = await GamePlans.LoadAsync(PlaceIds, refresh);
            }
            catch (Exception ex)
            {
                planError = ex.Message;
            }

            if (plan != null && plan.MapFiles.Count > 0)
            {
                MapPage = plan;
                _chestRows = ChestMapRow.Build(this, plan);
                ChestListStatus = string.Empty; // no description: the map speaks for itself
            }
            else
            {
                MapPage = null;
                _chestRows = ChestMapRow.Build(this, null);
                ChestListStatus = _chestRows.Count > 0 ? ChestMapFromSheet : ChestMapNone;
                if (!GamePlans.HasGame)
                    ChestListStatus += "\n" + GamePlanNoGame;
                else if (planError != null)
                    ChestListStatus += "\n" + string.Format(GamePlanError, planError);
            }
            NotifyChests();
        }

        private void NotifyChests()
        {
            foreach (var name in new[] { nameof(ChestRows), nameof(HasChestRows), nameof(ShownChests), nameof(AllChestsHidden), nameof(LockedChestCount), nameof(ChestSummaryText), nameof(ChestListStatus), nameof(MapPage) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        /// <summary>True when the reference data marks a chest with this item as missable.</summary>
        public bool IsMissableChestItem(string name) =>
            Data?.Chests.Any(e => e.Missable && CompletionData.ItemKey(e.Item) == CompletionData.ItemKey(name)) ?? false;

        /// <summary>Enemies that count for the Strategist achievement in this zone.</summary>
        public int EnemyTotal => Enemies.Count(e => e.Weakness != null);
        public int EnemyDone => Enemies.Count(e => e.Weakness != null && e.Weakness.IsBreakAll);
        public int EnemyMissing => EnemyTotal - EnemyDone;
        public string EnemyText => EnemyTotal == 0 ? ZoneNone : $"{EnemyDone}/{EnemyTotal}" + (EnemyMissing > 0 ? "  " + string.Format(ZoneMissingCount, EnemyMissing) : "  ✔");

        public IEnumerable<CompletionEntry> ChestItems => Data?.Chests ?? Enumerable.Empty<CompletionEntry>();
        public IEnumerable<CompletionEntry> HiddenItems => Data?.Hidden ?? Enumerable.Empty<CompletionEntry>();

        private List<ZoneMissable>? _missables;

        public bool HasMissableEntries => Missables.Count > 0;

        public bool HasEnemies => Enemies.Count > 0;

        // ---- Compact mode lists: pending first, then what you already have unless the settings hide it ----

        private static bool ShowDone => TrackerSettings.Current.ShowDone;

        /// <summary>The enemies of the zone that count for Strategist.</summary>
        public List<ZoneEnemyProgress> ShownEnemies => Enemies.Where(e => e.Weakness != null && (ShowDone || !e.IsComplete)).ToList();
        public bool HasShownEnemies => ShownEnemies.Count > 0;

        public List<ZoneMissable> ShownMissables => Missables.Where(m => m.IsMissable && (ShowDone || !m.IsDone)).OrderBy(m => m.IsDone).ToList();
        public bool HasShownMissables => ShownMissables.Count > 0;
        public string ShownMissablesTitle => ShowDone ? "⚠ " + TrackerSecMissables : TrackerSecMissablesHeader;

        public List<ObtainableItem> ShownObtainables => Obtainables.Where(o => o.IsGot == false || ShowDone && o.IsDone).ToList();
        public bool HasShownObtainables => ShownObtainables.Count > 0;
        public string ShownObtainablesTitle => ShowDone ? TrackerSecItems : TrackerMissingItems;

        public List<QuestProgress> ShownQuests => Quests.Where(q => ShowDone || !q.IsDone).OrderBy(q => q.IsDone).ToList();
        public bool HasShownQuests => ShownQuests.Count > 0;

        /// <summary>In the order of the map numbers.</summary>
        public List<ChestMapRow> ShownChests => ChestRows.Where(r => ShowDone || !r.IsDone).ToList();
        /// <summary>The zone has chests, but none to list: all opened.</summary>
        public bool AllChestsHidden => HasChestRows && ShownChests.Count == 0;

        public bool HasChestItems => ChestItems.Any();

        public bool HasHiddenItems => HiddenItems.Any();

        public List<ZoneMissable> Missables => _missables ??= BuildMissables();

        private List<ZoneMissable> BuildMissables()
        {
            var list = new List<ZoneMissable>();
            bool Got(string item) => _context.IsItemGot(item) == true;
            if (Data != null)
            {
                list.AddRange(Data.Chests.Where(e => e.Missable).Select(e => new ZoneMissable(TreasureStatesChest, CompletionData.Tr(e.DisplayText), e.DisplayNote, Got(e.Item)) { LostWhen = e.LostWhen }));
                list.AddRange(Data.Hidden.Where(e => e.Missable).Select(e => new ZoneMissable(TreasureStatesHiddenItem, CompletionData.Tr(e.DisplayText), e.DisplayNote, Got(e.Item)) { LostWhen = e.LostWhen }));
                foreach (var e in Data.Npcs)
                {
                    // done when every item the NPC has is obtained; an entry without items ("Weak Points x 3") goes by
                    // the missable items its note names ("Joshua's Weak Points & ..."), else it stays pending
                    var items = CompletionData.ParseNpcItems(e.Item).ToList();
                    var check = items.Count > 0 ? items
                        : CompletionData.Instance().MissableInventory.Select(m => m.Item)
                            .Where(i => e.Note?.Contains(i, StringComparison.OrdinalIgnoreCase) == true).ToList();
                    bool done = check.Count > 0 && check.All(Got);
                    list.Add(new ZoneMissable(e.Missable ? ZoneKindNpcMissable : ZoneKindNpc, NpcEntryText(e.Item, items), e.DisplayNote, done) { LostWhen = e.LostWhen });
                }
                // missable items of the NPCs' path actions (e.g. the Grand Armor a warrior drops when challenged during
                // Olberic chapter 2) that the NPC list of the sheet doesn't have (in any zone: there it is a row already,
                // or it isn't missable, like the Viper Dagger); not the information (weak points...) nor the key items
                // ("* Dragon Egg")
                var sheet = CompletionData.Instance().Zones;
                foreach (var e in Data.NpcItems.Where(e => e.Missable && e.Method != "info" && !e.Item.StartsWith('*') && !e.Item.Contains('\n')))
                {
                    var item = CompletionData.Tr(e.Item);
                    if (list.Any(m => m.Text.Contains(item, StringComparison.OrdinalIgnoreCase))
                        || sheet.Any(z => z.Npcs.Any(n => n.Item.Contains(e.Item, StringComparison.OrdinalIgnoreCase)))) continue;
                    list.Add(new ZoneMissable(ZoneKindNpcMissable, $"{CompletionData.Tr(e.Npc)}: {item}", e.NoteText, Got(e.Item)));
                }
            }
            list.AddRange(Enemies.Where(e => e.IsMissable).Select(e => new ZoneMissable(ZoneKindEnemy, e.DisplayName, e.Note, e.IsComplete)));
            list.AddRange(Enemies.Where(e => e.StealMissable).Select(e => new ZoneMissable(ZoneKindSteal, $"{e.DisplaySteal} ← {e.DisplayName}", e.Data.StealNote, Got(e.Steal!)) { LostWhen = e.Data.Chapter }));
            return list;
        }

        /// <summary>
        /// "Le Mann (NPC)\nItems:\nIntroduction to Adventuring\nOld Coin" → "Lemann: Introducción a la aventura, Moneda antigua";
        /// "Merchant (NPC) x 3" → "Mercader (x3)"; a list of NPCs without items ("...\nWeak Points x 3") → "A, B, C: Puntos débiles (x3)".
        /// </summary>
        private static string NpcEntryText(string raw, List<string> items)
        {
            static string Name(string line) => CompletionData.NpcName(line);
            var lines = raw.Replace("\\n", "\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var nameLines = lines.TakeWhile(l => !CompletionData.IsNpcItemsHeader(l))
                .Where(l => !l.EndsWith(':')).ToList(); // "Steal/Drop:", "Quest:"
            if (items.Count > 0)
                return $"{Name(string.Join(" ", nameLines))}: {string.Join(", ", items.Select(CompletionData.Tr))}";
            if (nameLines.Count > 1 && !nameLines[0].EndsWith('/'))
                return $"{string.Join(", ", nameLines.SkipLast(1).Select(Name))}: {Name(nameLines[^1])}";
            return Name(string.Join(" ", nameLines));
        }

        /// <summary>Missable content not obtained / analysed yet.</summary>
        public List<ZoneMissable> PendingMissables => Missables.Where(m => m.IsMissable && !m.IsDone).ToList();

        public bool HasPendingMissables => Missables.Any(m => m.IsMissable && !m.IsDone);

        private List<NpcProgress>? _npcs;

        /// <summary>NPCs of the zone with something still to get through their path actions.</summary>
        public List<NpcProgress> Npcs => _npcs ??= BuildNpcs();

        public bool HasNpcs => Npcs.Count > 0;

        private List<NpcProgress> BuildNpcs()
        {
            var list = new List<NpcProgress>();
            var gameNpcs = CompletionData.Instance().GameNpcs;
            if (gameNpcs.Count > 0 && _context.HasNpcStates)
            {
                // From the game files + the save's per-NPC flags: every interaction not done yet
                var placeIds = PlaceIds.Select(id => (int)id).ToHashSet();
                foreach (var npc in gameNpcs.Where(n => n.Levels.Any(placeIds.Contains)))
                {
                    var state = _context.NpcState(npc.Uid);
                    var pending = new List<NpcAction>();
                    if (npc.Shop != null)
                        for (int i = 0; i < npc.Shop.Count; i++)
                            if (npc.Shop[i].ItemId > 0 && !(state?.IsPurchased(i) ?? false))
                                pending.Add(NpcAction.ForItem("🛒", ActionPurchase, npc.Shop[i].ItemId, $"({npc.Shop[i].Price:N0} {LeavesUnit})", _context));
                    if (npc.Hear != null && !(state?.Heard ?? false))
                    {
                        if (npc.Hear.Count == 0) pending.Add(new NpcAction("🔍", ActionInquire, ActionInfoOnly, false, false));
                        foreach (var id in npc.Hear) pending.Add(NpcAction.ForItem("🔍", ActionInquire, id, null, _context));
                    }
                    // the game doesn't remember who you beat (IsSwoon only lasts while the NPC is knocked out): a
                    // challenge is listed only for its drop, while that item is still missing
                    if (npc.Battle > 0 && !(state?.Downed ?? false)
                        && NpcAction.ForItem("⚔", ActionChallenge, npc.Battle.Value, null, _context) is { IsNeeded: true } challenge)
                        pending.Add(challenge);
                    if (pending.Count > 0)
                    {
                        // conditions from the community sheet (e.g. "available after chapter 2")
                        var note = Data?.NpcItems.FirstOrDefault(e => CompletionData.ItemKey(System.Text.RegularExpressions.Regex.Replace(e.Npc, @"\s*\(\d+\)$", "")) == CompletionData.ItemKey(npc.NameEn ?? ""))?.NoteText;
                        list.Add(new NpcProgress(npc.Name, note, pending, translated: true));
                    }
                }
                // NPCs where you still need something for the Collector achievement first
                return list.OrderByDescending(n => n.Pending.Any(a => a.IsNeeded)).ThenBy(n => n.Name).ToList();
            }

            if (Data == null) return list;
            foreach (var group in Data.NpcItems.GroupBy(e => e.Npc))
            {
                var pending = group
                    .Select(e => (Entry: e, Got: _context.IsItemGot(e.Item)))
                    .Where(x => x.Got == false)
                    .Select(x => NpcAction.FromSheet(x.Entry))
                    .ToList();
                if (pending.Count > 0)
                    list.Add(new NpcProgress(group.Key, group.First().NoteText, pending));
            }
            return list;
        }

        /// <summary>Everything obtainable here (chests, hidden items, shop, NPCs, enemies, quest rewards), missing first.</summary>
        public List<ObtainableItem> Obtainables => _obtainables ??= BuildObtainables();

        public List<ObtainableItem> MissingObtainables => Obtainables.Where(o => o.IsGot == false).ToList();

        public bool HasObtainables => Obtainables.Count > 0;

        public string ObtainableText
        {
            get
            {
                int tracked = Obtainables.Where(o => o.IsGot != null).Select(o => o.DisplayName).Distinct().Count();
                int missing = MissingObtainables.Select(o => o.DisplayName).Distinct().Count();
                return tracked == 0 ? ZoneNone : missing == 0 ? $"{tracked}/{tracked}  ✔" : $"{tracked - missing}/{tracked}  " + string.Format(ZoneMissingCount, missing);
            }
        }

        public List<QuestProgress> Quests => _context.QuestsInZone(Name);

        public bool HasQuests => Quests.Count > 0;

        public List<QuestProgress> PendingQuests => Quests.Where(q => !q.IsDone).ToList();

        public string QuestText => Quests.Count == 0 ? ZoneNone
            : Quests.Count(q => q.IsDone) + "/" + Quests.Count + (PendingQuests.Count > 0 ? "  " + string.Format(ZoneMissingCount, PendingQuests.Count) : "  ✔");

        private List<ObtainableItem> BuildObtainables()
        {
            var list = new List<ObtainableItem>();
            void Add(string item, string method, bool missable, string? note)
            {
                if (string.IsNullOrWhiteSpace(item)) return;
                list.Add(new ObtainableItem(item, method, _context.IsItemGot(item), missable, note));
            }
            if (Data != null)
            {
                foreach (var e in Data.Chests) Add(e.Item, MethodChest, e.Missable, e.NoteText);
                foreach (var e in Data.Hidden) Add(e.Item, MethodHidden, e.Missable, e.NoteText);
                foreach (var e in Data.Shop) Add(e.Item, string.Format(e.Missable ? MethodShopLater : MethodShop, e.Note), false, null);
                foreach (var e in Data.NpcItems.Where(e => e.Method != "info"))
                {
                    var format = e.Method switch { "inquire" => MethodNpcInquire, "challenge" => MethodNpcChallenge, _ => MethodNpcPurchase };
                    Add(e.Item, string.Format(format, CompletionData.Tr(e.Npc)), e.Missable, e.NoteText);
                }
            }
            foreach (var e in Enemies.Where(e => !string.IsNullOrWhiteSpace(e.Steal)))
                Add(e.Steal!, string.Format(MethodEnemySteal, CompletionData.Tr(e.Name)), e.StealMissable, e.Chapter); // Chapter: in the UI language
            foreach (var q in Quests)
                foreach (var id in q.Quest.RewardItems)
                    list.Add(new ObtainableItem(CompletionData.ItemName(id), string.Format(MethodQuest, q.Title), _context.IsItemIdGot(id), false, q.Quest.RequirementsText, translated: true));

            // missing first, then items you can't track (money...), then obtained
            return list.OrderBy(o => o.IsGot == false ? 0 : o.IsGot == null ? 1 : 2).ThenBy(o => o.DisplayName).ToList();
        }

        /// <summary>
        /// What is left in the zone: chests, hidden items, enemies' weaknesses and items for the Collector achievement.
        /// An item that only comes from a chest / hidden item still to be taken counts once, as that chest.
        /// </summary>
        public int PendingCount => (int)ChestMissing + (int)HiddenMissing + EnemyMissing + (_missingItems ??= MissingObtainables
            .GroupBy(o => o.DisplayName)
            .Count(g => g.Any(o => !(o.Method == MethodChest && ChestMissing > 0 || o.Method == MethodHidden && HiddenMissing > 0))));

        private int? _missingItems;

        public bool HasPending => PendingCount > 0;

        public string PendingText => HasPending ? string.Format(ZonePendingCount, PendingCount) : "✔";

        public bool HasMissable => HasPendingMissables;

        private List<ZoneEnemyProgress> BuildEnemies()
        {
            // the enemies the game puts in this zone's battles: when two share a name, the one fought here
            var gameIds = GamePlans.EnemyIdsOfPlaces(PlaceIds, out var loading);
            if (gameIds == null && loading != null && System.Threading.SynchronizationContext.Current != null)
                loading.ContinueWith(_ => RebuildEnemies(), System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
            EnemyWeakness? Weakness(CompletionEnemy enemy)
            {
                if (!_context.WeaknessesByKey.TryGetValue(CompletionData.EnemyKey(enemy.Name), out var all)) return null;
                // the forced "Brigand 2" of Olberic's chapter 1 is not the "Brigand II" that counts for Strategist
                if (enemy.IsBoss && all.All(w => w.Info.Name.Trim() != enemy.Name)) return null;
                return gameIds != null && all.Count > 1 && all.FirstOrDefault(w => gameIds.Contains(w.Num)) is { } here ? here : all[0];
            }
            var placeIds = PlaceIds.ToList();
            var enemies = CompletionData.Instance().FindEnemiesInZone(Name)
                .Select(e => new ZoneEnemyProgress(e, Name, Weakness(e), _context.Encounters, placeIds))
                .ToList();
            // Pending first, bosses last.
            return enemies.OrderBy(e => e.Weakness == null ? 2 : e.IsComplete ? 1 : 0).ThenBy(e => e.Name).ToList();
        }

        /// <summary>Picks the zone's enemies again once the game's tables are read (enemies sharing a name).</summary>
        private void RebuildEnemies()
        {
            if (_enemies == null) return;
            _enemies = null;
            foreach (var name in new[] { nameof(Enemies), nameof(HasEnemies), nameof(EnemyTotal), nameof(EnemyDone), nameof(EnemyMissing), nameof(EnemyText),
                nameof(ShownEnemies), nameof(HasShownEnemies), nameof(PendingCount), nameof(HasPending), nameof(PendingText) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public static string StripCircledNumbers(string name)
        {
            var chars = name.Where(c => c < '①' || c > '⑳').ToArray();
            return new string(chars).Trim();
        }
    }

    class ZoneEnemyProgress : IHasDetail
    {
        public string DetailTitle => DisplayName;
        public string DetailText => string.Join("\n\n", new[] { Note, EncounterNote, Steal == null ? null : $"{ZoneColSteal}: {DisplaySteal}", Data.DisplayLocationText }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        public bool HasDetail => !string.IsNullOrWhiteSpace(Note) || EncounterNote.Length > 0;

        public ZoneEnemyProgress(CompletionEnemy data, string zoneName, EnemyWeakness? weakness,
            GamePlans.EncounterProgress? progress = null, IReadOnlyCollection<uint>? placeIds = null)
        {
            Data = data;
            Weakness = weakness;
            Levels = data.LevelsIn(zoneName) ?? string.Empty;
            _progress = progress;
            _placeIds = placeIds ?? Array.Empty<uint>();
        }

        private readonly GamePlans.EncounterProgress? _progress;
        private readonly IReadOnlyCollection<uint> _placeIds;
        private bool _oddsRead;
        private double _here, _hereLater;
        private bool _gone;
        private List<(int Place, double Rate)> _elsewhere = new();

        /// <summary>
        /// The odds of the random battles (game tables) at the save's point of the story: here, later here, elsewhere,
        /// and whether it can't appear in any random battle any more. False when unknown (no game, no save, boss).
        /// </summary>
        private bool ReadOdds()
        {
            if (_oddsRead) return _elsewhere != null;
            _oddsRead = true;
            _elsewhere = null!;
            if (Weakness == null || _progress is not { } progress) return false;
            int id = (int)Weakness.Num;
            var places = GamePlans.PlacesOfEnemy(id).ToList();
            if (places.Count == 0) return false; // not in random battles (boss, event battle)
            var elsewhere = new List<(int Place, double Rate)>();
            bool possible = false;
            foreach (var place in places)
            {
                if (GamePlans.OddsAt(place, id, progress) is not { } odds) return false;
                possible |= odds.Now > 0 || odds.Later > 0;
                if (_placeIds.Contains((uint)place))
                {
                    _here = Math.Max(_here, odds.Now);
                    _hereLater = Math.Max(_hereLater, odds.Later);
                }
                else if (odds.Now > 0)
                    elsewhere.Add((place, odds.Now));
            }
            _gone = !possible;
            _elsewhere = elsewhere.OrderByDescending(e => e.Rate).ToList();
            return true;
        }

        /// <summary>Can't appear in any random battle any more (its stage of the story is over).</summary>
        public bool IsGone => ReadOdds() && _gone && !IsComplete;

        /// <summary>"17 %" of the random battles here now; "—" not now; "✖" never again; empty when unknown.</summary>
        public string RateText => !ReadOdds() ? string.Empty : _here > 0 ? $"{_here:0.#} %" : _gone ? "✖" : "—";

        public string EncounterNote
        {
            get
            {
                if (!ReadOdds()) return string.Empty;
                if (_gone) return EnemyOddsGone;
                var lines = new List<string>();
                if (_here > 0) lines.Add(string.Format(EnemyOddsHere, $"{_here:0.#} %"));
                if (_hereLater > _here) lines.Add(string.Format(EnemyOddsLater, $"{_hereLater:0.#} %"));
                if (_elsewhere.Count > 0)
                {
                    var places = Info.Instance().Places;
                    var names = _elsewhere
                        .Select(e => (Name: places.FirstOrDefault(p => p.Value == (uint)e.Place) is { } p ? ZoneProgress.StripCircledNumbers(p.DisplayName) : $"#{e.Place}", e.Rate))
                        .GroupBy(e => e.Name).Select(g => $"{g.Key} ({g.Max(e => e.Rate):0.#} %)").Take(4);
                    lines.Add(string.Format(EnemyOddsElsewhere, string.Join(", ", names)));
                }
                return string.Join("\n", lines);
            }
        }

        public CompletionEnemy Data { get; }
        public EnemyWeakness? Weakness { get; }

        public string Name => Data.Name;
        public string DisplayName => CompletionData.Tr(Data.Name);
        public string? DisplaySteal => Steal == null ? null : CompletionData.Tr(Steal);
        public string Levels { get; }
        public string? Chapter => Data.DisplayChapter;
        public string? Steal => Data.Steal;
        public bool StealMissable => Data.StealMissable;
        public bool IsMissable => Data.Missable;
        public string? Note => IsMissable ? string.Format(MissableEnemyNote, Data.DisplayLocationText) : CompletionData.Loc(Data.Note, null);

        public string KindText => Data.Kind switch
        {
            "boss" => ZoneEnemyBoss,
            "miniboss" => ZoneEnemyMiniBoss,
            _ => ZoneEnemyNormal,
        };

        public bool IsComplete => Weakness?.IsBreakAll ?? false;

        /// <summary>"2/5", or "✔ 5/5" when every weakness is revealed (compact mode).</summary>
        public string RevealedText => Weakness == null ? string.Empty : (IsComplete ? "✔ " : string.Empty) + Weakness.RevealedProgress;

        public string WeaknessText => Weakness == null ? ZoneEnemyNotRequired : (IsComplete ? "✔ " : "✖ ") + Weakness.RevealedProgress;
    }

    /// <summary>Something with extra information the tracker can open in its own window (the 👁).</summary>
    interface IHasDetail
    {
        string DetailTitle { get; }
        string DetailText { get; }
        bool HasDetail { get; }
        /// <summary>Entries with a window of their own shown inside this one, each with its 👁 (the NPCs of a story).</summary>
        IReadOnlyList<IHasDetail> DetailLinks => Array.Empty<IHasDetail>();
        string DetailLinksTitle => string.Empty;
        /// <summary>Text shown after the links.</summary>
        string DetailTextAfter => string.Empty;
    }

    class ZoneMissable : IHasDetail
    {
        public ZoneMissable(string kind, string text, string? note, bool isDone)
        {
            Kind = kind;
            Text = text;
            Note = note ?? string.Empty;
            IsDone = isDone;
        }

        public string Kind { get; }
        public string Text { get; }
        public string Note { get; }
        /// <summary>When it can no longer be obtained (see <see cref="StoryProgress.IsPast"/>), null when unknown.</summary>
        public string? LostWhen { get; init; }
        public bool IsMissable => Kind != ZoneKindNpc;
        /// <summary>Already obtained / analysed.</summary>
        public bool IsDone { get; }

        public string DetailTitle => Text;
        public string DetailText => Note;
        public bool HasDetail => Note.Length > 0;
    }

    /// <summary>One missable thing of the whole game, for the Missables tab (merged over the zones it appears in).</summary>
    class MissableRow
    {
        public MissableRow(string kind, string text, string? note, bool isDone)
        {
            Kind = kind;
            Text = text;
            Note = note?.Replace("\\n", "\n").Trim() ?? string.Empty;
            IsDone = isDone;
        }

        /// <summary>"Cofre", "Enemigo"... (without the "⚠" and ":" of the zone tab labels).</summary>
        public string Kind { get; }
        public string Text { get; set; }
        public string Note { get; }
        public bool IsDone { get; }
        /// <summary>When it can no longer be obtained (see <see cref="StoryProgress.IsPast"/>).</summary>
        public string? LostWhen { get; set; }
        /// <summary>Not obtained and its moment has passed in the story: it can't be obtained any more.</summary>
        public bool IsLost { get; set; }
        /// <summary>Still obtainable.</summary>
        public bool IsPending => !IsDone && !IsLost;
        public List<ZoneProgress> Zones { get; } = new();
        /// <summary>Position of the first zone in the zone list (game order), for sorting.</summary>
        public int Order { get; set; } = int.MaxValue;

        public bool IsCurrent => Zones.Any(z => z.IsCurrent);
        public string ZoneText => Zones.Count == 0 ? "—" : (IsCurrent ? "📍 " : "") + string.Join(", ", Zones.Select(z => z.DisplayName));
        public string StateIcon => IsDone ? "✔" : IsLost ? "✖" : "⚠";
        public string StateText => IsDone ? MissablesStateDone : IsLost ? MissablesStateLost : MissablesStatePending;

        public bool Matches(string search) =>
            Text.Contains(search, StringComparison.OrdinalIgnoreCase)
            || Kind.Contains(search, StringComparison.OrdinalIgnoreCase)
            || Note.Contains(search, StringComparison.OrdinalIgnoreCase)
            || Zones.Any(z => z.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) || z.Name.Contains(search, StringComparison.OrdinalIgnoreCase));

        /// <summary>Kind label of a <see cref="ZoneMissable"/> for the Missables tab.</summary>
        public static string KindLabel(string zoneKind)
        {
            if (zoneKind == TreasureStatesChest) return MissablesKindChest;
            if (zoneKind == TreasureStatesHiddenItem) return MissablesKindHidden;
            return zoneKind.Replace("⚠", "").Trim().TrimEnd(':').Trim();
        }

        /// <summary>
        /// Every missable thing: the missable entries of each zone (chests, hidden items, NPCs, enemies, steals), then
        /// the missable items of the Collector list and the missable enemies that no zone lists.
        /// </summary>
        public static List<MissableRow> Build(IList<ZoneProgress> zones, IEnumerable<ItemInventoryState> items, IEnumerable<EnemyWeakness> enemies, StoryProgress story)
        {
            var rows = new Dictionary<string, MissableRow>();
            string enemyKind = KindLabel(ZoneKindEnemy), stealKind = KindLabel(ZoneKindSteal);
            // zones with their own data first: a zone that borrows its parent's data only adds what the parent lacks
            foreach (var zone in zones.OrderBy(z => z.DataNote.Length > 0 ? 1 : 0))
            {
                bool borrowed = zone.DataNote.Length > 0;
                int order = zones.IndexOf(zone);
                foreach (var m in zone.Missables.Where(m => m.IsMissable))
                {
                    string kind = KindLabel(m.Kind);
                    string key = kind + "|" + m.Text + "|" + m.Note;
                    if (!rows.TryGetValue(key, out var row))
                        rows[key] = row = new MissableRow(kind, m.Text, m.Note, m.IsDone) { LostWhen = m.LostWhen };
                    else if (borrowed && kind != enemyKind && kind != stealKind)
                        continue;
                    if (!row.Zones.Contains(zone)) row.Zones.Add(zone);
                    row.Order = Math.Min(row.Order, order);
                }
            }

            var list = rows.Values.ToList();
            // the zones' enemy rows, by their reference data (the sheet may spell a name differently, "Sea Birdian 4")
            var zoneEnemies = new Dictionary<CompletionEnemy, MissableRow>();
            foreach (var zone in zones)
                foreach (var e in zone.Enemies.Where(e => e.IsMissable))
                    if (list.FirstOrDefault(r => r.Kind == enemyKind && r.Text == e.DisplayName && r.Zones.Contains(zone)) is { } row)
                        zoneEnemies.TryAdd(e.Data, row);
            foreach (var enemy in enemies.Where(e => e.Info.IsMissable))
            {
                string name = enemy.Info.DisplayName;
                if (enemy.Info.Completion is { } data && zoneEnemies.TryGetValue(data, out var row))
                {
                    row.Text = name; // the game's name
                    continue;
                }
                if (list.Any(r => r.Kind == enemyKind && string.Equals(r.Text, name, StringComparison.OrdinalIgnoreCase))) continue;
                list.Add(new MissableRow(enemyKind, name, enemy.Info.MissableNote, enemy.IsBreakAll));
            }
            foreach (var item in items.Where(s => s.IsMissable && s.TypeName != "UNKNOWN"))
            {
                string name = item.DisplayName;
                if (list.Any(r => r.Kind != enemyKind && r.Text.Contains(name, StringComparison.OrdinalIgnoreCase))) continue;
                // information (journal entries, weak points) already explained by an NPC row
                if (item.TypeName.Equals("Knowledge", StringComparison.OrdinalIgnoreCase)
                    && list.Any(r => CompletionData.ItemKey(r.Note).Contains(CompletionData.ItemKey(item.Name)) || CompletionData.ItemKey(r.Note).Contains(CompletionData.ItemKey(name)))) continue;
                list.Add(new MissableRow(MissablesKindItem, name, item.MissableNote, item.IsGot) { LostWhen = CompletionData.Instance().FindLostWhen(item.Name) });
            }
            foreach (var row in list)
                row.IsLost = !row.IsDone && story.IsPast(row.LostWhen);
            // the zone you are in first, then in the order of the zone list
            return list.OrderBy(r => r.IsCurrent ? 0 : 1).ThenBy(r => r.Order).ThenBy(r => r.Kind).ThenBy(r => r.Text).ToList();
        }
    }

    /// <summary>An NPC with items or information still to get through the travelers' path actions.</summary>
    class NpcProgress : IHasDetail
    {
        public NpcProgress(string npc, string? note, List<NpcAction> pending, bool translated = false)
        {
            Name = translated ? npc : CompletionData.Tr(npc);
            Note = note?.Replace("\\n", "\n") ?? string.Empty;
            Pending = pending;
        }

        public string Name { get; }
        public string Note { get; }
        public List<NpcAction> Pending { get; }

        public string DetailTitle => Name;
        public string DetailText => Note;
        public bool HasDetail => Note.Length > 0;
    }

    class NpcAction
    {
        public NpcAction(string icon, string action, string item, bool isMissable, bool isNeeded)
        {
            Icon = icon;
            Action = action;
            Item = item;
            IsMissable = isMissable;
            IsNeeded = isNeeded;
        }

        /// <summary>An interaction that gives an item (by game item ID).</summary>
        public static NpcAction ForItem(string icon, string action, int itemId, string? suffix, CompletionContext context)
        {
            var name = CompletionData.ItemName(itemId);
            // "A Hidden Item" is the game's placeholder for inquiry rewards, not a collectible
            bool needed = context.IsItemIdGot(itemId) == false && CompletionData.ItemNameEn(itemId) != "A Hidden Item";
            bool missable = CompletionData.Instance().FindMissableItemNote(CompletionData.ItemNameEn(itemId)) != null;
            return new NpcAction(icon, action, suffix == null ? name : $"{name} {suffix}", missable, needed);
        }

        /// <summary>Fallback without game data: an entry of the community sheet.</summary>
        public static NpcAction FromSheet(CompletionNpcItem entry)
        {
            var (icon, action) = entry.Method switch
            {
                "purchase" => ("🛒", ActionPurchase),
                "inquire" => ("🔍", ActionInquireHidden),
                "info" => ("🔍", ActionInquire),
                "challenge" => ("⚔", ActionChallenge),
                _ => ("•", entry.Method),
            };
            return new NpcAction(icon, action, CompletionData.Tr(entry.Item), entry.Missable, true);
        }

        public string Icon { get; }
        public string Action { get; }
        public string Item { get; }
        public bool IsMissable { get; }
        /// <summary>The item is still missing for the Collector achievement.</summary>
        public bool IsNeeded { get; }
    }

    /// <summary>Lookups shared by all zones of a loaded save.</summary>
    class CompletionContext
    {
        private readonly Dictionary<string, uint> _itemIdByKey = new();
        private readonly HashSet<uint> _gotItemIds;
        private readonly HashSet<uint> _notNeededItemIds;
        private readonly Dictionary<string, List<QuestProgress>> _questsByZone;

        private readonly List<NpcSaveState> _npcStates;

        public CompletionContext(IReadOnlyDictionary<string, IReadOnlyList<EnemyWeakness>> weaknessesByKey, IEnumerable<ItemInventoryState> inventory,
            IEnumerable<QuestProgress> quests, List<NpcSaveState> npcStates)
        {
            WeaknessesByKey = weaknessesByKey;
            _npcStates = npcStates;
            foreach (var item in Info.Instance().ItemInventory)
                _itemIdByKey.TryAdd(CompletionData.ItemKey(item.Name), item.Value);
            // the names the info sheet spells its own way: "Bottle Breath" is the game's "Bottled Breath"
            foreach (var item in Info.Instance().ItemInventory.Where(i => i.Value > 0))
                if (CompletionData.ItemKey(CompletionData.ItemNameEn((int)item.Value)) is { Length: > 0 } key)
                    _itemIdByKey.TryAdd(key, item.Value);
            _gotItemIds = new HashSet<uint>(inventory.Where(s => s.IsGot).Select(s => s.ID));
            _notNeededItemIds = new HashSet<uint>(inventory.Where(s => s.IsNotNeeded).Select(s => s.ID));
            _questsByZone = quests.Where(q => q.Quest.Zone != null)
                .GroupBy(q => CompletionData.ZoneKey(q.Quest.Zone!)).ToDictionary(g => g.Key, g => g.ToList());
            _eventChecks = ReadFlagWords("EventCheckFlag");
            _eventFlags = ReadFlagWords("BitFlag");
            int? points = null;
            try
            {
                if (Util.FindFirstAddress("MainProgressPoint", 0, false) is { } address)
                {
                    var gvas = new GVAS(null);
                    gvas.AppendValue(address);
                    points = (int)gvas.ReadNumber("MainProgressPoint");
                }
            }
            catch (Exception)
            {
                // unexpected layout: no encounter odds
            }
            Encounters = points is { } p && _eventFlags.Length > 0 ? new GamePlans.EncounterProgress(p, IsEventFlag) : null;
        }

        private readonly uint[] _eventChecks;
        private readonly uint[] _eventFlags;

        /// <summary>
        /// The save's story points (MainProgressPoint: 1 / 4 / 8 / 16 per chapter 1 / 2 / 3 / 4 completed) and event
        /// flags, which pick the random battle tables; null when unknown.
        /// </summary>
        public GamePlans.EncounterProgress? Encounters { get; }

        private bool IsEventFlag(int flag) => flag >= 0 && flag / 32 < _eventFlags.Length && ((_eventFlags[flag / 32] >> (flag % 32)) & 1) == 1;

        /// <summary>
        /// Bit flag arrays of the save (32 per entry): EventCheckFlag = journal records seen; BitFlag = event flags.
        /// </summary>
        private static uint[] ReadFlagWords(string name)
        {
            try
            {
                var address = Util.FindFirstAddress(name, 0, false);
                if (address == null) return Array.Empty<uint>();
                var gvas = new GVAS(null);
                gvas.AppendValue(address);
                var words = new List<uint>();
                for (int i = 0; gvas.HasKey(name + "_" + i); i++)
                    words.Add(gvas.ReadNumber(name + "_" + i));
                return words.ToArray();
            }
            catch (Exception)
            {
                return Array.Empty<uint>(); // unexpected layout: those flags stay unknown
            }
        }

        /// <summary>A journal entry was added (any of its flags is set); null when unknown.</summary>
        private bool? IsJournalSeen(int[] flags)
        {
            if (_eventChecks.Length == 0) return null;
            return flags.Any(f => f >= 0 && f / 32 < _eventChecks.Length && ((_eventChecks[f / 32] >> (f % 32)) & 1) == 1);
        }

        /// <summary>Weakness entries by enemy name key, in EnemyID order (more than one when enemies share a name).</summary>
        public IReadOnlyDictionary<string, IReadOnlyList<EnemyWeakness>> WeaknessesByKey { get; }

        /// <summary>Collector flag of an item by English name; null if it is not an inventory item (leaves...) or doesn't count.</summary>
        public bool? IsItemGot(string name)
        {
            var key = CompletionData.ItemKey(System.Text.RegularExpressions.Regex.Replace(name, @"\s*\((locked|x\d+)\)\s*$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            if (_itemIdByKey.TryGetValue(key, out var id)) return IsItemIdGot((int)id);
            // "Journal Entry: True Belief": a story record of the journal, not an item
            return CompletionData.JournalFlags(name) is { } flags ? IsJournalSeen(flags) : null;
        }

        public bool? IsItemIdGot(int id) => id > 0 && !_notNeededItemIds.Contains((uint)id) ? _gotItemIds.Contains((uint)id) : null;

        public bool HasNpcStates => _npcStates.Count > 0;

        /// <summary>Path action flags of an NPC (by NPC_UnqIndex), null if out of range.</summary>
        public NpcSaveState? NpcState(int uid) => uid >= 0 && uid < _npcStates.Count ? _npcStates[uid] : null;

        public List<QuestProgress> QuestsInZone(string zoneName) =>
            _questsByZone.TryGetValue(CompletionData.ZoneKey(zoneName), out var list) ? list : new List<QuestProgress>();
    }

    class ObtainableItem : IHasDetail
    {
        public string DetailTitle => DisplayName;
        public string DetailText => Method + "\n\n" + Note;
        public bool HasDetail => HasNote;

        public ObtainableItem(string name, string method, bool? isGot, bool isMissable, string? note, bool translated = false)
        {
            Name = name;
            DisplayName = translated ? name : CompletionData.Tr(name);
            Method = method;
            IsGot = isGot;
            IsMissable = isMissable;
            Note = note?.Replace("\\n", "\n") ?? string.Empty;
        }

        public string Name { get; }
        public string DisplayName { get; }
        public string Method { get; }
        /// <summary>Collector flag (ever obtained); null when not tracked (leaves, unknown name).</summary>
        public bool? IsGot { get; }
        public bool IsDone => IsGot == true;
        public bool IsMissable { get; }
        public string Note { get; }
        public bool HasNote => Note.Length > 0;
        public string StatusText => IsGot == true ? ItemGot : IsGot == false ? ItemMissing : ItemNotTracked;
    }

    class QuestProgress : IHasDetail
    {
        public string DetailTitle => Title;
        public string DetailText => string.Join("\n\n", new[] { $"{StateText} · {Zone} · {Npc}", RewardText, Requirements }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        public string DetailTextAfter => SolutionNotes;
        public IReadOnlyList<IHasDetail> DetailLinks => NpcLocations;
        public string DetailLinksTitle => QuestNpcLocations;
        public bool HasDetail => Requirements.Length > 0 || HasLocations || HasSolutionNotes;

        /// <summary>
        /// What each solution does to NPCs ("⚠ Depends on the solution:\n• Purchase / Steal: Awkward Boy disappears"...);
        /// empty when the solution changes nothing.
        /// </summary>
        public string SolutionNotes => _solutionNotes ??= BuildSolutionNotes();
        private string? _solutionNotes;
        public bool HasSolutionNotes => SolutionNotes.Length > 0;
        /// <summary>"⚠ " in front of the title of a pending side story whose solution matters.</summary>
        public string SolutionMark => HasSolutionNotes && !IsDone ? "⚠ " : string.Empty;
        public string ToolTipText => string.Join("\n\n", new[] { Requirements, SolutionNotes }.Where(s => s.Length > 0));

        /// <summary>The NPCs of the story whose place is known; each opens its own window with the description.</summary>
        public IReadOnlyList<QuestNpcLocation> NpcLocations => Quest.Locations ?? (IReadOnlyList<QuestNpcLocation>)Array.Empty<QuestNpcLocation>();
        public bool HasLocations => NpcLocations.Count > 0;

        private string BuildSolutionNotes()
        {
            var effects = CompletionData.SolutionEffects(Quest.TitleEn);
            if (effects.Count == 0) return string.Empty;
            var lines = effects.GroupBy(e => e.Solution)
                .Select(g => $"• {CompletionData.SolutionName(g.Key)}: {string.Join("; ", g.Select(e => e.Text).Distinct())}");
            return $"⚠ {SolutionEffectsTitle}\n{string.Join("\n", lines)}";
        }

        public QuestProgress(CompletionQuest quest, uint state, uint clearIndex)
        {
            Quest = quest;
            State = state;
            ClearIndex = clearIndex;
        }

        public CompletionQuest Quest { get; }
        /// <summary>0 not started, 1 in progress, 2 completed (save MissionState_).</summary>
        public uint State { get; }
        public uint ClearIndex { get; }

        public string Title => Quest.Title;
        public bool IsDone => State >= 2;
        public bool IsActive => State == 1;
        public string Zone => Quest.Zone == null ? RegionName : CompletionData.Tr(Quest.Zone);
        public string RegionName => Quest.Area switch
        {
            0 => CompletionData.Tr("Frostlands"), 1 => CompletionData.Tr("Flatlands"), 2 => CompletionData.Tr("Coastlands"), 3 => CompletionData.Tr("Highlands"),
            4 => CompletionData.Tr("Sunlands"), 5 => CompletionData.Tr("Riverlands"), 6 => CompletionData.Tr("Cliftlands"), 7 => CompletionData.Tr("Woodlands"),
            _ => string.Empty,
        };
        public string Npc => CompletionData.Tr(Quest.Npc);
        public string Requirements => Quest.RequirementsText;

        public string RewardText
        {
            get
            {
                var parts = new List<string>();
                if (Quest.Money > 0) parts.Add($"{Quest.Money:N0} {LeavesUnit}");
                parts.AddRange(Quest.RewardItems.Select(CompletionData.ItemName));
                return string.Join(", ", parts);
            }
        }

        public string StateText => State switch
        {
            0 => QuestStateNone,
            1 => QuestStateActive,
            _ => Quest.Solutions > 1 && ClearIndex > 0 ? $"{QuestStateDone} ({string.Format(QuestSolution, ClearIndex)})" : QuestStateDone,
        };

        public string StateIcon => State switch { 0 => "○", 1 => "◐", _ => "✔" };
    }

    class CompletionSummary
    {
        public string Strategist { get; init; } = string.Empty;
        public string TreasureHunter { get; init; } = string.Empty;
        public string EagleEyed { get; init; } = string.Empty;
        public string Collector { get; init; } = string.Empty;
        public string Places { get; init; } = string.Empty;
        public string MissableEnemies { get; init; } = string.Empty;
        public string MissableItems { get; init; } = string.Empty;
        public string Quests { get; init; } = string.Empty;

        public static string Progress(int done, int total)
        {
            if (total <= 0) return "-";
            // rounded down: 577/578 is not 100 % yet
            return $"{done}/{total} ({Math.Floor(done * 100d / total) / 100:P0})" + (done >= total ? " ✔" : string.Empty);
        }
    }
}
