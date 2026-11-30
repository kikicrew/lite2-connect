// Checks of the pure logic: parsing, mapping and the driver report. No hardware, no input injection.
using System;
using System.Windows.Forms;

namespace Lite2Connect
{
    static class Tests
    {
        static int failed, total;

        static void Check(bool ok, string name)
        {
            total++;
            if (!ok) { failed++; Console.WriteLine("FAIL " + name); }
        }

        static byte[] Full(byte r, byte m, byte l, int lx, int ly, int rx, int ry)
        {
            var d = new byte[49];
            d[0] = 0x30; d[2] = 0x80; d[3] = r; d[4] = m; d[5] = l;
            d[6] = (byte)lx; d[7] = (byte)((lx >> 8) | ((ly & 0x0F) << 4)); d[8] = (byte)(ly >> 4);
            d[9] = (byte)rx; d[10] = (byte)((rx >> 8) | ((ry & 0x0F) << 4)); d[11] = (byte)(ry >> 4);
            return d;
        }

        static byte[] Simple(byte a, byte m, byte hat, int lx, int ly)
        {
            var d = new byte[12];
            d[0] = 0x3F; d[1] = a; d[2] = m; d[3] = hat;
            d[4] = (byte)lx; d[5] = (byte)(lx >> 8); d[6] = (byte)ly; d[7] = (byte)(ly >> 8);
            d[9] = 0x80; d[11] = 0x80;
            return d;
        }

        static bool Near(float a, float b) { return Math.Abs(a - b) < 0.02f; }

        static int Main()
        {
            PadState s;
            var p = new SwitchParser();
            Check(p.TryParse(Full(0, 0, 0, 2048, 2048, 2048, 2048), 49, out s) && s.Buttons == Btn.None && s.LX == 0 && s.RY == 0, "full: centred");
            Check(s.Battery == 4, "full: battery");
            p.TryParse(Full(0x04 | 0x80, 0x02, 0x02, 3448, 2048, 2048, 648), 49, out s);
            Check(s.Buttons == (Btn.South | Btn.ZR | Btn.Plus | Btn.Up), "full: buttons " + s.Buttons);
            Check(Near(s.LX, 1) && Near(s.LY, 0) && Near(s.RY, -1), "full: sticks");
            p.TryParse(Full(0, 0, 0, 4095, 2048, 2048, 2048), 49, out s);
            Check(Near(s.LX, 1), "full: wider travel stays within 1");
            p.TryParse(Full(0, 0, 0, 3071, 2048, 2048, 2048), 49, out s);
            Check(Near(s.LX, 0.5f), "full: range was widened");

            p = new SwitchParser();
            p.TryParse(Simple(0, 0, 8, 32768, 32768), 12, out s);
            Check(s.Buttons == Btn.None && s.LX == 0 && s.LY == 0, "simple: centred");
            p.TryParse(Simple(0x02 | 0x40, 0x01, 1, 32768, 0), 12, out s);
            Check(s.Buttons == (Btn.East | Btn.ZL | Btn.Minus | Btn.Up | Btn.Right), "simple: buttons " + s.Buttons);
            Check(Near(s.LY, 1), "simple: up is positive");
            Check(!p.TryParse(new byte[64], 64, out s), "unknown report ignored");
            Check(!p.TryParse(new byte[] { 0x30, 0, 0 }, 3, out s), "short report ignored");

            float x = 0.05f, y = 0.05f;
            SwitchParser.DeadZone(ref x, ref y, 0.1f);
            Check(x == 0 && y == 0, "dead zone");
            x = 1; y = 0;
            SwitchParser.DeadZone(ref x, ref y, 0.1f);
            Check(Near(x, 1), "dead zone keeps full travel");

            Check(XboxOutput.PlugIn == 0x2AA004 && XboxOutput.UnPlug == 0x2AA008 && XboxOutput.CheckVersion == 0x2AA00C
                  && XboxOutput.WaitReady == 0x2AA010 && XboxOutput.Submit == 0x2AA808, "ioctl codes");
            var st = new PadState { Buttons = Btn.South | Btn.ZL | Btn.Plus, LX = 1, LY = -1 };
            byte[] r = XboxOutput.BuildReport(3, st, false);
            Check(r.Length == 20 && BitConverter.ToInt32(r, 0) == 20 && BitConverter.ToInt32(r, 4) == 3, "xbox: header");
            Check(BitConverter.ToUInt16(r, 8) == 0x1010 && r[10] == 255 && r[11] == 0, "xbox: bottom button is A");
            Check(BitConverter.ToInt16(r, 12) > 23000 && BitConverter.ToInt16(r, 14) < -23000, "xbox: sticks");
            Check(BitConverter.ToUInt16(XboxOutput.BuildReport(1, st, true), 8) == 0x2010, "xbox: letter layout");

            KeyMap map = KeyMap.Parse(KeyMap.DefaultText);
            Check(map.Errors.Count == 0, "keymap: default parses " + string.Join(",", map.Errors.ToArray()));
            Check(map.Bindings.Count == KeyMap.Names.Length, "keymap: every control listed");
            var wanted = map.Wanted(new PadState { Buttons = Btn.ZR | Btn.South | Btn.Home, LY = 1 });
            Check(wanted.Count == 3 && wanted.Contains(new Target { Mouse = 1 }) && wanted.Contains(new Target { Key = Keys.Space })
                  && wanted.Contains(new Target { Key = Keys.W }), "keymap: held targets");
            Check(map.Wanted(new PadState()).Count == 0, "keymap: neutral releases all");
            KeyMap bad = KeyMap.Parse("South=Nope\nEast=65\nWrong=A\nWest=A, B\nMouseSpeed=x\nNorth=enter");
            Check(bad.Errors.Count == 5 && bad.Bindings.Count == 1, "keymap: bad lines reported " + bad.Errors.Count);

            Check(Reader.IsSwitchPad(@"\\?\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002057e_pid&2009#6&1"), "path: bluetooth");
            Check(Reader.IsSwitchPad(@"\\?\HID#VID_057E&PID_2009#6&1"), "path: usb");
            Check(!Reader.IsSwitchPad(@"\\?\hid#vid_045e&pid_028e#1"), "path: other pad");

            Check(BitConverter.ToString(Rumble.Encode(0, 0)) == "00-01-40-40" && Rumble.IsSilent(Rumble.Encode(0, 0)), "rumble: silent");
            Check(BitConverter.ToString(Rumble.Encode(0.5f, 0.5f)) == "00-65-40-59", "rumble: half");
            Check(BitConverter.ToString(Rumble.Encode(1, 1)) == "00-C9-40-72" && BitConverter.ToString(Rumble.Encode(5, 5)) == "00-C9-40-72", "rumble: full and clamped");
            Check(BitConverter.ToString(Rumble.Encode(0.01f, 0)) == "00-01-C0-40" && !Rumble.IsSilent(Rumble.Encode(0.01f, 0)), "rumble: heavy only, odd step");
            Check(!Rumble.IsSilent(Rumble.Encode(0, 1)), "rumble: light only");
            Check(XboxOutput.Notification == 0x2AE804, "ioctl: notification");

            Console.WriteLine((total - failed) + "/" + total + " passed");
            return failed == 0 ? 0 : 1;
        }
    }
}
