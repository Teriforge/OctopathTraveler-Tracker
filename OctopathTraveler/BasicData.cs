using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;

namespace OctopathTraveler
{
    class BasicData
    {
        private readonly uint _moneyAddress;
        private readonly uint _heroAddress;
        private readonly uint? _battleCountAddress;
        private readonly uint? _escapeCountAddress;
        private readonly uint? _treasureCountAddress;
        private readonly uint? _hiddenPointCountAddress;

        public bool IsExistBattleCount => _battleCountAddress != null;

        public bool IsExistEscapeCount => _escapeCountAddress != null;

        public bool IsExistTreasureCount => _treasureCountAddress != null;

        public bool IsExistHiddenPointCount => _hiddenPointCountAddress != null;

        public string SaveDate { get; }

        public string PlayTime { get; }

        public uint Money
        {
            get { return SaveData.Instance().ReadNumber(_moneyAddress, 4); }
        }

        public uint Hero
        {
            get => SaveData.Instance().ReadNumber(_heroAddress, 4);
        }

        public uint BattleCount
        {
            get => SaveData.Instance().ReadNumber(_battleCountAddress, 4);
        }

        public uint EscapeCount
        {
            get => SaveData.Instance().ReadNumber(_escapeCountAddress, 4);
        }

        public uint TreasureCount
        {
            get => SaveData.Instance().ReadNumber(_treasureCountAddress, 4);
        }

        public uint HiddenPointCount
        {
            get => SaveData.Instance().ReadNumber(_hiddenPointCountAddress, 4);
        }

        public List<ItemInventoryState> ItemInventoryStates { get; } = new List<ItemInventoryState>();
        public List<ItemInventoryTypeState> ItemInventoryTypeStates { get; private set; } = new List<ItemInventoryTypeState>();

        public int ItemInventoryCount { get; private set; }

        /// <summary>
        /// Aristocrat's Mask, Attendant's Mask and Black Market Inventory: three ways into the same place, any of them
        /// is enough for the Collector achievement.
        /// </summary>
        private static readonly uint[] OneIsEnough = { 325, 326, 327 };

        public BasicData(ReadOnlyCollection<Item> ownedItems)
        {
            var gvas = new GVAS(null);

            uint? soltDataAddress = Util.FindFirstAddress("slotData", 0, false);
            if (soltDataAddress == null)
            {
                SaveDate = "N/A";
                PlayTime = "N/A";
            }
            else
            {
                foreach (var address in SaveData.Instance().FindAddress("SaveDate_", soltDataAddress.Value))
                {
                    gvas.AppendValue(address, false);
                }
                SaveDate = new DateTime((int)gvas.ReadNumberOrDefault("SaveDate_Year"), (int)gvas.ReadNumberOrDefault("SaveDate_Month"),
                    (int)gvas.ReadNumberOrDefault("SaveDate_Day"), (int)gvas.ReadNumberOrDefault("SaveDate_Hour"),
                    (int)gvas.ReadNumberOrDefault("SaveDate_Minute"), (int)gvas.ReadNumberOrDefault("SaveDate_Second")).ToString();

                gvas.AppendValue(Util.FindFirstAddress("PlayTime", soltDataAddress));
                var playTime = new TimeSpan(gvas.ReadNumberOrDefault("PlayTime") * TimeSpan.TicksPerSecond);
                PlayTime = $"{(int)playTime.TotalHours}:{playTime.Minutes:D2}:{playTime.Seconds:D2}";
            }

            gvas.AppendValue(Util.FindFirstAddress("Money_", 0));
            _moneyAddress = gvas.Key("Money").Address;

            gvas.AppendValue(Util.FindFirstAddress("FirstSelectCharacterID", 0));
            _heroAddress = gvas.Key("FirstSelectCharacterID").Address;

            // NS save data does not have achievement data(maybe)
            uint? achievementAddress = Util.FindFirstAddress("Achievement", 0, false);
            gvas.AppendValue(Util.FindFirstAddress("BattleCount", achievementAddress, false));
            _battleCountAddress = gvas.KeyOrNull("BattleCount")?.Address;

            gvas.AppendValue(Util.FindFirstAddress("EscapeCount", achievementAddress, false));
            _escapeCountAddress = gvas.KeyOrNull("EscapeCount")?.Address;

            gvas.AppendValue(Util.FindFirstAddress("TreasureCount", achievementAddress, false));
            _treasureCountAddress = gvas.KeyOrNull("TreasureCount")?.Address;

            gvas.AppendValue(Util.FindFirstAddress("HiddenPointCount", achievementAddress, false));
            _hiddenPointCountAddress = gvas.KeyOrNull("HiddenPointCount")?.Address;

            gvas = new GVAS(null);
            gvas.AppendValue(Util.FindFirstAddress("ItemFlag", achievementAddress, false));

            int flagIndex = 0;
            string flagKey = "ItemFlag_" + flagIndex;
            var gotItemIds = new HashSet<uint>();
            while (gvas.HasKey(flagKey))
            {
                uint flags = gvas.ReadNumber(flagKey);
                for (int i = 0; i < 32; i++)
                {
                    uint itemId = (uint)(flagIndex * 32 + i);
                    bool isGot = ((flags >> i) & 1) == 1;
                    if (isGot)
                    {
                        gotItemIds.Add(itemId);
                        ItemInventoryCount++;
                    }
                }

                flagIndex++;
                flagKey = "ItemFlag_" + flagIndex;
            }
            gotItemIds.Remove(0);//Remove the item ID 0, which is invalid

            var itemInventory = Info.Instance().ItemInventory;
            itemInventory.Sort((x, y) =>
            {
                int typeCompare = x.Type.CompareTo(y.Type);
                if (typeCompare != 0)
                    return typeCompare;
                return x.Value.CompareTo(y.Value);
            });

            var inventoryTypeStates = new Dictionary<int, ItemInventoryTypeState>();
            foreach (var item in itemInventory)
            {
                uint id = item.Value;
                // the game doesn't flag knowledge (weak points, conditions...) as collected: it stays in the inventory
                bool isGot = gotItemIds.Remove(item.Value)
                    || item.TypeName.Equals("Knowledge", StringComparison.OrdinalIgnoreCase) && ownedItems.Any(i => i.ID == id);
                var inventoryState = new ItemInventoryState(id, isGot, item, ownedItems);
                ItemInventoryStates.Add(inventoryState);
                if (!inventoryTypeStates.TryGetValue(item.Type, out var typeInfo))
                {
                    typeInfo = new ItemInventoryTypeState
                    {
                        Type = item.Type < 10 ? $" {item.Type}  {inventoryState.TypeDisplay}" : $"{item.Type}  {inventoryState.TypeDisplay}",
                    };
                    inventoryTypeStates.Add(item.Type, typeInfo);
                    ItemInventoryTypeStates.Add(typeInfo);
                }
                typeInfo.TotalCount++;
                inventoryState.Order = typeInfo.TotalCount;
                if (isGot)
                {
                    typeInfo.GotCount++;
                }
            }
            // with one of them the other two don't count: nor in the totals, nor as missing
            var oneOf = ItemInventoryStates.Where(s => OneIsEnough.Contains(s.ID)).ToList();
            if (oneOf.Any(s => s.IsGot))
                foreach (var state in oneOf.Where(s => !s.IsGot))
                {
                    state.IsNotNeeded = true;
                    inventoryTypeStates[itemInventory.First(i => i.Value == state.ID).Type].TotalCount--;
                }
            foreach (var itemId in gotItemIds)
            {
                ItemInventoryStates.Add(new ItemInventoryState(itemId, true, null, ownedItems));
            }
        }
    }

