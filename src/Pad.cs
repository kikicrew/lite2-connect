// Input model and parser for a controller in Switch mode (Nintendo Pro Controller protocol).
using System;

namespace Lite2Connect
{
    [Flags]
    public enum Btn
    {
        None = 0,
        South = 1 << 0, East = 1 << 1, West = 1 << 2, North = 1 << 3,
        L = 1 << 4, R = 1 << 5, ZL = 1 << 6, ZR = 1 << 7,
        Minus = 1 << 8, Plus = 1 << 9, LS = 1 << 10, RS = 1 << 11,
        Home = 1 << 12, Capture = 1 << 13,
        Up = 1 << 14, Down = 1 << 15, Left = 1 << 16, Right = 1 << 17
    }

    public struct PadState
    {
        public Btn Buttons;
        public float LX, LY, RX, RY;   // -1..1, up and right are positive
        public int Battery;            // 0..4, -1 when unknown
        public bool Has(Btn b) { return (Buttons & b) != 0; }
    }

    // Learns the centre from the first sample and widens the range as the stick travels further.
    sealed class Axis
    {
        readonly int nominal, startRange;
        int center, range;
        bool seen;

        public Axis(int nominal, int startRange) { this.nominal = nominal; this.startRange = startRange; range = startRange; }

        public float Read(int raw)
        {
            if (!seen)
            {
                seen = true;
                center = Math.Abs(raw - nominal) < startRange * 0.3 ? raw : nominal;
            }
            int d = raw - center;
            if (Math.Abs(d) > range) range = Math.Abs(d);
            return (float)d / range;
        }
    }

    // Vibration in the Switch format: 4 bytes holding a high and a low band, each with its own strength.
    public static class Rumble
    {
        // low is the heavy motor, high the light one, both 0..1. Frequencies stay at 160 Hz and 320 Hz.
        public static byte[] Encode(float low, float high)
        {
            int l = Step(low), h = Step(high);
            return new byte[] { 0x00, (byte)(0x01 + 2 * h), (byte)(0x40 + (l % 2) * 0x80), (byte)(0x40 + l / 2) };
        }

        // Step 100 is the strongest value considered safe in public documentation of the protocol.
        static int Step(float v) { return (int)Math.Round(Math.Max(0f, Math.Min(1f, v)) * 100); }

        public static bool IsSilent(byte[] d) { return d[1] == 0x01 && d[2] == 0x40 && d[3] == 0x40; }
    }

    public sealed class SwitchParser
    {
        // 0x30: full report, 12-bit sticks. 0x3F: simple Bluetooth report, 16-bit sticks.
        readonly Axis[] full = { new Axis(2048, 1400), new Axis(2048, 1400), new Axis(2048, 1400), new Axis(2048, 1400) };
        readonly Axis[] simple = { new Axis(32768, 24000), new Axis(32768, 24000), new Axis(32768, 24000), new Axis(32768, 24000) };

        public bool TryParse(byte[] d, int length, out PadState s)
        {
            s = new PadState();
            s.Battery = -1;
            if (length >= 12 && (d[0] == 0x30 || d[0] == 0x21)) { ParseFull(d, ref s); return true; }
            if (length >= 12 && d[0] == 0x3F) { ParseSimple(d, ref s); return true; }
            return false;
        }

        static void Set(ref PadState s, int value, int mask, Btn b) { if ((value & mask) != 0) s.Buttons |= b; }

        void ParseFull(byte[] d, ref PadState s)
        {
            int r = d[3], m = d[4], l = d[5];
            Set(ref s, r, 0x01, Btn.West); Set(ref s, r, 0x02, Btn.North); Set(ref s, r, 0x04, Btn.South); Set(ref s, r, 0x08, Btn.East);
            Set(ref s, r, 0x40, Btn.R); Set(ref s, r, 0x80, Btn.ZR);
            Set(ref s, m, 0x01, Btn.Minus); Set(ref s, m, 0x02, Btn.Plus); Set(ref s, m, 0x04, Btn.RS); Set(ref s, m, 0x08, Btn.LS);
            Set(ref s, m, 0x10, Btn.Home); Set(ref s, m, 0x20, Btn.Capture);
            Set(ref s, l, 0x01, Btn.Down); Set(ref s, l, 0x02, Btn.Up); Set(ref s, l, 0x04, Btn.Right); Set(ref s, l, 0x08, Btn.Left);
            Set(ref s, l, 0x40, Btn.L); Set(ref s, l, 0x80, Btn.ZL);
            s.LX = full[0].Read(d[6] | ((d[7] & 0x0F) << 8));
            s.LY = full[1].Read((d[7] >> 4) | (d[8] << 4));
            s.RX = full[2].Read(d[9] | ((d[10] & 0x0F) << 8));
            s.RY = full[3].Read((d[10] >> 4) | (d[11] << 4));
            s.Battery = Math.Min(4, d[2] >> 5);
        }

        void ParseSimple(byte[] d, ref PadState s)
        {
            int a = d[1], m = d[2], hat = d[3];
            Set(ref s, a, 0x01, Btn.South); Set(ref s, a, 0x02, Btn.East); Set(ref s, a, 0x04, Btn.West); Set(ref s, a, 0x08, Btn.North);
            Set(ref s, a, 0x10, Btn.L); Set(ref s, a, 0x20, Btn.R); Set(ref s, a, 0x40, Btn.ZL); Set(ref s, a, 0x80, Btn.ZR);
            Set(ref s, m, 0x01, Btn.Minus); Set(ref s, m, 0x02, Btn.Plus); Set(ref s, m, 0x04, Btn.LS); Set(ref s, m, 0x08, Btn.RS);
            Set(ref s, m, 0x10, Btn.Home); Set(ref s, m, 0x20, Btn.Capture);
            if (hat == 7 || hat == 0 || hat == 1) s.Buttons |= Btn.Up;
            if (hat >= 1 && hat <= 3) s.Buttons |= Btn.Right;
            if (hat >= 3 && hat <= 5) s.Buttons |= Btn.Down;
            if (hat >= 5 && hat <= 7) s.Buttons |= Btn.Left;
            s.LX = simple[0].Read(d[4] | (d[5] << 8));
            s.LY = -simple[1].Read(d[6] | (d[7] << 8));
            s.RX = simple[2].Read(d[8] | (d[9] << 8));
            s.RY = -simple[3].Read(d[10] | (d[11] << 8));
        }

        // Radial dead zone, rescaled so movement starts from zero at the edge of the zone.
        public static void DeadZone(ref float x, ref float y, float zone)
        {
            double len = Math.Sqrt(x * x + y * y);
            if (len <= zone) { x = 0; y = 0; return; }
            double k = Math.Min(1.0, (len - zone) / (1.0 - zone)) / len;
            x = (float)(x * k);
            y = (float)(y * k);
        }
    }
}
