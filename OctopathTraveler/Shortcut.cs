using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace OctopathTraveler
{
    /// <summary>A keyboard shortcut such as "Ctrl+1", "F2" or "1", stored as text in the tracker settings.</summary>
    readonly struct Shortcut
    {
        public Shortcut(ModifierKeys modifiers, Key key)
        {
            Modifiers = modifiers;
            Key = key;
        }

        public ModifierKeys Modifiers { get; }
        public Key Key { get; }
        public bool IsEmpty => Key == Key.None;

        public bool Matches(ModifierKeys modifiers, Key key) => !IsEmpty && Key == key && Modifiers == modifiers;

        public override string ToString()
        {
            if (IsEmpty) return string.Empty;
            var parts = new List<string>();
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(KeyText(Key));
            return string.Join("+", parts);
        }

        private static string KeyText(Key key) => key switch
        {
            >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => "Num" + (int)(key - Key.NumPad0),
            _ => key.ToString(),
        };

        public static Shortcut Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return default;
            var modifiers = ModifierKeys.None;
            Key key = Key.None;
            foreach (var part in text.Split('+').Select(p => p.Trim()))
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl": modifiers |= ModifierKeys.Control; continue;
                    case "alt": modifiers |= ModifierKeys.Alt; continue;
                    case "shift": modifiers |= ModifierKeys.Shift; continue;
                    case "win": modifiers |= ModifierKeys.Windows; continue;
                }
                if (part.Length == 1 && char.IsDigit(part[0])) key = Key.D0 + (part[0] - '0');
                else if (part.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && part.Length == 4 && char.IsDigit(part[3])) key = Key.NumPad0 + (part[3] - '0');
                else if (Enum.TryParse<Key>(part, true, out var parsed)) key = parsed;
            }
            return new Shortcut(modifiers, key);
        }

        /// <summary>The real key of a KeyEventArgs (Alt combinations come as Key.System).</summary>
        public static Key RealKey(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;

        public static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;
    }

    /// <summary>TextBox that records a key combination when pressed (Backspace / Delete clears it).</summary>
    class ShortcutBox : TextBox
    {
        public ShortcutBox()
        {
            IsReadOnly = true;
            IsReadOnlyCaretVisible = false;
            Cursor = Cursors.Hand;
            HorizontalContentAlignment = HorizontalAlignment.Center;
        }

        public Shortcut Shortcut
        {
            get => Shortcut.Parse(Text);
            set => Text = value.ToString();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            var key = Shortcut.RealKey(e);
            if (key is Key.Tab) return; // keep keyboard navigation
            e.Handled = true;
            if (key is Key.Back or Key.Delete or Key.Escape)
            {
                Text = string.Empty;
                return;
            }
            if (Shortcut.IsModifierKey(key)) return;
            Text = new Shortcut(Keyboard.Modifiers, key).ToString();
        }
    }

    /// <summary>System-wide hotkeys (they work while the game has the focus) through RegisterHotKey.</summary>
    sealed class GlobalHotkeys : IDisposable
    {
        private const int WmHotkey = 0x0312;
        private const uint ModNoRepeat = 0x4000;

        private readonly IntPtr _hwnd;
        private readonly HwndSource _source;
        private readonly Dictionary<int, Action> _actions = new();
        private int _nextId = 0xB000;

        public GlobalHotkeys(Window owner)
        {
            _hwnd = new WindowInteropHelper(owner).EnsureHandle();
            _source = HwndSource.FromHwnd(_hwnd);
            _source.AddHook(Hook);
        }

        /// <summary>Registers a hotkey; false if Windows refuses it (already used by another program).</summary>
        public bool Register(Shortcut shortcut, Action action)
        {
            if (shortcut.IsEmpty) return false;
            uint modifiers = ModNoRepeat;
            if (shortcut.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= 0x1;
            if (shortcut.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= 0x2;
            if (shortcut.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= 0x4;
            if (shortcut.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= 0x8;
            int id = _nextId++;
            if (!RegisterHotKey(_hwnd, id, modifiers, (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key)))
                return false;
            _actions[id] = action;
            return true;
        }

        public void Clear()
        {
            foreach (var id in _actions.Keys) UnregisterHotKey(_hwnd, id);
            _actions.Clear();
        }

        private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out var action))
            {
                action();
                handled = true;
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            Clear();
            _source.RemoveHook(Hook);
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}