    class ItemInventoryState
    {
        public uint ID { get; }

        public bool IsGot { get; }

        /// <summary>Not obtained, but it doesn't count for the Collector achievement: an equivalent item was.</summary>
        public bool IsNotNeeded { get; set; }

        public bool IsOwned
        {
            get
            {
                if (ID == 0)
                    return false;

                if (_item == null || _item.ID != ID)
                {
                    _item = _ownedItems.FirstOrDefault(i => i.ID == ID);
                }
                return _item != null;
            }
        }

        public uint ItemCount => IsOwned ? _item!.Count : 0;

        /// <summary>The English name (key of the reference data).</summary>
        public string Name { get; }

        /// <summary>The name shown, in the UI language.</summary>
        public string DisplayName => _inventoryItem?.DisplayName ?? Name;

        /// <summary>The English type of the info sheet (Sword, Knowledge...): used to compare.</summary>
        public string TypeName { get; }

        /// <summary>False for the items that are not in the sheet.</summary>
        public bool HasType => _inventoryItem != null;

        /// <summary>The type shown, in the UI language (ItemSword, ItemKnowledge... of the resources).</summary>
        public string TypeDisplay => Properties.Resources.ResourceManager.GetString("Item" + TypeName, Properties.Resources.Culture) ?? TypeName;

        public int Order { get; set; }

        public bool IsMissable => _inventoryItem?.IsMissable ?? false;

        public string MissableNote => _inventoryItem?.MissableNote ?? string.Empty;

        private readonly InventoryItemInfo? _inventoryItem;

        private readonly ReadOnlyCollection<Item> _ownedItems;

        private Item? _item;

        public ItemInventoryState(uint id, bool isGot, InventoryItemInfo? inventoryItem, ReadOnlyCollection<Item> ownedItems)
        {
            ID = id;
            IsGot = isGot;
            _ownedItems = ownedItems;
            _inventoryItem = inventoryItem;
            if (inventoryItem != null)
            {
                Name = inventoryItem.Name;
                TypeName = inventoryItem.TypeName;
            }
            else
            {
                Name = "UNKNOWN";
                TypeName = "UNKNOWN";
            }
        }
    }

    class ItemInventoryTypeState
    {
        public string Type { get; init; } = string.Empty;

        public int TotalCount { get; set; }

        public int GotCount { get; set; }

        public string Count => $"{GotCount}/{TotalCount}";

        public bool IsCompleted => TotalCount > 0 && GotCount >= TotalCount;

        public string Progress => TotalCount > 0 ? (GotCount / (float)TotalCount).ToString("P0") : string.Empty;
    }
}
