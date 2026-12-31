using System;
using System.Collections.Generic;

namespace OctopathTraveler
{
    /// <summary>What the ID of an info row is, to find its official name in the game files.</summary>
    enum InfoNameKind { Text, Item, Enemy }

    class NameValueInfo : IRowParser
    {
        public uint Value { get; set; }
        /// <summary>The English name of info.xlsx: the key that matches the reference data. Shown as <see cref="DisplayName"/>.</summary>
        public string Name { get; set; } = string.Empty;

        public InfoNameKind Kind { get; set; }

        /// <summary>The name of the translated info sheet of the UI language (info_zh_cn.xlsx), used when the game isn't found.</summary>
        public string? FallbackName { get; set; }

        private string? mDisplayName;

        /// <summary>The name shown: the game's official name in the UI language (by ID for items and enemies).</summary>
        public string DisplayName => mDisplayName ??= LocalizedName();

        private string LocalizedName()
        {
            if (string.IsNullOrEmpty(Name)) return FallbackName ?? Name;
            var byId = Kind switch
            {
                InfoNameKind.Item => CompletionData.ItemNameOrNull(Value),
                InfoNameKind.Enemy => CompletionData.EnemyName(Value),
                _ => null,
            };
            if (byId != null) return byId;
            if (Name.StartsWith("Don't know the name")) return Properties.Resources.UnknownPlaceName;
            var key = TextKey ?? Name;
            var translated = CompletionData.Tr(key);
            if (translated != key) return translated;
            // "Ruins of Eld①": the sheet numbers places that share a name
            if (key.Length > 1 && key[^1] >= '①' && key[^1] <= '⑳')
            {
                var stem = key[..^1];
                var translatedStem = CompletionData.Tr(stem);
                if (translatedStem != stem) return translatedStem + key[^1];
            }
            return FallbackName ?? key;
        }

        /// <summary>The game's English name when the sheet's differs from it ("Frost Land" is "Frostlands" in the game).</summary>
        public string? TextKey { get; set; }

        public override string ToString() => DisplayName;

        public virtual bool CheckHeaderRow(IDictionary<string, object> row)
        {
            if (row.Count < 2 || !row.TryGetValue("A", out var id))
                return false;

            if (id is string content && (content == "#ID" || content == "ID"))
                return true;

            return false;
        }

        public virtual bool Parse(dynamic row)
        {
            if (row.A == null)
                return false;

            var cell0 = row.A.ToString() ?? string.Empty;
            if (cell0.Length >= 3 && cell0[0] == '0' && cell0[1] == 'x')
            {
                Value = Convert.ToUInt32(cell0, 16);
            }
            else
            {
                try
                {
                    Value = Convert.ToUInt32(cell0);
                }
                catch (Exception)
                {

                    throw;
                }
            }
            Name = row.B?.ToString() ?? string.Empty;
            return !string.IsNullOrWhiteSpace(Name);
        }
    }
}
