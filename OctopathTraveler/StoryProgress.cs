using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OctopathTraveler
{
    /// <summary>
    /// How far the story went: chapters completed by each traveler (the save's MainMissionProgressCnt, 1000 per
    /// completed chapter plus the progress in the next one) and the side stories completed. Used to tell which
    /// missables can no longer be obtained.
    /// </summary>
    class StoryProgress
    {
        // CharacterID of the save → traveler
        private static readonly string[] Travelers = { "", "Olberic", "Tressa", "Cyrus", "Primrose", "H'aanit", "Therion", "Ophilia", "Alfyn" };

        private readonly Dictionary<string, int> _chapters = new();
        private readonly HashSet<string> _questsDone;

        private StoryProgress(HashSet<string> questsDone) => _questsDone = questsDone;

        public static StoryProgress Read(IEnumerable<QuestProgress> quests)
        {
            var story = new StoryProgress(quests.Where(q => q.IsDone).Select(q => Key(q.Quest.TitleEn)).ToHashSet());
            try
            {
                var save = SaveData.Instance();
                var ids = save.FindAddress("CharacterID_", 0);
                var progress = save.FindAddress("MainMissionProgressCnt_", 0);
                for (int i = 0; i < ids.Count && i < progress.Count; i++)
                {
                    uint id = ReadInt(ids[i], "CharacterID"), count = ReadInt(progress[i], "MainMissionProgressCnt");
                    if (id > 0 && id < Travelers.Length)
                        story._chapters[Key(Travelers[id])] = (int)Math.Min(count / 1000, 4);
                }
            }
            catch (Exception)
            {
                // unexpected layout: chapters stay unknown
            }
            return story;
        }

        private static uint ReadInt(uint address, string key)
        {
            var gvas = new GVAS(null);
            gvas.AppendValue(address);
            return SaveData.Instance().ReadNumber(gvas.Key(key).Address, 4);
        }

        private static string Key(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

        /// <summary>Chapters completed by a traveler, null when unknown.</summary>
        public int? ChaptersDone(string traveler) => _chapters.TryGetValue(Key(traveler), out var n) ? n : null;

        /// <summary>
        /// True when the moment has passed: "Olberic 3" / "Olberic chapter 3" (chapter completed), "quest:Title"
        /// (side story completed), "A &amp; B" (both), "A; B" (any). Unknown conditions are never past.
        /// </summary>
        public bool IsPast(string? when)
        {
            if (string.IsNullOrWhiteSpace(when)) return false;
            return when.Split(';').Any(any => any.Split('&').All(term => IsTermPast(term.Trim())));
        }

        private bool IsTermPast(string term)
        {
            if (term.StartsWith("quest:", StringComparison.OrdinalIgnoreCase))
                return _questsDone.Contains(Key(term[6..]));
            var m = Regex.Match(term, @"^(.+?)(?:'s)?\s+(?:chapter\s+)?(\d+)$", RegexOptions.IgnoreCase);
            return m.Success && ChaptersDone(m.Groups[1].Value) is { } done && done >= int.Parse(m.Groups[2].Value);
        }
    }
}
