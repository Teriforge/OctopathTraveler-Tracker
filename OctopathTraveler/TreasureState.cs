using System;

namespace OctopathTraveler
{
    class TreasureState/* : INotifyPropertyChanged*/
    {
        private uint summation;
        private uint chest;
        private uint hiddenItem;
        private string value;

        //I don't know how to make the CheckBox control read-only, so I can only keep an empty set method
        public bool IsCollectAll => summation == Info.Summation;
        public bool IsCollectChest => chest == Info.Chest;
        public bool IsCollectHiddenItem => hiddenItem == Info.HiddenItem;

        public string SummationProgress => $"{summation}/{Info.Summation}";
        public string ChestProgress => $"{chest}/{Info.Chest}";
        public string HiddenItemProgress => $"{hiddenItem}/{Info.HiddenItem}";

        public uint Summation => summation;
        public uint Chest => chest;
        public uint HiddenItem => hiddenItem;
        public string Value => value;

        public TreasureStateInfo Info { get; }

        /// <summary>Map (place ID) of this array: TreasureStateArray_N is the map with ID N.</summary>
        public int PlaceId { get; init; }

        /// <summary>
        /// State of one slot (1-based): the level's chests in label order, then its hidden items.
        /// True = opened / found; null when the slot is outside the array.
        /// </summary>
        public bool? Slot(int slot) => slot >= 1 && slot <= value.Length ? value[slot - 1] == '1' : null;

        private string? missableNote;

        /// <summary>Missable chests / hidden items of this zone, from the tips column and the completion data.</summary>
        public string MissableNote
        {
            get
            {
                if (missableNote != null) return missableNote;
                var lines = new System.Collections.Generic.List<string>();
                if (!string.IsNullOrWhiteSpace(Info.Tips)) lines.Add(Info.TipsText);
                var zone = CompletionData.Instance().FindZone(Info.Name);
                if (zone != null)
                {
                    foreach (var e in zone.Chests) if (e.Missable) lines.Add($"{Properties.Resources.TreasureStatesChest}: {e.DisplayName} {e.DisplayNote}".Trim());
                    foreach (var e in zone.Hidden) if (e.Missable) lines.Add($"{Properties.Resources.TreasureStatesHiddenItem}: {e.DisplayName} {e.DisplayNote}".Trim());
                }
                return missableNote = string.Join("\n", lines);
            }
        }

        public bool HasMissable => MissableNote.Length > 0;

        //public event PropertyChangedEventHandler PropertyChanged;

        public TreasureState(uint address, TreasureStateInfo info)
        {
            //var sb = new StringBuilder();
            address += 3;//Ignore the first three, because these values are all 0

            uint showValue = 0;
            for (uint i = 0; i < info.Summation; i++)
            {
                uint readValue = SaveData.Instance().ReadNumber(address + i, 1);
                showValue = checked((showValue << 1) + readValue);
                if (readValue != 0)
                {
                    summation++;
                    if (i < info.Chest)
                        chest++;
                    else
                        hiddenItem++;

                }
            }

            value = Convert.ToString(showValue, 2).PadLeft((int)info.Summation, '0'); //sb.ToString().TrimEnd();
            Info = info;
        }
    }
}
