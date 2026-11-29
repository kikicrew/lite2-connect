// Turns the controller into keyboard and mouse input. Needs no driver.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Lite2Connect
{
    // One thing a pad button can press: a key, a mouse button or nothing.
    public struct Target : IEquatable<Target>
    {
        public Keys Key;
        public int Mouse;     // 1 left, 2 right, 3 middle
        public bool IsEmpty { get { return Key == Keys.None && Mouse == 0; } }
        public bool Equals(Target o) { return Key == o.Key && Mouse == o.Mouse; }
        public override int GetHashCode() { return (int)Key * 8 + Mouse; }
    }

    public sealed class KeyMap
    {
        public static readonly string[] Names = {
            "South", "East", "West", "North", "L", "R", "ZL", "ZR", "Minus", "Plus", "LS", "RS", "Home", "Capture",
            "Up", "Down", "Left", "Right", "StickUp", "StickDown", "StickLeft", "StickRight" };

        public readonly Dictionary<string, Target> Bindings = new Dictionary<string, Target>();
        public float MouseSpeed = 1400;
        public readonly List<string> Errors = new List<string>();

        public const string DefaultText =
@"# Lite 2 키보드·마우스 설정. 저장하면 바로 적용돼요.
# 값: 키 이름(A, Space, Enter, Escape, ShiftKey, ControlKey, Menu, Tab, Up, F1, D1 ...),
#     MouseLeft, MouseRight, MouseMiddle, None
# South=아래(B)  East=오른쪽(A)  West=왼쪽(Y)  North=위(X)

South=Space
East=E
West=R
North=F
L=Q
R=Tab
ZL=MouseRight
ZR=MouseLeft
Minus=M
Plus=Escape
LS=ShiftKey
RS=ControlKey
Home=None
Capture=None

# 십자키
Up=Up
Down=Down
Left=Left
Right=Right

# 왼쪽 스틱
StickUp=W
StickDown=S
StickLeft=A
StickRight=D

# 오른쪽 스틱은 마우스 이동 (초당 픽셀)
MouseSpeed=1400
";

        public static KeyMap Parse(string text)
        {
            var map = new KeyMap();
            int line = 0;
            foreach (string raw in text.Split('\n'))
            {
                line++;
                string t = raw.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;
                int eq = t.IndexOf('=');
                string name = eq > 0 ? t.Substring(0, eq).Trim() : t;
                string value = eq > 0 ? t.Substring(eq + 1).Trim() : "";
                if (name == "MouseSpeed")
                {
                    float speed;
                    if (float.TryParse(value, out speed) && speed >= 0) map.MouseSpeed = speed;
                    else map.Errors.Add(line + "번째 줄");
                    continue;
                }
                Target target = new Target();
                Keys key;
                bool ok = Array.IndexOf(Names, name) >= 0;
                if (value == "MouseLeft") target.Mouse = 1;
                else if (value == "MouseRight") target.Mouse = 2;
                else if (value == "MouseMiddle") target.Mouse = 3;
                else if (value.Length > 0 && !char.IsDigit(value[0]) && value.IndexOf(',') < 0
                         && Enum.TryParse<Keys>(value, true, out key) && Enum.IsDefined(typeof(Keys), key)
                         && (int)key < 256) target.Key = key;
                else ok = false;
                if (ok) map.Bindings[name] = target;
                else map.Errors.Add(line + "번째 줄");
            }
            return map;
        }

        public static KeyMap Load(string path)
        {
            if (!File.Exists(path)) File.WriteAllText(path, DefaultText.Replace("\r", "").Replace("\n", "\r\n"), new UTF8Encoding(true));
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }

        // Targets that should be held for this input.
        public HashSet<Target> Wanted(PadState s)
        {
            var set = new HashSet<Target>();
            float x = s.LX, y = s.LY;
            SwitchParser.DeadZone(ref x, ref y, 0.25f);
            foreach (var pair in Bindings)
            {
                bool on;
                if (pair.Key == "StickUp") on = y > 0.3f;
                else if (pair.Key == "StickDown") on = y < -0.3f;
                else if (pair.Key == "StickLeft") on = x < -0.3f;
                else if (pair.Key == "StickRight") on = x > 0.3f;
                else on = s.Has((Btn)Enum.Parse(typeof(Btn), pair.Key));
                if (on && !pair.Value.IsEmpty) set.Add(pair.Value);
            }
            return set;
        }
    }

    public sealed class KeyOutput : IOutput
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct Union { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint Type; public Union U; }

        [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);

        public volatile KeyMap Map;
        readonly HashSet<Target> held = new HashSet<Target>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        double restX, restY;

        public KeyOutput(KeyMap map) { Map = map; }

        public void Apply(PadState s)
        {
            KeyMap map = Map;
            HashSet<Target> wanted = map.Wanted(s);
            foreach (Target t in new List<Target>(held))
                if (!wanted.Contains(t)) { Press(t, false); held.Remove(t); }
            foreach (Target t in wanted)
                if (held.Add(t)) Press(t, true);

            // Mouse speed is per second, so it does not depend on the report rate.
            double dt = Math.Min(0.05, clock.Elapsed.TotalSeconds);
            clock.Restart();
            float x = s.RX, y = s.RY;
            SwitchParser.DeadZone(ref x, ref y, 0.12f);
            if (x == 0 && y == 0) { restX = restY = 0; return; }
            double len = Math.Sqrt(x * x + y * y);        // squared response for fine aiming
            restX += x * len * map.MouseSpeed * dt;
            restY += -y * len * map.MouseSpeed * dt;
            int mx = (int)restX, my = (int)restY;
            if (mx == 0 && my == 0) return;
            restX -= mx;
            restY -= my;
            var input = new Input();
            input.U.Mouse.X = mx;
            input.U.Mouse.Y = my;
            input.U.Mouse.Flags = 0x0001;                 // MOVE
            Send(input);
        }

        static bool IsExtended(Keys k)
        {
            switch (k)
            {
                case Keys.Up: case Keys.Down: case Keys.Left: case Keys.Right:
                case Keys.Insert: case Keys.Delete: case Keys.Home: case Keys.End:
                case Keys.PageUp: case Keys.PageDown: case Keys.LWin: case Keys.RWin:
                case Keys.RControlKey: case Keys.RMenu: case Keys.Divide: case Keys.PrintScreen:
                    return true;
                default:
                    return false;
            }
        }

        static void Press(Target t, bool down)
        {
            var input = new Input();
            if (t.Mouse != 0)
            {
                uint[] flags = { 0, 0x0002, 0x0008, 0x0020 };   // left, right, middle "down"; "up" is twice that
                input.U.Mouse.Flags = down ? flags[t.Mouse] : flags[t.Mouse] * 2;
            }
            else
            {
                input.Type = 1;
                input.U.Key.Vk = (ushort)t.Key;
                input.U.Key.Scan = (ushort)MapVirtualKey((uint)t.Key, 0);   // many games read scan codes
                input.U.Key.Flags = (down ? 0u : 0x0002u) | (IsExtended(t.Key) ? 0x0001u : 0u);
            }
            Send(input);
        }

        static void Send(Input input) { SendInput(1, new Input[] { input }, Marshal.SizeOf(typeof(Input))); }

        public void Dispose()
        {
            foreach (Target t in held) Press(t, false);
            held.Clear();
        }
    }
}
