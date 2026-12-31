using System;
using System.Collections.Generic;

namespace OctopathTraveler
{
    /// <summary>
    /// Path action state of one NPC, from the save's NPCEventList (one NPCEventData per NPC_UnqIndex):
    /// IsSwoon, DownedFlag[], IsPurchasedItem[], SwoonBattleID, PurchaseRestock, HearFlag.
    /// </summary>
    class NpcSaveState
    {
        public bool Heard { get; private set; }
        /// <summary>Beaten with Challenge / Provoke: the game sets IsSwoon (DownedFlag[] stays empty).</summary>
        public bool Downed => Swoon || Array.Exists(DownedFlags, f => f);
        public bool Swoon { get; private set; }
        public bool[] DownedFlags { get; private set; } = Array.Empty<bool>();
        public bool[] Purchased { get; private set; } = Array.Empty<bool>();

        // where the values are in the save buffer, to copy the live game's over them (GameSnapshot.ApplyTo)
        public uint SwoonAddress { get; private set; }
        public uint HeardAddress { get; private set; }
        public uint DownedAddress { get; private set; }
        public uint PurchasedAddress { get; private set; }

        public bool IsPurchased(int index) => index < Purchased.Length && Purchased[index];

        /// <summary>Reads every NPCEventData entry, in order (the list index is the NPC's unique index).</summary>
        public static List<NpcSaveState> ReadAll()
        {
            var save = SaveData.Instance();
            var list = new List<NpcSaveState>();
            // Each entry starts with its IsSwoon_ property
            foreach (var start in save.FindAddress("IsSwoon_", 0))
            {
                var state = new NpcSaveState();
                uint pos = start;
                for (int i = 0; i < 10; i++)
                {
                    uint nameLength = save.ReadNumber(pos - 4, 4);
                    if (nameLength == 0 || nameLength > 128) break;
                    string name = save.ReadText(pos, nameLength);
                    if (name == "None") break;
                    uint p = pos + nameLength;
                    uint typeLength = save.ReadNumber(p, 4);
                    if (typeLength == 0 || typeLength > 64) break;
                    string type = save.ReadText(p + 4, typeLength);
                    p += 4 + typeLength;
                    uint next;
                    switch (type)
                    {
                        case "BoolProperty":
                            // int64 size (0), value, guid flag
                            bool value = save.ReadNumber(p + 8, 1) != 0;
                            if (name.StartsWith("HearFlag")) { state.Heard = value; state.HeardAddress = p + 8; }
                            else if (name.StartsWith("IsSwoon")) { state.Swoon = value; state.SwoonAddress = p + 8; }
                            next = p + 8 + 1 + 1;
                            break;
                        case "IntProperty":
                            next = p + 8 + 1 + 4;
                            break;
                        case "ArrayProperty":
                        {
                            // int64 size, inner type, guid flag, then [count, elements] (= size bytes)
                            uint size = save.ReadNumber(p, 4);
                            uint innerLength = save.ReadNumber(p + 8, 4);
                            uint data = p + 8 + 4 + innerLength + 1;
                            uint count = save.ReadNumber(data, 4);
                            var flags = new bool[Math.Min(count, 256)];
                            for (uint k = 0; k < flags.Length; k++)
                                flags[k] = save.ReadNumber(data + 4 + k, 1) != 0;
                            if (name.StartsWith("IsPurchasedItem")) { state.Purchased = flags; state.PurchasedAddress = data + 4; }
                            else if (name.StartsWith("DownedFlag")) { state.DownedFlags = flags; state.DownedAddress = data + 4; }
                            next = data + size;
                            break;
                        }
                        default:
                            next = 0;
                            break;
                    }
                    if (next == 0) break;
                    pos = next + 4; // skip the next property's name length
                }
                list.Add(state);
            }
            return list;
        }
    }
}
