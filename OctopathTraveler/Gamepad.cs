using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace OctopathTraveler
{
    /// <summary>Gamepad buttons with the Xbox layout (the low 16 bits are XInput's); PlayStation buttons are mapped to them.</summary>
    [Flags]
    enum PadButtons : uint
    {
        None = 0,
        Up = 0x1, Down = 0x2, Left = 0x4, Right = 0x8,
        Start = 0x10, Back = 0x20, LS = 0x40, RS = 0x80,
        LB = 0x100, RB = 0x200, Guide = 0x400,
        A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
        LT = 0x10000, RT = 0x20000, Touch = 0x40000,
    }

    /// <summary>A combination of gamepad buttons such as "LS+RB", stored with the Xbox names in the tracker settings.</summary>
    readonly struct PadCombo
    {
        public PadCombo(PadButtons buttons) => Buttons = buttons;

        public PadButtons Buttons { get; }
        public bool IsEmpty => Buttons == PadButtons.None;
        public int Count => System.Numerics.BitOperations.PopCount((uint)Buttons);

        // the usual "held" buttons first: "LS + ↓" rather than "↓ + LS"
        private static readonly PadButtons[] DisplayOrder =
        {
            PadButtons.Back, PadButtons.Start, PadButtons.Guide, PadButtons.LS, PadButtons.RS, PadButtons.LB, PadButtons.RB, PadButtons.LT, PadButtons.RT,
            PadButtons.Up, PadButtons.Down, PadButtons.Left, PadButtons.Right, PadButtons.A, PadButtons.B, PadButtons.X, PadButtons.Y, PadButtons.Touch,
        };

        private static IEnumerable<PadButtons> Each(PadButtons buttons) => DisplayOrder.Where(b => buttons.HasFlag(b));

        public override string ToString() => string.Join("+", Each(Buttons));

        /// <summary>Text for the user, with the PlayStation names when that is the connected gamepad.</summary>
        public string Display(bool sony) => string.Join(" + ", Each(Buttons).Select(b => Name(b, sony)));

        private static string Name(PadButtons button, bool sony) => button switch
        {
            PadButtons.Up => "↑", PadButtons.Down => "↓", PadButtons.Left => "←", PadButtons.Right => "→",
            PadButtons.A => sony ? "✕" : "A", PadButtons.B => sony ? "○" : "B",
            PadButtons.X => sony ? "□" : "X", PadButtons.Y => sony ? "△" : "Y",
            PadButtons.LB => sony ? "L1" : "LB", PadButtons.RB => sony ? "R1" : "RB",
            PadButtons.LT => sony ? "L2" : "LT", PadButtons.RT => sony ? "R2" : "RT",
            PadButtons.LS => sony ? "L3" : "LS", PadButtons.RS => sony ? "R3" : "RS",
            PadButtons.Back => sony ? "Share" : "View", PadButtons.Start => sony ? "Options" : "Menu",
            PadButtons.Guide => sony ? "PS" : "Xbox", PadButtons.Touch => "Touchpad",
            _ => button.ToString(),
        };

        public static PadCombo Parse(string? text)
        {
            var buttons = PadButtons.None;
            foreach (var part in (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Enum.TryParse<PadButtons>(part, true, out var b)) buttons |= b;
            return new PadCombo(buttons);
        }
    }

    /// <summary>
    /// Polls the first gamepad: XInput (Xbox and compatible) or, if there is none, the Windows joystick API
    /// (PlayStation DualShock 4 / DualSense and other DirectInput pads). Both work while the game has the focus.
    /// </summary>
    sealed class GamepadReader : IDisposable
    {
        private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
        private int _xinputIndex = -1;
        private int _joyId = -1;
        private bool _joySony;
        private DateTime _nextScan;

        /// <summary>Buttons held now and the ones held in the previous poll.</summary>
        public event Action<PadButtons, PadButtons>? Changed;

        public PadButtons Current { get; private set; }
        public bool IsConnected => _xinputIndex >= 0 || _joyId >= 0;
        public bool IsSony => _xinputIndex < 0 && _joyId >= 0 && _joySony;
        public string DeviceName { get; private set; } = "";

        public GamepadReader()
        {
            _timer.Tick += (_, _) => Poll();
        }

        public bool Enabled
        {
            get => _timer.IsEnabled;
            set
            {
                if (value) _timer.Start();
                else
                {
                    _timer.Stop();
                    Current = PadButtons.None;
                }
            }
        }

        private void Poll()
        {
            var now = Read();
            if (now == Current) return;
            var previous = Current;
            Current = now;
            Changed?.Invoke(now, previous);
        }

        private PadButtons Read()
        {
            if (_xinputIndex >= 0 && TryXInput(_xinputIndex, out var buttons)) return buttons;
            _xinputIndex = -1;
            if (_joyId >= 0 && TryJoystick(_joyId, out buttons)) return buttons;
            _joyId = -1;

            // nothing connected: look again (not on every poll, a missing pad is slow to ask)
            if (DateTime.Now < _nextScan) return PadButtons.None;
            _nextScan = DateTime.Now.AddSeconds(1.5);
            for (int i = 0; i < 4; i++)
                if (TryXInput(i, out buttons))
                {
                    _xinputIndex = i;
                    DeviceName = "Xbox / XInput";
                    return buttons;
                }
            for (int id = 0; id < 16; id++)
            {
                var caps = new JoyCaps();
                if (joyGetDevCapsW((IntPtr)id, ref caps, (uint)Marshal.SizeOf<JoyCaps>()) != 0) continue;
                _joySony = caps.wMid == 0x054C; // Sony
                if (!TryJoystick(id, out buttons)) continue;
                _joyId = id;
                DeviceName = (_joySony ? "PlayStation · " : "") + caps.szPname;
                return buttons;
            }
            DeviceName = "";
            return PadButtons.None;
        }

        private static bool TryXInput(int index, out PadButtons buttons)
        {
            buttons = PadButtons.None;
            XInputState state;
            try
            {
                if (XInputGetState(index, out state) != 0) return false;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            buttons = (PadButtons)state.wButtons & ~PadButtons.Guide;
            if (state.bLeftTrigger > 100) buttons |= PadButtons.LT;
            if (state.bRightTrigger > 100) buttons |= PadButtons.RT;
            return true;
        }

        // DirectInput button numbers (1 = bit 0) in the Xbox layout
        private static readonly PadButtons[] SonyMap =
        {
            PadButtons.X, PadButtons.A, PadButtons.B, PadButtons.Y, PadButtons.LB, PadButtons.RB, PadButtons.LT, PadButtons.RT,
            PadButtons.Back, PadButtons.Start, PadButtons.LS, PadButtons.RS, PadButtons.Guide, PadButtons.Touch,
        };
        private static readonly PadButtons[] GenericMap =
        {
            PadButtons.A, PadButtons.B, PadButtons.X, PadButtons.Y, PadButtons.LB, PadButtons.RB,
            PadButtons.Back, PadButtons.Start, PadButtons.LS, PadButtons.RS,
        };

        private bool TryJoystick(int id, out PadButtons buttons)
        {
            buttons = PadButtons.None;
            var info = new JoyInfoEx { dwSize = (uint)Marshal.SizeOf<JoyInfoEx>(), dwFlags = 0xFF | 0x200 }; // JOY_RETURNALL | JOY_RETURNPOVCTS
            if (joyGetPosEx((uint)id, ref info) != 0) return false;
            var map = _joySony ? SonyMap : GenericMap;
            for (int i = 0; i < map.Length; i++)
                if ((info.dwButtons & (1u << i)) != 0) buttons |= map[i];
            if (info.dwPOV <= 36000)
            {
                uint pov = info.dwPOV;
                if (pov >= 31500 || pov <= 4500) buttons |= PadButtons.Up;
                if (pov >= 4500 && pov <= 13500) buttons |= PadButtons.Right;
                if (pov >= 13500 && pov <= 22500) buttons |= PadButtons.Down;
                if (pov >= 22500 && pov <= 31500) buttons |= PadButtons.Left;
            }
            return true;
        }

        public void Dispose() => _timer.Stop();

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint dwPacketNumber;
            public ushort wButtons;
            public byte bLeftTrigger, bRightTrigger;
            public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JoyInfoEx
        {
            public uint dwSize, dwFlags, dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos, dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct JoyCaps
        {
            public ushort wMid, wPid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
            public uint wXmin, wXmax, wYmin, wYmax, wZmin, wZmax, wNumButtons, wPeriodMin, wPeriodMax;
            public uint wRmin, wRmax, wUmin, wUmax, wVmin, wVmax, wCaps, wMaxAxes, wNumAxes, wMaxButtons;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szRegKey;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szOEMVxD;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(int dwUserIndex, out XInputState pState);

        [DllImport("winmm.dll")]
        private static extern uint joyGetPosEx(uint uJoyID, ref JoyInfoEx pji);

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint joyGetDevCapsW(IntPtr uJoyID, ref JoyCaps pjc, uint cbjc);
    }

    /// <summary>TextBox that records a gamepad button combination: click it and press the buttons together.</summary>
    class PadBox : TextBox
    {
        private readonly GamepadReader _reader;
        private PadButtons _recording;
        private PadCombo _combo;

        public PadBox(GamepadReader reader)
        {
            _reader = reader;
            IsReadOnly = true;
            IsReadOnlyCaretVisible = false;
            Cursor = Cursors.Hand;
            HorizontalContentAlignment = HorizontalAlignment.Center;
            GotKeyboardFocus += (_, _) => { _reader.Changed += Pad_Changed; Show(); };
            LostKeyboardFocus += (_, _) => { _reader.Changed -= Pad_Changed; _recording = PadButtons.None; Show(); };
        }

        public PadCombo Combo
        {
            get => _combo;
            set { _combo = value; Show(); }
        }

        private void Show()
        {
            Text = !_combo.IsEmpty ? _combo.Display(_reader.IsSony) : IsKeyboardFocused ? Properties.Resources.TrackerPadPress : "";
        }

        private void Pad_Changed(PadButtons now, PadButtons previous)
        {
            if (now != PadButtons.None)
            {
                // keep every button pressed until all are released
                _recording |= now;
                _combo = new PadCombo(_recording);
                Show();
            }
            else
            {
                _recording = PadButtons.None;
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key is Key.Tab) return;
            e.Handled = true;
            if (e.Key is Key.Back or Key.Delete or Key.Escape)
                Combo = default;
        }
    }
}
