using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>
    /// Compact mode as a game HUD: every window (the tracker, the map and the pop-ups of the 👁) has its own fixed place on the
    /// screen. There is a base layout, in proportion to the screen, and the user changes all of them at once in
    /// <see cref="HudEditorWindow"/>; what was never adjusted stays in its base place.
    /// </summary>
    static class HudLayout
    {
        /// <summary>The map, the pop-up of a story / entry and the pop-up with the place of one NPC.</summary>
        public const string Map = "Map", Detail = "Detail", Npc = "Npc";
        private const string Separate = "Separate.";

        public static string SectionKey(TrackerSection section) => Separate + section;

        /// <summary>The windows of a layout: the tracker ones first, then the map and the pop-ups.</summary>
        public static List<string> Keys(TrackerLayout layout, IReadOnlyList<TrackerSection> sections)
        {
            var keys = TrackerKeys(layout, sections);
            keys.AddRange(new[] { Map, Detail, Npc });
            return keys;
        }

        public static List<string> TrackerKeys(TrackerLayout layout, IReadOnlyList<TrackerSection> sections) => layout switch
        {
            TrackerLayout.Separate => sections.Select(SectionKey).ToList(),
            TrackerLayout.Tabs => new List<string> { "Tabs" },
            _ => new List<string> { "Single" },
        };

        public static string Title(string key) => key switch
        {
            Map => "🗺 " + HudMap,
            Detail => "👁 " + HudDetail,
            Npc => "📍 " + HudNpc,
            _ when key.StartsWith(Separate, StringComparison.Ordinal) && Enum.TryParse<TrackerSection>(key[Separate.Length..], out var section)
                => TrackerWindow.SectionTitle(section),
            _ => ZoneCompactMode,
        };

        public static Size MinSize(string key) => key switch
        {
            Map => new Size(ChestMapWindow.MinimumWidth, ChestMapWindow.MinimumHeight),
            Detail or Npc => new Size(200, 90),
            _ => new Size(200, 90),
        };

        /// <summary>Where a window goes: the user's place if it is on a screen that is still there, or else the base one.</summary>
        public static Rect Place(TrackerSettings settings, string key, IReadOnlyList<string> trackerKeys)
        {
            var saved = key == Map ? settings.MapPlacement : settings.Bounds.TryGetValue(key, out var b) ? b : null;
            if (saved is { Length: 4 } p && p.All(double.IsFinite) && p[2] > 0 && p[3] > 0)
            {
                var place = new Rect(p[0], p[1], p[2], p[3]);
                var visible = Rect.Intersect(Screen, place);
                if (!visible.IsEmpty && visible.Width >= 60 && visible.Height >= 40) return place;
            }
            return Base(key, trackerKeys);
        }

        public static void SetPlace(TrackerSettings settings, string key, Rect place)
        {
            var saved = new[] { Math.Round(place.Left), Math.Round(place.Top), Math.Round(place.Width), Math.Round(place.Height) };
            if (key == Map) settings.MapPlacement = saved;
            else settings.Bounds[key] = saved;
        }

        /// <summary>All the monitors together.</summary>
        public static Rect Screen => new(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

        /// <summary>
        /// The base layout: the map, the story and the NPC in a column on the left, the tracker at the top right (one window per
        /// section: columns of four from the right). The middle and the bottom right, where the game has its own radar, stay free.
        /// </summary>
        public static Rect Base(string key, IReadOnlyList<string> trackerKeys)
        {
            const double margin = 16, gap = 8;
            var area = SystemParameters.WorkArea;
            double left = area.Left + margin, top = area.Top + margin, height = area.Height - 2 * margin;
            double column = Math.Clamp(area.Width * 0.21, 240, 460);
            double map = Math.Max(ChestMapWindow.MinimumHeight, height * 0.32), detail = height * 0.40, npc = Math.Max(90, height - map - detail - 2 * gap);
            switch (key)
            {
                case Map: return new Rect(left, top, column, map);
                case Detail: return new Rect(left, top + map + gap, column, detail);
                case Npc: return new Rect(left, top + map + detail + 2 * gap, column, npc);
            }
            double width = Math.Clamp(area.Width * 0.17, 220, 380);
            double right = area.Right - margin - width;
            int index = trackerKeys.Count > 1 ? Math.Max(0, trackerKeys.ToList().IndexOf(key)) : 0;
            if (trackerKeys.Count <= 1) return new Rect(right, top, width, height * 0.45);
            double each = Math.Min(260, (height - 3 * gap) / 4);
            return new Rect(right - (index / 4) * (width + gap), top + (index % 4) * (each + gap), width, each);
        }
    }
}