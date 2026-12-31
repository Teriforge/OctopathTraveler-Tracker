using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace OctopathTraveler
{
    enum TrackerSection { General, Missables, Weak, Items, Npcs, Quests, Chests }

    enum TrackerLayout { Single, Separate, Tabs }

    /// <summary>Compact mode actions besides showing a section, for the gamepad.</summary>
    enum TrackerPadAction { NextTab, PrevTab, SelectNext, SelectPrev, Open, CloseDetails, ShowMap, MapZoom }

    /// <summary>Compact mode preferences, kept in %APPDATA%\OctopathTraveler-Tracker-Editor\tracker.json.</summary>
    class TrackerSettings
    {
        public TrackerLayout Layout { get; set; } = TrackerLayout.Single;
        public List<TrackerSection> Hidden { get; set; } = new();
        /// <summary>Order of the sections / tabs (sections missing from the list go at the end in their default order).</summary>
        public List<TrackerSection> Order { get; set; } = new();
        /// <summary>Keyboard shortcut per section ("Ctrl+1", "F2", "1"...); empty = none.</summary>
        public Dictionary<TrackerSection, string> Shortcuts { get; set; } = new()
        {
            [TrackerSection.General] = "Ctrl+1",
            [TrackerSection.Missables] = "Ctrl+2",
            [TrackerSection.Weak] = "Ctrl+3",
            [TrackerSection.Items] = "Ctrl+4",
            [TrackerSection.Npcs] = "Ctrl+5",
            [TrackerSection.Quests] = "Ctrl+6",
            [TrackerSection.Chests] = "Ctrl+7",
        };

        /// <summary>List what you already have too (dimmed, after the pending ones); false = only what is left.</summary>
        public bool ShowDone { get; set; } = true;

        /// <summary>Register the shortcuts system-wide so they work while the game has the focus.</summary>
        public bool GlobalShortcuts { get; set; } = true;

        public Shortcut ShortcutOf(TrackerSection section) =>
            Shortcuts.TryGetValue(section, out var text) ? Shortcut.Parse(text) : default;

        /// <summary>Gamepad combination per section name or <see cref="TrackerPadAction"/> name ("LS+RB"...); empty = none.</summary>
        public Dictionary<string, string> PadShortcuts { get; set; } = new()
        {
            [nameof(TrackerPadAction.NextTab)] = "LS+RB",
            [nameof(TrackerPadAction.PrevTab)] = "LS+LB",
            [nameof(TrackerPadAction.SelectNext)] = "LS+Down",
            [nameof(TrackerPadAction.SelectPrev)] = "LS+Up",
            [nameof(TrackerPadAction.Open)] = "LS+A",
            [nameof(TrackerPadAction.CloseDetails)] = "LS+B",
            [nameof(TrackerPadAction.ShowMap)] = "RS",
            [nameof(TrackerPadAction.MapZoom)] = "LS+RS",
        };

        /// <summary>Keyboard shortcut of the map actions (<see cref="KeyActions"/>) by action name; empty = none.</summary>
        public Dictionary<string, string> ActionShortcuts { get; set; } = new()
        {
            [nameof(TrackerPadAction.ShowMap)] = "Ctrl+8",
            [nameof(TrackerPadAction.MapZoom)] = "Ctrl+9",
        };

        /// <summary>The actions that also have a keyboard shortcut.</summary>
        public static readonly TrackerPadAction[] KeyActions = { TrackerPadAction.ShowMap, TrackerPadAction.MapZoom };

        public Shortcut ActionShortcutOf(TrackerPadAction action) =>
            ActionShortcuts.TryGetValue(action.ToString(), out var text) ? Shortcut.Parse(text) : default;

        public bool PadEnabled { get; set; } = true;

        public PadCombo PadOf(string name) =>
            PadShortcuts.TryGetValue(name, out var text) ? PadCombo.Parse(text) : default;

        /// <summary>Place of the HUD windows by key ("Single", "Tabs", "Separate.Weak", "Detail", "Npc"...): left, top, width, height. See <see cref="HudLayout"/>.</summary>
        public Dictionary<string, double[]> Bounds { get; set; } = new();

        /// <summary>Minimap: close view following you (true) or the whole map fitted (false).</summary>
        public bool MapCloseUp { get; set; }

        /// <summary>Place of the map in the HUD (left, top, width, height); null = the base one.</summary>
        public double[]? MapPlacement { get; set; }

        /// <summary>Interactive map layers.</summary>
        public bool MapShowChests { get; set; } = true;
        public bool MapShowHidden { get; set; } = true;
        public bool MapShowLandmarks { get; set; } = true;
        public bool MapHideDone { get; set; }

        private static TrackerSettings? _current;

        /// <summary>The settings in use (the same instance the compact mode edits).</summary>
        public static TrackerSettings Current => _current ??= Load();

        /// <summary>All sections in the user's order.</summary>
        public List<TrackerSection> OrderedSections =>
            Order.Where(s => Enum.IsDefined(s)).Distinct().Concat(Enum.GetValues<TrackerSection>().Where(s => !Order.Contains(s))).ToList();

        public IEnumerable<TrackerSection> VisibleSections => OrderedSections.Where(s => !Hidden.Contains(s));

        public bool IsVisible(TrackerSection section) => !Hidden.Contains(section);

        public void SetVisible(TrackerSection section, bool visible)
        {
            Hidden.Remove(section);
            if (!visible) Hidden.Add(section);
        }

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OctopathTraveler-Tracker-Editor", "tracker.json");

        public static TrackerSettings Load() => _current ??= LoadFile();

        private static TrackerSettings LoadFile()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var settings = JsonSerializer.Deserialize<TrackerSettings>(File.ReadAllText(FilePath)) ?? new TrackerSettings();
                    // sections added in later versions get their default shortcut, if it is free
                    foreach (var (section, shortcut) in new TrackerSettings().Shortcuts)
                        if (!settings.Shortcuts.ContainsKey(section) && !settings.Shortcuts.ContainsValue(shortcut))
                            settings.Shortcuts[section] = shortcut;
                    // gamepad actions added later (the 🗺 on R3) likewise
                    foreach (var (action, pad) in new TrackerSettings().PadShortcuts)
                        if (!settings.PadShortcuts.ContainsKey(action) && !settings.PadShortcuts.ContainsValue(pad))
                            settings.PadShortcuts[action] = pad;
                    foreach (var (action, key) in new TrackerSettings().ActionShortcuts)
                        if (!settings.ActionShortcuts.ContainsKey(action) && !settings.ActionShortcuts.ContainsValue(key)
                            && !settings.Shortcuts.ContainsValue(key))
                            settings.ActionShortcuts[action] = key;
                    return settings;
                }
            }
            catch (Exception)
            {
                // corrupt or unreadable: start from the defaults
            }
            return new TrackerSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception)
            {
                // preferences are a convenience: ignore write errors
            }
        }
    }
}
