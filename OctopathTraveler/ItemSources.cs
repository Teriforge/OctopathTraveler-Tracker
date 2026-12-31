using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// Everywhere an item of the Collector list can be obtained, zone by zone: chests, hidden items, shops, NPCs, side
    /// stories and enemies. Shown in a <see cref="DetailWindow"/> (the 📍 button of the Collector tab).
    /// </summary>
    class ItemSources : IHasDetail
    {
        private enum Kind { Chest, Hidden, Shop, Npc, Quest, Enemy }

        private record Source(string Zone, Kind Kind, string Method, string? Note, string? DropRate = null)
        {
            /// <summary>The highest chance, to sort by it.</summary>
            public int Rate => int.TryParse(DropRate?.Split('-')[^1], out int rate) ? rate : 0;
        }

        /// <summary>What each traveler wears at the start (the game's PlayableCharacterDB): item ID → travelers.</summary>
        private static readonly Dictionary<int, string[]> StartingGear = new()
        {
            [1229] = new[] { "Primrose", "Therion" },
            [1430] = new[] { "Tressa", "H'aanit" },
            [1532] = new[] { "Cyrus", "Ophilia" },
            [1740] = new[] { "Olberic", "Tressa" },
            [1741] = new[] { "Primrose", "H'aanit", "Therion" },
            [1742] = new[] { "Cyrus", "Ophilia", "Alfyn" },
            [1848] = new[] { "Olberic", "Tressa" },
            [1849] = new[] { "Primrose", "H'aanit", "Therion" },
            [1850] = new[] { "Cyrus", "Ophilia", "Alfyn" },
        };

        private readonly ItemInventoryState _item;
        private readonly HashSet<string> _keys;
        private readonly int _id;
        private readonly List<Source> _sources = new();
        private readonly string? _currentZone;
        private readonly StoryProgress _story;

        public ItemSources(ItemInventoryState item, DataContext context)
        {
            _item = item;
            _id = (int)item.ID;
            // the info sheet spells some names its own way ("Bottle Breath" is the game's "Bottled Breath")
            _keys = new[] { item.HasType ? item.Name : string.Empty, CompletionData.ItemNameEn(_id) }.Select(KeyOf).Where(k => k.Length > 0).ToHashSet();
            _currentZone = context.CurrentZone?.DisplayName;
            _story = context.Story;

            var data = CompletionData.Instance();
            if (_id > 0) AddNpcsOfTheGame(data);
            foreach (var zone in data.Zones) AddZone(zone);
            foreach (var quest in context.Quests.Where(q => _id > 0 && q.Quest.RewardItems.Contains(_id)))
            {
                // "West S'warkii Trail (quest giver location is actually in the Woodlands...)": the remark goes below
                var remark = Regex.Match(quest.Zone, @"^([^(（]+)[(（](.{12,})[)）]$");
                Add(remark.Success ? remark.Groups[1].Value.Trim() : quest.Zone, Kind.Quest, $"{string.Format(MethodQuest, quest.Title)} ({quest.StateText})", remark.Success ? remark.Groups[2].Value : null);
            }
            foreach (var enemy in data.Enemies.Where(e => !string.IsNullOrWhiteSpace(e.Steal) && Is(e.Steal!)))
                foreach (var location in enemy.Locations)
                    AddMissable(ZoneName(location.Zone), Kind.Enemy, string.Format(MethodEnemySteal, CompletionData.Tr(enemy.Name)), enemy.DisplayChapter, enemy.StealMissable, enemy.Chapter, enemy.DropRate);
        }

        /// <summary>Weak points, conditions...: told by the NPC, not an item they hide.</summary>
        private bool IsKnowledge => _item.TypeName.Equals("Knowledge", StringComparison.OrdinalIgnoreCase);

        public int Count => _sources.Count;

        public string DetailTitle => _item.HasType ? _item.DisplayName : CompletionData.ItemName(_id);

        public bool HasDetail => true;

        public string DetailText
        {
            get
            {
                var parts = new List<string> { _item.IsGot ? ItemGot : _item.IsNotNeeded ? ItemNotNeededTip : ItemMissing };
                bool starting = StartingGear.TryGetValue(_id, out var travelers);
                if (starting) parts.Add("• " + string.Format(ItemWhereStart, string.Join(", ", travelers!.Select(CompletionData.Tr))));
                // the zone you are in first; the zones where only enemies have it last, the best chance first
                parts.AddRange(_sources.GroupBy(s => s.Zone)
                    .OrderBy(g => g.Key == _currentZone ? 0 : 1).ThenBy(g => g.Min(s => s.Kind) == Kind.Enemy ? 1 : 0)
                    .ThenByDescending(g => g.Min(s => s.Kind) == Kind.Enemy ? g.Max(s => s.Rate) : 0)
                    .Select(g => $"📍 {g.Key}\n" + string.Join("\n", g.OrderBy(s => s.Kind).ThenByDescending(s => s.Kind == Kind.Enemy ? s.Rate : 0).GroupBy(s => (s.Method, s.Note, s.DropRate)).Select(Line))));
                if (_sources.Count == 0 && !starting) parts.Add(_item.IsMissable ? _item.MissableNote : ItemWhereNone);
                return string.Join("\n\n", parts);
            }
        }

        private static string Line(IGrouping<(string Method, string? Note, string? DropRate), Source> same) =>
            $"   • {same.Key.Method}{(same.Count() > 1 ? $" (x{same.Count()})" : string.Empty)}"
            + (same.Key.DropRate == null ? string.Empty : " — " + string.Format(ItemWhereDrop, same.Key.DropRate))
            + (string.IsNullOrWhiteSpace(same.Key.Note) ? string.Empty : $"\n      {same.Key.Note!.Trim().Replace("\n", "\n      ")}");

        private void AddZone(CompletionZone zone)
        {
            var name = ZoneName(zone.Name);
            foreach (var e in zone.Chests.Where(e => Is(e.Item)))
                AddMissable(name, Kind.Chest, MethodChest, e.DisplayNote, e.Missable, e.LostWhen);
            foreach (var e in zone.Hidden.Where(e => Is(e.Item)))
                AddMissable(name, Kind.Hidden, MethodHidden, e.DisplayNote, e.Missable, e.LostWhen);
            foreach (var e in zone.Shop.Where(e => Is(e.Item)))
                Add(name, Kind.Shop, string.Format(e.Missable ? MethodShopLater : MethodShop, e.Note), null);
            foreach (var e in zone.NpcItems.Where(e => Is(e.Item)))
            {
                var method = NpcMethod(e.Method, CompletionData.NpcName(e.Npc));
                // the NPC as the game's files have them: only the conditions of the sheet are new
                int known = _sources.FindIndex(s => s.Kind == Kind.Npc && s.Zone == name && s.Note == null
                    && s.Method == NpcMethod(e.Method, CompletionData.NpcName(Regex.Replace(e.Npc, @"\s*\(\d+\)$", ""))));
                var mark = e.Missable ? "⚠ " : string.Empty;
                if (known >= 0)
                    _sources[known] = _sources[known] with { Method = mark + _sources[known].Method, Note = e.NoteText ?? string.Empty };
                else
                    Add(name, Kind.Npc, mark + method, e.NoteText);
            }
        }

        /// <summary>The NPCs that sell, tell or drop the item, in every map where they can be found.</summary>
        private void AddNpcsOfTheGame(CompletionData data)
        {
            var places = Info.Instance().Places;
            foreach (var npc in data.GameNpcs)
            {
                var methods = new List<string>();
                if (npc.Shop?.Any(s => s.ItemId == _id) == true) methods.Add("purchase");
                if (npc.Hear?.Contains(_id) == true) methods.Add(IsKnowledge ? "info" : "inquire");
                if (npc.Battle == _id) methods.Add("challenge");
                if (methods.Count == 0) continue;
                var zones = npc.Levels.Select(l => places.FirstOrDefault(p => p.Value == l)).Where(p => p != null)
                    .Select(p => ZoneProgress.StripCircledNumbers(p!.DisplayName)).Distinct();
                foreach (var zone in zones)
                    foreach (var method in methods)
                        Add(zone, Kind.Npc, NpcMethod(method, npc.Name), null, method == "challenge" ? npc.DropRate : null);
            }
        }

        private static string NpcMethod(string method, string npc) => method switch
        {
            "inquire" => string.Format(MethodNpcInquire, npc),
            "info" => $"{ActionInquire} {npc}",
            "challenge" => string.Format(MethodNpcChallenge, npc),
            _ => string.Format(MethodNpcPurchase, npc),
        };

        /// <summary>With "⚠" when it can be missed, or "✖" and a note when the story has left it behind.</summary>
        private void AddMissable(string zone, Kind kind, string method, string? note, bool missable, string? lostWhen, string? dropRate = null)
        {
            bool lost = missable && !_item.IsGot && _story.IsPast(lostWhen);
            Add(zone, kind, (lost ? "✖ " : missable ? "⚠ " : string.Empty) + method, lost ? $"{MissablesStateLost}\n{note}" : note, dropRate);
        }

        private void Add(string zone, Kind kind, string method, string? note, string? dropRate = null) => _sources.Add(new Source(zone, kind, method, note, dropRate));

        /// <summary>"* Nondescript Stone / Skystone" (a key item, before and after) is any of the two.</summary>
        private bool Is(string sheetItem) => _keys.Contains(KeyOf(sheetItem)) || sheetItem.Contains(" / ") && sheetItem.Split(" / ").Any(i => _keys.Contains(KeyOf(i)));

        /// <summary>"Hasty Helm (locked)", "Olive of Life (x2)", "Skystone(311=312)" are the item too.</summary>
        private static string KeyOf(string name) =>
            CompletionData.ItemKey(Regex.Replace(name, @"\s*\((locked|x\d+|can't steal|unknown id|\d+(=\d+)+)\)\s*$", "", RegexOptions.IgnoreCase));

        /// <summary>The zone in the UI language, without the danger level of the sheet: "Ebony Grotto (45)".</summary>
        private static string ZoneName(string sheetZone) =>
            ZoneProgress.StripCircledNumbers(CompletionData.Tr(Regex.Replace(sheetZone, @"\s*\(\d+\)$", "")));
    }
}