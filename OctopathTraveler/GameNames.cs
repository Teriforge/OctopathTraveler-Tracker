using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OctopathTraveler
{
    /// <summary>
    /// The official names of the game (items, enemies, places, regions, NPCs, jobs, characters, side quests) in the
    /// UI language, read from the player's own game files: the game's GameText tables of every language share their
    /// labels, so the English name used by the data of this program leads to the same label in the other language.
    /// Cached under %LOCALAPPDATA% per language (only names, no dialog).
    /// </summary>
    static class GameNames
    {
        private const int CacheVersion = 3;
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OctopathTraveler-Tracker-Editor", "names", "v" + CacheVersion);

        /// <summary>
        /// Labels of names, by priority when one English text has several labels: items and enemies, places (map
        /// names, levels), regions, jobs, the travelers, side quests, NPCs.
        /// </summary>
        private static readonly Regex[] NameLabels =
        {
            new(@"^TX_NA_"),
            new(@"^eMAP_NAME_"),
            new(@"^[TFD]_[A-Za-z]+_"),
            new(@"^eAREA_NAME_ONLY_"),
            new(@"^eAREA_NAME_"),
            new(@"^eCLASS_NAME_"),
            new(@"^ePLAYABLE_CHARA_NAME_"),
            new(@"^SMR_.*_TITLE$"),
            new(@"^MMR_.*_TITLE$"), // journal records of the main stories
            new(@"^CNF?_"),
            new(@"^BT_ABI_NAME_"), // abilities: the skills of the tameable monsters
        };

        /// <summary>Suffix of the game's GameText table for a UI language; null for English (the data's own language).</summary>
        public static string? LanguageCode(CultureInfo culture)
        {
            var name = culture.Name.ToLowerInvariant();
            if (name.StartsWith("zh", StringComparison.Ordinal))
                return name.Contains("tw") || name.Contains("hk") || name.Contains("mo") || name.Contains("hant") ? "ZH_TW" : "ZH_CN";
            return culture.TwoLetterISOLanguageName switch
            {
                "es" => "ES",
                "ja" => "JA",
                "fr" => "FR",
                "de" => "DE",
                "it" => "IT",
                "ko" => "KR",
                _ => null,
            };
        }

        public static string? CurrentCode => LanguageCode(Properties.Resources.Culture ?? CultureInfo.CurrentUICulture);

        internal sealed class Data
        {
            public int Version { get; set; }
            public long PakSize { get; set; }
            public string Lang { get; set; } = string.Empty;
            /// <summary>English name → the name in the language.</summary>
            public Dictionary<string, string> Names { get; set; } = new();
            /// <summary>Item ID (ItemDB ItemID = the save's item IDs) → name.</summary>
            public Dictionary<int, string> Items { get; set; } = new();
            /// <summary>Enemy ID (EnemyDB EnemyID = index of the save's EnemyInfoData) → name.</summary>
            public Dictionary<int, string> Enemies { get; set; } = new();
        }

        private static readonly Dictionary<string, Data?> Loaded = new();

        /// <summary>The names in the language of this GameText code, or null (English, or the game wasn't found).</summary>
        public static Data? For(string? code)
        {
            if (code == null) return null;
            lock (Loaded)
            {
                if (!Loaded.TryGetValue(code, out var data))
                    Loaded[code] = data = TryLoad(code);
                return data;
            }
        }

        private static Data? TryLoad(string code)
        {
            try
            {
                var pak = GamePlans.TryOpenPak();
                if (pak == null) return null;
                long size = new FileInfo(pak.Path).Length;
                var file = Path.Combine(CacheDir, code + ".json");
                try
                {
                    if (File.Exists(file))
                    {
                        var cached = JsonSerializer.Deserialize<Data>(File.ReadAllText(file));
                        if (cached != null && cached.Version == CacheVersion && cached.PakSize == size && cached.Names.Count > 0) return cached;
                    }
                }
                catch (Exception)
                {
                    // rebuild
                }
                var data = Build(pak, code);
                if (data == null) return null;
                data.PakSize = size;
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    File.WriteAllText(file, JsonSerializer.Serialize(data));
                }
                catch (Exception)
                {
                    // read-only profile: just build it again next time
                }
                return data;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine("Game names not loaded: " + ex);
                return null;
            }
        }

        private static Data? Build(GamePak pak, string code)
        {
            const string root = "Octopath_Traveler/Content/";
            Dictionary<string, JsonObject> Table(string rel) => new UPackage(pak.Read(root + rel + ".uasset"), pak.Read(root + rel + ".uexp")).ReadDataTable();
            string? Str(JsonObject row, string field) => UPackage.Field(row, field) is JsonValue v && v.TryGetValue<string>(out var s) && s != "None" ? s : null;
            int Int(JsonObject row, string field)
            {
                if (UPackage.Field(row, field) is not JsonValue v) return 0;
                try
                {
                    return Convert.ToInt32(v.GetValue<object>(), CultureInfo.InvariantCulture);
                }
                catch (Exception)
                {
                    return 0;
                }
            }
            Dictionary<string, string> Texts(string lang)
            {
                var texts = new Dictionary<string, string>();
                if (!pak.Exists(root + "GameText/Database/GameText" + lang + ".uasset")) return texts;
                foreach (var (label, row) in Table("GameText/Database/GameText" + lang))
                    if (Str(row, "Text") is { } t && Clean(t) is { Length: > 0 } clean) texts[label] = clean;
                return texts;
            }

            var en = Texts("EN");
            var local = Texts(code);
            if (en.Count == 0 || local.Count == 0) return null;
            var data = new Data { Version = CacheVersion, Lang = code };

            foreach (var pattern in NameLabels)
                foreach (var (label, english) in en)
                {
                    if (!pattern.IsMatch(label) || !local.TryGetValue(label, out var name)) continue;
                    if (english.Length > 80 || english.Contains('\n') || name.Contains('\n')) continue;
                    data.Names.TryAdd(english, name);
                }

            foreach (var (_, row) in Table("Item/Database/ItemDB"))
            {
                int id = Int(row, "ItemID");
                if (id > 0 && Str(row, "ItemNameID") is { } label && local.TryGetValue(label, out var name))
                    data.Items.TryAdd(id, name);
            }
            foreach (var (_, row) in Table("Character/Database/EnemyDB"))
            {
                int id = Int(row, "EnemyID");
                if (id > 0 && Str(row, "DisplayNameID") is { } label && local.TryGetValue(label, out var name))
                    data.Enemies.TryAdd(id, name);
            }
            return data;
        }

        /// <summary>The text without the game's markup (ruby, colour tags) and surrounding blanks.</summary>
        private static string Clean(string text)
        {
            text = Regex.Replace(text, @"<[^<>]*>", string.Empty);
            return text.Replace("\r", string.Empty).Trim();
        }
    }
}
