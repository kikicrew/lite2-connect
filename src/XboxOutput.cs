// Virtual Xbox 360 controller through the ViGEmBus driver.
// Protocol constants follow ViGEmClient (MIT, (c) 2016-2023 Nefarius Software Solutions e.U. and Contributors).
using System;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Lite2Connect
{
    public interface IOutput : IDisposable
    {
        void Apply(PadState s);
    }

    public sealed class XboxOutput : IOutput
    {
        static readonly Guid Bus = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F");

        // CTL_CODE(FILE_DEVICE_BUS_EXTENDER, function, METHOD_BUFFERED, FILE_WRITE_DATA)
        static uint Ioctl(uint function) { return (0x2Au << 16) | (2u << 14) | (function << 2); }
        public static readonly uint PlugIn = Ioctl(0x801), UnPlug = Ioctl(0x802), CheckVersion = Ioctl(0x803),
            WaitReady = Ioctl(0x804), Submit = Ioctl(0x801 + 0x201);
        // This one also needs FILE_READ_DATA because the driver writes the motor strengths back.
        public static readonly uint Notification = Ioctl(0x801 + 0x200) | (1u << 14);

        readonly SafeFileHandle bus;
        readonly string busPath;
        readonly Action<byte, byte> onRumble;
        Thread listener;
        volatile bool closing;
        readonly int serial;
        public bool LetterLayout;       // true: the button printed "A" acts as Xbox A

        public static bool DriverInstalled() { return Native.InterfacePaths(Bus).Count > 0; }

        // onRumble(heavy, light) is called from a background thread when a game changes the vibration.
        public XboxOutput(Action<byte, byte> onRumble)
        {
            this.onRumble = onRumble;
            foreach (string path in Native.InterfacePaths(Bus))
            {
                SafeFileHandle h = Native.Open(path);
                if (h.IsInvalid || !Send(h, CheckVersion, Words(8, 1))) { h.Dispose(); continue; }
                for (int n = 1; n <= 16; n++)
                {
                    // size, serial, target type 0 = Xbox 360, vendor/product left at 0
                    if (!Send(h, PlugIn, Words(16, n, 0, 0))) continue;
                    // Drivers older than 1.17 lack this call; the target is already usable then.
                    Send(h, WaitReady, Words(8, n));
                    bus = h;
                    serial = n;
                    busPath = path;
                    listener = new Thread(Listen);
                    listener.IsBackground = true;
                    listener.Start();
                    return;
                }
                h.Dispose();
            }
            throw new InvalidOperationException("가상 Xbox 패드를 만들지 못했어요. ViGEmBus 드라이버를 확인해 주세요.");
        }

        static byte[] Words(params int[] values)
        {
            var b = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, b, 0, b.Length);
            return b;
        }

        static bool Send(SafeFileHandle h, uint code, byte[] data)
        {
            int returned;
            return Native.DeviceIoControl(h, code, data, data.Length, null, 0, out returned, IntPtr.Zero);
        }

        static short Stick(float v) { return (short)Math.Round(Math.Max(-1f, Math.Min(1f, v)) * 32767); }

        // XUSB_SUBMIT_REPORT: size, serial, buttons, triggers, two sticks (20 bytes).
        public static byte[] BuildReport(int serial, PadState s, bool letterLayout)
        {
            ushort b = 0;
            if (s.Has(Btn.Up)) b |= 0x0001;
            if (s.Has(Btn.Down)) b |= 0x0002;
            if (s.Has(Btn.Left)) b |= 0x0004;
            if (s.Has(Btn.Right)) b |= 0x0008;
            if (s.Has(Btn.Plus)) b |= 0x0010;
            if (s.Has(Btn.Minus)) b |= 0x0020;
            if (s.Has(Btn.LS)) b |= 0x0040;
            if (s.Has(Btn.RS)) b |= 0x0080;
            if (s.Has(Btn.L)) b |= 0x0100;
            if (s.Has(Btn.R)) b |= 0x0200;
            if (s.Has(Btn.Home)) b |= 0x0400;
            if (s.Has(letterLayout ? Btn.East : Btn.South)) b |= 0x1000;   // A
            if (s.Has(letterLayout ? Btn.South : Btn.East)) b |= 0x2000;   // B
            if (s.Has(letterLayout ? Btn.North : Btn.West)) b |= 0x4000;   // X
            if (s.Has(letterLayout ? Btn.West : Btn.North)) b |= 0x8000;   // Y

            float lx = s.LX, ly = s.LY, rx = s.RX, ry = s.RY;
            SwitchParser.DeadZone(ref lx, ref ly, 0.10f);
            SwitchParser.DeadZone(ref rx, ref ry, 0.10f);

            var r = new byte[20];
            Buffer.BlockCopy(new int[] { 20, serial }, 0, r, 0, 8);
            Buffer.BlockCopy(new ushort[] { b }, 0, r, 8, 2);
            r[10] = (byte)(s.Has(Btn.ZL) ? 255 : 0);
            r[11] = (byte)(s.Has(Btn.ZR) ? 255 : 0);
            Buffer.BlockCopy(new short[] { Stick(lx), Stick(ly), Stick(rx), Stick(ry) }, 0, r, 12, 8);
            return r;
        }

        public void Apply(PadState s) { Send(bus, Submit, BuildReport(serial, s, LetterLayout)); }

        void Listen()
        {
            // A second handle: this request waits for the game and would block input on a shared one.
            using (SafeFileHandle h = Native.Open(busPath))
            {
                while (!closing)
                {
                    // size, serial, then the driver fills heavy motor, light motor and LED number
                    var data = Words(12, serial, 0);
                    int returned;
                    if (!Native.DeviceIoControl(h, Notification, data, data.Length, data, data.Length, out returned, IntPtr.Zero)) return;
                    if (!closing) onRumble(data[8], data[9]);
                }
            }
        }

        public void Dispose()
        {
            closing = true;
            Send(bus, UnPlug, Words(8, serial));      // also completes the waiting request
            listener.Join(500);
            bus.Dispose();
            onRumble(0, 0);
        }
    }
}
