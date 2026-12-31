using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using static OctopathTraveler.Properties.Resources;

namespace OctopathTraveler
{
    /// <summary>One chest of a zone: its number on the map (when known), its item and whether it is a purple (locked) chest.</summary>
    class ChestMapRow
    {
        public ChestMapRow(string number, string itemEn, bool? isGot, bool isMissable, bool isLocked, string? key = null, bool? isOpened = null)
        {
            // "2 (requires Therion)" → "2"
            var m = Regex.Match(number, @"^\s*(\d+[a-zA-Z]?)\b");
            Number = m.Success ? m.Groups[1].Value : number.Trim();
            ItemEn = itemEn;
            Item = CompletionData.Tr(itemEn);
            IsGot = isGot;
            IsOpened = isOpened;
            IsLocked = isLocked;
            Key = key;
            IsMissable = isMissable && !IsDone;
        }

        public string Number { get; }
        public string ItemEn { get; }
        public string Item { get; }
        /// <summary>You have the item (from anywhere).</summary>
        public bool? IsGot { get; }
        /// <summary>This very chest was opened (the map's treasure array of the save / live game); null when unknown.</summary>
        public bool? IsOpened { get; }
        public bool IsMissable { get; }
        /// <summary>Purple chest: only Therion (Thief) can open it.</summary>
        public bool IsLocked { get; }
        /// <summary>Game plans: "level|label" of the chest.</summary>
        public string? Key { get; }
        /// <summary>
        /// Done when the chest was opened (read from the save: automatic, nothing to mark by hand). Only when that is
        /// unknown (no game plans), having the item counts.
        /// </summary>
        public bool IsDone => IsOpened ?? IsGot == true;
        public string StatusText => IsOpened is { } opened ? (opened ? ChestOpened : ChestNotOpened)
            : IsGot == true ? ItemGot : IsGot == false ? ItemMissing : "—";
        public string KindText => IsLocked ? ChestLockedTherion : ChestNormal;
        public string LockTag => IsLocked ? "🔒 " + ChestLockedTherion : string.Empty;
        public string StatusIcon => IsOpened is { } o ? (o ? "✔" : "✖") : IsGot == true ? "✔" : IsGot == false ? "✖" : "—";
        public string Tip => Item + (IsLocked ? "\n" + ChestLockedTip : string.Empty);

        /// <summary>"Hasty Helm (locked)" → ("Hasty Helm", true).</summary>
        public static (string Item, bool Locked) Normalize(string item)
        {
            bool locked = Regex.IsMatch(item, @"\(\s*locked\s*\)", RegexOptions.IgnoreCase);
            item = Regex.Replace(item, @"\s*\(\s*locked\s*\)", "", RegexOptions.IgnoreCase).Trim();
            return (item, locked);
        }

        /// <summary>
        /// Rows from the map's numbered chests; purple chests are the ones the game marks as locked, or that the
        /// community sheet lists as "(locked)". Without a map the sheet's list is used (no numbers).
        /// </summary>
        public static List<ChestMapRow> Build(ZoneProgress zone, ZoneMapPage? page)
        {
            bool allOpened = zone.ChestTotal > 0 && zone.ChestMissing == 0;
            bool? Got(string item) => allOpened ? true : zone.IsItemGot(item);

            var sheet = (zone.Data?.Chests ?? new List<CompletionEntry>()).Select(e => Normalize(e.Item)).ToList();
            var rows = new List<ChestMapRow>();
            if (page != null && page.Chests.Count > 0)
            {
                // locked chests of the sheet, consumed one by one (the same item can be in a normal and a purple chest)
                var lockedKeys = sheet.Where(s => s.Locked).Select(s => CompletionData.ItemKey(s.Item)).ToList();
                var parsed = page.Chests.Select(c =>
                {
                    var (item, lockedInName) = Normalize(c.Item);
                    bool marked = lockedInName || Regex.IsMatch(c.Number + " " + c.Item, @"therion|locked|purple", RegexOptions.IgnoreCase);
                    return (c.Number, Item: item, Locked: marked, c.Key);
                }).ToList();
                foreach (var p in parsed.Where(p => p.Locked))
                    lockedKeys.Remove(CompletionData.ItemKey(p.Item));
                foreach (var p in parsed)
                {
                    bool locked = p.Locked || lockedKeys.Remove(CompletionData.ItemKey(p.Item));
                    rows.Add(new ChestMapRow(p.Number, p.Item, Got(p.Item), zone.IsMissableChestItem(p.Item), locked, p.Key, zone.IsTreasureTaken(p.Key)));
                }
            }
            else
            {
                foreach (var (item, locked) in sheet)
                    rows.Add(new ChestMapRow(string.Empty, item, Got(item), zone.IsMissableChestItem(item), locked));
            }
            return rows;
        }
    }

    /// <summary>Small treasure chest drawn in code: brown = normal chest, purple = locked (Therion).</summary>
    class ChestIcon : Viewbox
    {
        public static readonly DependencyProperty IsLockedProperty = DependencyProperty.Register(
            nameof(IsLocked), typeof(bool), typeof(ChestIcon), new PropertyMetadata(false, (d, _) => ((ChestIcon)d).Paint()));

        public bool IsLocked
        {
            get => (bool)GetValue(IsLockedProperty);
            set => SetValue(IsLockedProperty, value);
        }

        private static readonly Brush Outline = Frozen(0x3A, 0x24, 0x10);
        private static readonly Brush Gold = Frozen(0xE8, 0xB8, 0x4A);
        private static readonly Brush NormalBody = Frozen(0xA8, 0x4A, 0x24);
        private static readonly Brush NormalLid = Frozen(0xC8, 0x64, 0x34);
        private static readonly Brush LockedBody = Frozen(0x6A, 0x3A, 0xA8);
        private static readonly Brush LockedLid = Frozen(0x8E, 0x5A, 0xD0);

        private readonly Path _lid;
        private readonly Rectangle _body;

        public ChestIcon()
        {
            Width = 18;
            Height = 15;
            Stretch = Stretch.Uniform;
            VerticalAlignment = VerticalAlignment.Center;
            var canvas = new Canvas { Width = 18, Height = 15 };
            _lid = new Path { Data = Geometry.Parse("M1,6.5 L1,4.5 C1,2 2.5,1 5,1 L13,1 C15.5,1 17,2 17,4.5 L17,6.5 Z"), Stroke = Outline, StrokeThickness = 0.9 };
            _body = new Rectangle { Width = 16, Height = 7.5, Stroke = Outline, StrokeThickness = 0.9 };
            Canvas.SetLeft(_body, 1);
            Canvas.SetTop(_body, 6.5);
            canvas.Children.Add(_body);
            canvas.Children.Add(_lid);
            foreach (var x in new[] { 3.6, 12.8 })
            {
                var band = new Rectangle { Width = 1.6, Height = 13, Fill = Gold };
                Canvas.SetLeft(band, x);
                Canvas.SetTop(band, 1);
                canvas.Children.Add(band);
            }
            var plate = new Rectangle { Width = 3.4, Height = 4, Fill = Gold, Stroke = Outline, StrokeThickness = 0.6 };
            Canvas.SetLeft(plate, 7.3);
            Canvas.SetTop(plate, 5);
            canvas.Children.Add(plate);
            Child = canvas;
            Paint();
        }

        private void Paint()
        {
            _lid.Fill = IsLocked ? LockedLid : NormalLid;
            _body.Fill = IsLocked ? LockedBody : NormalBody;
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
