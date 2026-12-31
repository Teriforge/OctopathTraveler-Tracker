using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// Builds game_data.json for tools/CompletionDataGen from the extracted DataTables:
/// side quests (save slot, title, rewards), item names by ID and English→Spanish names.
/// Only names are exported (no dialog or descriptions).
/// </summary>
static class GameDataExport
{
    public static void Run(string contentDir, string outPath)
    {
        string T(string rel) => Path.Combine(contentDir, rel.Replace('/', Path.DirectorySeparatorChar));
        var en = Texts(DataTable.Read(T("GameText/Database/GameTextEN.uasset")));
        var es = Texts(DataTable.Read(T("GameText/Database/GameTextES.uasset")));
        string? En(string label) => en.TryGetValue(label, out var v) ? v : null;
        string? Es(string label) => es.TryGetValue(label, out var v) ? v : null;

        // Items: label -> ID, names
        var itemDb = DataTable.Read(T("Item/Database/ItemDB.uasset"));
        var itemIdByLabel = new Dictionary<string, int>();
        var items = new JsonObject();
        foreach (var (label, row) in itemDb)
        {
            var o = row!.AsObject();
            int id = (int)Field(o, "ItemID")!;
            var nameLabel = (string?)Field(o, "ItemNameID");
            itemIdByLabel[label] = id;
            var nameEn = nameLabel == null ? null : En(nameLabel);
            if (id > 0 && !string.IsNullOrWhiteSpace(nameEn))
                items[id.ToString()] = new JsonArray(nameEn, nameLabel == null ? nameEn : Es(nameLabel) ?? nameEn);
        }

        // Enemies: ID (same index as the save's EnemyInfoData) -> names
        var enemies = new JsonObject();
        foreach (var (_, row) in DataTable.Read(T("Character/Database/EnemyDB.uasset")))
        {
            var o = row!.AsObject();
            if (Field(o, "EnemyID") is not JsonValue idValue || Field(o, "DisplayNameID") is not JsonValue labelValue) continue;
            int id = (int)idValue;
            var label = (string)labelValue!;
            var nameEn = En(label);
            if (id > 0 && !string.IsNullOrWhiteSpace(nameEn) && !enemies.ContainsKey(id.ToString()))
                enemies[id.ToString()] = new JsonArray(nameEn, Es(label) ?? nameEn);
        }

        var npcs = ExportNpcs(T, En, Es, itemIdByLabel);

        // Side quests
        // The save keeps quest states per region (MissionState_/ClearIndex_ arrays): the slot is the
        // row position inside its region in table order, unused (untitled) rows included.
        var quests = new JsonArray();
        var slotByArea = new Dictionary<int, int>();
        foreach (var (label, row) in DataTable.Read(T("Mission/Database/Sub_MissionRecord.uasset")))
        {
            var o = row!.AsObject();
            int area = (int)o["AreaIndex"]!;
            int slot = slotByArea.TryGetValue(area, out var s) ? s : 0;
            slotByArea[area] = slot + 1;
            var title = (string?)o["TitleTextLabel"];
            if (title == null || En(title) == null) continue;
            var results = o["ClearTextLabel"]!.AsArray().Select(x => (string?)x).Count(x => x != null && x != "None" && En(x) != null);
            var rewards = new JsonArray();
            var param = o["RewardParam"]!.AsArray().Select(x => (string?)x).ToList();
            for (int i = 0; i + 1 < param.Count; i += 2)
            {
                if (param[i] == null || param[i] == "None" || !itemIdByLabel.TryGetValue(param[i]!, out var itemId)) continue;
                rewards.Add(new JsonObject { ["itemId"] = itemId, ["count"] = int.TryParse(param[i + 1], out var c) ? c : 1 });
            }
            var npc = (string?)o["NPCName"];
            quests.Add(new JsonObject
            {
                ["id"] = label,
                ["area"] = area,
                ["slot"] = slot,
                ["index"] = (int)o["MissionIndex"]!,
                ["titleEn"] = En(title),
                ["titleEs"] = Es(title) ?? En(title),
                ["npcEn"] = npc == null || npc == "None" ? null : En(npc),
                ["npcEs"] = npc == null || npc == "None" ? null : Es(npc) ?? En(npc),
                ["money"] = (int)o["RewardMoney"]!,
                ["rewards"] = rewards,
                ["solutions"] = Math.Max(1, results),
            });
        }

        // English -> Spanish for names only: items/enemies (TX_NA_), places (eMAP_NAME_), NPCs (CN_/CNF_), quests, jobs
        var names = new Regex(@"^(TX_NA_|eMAP_NAME_|eAREA_NAME_|CN_|CNF_|eCLASS_NAME_)|^SMR_.*_TITLE$");
        var translations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (label, textEn) in en)
        {
            if (!names.IsMatch(label) || !es.TryGetValue(label, out var textEs)) continue;
            if (textEn.Length == 0 || textEn.Length > 60 || textEn.Contains('\n') || textEn == textEs) continue;
            translations.TryAdd(textEn, textEs);
        }

