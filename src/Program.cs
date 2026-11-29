using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Lite 2 연결")]
[assembly: AssemblyProduct("Lite2Connect")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Lite2Connect
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string folder = AppDomain.CurrentDomain.BaseDirectory;

            // Diagnostics: they only read the controller and never send input anywhere.
            if (args.Length == 2 && args[0] == "--probe") return Probe(args[1]);
            if (args.Length == 2 && args[0] == "--snapshot") return Snapshot(folder, args[1]);

            bool first;
            using (var once = new Mutex(true, "Lite2Connect.single", out first))
            {
                if (!first)
                {
                    MessageBox.Show("이미 실행 중이에요.", "Lite 2 연결");
                    return 0;
                }
                Application.Run(new MainForm(folder, false));
            }
            return 0;
        }

        static int Probe(string logPath)
        {
            PadState last = new PadState();
            var pad = new Reader(delegate(PadState s) { last = s; });
            pad.Start();
            Thread.Sleep(4000);
            var text = new StringBuilder();
            text.AppendLine("pointer=" + IntPtr.Size * 8 + "bit arch=" + RuntimeInformation.ProcessArchitecture);
            text.AppendLine("connected=" + pad.Connected + " bluetooth=" + pad.Bluetooth + " problem=" + pad.Problem);
            text.AppendLine("reports=" + Interlocked.Read(ref pad.Reports) + " lastReportId=0x" + pad.LastReportId.ToString("X2"));
            PadState p = pad.Latest;
            text.AppendLine("buttons=" + p.Buttons + " battery=" + p.Battery);
            text.AppendLine("sticks=" + p.LX.ToString("0.000") + "," + p.LY.ToString("0.000") + "," + p.RX.ToString("0.000") + "," + p.RY.ToString("0.000"));
            text.AppendLine("vigembus=" + XboxOutput.DriverInstalled());
            pad.Stop();
            File.WriteAllText(logPath, text.ToString(), Encoding.UTF8);
            return pad.Connected ? 0 : 2;
        }

        // Renders the window with sample input to a PNG, without showing it.
        static int Snapshot(string folder, string pngPath)
        {
            using (var form = new MainForm(folder, true))
            using (var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
            {
                var s = new PadState { Buttons = Btn.South | Btn.ZR | Btn.Up, LX = -0.7f, LY = 0.6f, Battery = 3 };
                using (var g = Graphics.FromImage(bmp)) form.Render(g, s, true);
                bmp.Save(pngPath, ImageFormat.Png);
            }
            return 0;
        }
    }
}
