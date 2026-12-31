using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace OctopathTraveler
{
    class DataContext
    {
        public BasicData BasicData { get; private set; }
        public ObservableCollection<Member> MainParty { get; set; } = new ObservableCollection<Member>();
        public ObservableCollection<Charactor> Charactors { get; set; } = new ObservableCollection<Charactor>();
        public ObservableCollection<CountryMission> Countris { get; set; } = new ObservableCollection<CountryMission>();
        public ObservableCollection<Place> Places { get; set; } = new ObservableCollection<Place>();
        public ObservableCollection<TameMonster> TameMonsters { get; set; } = new ObservableCollection<TameMonster>();
        public ObservableCollection<EnemyWeakness> EnemyWeaknesses { get; set; } = new ObservableCollection<EnemyWeakness>();
        public ObservableCollection<TreasureState> TreasureStates { get; set; } = new ObservableCollection<TreasureState>();

        public static Info Info => Info.Instance();

        public DataContext()
        {
            var save = SaveData.Instance();

            foreach (var address in save.FindAddress("CharacterID_", 0))
            {
                var chara = new Charactor(address);
                if (chara.ID < 0 || chara.ID > 8) continue;
                Charactors.Add(chara);
            }

            var items = new List<Item>(Info.Instance().Items.Count);
            foreach (var address in save.FindAddress("ItemID_", 0))
            {
                var item = new Item(address);
                if (item.ID == 0) // empty slot
                    continue;

                items.Add(item);
            }
            items.Sort((x, y) => x.ID.CompareTo(y.ID));
            BasicData = new BasicData(items.AsReadOnly());

            var gvas = new GVAS(null);
            gvas.AppendValue(save.FindAddress("MainMemberID_", 0).First());
            for (uint i = 0; i < 4; i++)
            {
                MainParty.Add(new Member(gvas.Key("MainMemberID_" + i.ToString()).Address));
            }

            var missionStates = save.FindAddress("MissionState_", 0);
            var clearIndex = save.FindAddress("ClearIndex_", 0);
            if (missionStates.Count == clearIndex.Count)
            {
                for (int i = 0; i < missionStates.Count; i++)
                {
                    var stateGvas = new GVAS(null);
                    stateGvas.AppendValue(missionStates[i]);
                    var clearGvas = new GVAS(null);
                    clearGvas.AppendValue(clearIndex[i]);

                    var mission = new CountryMission();
                    for (int j = 0; j < 100; j++)
                    {
                        mission.Missions.Add(new Mission(stateGvas.Key("MissionState_" + j.ToString()), clearGvas.Key("ClearIndex_" + j.ToString())));
                    }
                    Countris.Add(mission);
                }
            }

            gvas = new GVAS(null);
            gvas.AppendValue(save.FindAddress("VisitedMap", 0).First());
            uint id = 0;
            for (uint i = 0; i < 10; i++)
            {
                var data = gvas.Key("VisitedMap_" + i.ToString());
                for (uint size = 0; size < data.Size; size++)
                {
                    for (uint bit = 0; bit < 8; bit++, id++)
                    {
                        if (id < 12)//Ignore the first 12, as these values are all 0
                            continue;

                        var info = Info.Search(Info.Instance().Places, id);
                        uint placeAddress = data.Address + size;
                        if (info == null && !Place.IsVisit(placeAddress, bit))
                            continue;

                        Places.Add(new Place(placeAddress, bit, info ?? new PlaceInfo { Value = id, Name = "UNKNOWN" }));
                    }
                }
            }

            var treasures = save.FindAddress("TreasureStateArray", 0);

            //1257303 is the valid starting address for the treasure status of STEAM® save data
            //Refer to the table at https://docs.google.com/spreadsheets/d/1WGN0166crI5IbnJ4QADnLiNHrL2FUr0MVFqmWH7dBRg
            //Chinese description https://tieba.baidu.com/p/7822253075
            int diff = treasures.Count > 12 ? checked((int)treasures[12] - 1257303) : 0;
            for (int i = 0; i < treasures.Count; i++)
            {
                if (i < 12)//Ignore the first 12, as these values are all 0
                    continue;

                //gvas = new GVAS(null);
                //gvas.AppendValue(treasures[i]);
                uint tid = checked((uint)((int)treasures[i] - diff));
                var info = Info.Search(Info.Instance().TreasureStates, tid);
#if DEBUG
                info ??= new TreasureStateInfo { Value = tid };
#else
                if (info == null || info.Summation == 0)
                    continue;
#endif

                uint treausreAddress = treasures[i] + 100;
                //var data = gvas.Key("TreasureStateArray_" + i);
                var treasure = new TreasureState(treausreAddress, info) { PlaceId = i };
                TreasureStates.Add(treasure);
            }

            uint tame = save.FindAddress("TameMonsterData", 0).First();
            for (uint i = 0; i < 10; i++)
            {
                uint enemyAddress = save.FindAddress("EnemyID_", tame).First();
                TameMonsters.Add(new TameMonster(enemyAddress));
                tame = enemyAddress + 1;
            }

            uint weaks = save.FindAddress("EnemyInfoData", 0).First();
            Console.WriteLine(save.FindAddress("IsAnalyse_", 0).Count);
            var isAnalyseList = save.FindAddress("IsAnalyse_", 0);

            var lastEnemy = Info.Instance().Enemies.LastOrDefault();
            int maxNum = lastEnemy == null ? -1 : (int)lastEnemy.Value;
            for (int num = 0; num < Math.Min(isAnalyseList.Count, maxNum + 1); num++)
            {
                //if (num == 422) break;
                var info = Info.Search(Info.Instance().Enemies, checked((uint)num));
                if (info == null)
                    continue;

                uint i = isAnalyseList[num];
                EnemyWeaknesses.Add(new EnemyWeakness(i, num, info));
            }

            ReadPlayerLocation();
            BuildZones();
            Summary = BuildSummary();
            Story = StoryProgress.Read(Quests);
            foreach (var row in MissableRow.Build(Zones, BasicData.ItemInventoryStates, EnemyWeaknesses, Story))
                Missables.Add(row);
        }

        /// <summary>Chapters and side stories completed in the save.</summary>
        public StoryProgress Story { get; }

        /// <summary>Everything missable in the game (Missables tab), done or not.</summary>
        public ObservableCollection<MissableRow> Missables { get; } = new ObservableCollection<MissableRow>();

        public int MissablesLeft => Missables.Count(m => m.IsPending);

        public int MissablesLost => Missables.Count(m => m.IsLost);

        public string MissablesSummary =>
            (MissablesLeft == 0 ? Properties.Resources.MissablesNone : string.Format(Properties.Resources.MissablesSummary, MissablesLeft, Missables.Count))
            + (MissablesLost > 0 ? "   " + string.Format(Properties.Resources.MissablesLostCount, MissablesLost) : string.Empty);

        /// <summary>LevelID of the map the player was in when the game saved (same IDs as the Places tab).</summary>
        public uint? CurrentPlaceId { get; private set; }

        public string CurrentLevelName { get; private set; } = string.Empty;

        public ObservableCollection<ZoneProgress> Zones { get; } = new ObservableCollection<ZoneProgress>();

        public ZoneProgress? CurrentZone { get; private set; }

        public CompletionSummary Summary { get; }

        private void ReadPlayerLocation()
        {
            var save = SaveData.Instance();
            uint? location = Util.FindFirstAddress("PlayerLocation", 0, false);
            if (location == null)
                return;

            var gvas = new GVAS(null);
            gvas.AppendValue(Util.FindFirstAddress("LevelID", location, false));
            var levelId = gvas.KeyOrNull("LevelID");
            if (levelId != null)
                CurrentPlaceId = levelId.ReadNumber();

            uint? levelName = Util.FindFirstAddress("LevelName", location, false);
            if (levelName != null)
            {
                // LevelName NameProperty: key, type, int64 size, 1 byte padding, int32 length, string
                uint address = levelName.Value + 10 + 4 + 13 + 8 + 1;
                uint length = save.ReadNumber(address, 4);
                if (length > 0 && length < 64)
                    CurrentLevelName = save.ReadText(address + 4, length);
            }
        }

        /// <summary>Side stories with their state in the save (MissionState_/ClearIndex_ per region).</summary>
        public ObservableCollection<QuestProgress> Quests { get; } = new ObservableCollection<QuestProgress>();

        private void BuildQuests()
        {
            var all = new List<QuestProgress>();
            foreach (var quest in CompletionData.Instance().Quests)
            {
                uint state = 0, clear = 0;
                if (quest.Area >= 0 && quest.Area < Countris.Count && quest.Slot >= 0 && quest.Slot < Countris[quest.Area].Missions.Count)
                {
                    var mission = Countris[quest.Area].Missions[quest.Slot];
                    state = mission.State;
                    clear = mission.ClearIndex;
                }
                all.Add(new QuestProgress(quest, state, clear));
            }
            // "Kit, the Traveler" exists once per region but only the starting traveler's region is used
            var kit = all.Where(q => q.Quest.TitleEn == "Kit, the Traveler").ToList();
            var kitShown = kit.Where(q => q.State > 0).ToList();
            if (kitShown.Count == 0 && kit.Count > 0) kitShown.Add(kit[0]);
            foreach (var q in all.Where(q => !kit.Contains(q) || kitShown.Contains(q))
                .OrderBy(q => q.Quest.Area).ThenBy(q => q.Quest.Slot))
                Quests.Add(q);
        }

        private void BuildZones()
        {
            // several enemies can share a name ("Sand Lizardking I" of two areas): each zone picks its own (see ZoneProgress)
            var weaknessesByKey = EnemyWeaknesses.GroupBy(w => CompletionData.EnemyKey(w.Info.Name))
                .ToDictionary(g => g.Key, g => (IReadOnlyList<EnemyWeakness>)g.ToList());

            BuildQuests();
            List<NpcSaveState> npcStates;
            try
            {
                npcStates = NpcSaveState.ReadAll();
            }
            catch (Exception)
            {
                npcStates = new List<NpcSaveState>(); // unexpected layout: fall back to the community data
            }
            var context = new CompletionContext(weaknessesByKey, BasicData.ItemInventoryStates, Quests, npcStates);

            var treasuresByKey = TreasureStates.GroupBy(t => CompletionData.ZoneKey(t.Info.Name)).ToDictionary(g => g.Key, g => g.ToList());
            var groups = Places
                .Where(p => !string.IsNullOrWhiteSpace(p.Info.Name) && p.Info.Name != "UNKNOWN")
                .GroupBy(p => CompletionData.ZoneKey(p.Info.Name))
                .Where(g => g.Key.Length > 0);
            foreach (var group in groups)
            {
                var treasures = treasuresByKey.TryGetValue(group.Key, out var list) ? list : new List<TreasureState>();
                var zone = new ZoneProgress(group.Key, group, treasures, context);
                if (CurrentPlaceId != null && zone.PlaceIds.Contains(CurrentPlaceId.Value))
                {
                    zone.IsCurrent = true;
                    CurrentZone = zone;
                }
                Zones.Add(zone);
            }
        }

        private CompletionSummary BuildSummary()
        {
            var collectible = BasicData.ItemInventoryStates.Where(s => !s.IsNotNeeded && s.TypeName != "UNKNOWN" && !s.TypeName.Equals("Knowledge", StringComparison.OrdinalIgnoreCase)).ToList();
            var missableEnemies = EnemyWeaknesses.Where(e => e.Info.IsMissable).ToList();
            var missableItems = collectible.Where(s => s.IsMissable).ToList();
            var visitedPlaces = Places.Where(p => p.Info.Name != "UNKNOWN").ToList();
            return new CompletionSummary
            {
                Strategist = CompletionSummary.Progress(EnemyWeaknesses.Count(e => e.IsBreakAll), EnemyWeaknesses.Count),
                TreasureHunter = CompletionSummary.Progress((int)TreasureStates.Sum(t => t.Chest), (int)TreasureStates.Sum(t => t.Info.Chest)),
                EagleEyed = CompletionSummary.Progress((int)TreasureStates.Sum(t => t.HiddenItem), (int)TreasureStates.Sum(t => t.Info.HiddenItem)),
                Collector = CompletionSummary.Progress(collectible.Count(s => s.IsGot), collectible.Count),
                Places = CompletionSummary.Progress(visitedPlaces.Count(p => p.Visit), visitedPlaces.Count),
                MissableEnemies = CompletionSummary.Progress(missableEnemies.Count(e => e.IsBreakAll), missableEnemies.Count),
                MissableItems = CompletionSummary.Progress(missableItems.Count(s => s.IsGot), missableItems.Count),
                Quests = CompletionSummary.Progress(Quests.Count(q => q.IsDone), Quests.Count),
            };
        }
    }
}