        var result = new JsonObject
        {
            ["quests"] = quests,
            ["items"] = items,
            ["enemies"] = enemies,
            ["npcs"] = npcs,
            ["translations"] = JsonSerializer.SerializeToNode(translations),
        };
        File.WriteAllText(outPath, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"quests {quests.Count}, items {items.Count}, enemies {enemies.Count}, translations {translations.Count}");
    }

    /// <summary>
    /// NPCs with path actions, keyed by NPC_UnqIndex (= index of the save's NPCEventList entry, which holds
    /// IsPurchasedItem[] / HearFlag / DownedFlag). Levels are LevelTable row numbers (= the save's LevelID).
    /// </summary>
    static JsonArray ExportNpcs(Func<string, string> T, Func<string, string?> En, Func<string, string?> Es, Dictionary<string, int> itemIdByLabel)
    {
        var levelIdsByName = new Dictionary<string, List<int>>();
        foreach (var (key, row) in DataTable.Read(T("Level/Database/LevelTable.uasset")))
        {
            var name = (string?)row!["LevelName"];
            if (name == null || !int.TryParse(key, out var id)) continue;
            if (!levelIdsByName.TryGetValue(name, out var ids)) levelIdsByName[name] = ids = new List<int>();
            ids.Add(id);
        }
        var placement = DataTable.Read(T("Character/Database/PlacementInfoData.uasset"));
        var purchase = DataTable.Read(T("Character/Database/NPCPurchaseData.uasset"));
        var shops = DataTable.Read(T("Shop/Database/ShopList.uasset"));
        var shopItems = DataTable.Read(T("Shop/Database/PurchaseItemTable.uasset"));
        var hear = DataTable.Read(T("Character/Database/NPCHearData.uasset"));
        var infoSets = DataTable.Read(T("Character/Database/HearInfoSetList.uasset"));
        var infos = DataTable.Read(T("Character/Database/NPCHearInfoData.uasset"));
        var battles = DataTable.Read(T("Character/Database/NPCBattleData.uasset"));
        var groups = DataTable.Read(T("Battle/Database/EnemyGroupData.uasset"));
        var enemyDb = DataTable.Read(T("Character/Database/EnemyDB.uasset"));

        string? Str(JsonObject? o, string field) => o == null ? null : Field(o, field) is JsonValue v && v.TryGetValue<string>(out var s) && s != "None" ? s : null;
        JsonObject? Row(JsonObject table, string? key) => key != null && table[key] is JsonObject o ? o : null;

        var byUid = new SortedDictionary<int, JsonObject>();
        foreach (var (mapName, row) in DataTable.Read(T("Character/Database/PlacementInfoList.uasset")))
        {
            if (!levelIdsByName.TryGetValue(mapName, out var levels)) continue;
            var labels = (Field(row!.AsObject(), "LabelList") as JsonArray)?.Select(x => (string?)x).Where(x => x != null && x.StartsWith("NPC_")) ?? Enumerable.Empty<string?>();
            foreach (var label in labels)
            {
                var p = Row(placement, label);
                if (p == null || Field(p, "NPC_UnqIndex") is not JsonValue uidValue) continue;
                int uid = (int)uidValue;
                var purchaseId = Str(p, "FCmd_Purchase_ID");
                var searchId = Str(p, "FCmd_Search_ID");
                var battleId = Str(p, "FCmd_Battle_ID");
                if (uid <= 0 || (purchaseId == null && searchId == null && battleId == null)) continue;

                if (!byUid.TryGetValue(uid, out var npc))
                {
                    var nameLabel = Str(p, "TextLabel");
                    byUid[uid] = npc = new JsonObject
                    {
                        ["uid"] = uid,
                        ["nameEn"] = nameLabel == null ? null : En(nameLabel),
                        ["nameEs"] = nameLabel == null ? null : Es(nameLabel) ?? En(nameLabel),
                        ["levels"] = new JsonArray(),
                    };
                }
                var levelArray = npc["levels"]!.AsArray();
                foreach (var id in levels)
                    if (!levelArray.Any(x => (int)x! == id)) levelArray.Add(id);

                // Purchase / Steal: the shop of the first placement that has one (IsPurchasedItem[] follows its order)
                if (npc["shop"] == null && Str(Row(purchase, purchaseId), "ShopID") is { } shopId && Row(shops, shopId) is { } shop)
                {
                    var items = new JsonArray();
                    foreach (var itemRow in (Field(shop, "LabelList") as JsonArray ?? new JsonArray()).Select(x => Row(shopItems, (string?)x)))
                    {
                        var itemLabel = Str(itemRow, "ItemLabel");
                        int price = itemRow != null && Field(itemRow, "FCPrice") is JsonValue pv ? (int)pv : 0;
                        items.Add(new JsonObject { ["itemId"] = itemLabel != null && itemIdByLabel.TryGetValue(itemLabel, out var iid) ? iid : 0, ["price"] = price });
                    }
                    if (items.Count > 0) npc["shop"] = items;
                }
                // Scrutinize / Inquire: info set -> items given (none = only a piece of knowledge)
                if (npc["hear"] == null && Row(hear, searchId) is { } h && Str(h, "GetInfoSetID") is { } setId && Row(infoSets, setId) is { } set)
                {
                    var given = new JsonArray();
                    foreach (var info in (Field(set, "LabelList") as JsonArray ?? new JsonArray()).Select(x => Row(infos, (string?)x)))
                        if (Str(info, "ItemID") is { } giveLabel && itemIdByLabel.TryGetValue(giveLabel, out var gid))
                            given.Add(gid);
                    npc["hear"] = given;
                }
                // Challenge / Provoke: the item held by the NPC's battle enemy
                if (npc["battle"] == null && Row(battles, battleId) is { } b)
                {
                    int drop = 0;
                    if (Row(groups, Str(b, "EnemyGroupID")) is { } g && (Field(g, "EnemyID") as JsonArray)?.FirstOrDefault() is JsonValue first
                        && Row(enemyDb, (string)first!) is { } enemy
                        && Str(enemy, "HaveItemID") is { } dropLabel && itemIdByLabel.TryGetValue(dropLabel, out var did))
                        drop = did;
                    npc["battle"] = drop;
                }
            }
        }
        return new JsonArray(byUid.Values.ToArray<JsonNode>());
    }

    static Dictionary<string, string> Texts(JsonObject table)
    {
        var d = new Dictionary<string, string>();
        foreach (var (label, row) in table)
        {
            var text = row?["Text"]?.GetValue<string>();
            if (text != null) d[label] = text.Trim();
        }
        return d;
    }

    // DataTable property names carry a GUID suffix (ItemID_117_6F1F...): match by prefix
    static JsonNode? Field(JsonObject o, string name) =>
        o.FirstOrDefault(kv => kv.Key == name || kv.Key.StartsWith(name + "_")).Value;
}
