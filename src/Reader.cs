// Finds the controller, switches it to full reports and reads it on a background thread.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Lite2Connect
{
    public sealed class Reader
    {
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, [Out] short[] caps);

        public volatile bool Connected;
        public volatile bool Bluetooth;
        public volatile string Problem;          // shown in the UI when the device cannot be opened
        public volatile int LastReportId;
        public long Reports;

        readonly Action<PadState> onState;
        PadState latest;
        readonly object gate = new object();
        volatile bool running = true;
        byte packet;

        public Reader(Action<PadState> onState) { this.onState = onState; }

        public PadState Latest { get { lock (gate) return latest; } }

        public void Start()
        {
            var t = new Thread(Run);
            t.IsBackground = true;
            t.Start();
        }

        public void Stop() { running = false; }

        // Nintendo vendor 057E, Pro Controller 2009. Bluetooth paths spell it "VID&0002057e_PID&2009".
        public static bool IsSwitchPad(string path)
        {
            string p = path.ToLowerInvariant();
            return p.Contains("057e") && (p.Contains("pid_2009") || p.Contains("pid&2009"));
        }

        static string Find()
        {
            Guid hid;
            HidD_GetHidGuid(out hid);
            foreach (string path in Native.InterfacePaths(hid))
                if (IsSwitchPad(path)) return path;
            return null;
        }

        void Run()
        {
            while (running)
            {
                try
                {
                    string path = Find();
                    if (path == null) Problem = null;
                    else Session(path);
                }
                catch (Exception e) { Problem = e.Message; }

                if (Connected)
                {
                    Connected = false;
                    Publish(new PadState { Battery = -1 });   // release everything that was held
                }
                Thread.Sleep(1000);
            }
        }

        void Publish(PadState s)
        {
            lock (gate) latest = s;
            onState(s);
        }

        void Session(string path)
        {
            using (SafeFileHandle h = Native.Open(path))
            {
                if (h.IsInvalid) { Problem = "장치를 열 수 없어요 (오류 " + Marshal.GetLastWin32Error() + ")"; return; }

                int inputLength = 64, outputLength = 49;
                IntPtr pre;
                if (HidD_GetPreparsedData(h, out pre))
                {
                    var caps = new short[32];                  // HIDP_CAPS is 64 bytes
                    HidP_GetCaps(pre, caps);
                    if (caps[2] > 0) inputLength = (ushort)caps[2];
                    if (caps[3] > 0) outputLength = (ushort)caps[3];
                    HidD_FreePreparsedData(pre);
                }

                Bluetooth = path.ToLowerInvariant().Contains("00001124-0000-1000-8000-00805f9b34fb");
                if (!Bluetooth)
                {
                    // USB needs a handshake before it sends input.
                    foreach (byte cmd in new byte[] { 0x02, 0x03, 0x02, 0x04 })
                    {
                        Write(h, outputLength, new byte[] { 0x80, cmd });
                        Thread.Sleep(30);
                    }
                }
                Subcommand(h, outputLength, 0x03, 0x30);       // full input reports
                Thread.Sleep(50);
                Subcommand(h, outputLength, 0x30, 0x01);       // player 1 light

                var parser = new SwitchParser();
                var buffer = new byte[inputLength];
                while (running)
                {
                    int read;
                    if (!Native.ReadFile(h, buffer, buffer.Length, out read, IntPtr.Zero) || read == 0) return;
                    LastReportId = buffer[0];
                    PadState s;
                    if (!parser.TryParse(buffer, read, out s)) continue;
                    Interlocked.Increment(ref Reports);
                    Connected = true;
                    Problem = null;
                    Publish(s);
                }
            }
        }

        void Subcommand(SafeFileHandle h, int length, byte id, byte arg)
        {
            // report 0x01: counter, 8 bytes of neutral rumble, subcommand, argument
            Write(h, length, new byte[] { 0x01, (byte)(packet++ & 0x0F), 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40, id, arg });
        }

        static void Write(SafeFileHandle h, int length, byte[] data)
        {
            var report = new byte[Math.Max(length, data.Length)];
            Array.Copy(data, report, data.Length);
            int written;
            // Failure is not fatal: without these the pad still sends simple reports over Bluetooth.
            Native.WriteFile(h, report, report.Length, out written, IntPtr.Zero);
        }
    }
}
