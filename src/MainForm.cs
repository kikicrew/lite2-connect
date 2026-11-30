// Single window, painted by hand in a Material You style.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;

namespace Lite2Connect
{
    public enum Mode { Xbox, Keyboard, Off }

    public sealed class MainForm : Form
    {
        const int W = 440, H = 750;
        const string DriverPage = "https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0";

        static readonly Color Bg = Hex(0x141218), Card = Hex(0x211F26), CardHigh = Hex(0x2B2930),
            Primary = Hex(0xD0BCFF), OnPrimary = Hex(0x381E72), Tonal = Hex(0x4F378B), Text_ = Hex(0xE6E0E9),
            Muted = Hex(0xCAC4D0), Good = Hex(0xA8DAB5), Warn = Hex(0xFFD599), Idle = Hex(0x49454F);

        static Color Hex(int v) { return Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255); }

        readonly string settingsPath, keymapPath;
        readonly object gate = new object();     // guards output, shared with the reader thread
        IOutput output;
        Mode mode = Mode.Xbox;
        bool letterLayout;
        string outputProblem;
        bool driver;
        KeyMap keymap;
        DateTime keymapTime;
        int ticks;

        // vibration: the last value the game asked for, shared with the driver thread
        readonly object rumbleGate = new object();
        static readonly float[] Strengths = { 0.4f, 0.7f, 1.0f };
        static readonly string[] StrengthNames = { "약", "중", "강" };
        bool rumbleOn = true;
        int strength = 2;
        byte gameHeavy, gameLight;
        int gameSince, testStart;
        bool testing;

        public readonly Reader Pad;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly List<KeyValuePair<RectangleF, Action>> hits = new List<KeyValuePair<RectangleF, Action>>();
        float scale = 1;
        Graphics g;

        public MainForm(string folder, bool preview)
        {
            settingsPath = Path.Combine(folder, "settings.txt");
            keymapPath = Path.Combine(folder, "keymap.txt");
            Text = "Lite 2 연결";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Bg;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.CenterScreen;
            using (Graphics probe = CreateGraphics()) scale = probe.DpiX / 96f;
            // shrink if the window would not fit on screen
            scale = Math.Min(scale, (Screen.PrimaryScreen.WorkingArea.Height - 60) / (float)H);
            ClientSize = new Size((int)(W * scale), (int)(H * scale));
            Icon = MakeIcon();

            Pad = new Reader(Feed);
            driver = XboxOutput.DriverInstalled();
            LoadSettings();
            if (!preview)
            {
                ReloadKeymap();
                SwitchTo(mode);
                Pad.Start();
                timer.Interval = 33;
                timer.Tick += delegate { Tick(); };
                timer.Start();
            }
        }

        void Feed(PadState s)
        {
            lock (gate) if (output != null) output.Apply(s);
        }

        void GameRumble(byte heavy, byte light)
        {
            lock (rumbleGate)
            {
                if (heavy != gameHeavy || light != gameLight) gameSince = Environment.TickCount;
                gameHeavy = heavy;
                gameLight = light;
                UpdateRumble();
            }
        }

        void TestRumble()
        {
            lock (rumbleGate) { testing = true; testStart = Environment.TickCount; UpdateRumble(); }
        }

        // Works out what the pad should be doing now and hands it to the reader.
        void UpdateRumble()
        {
            lock (rumbleGate)
            {
                float heavy = 0, light = 0;
                // A game that ends without stopping the motors would leave them running: give up after 10 s unchanged.
                if (rumbleOn && unchecked(Environment.TickCount - gameSince) < 10000)
                {
                    heavy = gameHeavy / 255f;
                    light = gameLight / 255f;
                }
                if (testing && unchecked(Environment.TickCount - testStart) >= 700) testing = false;
                if (testing) heavy = light = 1;       // the test button works even when forwarding is off
                float k = Strengths[strength];
                Pad.SetRumble(Rumble.Encode(heavy * k, light * k));
            }
        }

        void Tick()
        {
            UpdateRumble();
            if (++ticks % 60 == 0)
            {
                // pick up a freshly installed driver or an edited key map without a restart
                bool now = XboxOutput.DriverInstalled();
                if (now != driver) { driver = now; SwitchTo(mode); }
                if (File.Exists(keymapPath) && File.GetLastWriteTimeUtc(keymapPath) != keymapTime) ReloadKeymap();
            }
            // Repaint only when something visible changed; redrawing every tick costs a lot of CPU.
            string view = Snapshot();
            if (view != painted && WindowState != FormWindowState.Minimized) { painted = view; Invalidate(); }
        }

        string painted;

        // Everything the window shows, with sticks rounded to the pixels they move.
        string Snapshot()
        {
            PadState s = Pad.Latest;
            return string.Join("|", new object[] { Pad.Connected, Pad.Bluetooth, Pad.Problem, s.Battery, (int)s.Buttons,
                Math.Round(s.LX * 24), Math.Round(s.LY * 24), Math.Round(s.RX * 24), Math.Round(s.RY * 24),
                mode, driver, outputProblem, letterLayout, rumbleOn, strength, keymap == null ? 0 : keymap.Errors.Count });
        }

        void ReloadKeymap()
        {
            try
            {
                keymap = KeyMap.Load(keymapPath);
                keymapTime = File.GetLastWriteTimeUtc(keymapPath);
                lock (gate)
                {
                    var keys = output as KeyOutput;
                    if (keys != null) keys.Map = keymap;
                }
            }
            catch (IOException) { }   // the editor is still writing; the next tick retries
            catch (UnauthorizedAccessException) { }
            if (keymap == null) keymap = KeyMap.Parse(KeyMap.DefaultText);
        }

        void SwitchTo(Mode next)
        {
            mode = next;
            outputProblem = null;
            lock (gate)
            {
                if (output != null) { output.Dispose(); output = null; }
                try
                {
                    if (next == Mode.Xbox && driver)
                    {
                        var x = new XboxOutput(GameRumble);
                        x.LetterLayout = letterLayout;
                        output = x;
                    }
                    else if (next == Mode.Keyboard) output = new KeyOutput(keymap);
                    if (output != null) output.Apply(Pad.Latest);
                }
                catch (InvalidOperationException e) { outputProblem = e.Message; }
            }
            Invalidate();
        }

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(settingsPath)) return;
                foreach (string line in File.ReadAllLines(settingsPath))
                {
                    if (line == "mode=Keyboard") mode = Mode.Keyboard;
                    if (line == "mode=Off") mode = Mode.Off;
                    if (line == "letters=True") letterLayout = true;
                    if (line == "rumble=False") rumbleOn = false;
                    for (int i = 0; i < Strengths.Length; i++)
                        if (line == "strength=" + i) strength = i;
                }
            }
            catch (IOException) { }
        }

        void SaveSettings()
        {
            try { File.WriteAllLines(settingsPath, new string[] { "mode=" + mode, "letters=" + letterLayout, "rumble=" + rumbleOn, "strength=" + strength }); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop();
            lock (gate) if (output != null) { output.Dispose(); output = null; }
            lock (rumbleGate) { testing = false; gameHeavy = gameLight = 0; UpdateRumble(); }
            Pad.Stop();
            base.OnFormClosed(e);
        }

        Action HitAt(Point p)
        {
            var at = new PointF(p.X / scale, p.Y / scale);
            foreach (var hit in hits) if (hit.Key.Contains(at)) return hit.Value;
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Cursor = HitAt(e.Location) != null ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            Action a = e.Button == MouseButtons.Left ? HitAt(e.Location) : null;
            if (a != null) a();
            base.OnMouseClick(e);
        }

        // ---------- drawing ----------

        static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        void Box(RectangleF r, float radius, Color c)
        {
            using (var path = Round(r, radius))
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
        }

        void Dot(float x, float y, float radius, Color c)
        {
            using (var b = new SolidBrush(c)) g.FillEllipse(b, x - radius, y - radius, radius * 2, radius * 2);
        }

        void Write(string text, float size, FontStyle style, Color c, RectangleF r, StringAlignment align)
        {
            using (var font = new Font("Malgun Gothic", size, style, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(c))
            using (var format = new StringFormat())
            {
                format.Alignment = align;
                format.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, brush, r, format);
            }
        }

        void Pill(RectangleF r, string text, bool filled, Action click)
        {
            Box(r, r.Height / 2, filled ? Primary : CardHigh);
            Write(text, 13, FontStyle.Bold, filled ? OnPrimary : Text_, r, StringAlignment.Center);
            hits.Add(new KeyValuePair<RectangleF, Action>(r, click));
        }

        static void Gamepad(Graphics gr, float x, float y, float s, Color body, Color detail)
        {
            using (var b = new SolidBrush(body))
            using (var path = Round(new RectangleF(x, y + s * 0.24f, s, s * 0.52f), s * 0.26f)) gr.FillPath(b, path);
            using (var d = new SolidBrush(detail))
            {
                gr.FillRectangle(d, x + s * 0.17f, y + s * 0.46f, s * 0.22f, s * 0.08f);
                gr.FillRectangle(d, x + s * 0.24f, y + s * 0.39f, s * 0.08f, s * 0.22f);
                gr.FillEllipse(d, x + s * 0.62f, y + s * 0.49f, s * 0.11f, s * 0.11f);
                gr.FillEllipse(d, x + s * 0.74f, y + s * 0.38f, s * 0.11f, s * 0.11f);
            }
        }

        static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(64, 64))
            {
                using (var gr = Graphics.FromImage(bmp))
                {
                    gr.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(Primary)) gr.FillEllipse(b, 0, 0, 63, 63);
                    Gamepad(gr, 9, 9, 46, OnPrimary, Primary);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics, Pad.Latest, Pad.Connected);
        }

        public void Render(Graphics graphics, PadState s, bool connected)
        {
            g = graphics;
            g.Clear(Bg);
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            hits.Clear();

            // header
            Box(new RectangleF(20, 18, 56, 56), 20, Primary);
            Gamepad(g, 28, 26, 40, OnPrimary, Primary);
            Write("Lite 2 연결", 26, FontStyle.Bold, Text_, new RectangleF(88, 18, 330, 34), StringAlignment.Near);
            Write("8BitDo Lite 2를 윈도우 게임에서 쓰기", 12, FontStyle.Regular, Muted, new RectangleF(90, 52, 330, 20), StringAlignment.Near);

            // connection
            Box(new RectangleF(16, 90, 408, 76), 24, Card);
            Dot(44, 128, 8, connected ? Good : Warn);
            string title = connected ? "컨트롤러 연결됨" : "컨트롤러를 찾는 중";
            string detail = connected
                ? (Pad.Bluetooth ? "블루투스" : "USB") + (s.Battery >= 0 ? " · 배터리 " + s.Battery + "/4" : "")
                : (Pad.Problem ?? "뒷면 스위치를 S에 두고 블루투스로 페어링하세요");
            Write(title, 17, FontStyle.Bold, Text_, new RectangleF(64, 104, 350, 26), StringAlignment.Near);
            Write(detail, 12, FontStyle.Regular, Muted, new RectangleF(64, 131, 354, 22), StringAlignment.Near);

            // mode
            Pill(new RectangleF(16, 180, 130, 44), "Xbox 패드", mode == Mode.Xbox, delegate { SwitchTo(Mode.Xbox); SaveSettings(); });
            Pill(new RectangleF(152, 180, 160, 44), "키보드·마우스", mode == Mode.Keyboard, delegate { SwitchTo(Mode.Keyboard); SaveSettings(); });
            Pill(new RectangleF(318, 180, 106, 44), "끄기", mode == Mode.Off, delegate { SwitchTo(Mode.Off); SaveSettings(); });

            DrawModeCard();
            DrawRumbleCard();
            g.TranslateTransform(0, 58);     // the controller picture sits below the vibration row
            DrawPad(s);
        }

        void DrawRumbleCard()
        {
            Box(new RectangleF(16, 380, 408, 52), 24, Card);
            Pill(new RectangleF(24, 388, 136, 36), rumbleOn ? "게임 진동 켬" : "게임 진동 끔", rumbleOn,
                delegate { rumbleOn = !rumbleOn; RumbleChanged(); });
            Pill(new RectangleF(168, 388, 112, 36), "세기 " + StrengthNames[strength], false,
                delegate { strength = (strength + 1) % Strengths.Length; RumbleChanged(); TestRumble(); });
            Pill(new RectangleF(288, 388, 128, 36), "진동 시험", false, TestRumble);
        }

        void RumbleChanged()
        {
            UpdateRumble();
            SaveSettings();
            Invalidate();
        }

        void DrawModeCard()
        {
            Box(new RectangleF(16, 238, 408, 132), 24, Card);
            string title, line1, line2;
            Color color = Text_;
            if (mode == Mode.Xbox && !driver)
            {
                title = "드라이버 설치가 필요해요"; color = Warn;
                line1 = "ViGEmBus 1.22.0 (arm64 포함) 설치 파일을 받아 실행하세요.";
                line2 = "설치되면 자동으로 연결돼요.";
            }
            else if (mode == Mode.Xbox && outputProblem != null)
            {
                title = "가상 패드 오류"; color = Warn; line1 = outputProblem; line2 = "";
            }
            else if (mode == Mode.Xbox)
            {
                title = "Xbox 360 패드로 동작 중"; color = Good;
                line1 = "게임에서 Xbox 컨트롤러로 보여요.";
                line2 = letterLayout ? "배치: 글자 기준 (A→A)" : "배치: 위치 기준 (아래 버튼→A)";
            }
            else if (mode == Mode.Keyboard)
            {
                int bad = keymap == null ? 0 : keymap.Errors.Count;
                title = "키보드·마우스로 동작 중"; color = Good;
                line1 = "왼쪽 스틱 WASD · 오른쪽 스틱 마우스 · ZR 클릭";
                line2 = bad > 0 ? "설정 파일에서 못 읽은 곳: " + string.Join(", ", keymap.Errors.ToArray()) : "";
                if (bad > 0) color = Warn;
            }
            else
            {
                title = "꺼짐"; line1 = "컨트롤러 입력을 다른 곳으로 보내지 않아요."; line2 = "";
            }
            Write(title, 16, FontStyle.Bold, color, new RectangleF(32, 248, 380, 26), StringAlignment.Near);
            Write(line1, 12, FontStyle.Regular, Muted, new RectangleF(32, 275, 386, 20), StringAlignment.Near);
            Write(line2, 12, FontStyle.Regular, Muted, new RectangleF(32, 295, 386, 20), StringAlignment.Near);

            var button = new RectangleF(32, 321, 180, 36);
            if (mode == Mode.Xbox && !driver) Pill(button, "드라이버 받기 페이지", true, delegate { Open(DriverPage); });
            else if (mode == Mode.Xbox) Pill(button, "A/B 배치 바꾸기", false, delegate { letterLayout = !letterLayout; SwitchTo(mode); SaveSettings(); });
            else if (mode == Mode.Keyboard) Pill(button, "키 설정 편집", false, delegate { Open("notepad.exe", "\"" + keymapPath + "\""); });
        }

        void Open(string file, string arguments = "")
        {
            try { Process.Start(file, arguments); }
            catch (System.ComponentModel.Win32Exception e) { MessageBox.Show(this, e.Message + "\n" + file + " " + arguments, Text); }
        }

        void DrawPad(PadState s)
        {
            Box(new RectangleF(16, 384, 408, 292), 28, Card);
            Func<Btn, Color> c = delegate(Btn b) { return s.Has(b) ? Primary : Idle; };
            Func<Btn, Color> t = delegate(Btn b) { return s.Has(b) ? OnPrimary : Text_; };

            Action<RectangleF, string, Btn> key = delegate(RectangleF r, string label, Btn b)
            {
                Box(r, r.Height / 2, c(b));
                Write(label, 11, FontStyle.Bold, t(b), r, StringAlignment.Center);
            };
            key(new RectangleF(40, 400, 76, 26), "ZL", Btn.ZL);
            key(new RectangleF(122, 400, 56, 26), "L", Btn.L);
            key(new RectangleF(262, 400, 56, 26), "R", Btn.R);
            key(new RectangleF(324, 400, 76, 26), "ZR", Btn.ZR);

            // d-pad
            Box(new RectangleF(81, 450, 28, 30), 8, c(Btn.Up));
            Box(new RectangleF(81, 510, 28, 30), 8, c(Btn.Down));
            Box(new RectangleF(50, 481, 30, 28), 8, c(Btn.Left));
            Box(new RectangleF(110, 481, 30, 28), 8, c(Btn.Right));

            // face buttons, labelled as printed on the pad
            Action<float, float, string, Btn> face = delegate(float x, float y, string label, Btn b)
            {
                Dot(x, y, 18, c(b));
                Write(label, 13, FontStyle.Bold, t(b), new RectangleF(x - 18, y - 18, 36, 36), StringAlignment.Center);
            };
            face(345, 462, "X", Btn.North);
            face(345, 528, "B", Btn.South);
            face(312, 495, "Y", Btn.West);
            face(378, 495, "A", Btn.East);

            key(new RectangleF(180, 450, 36, 24), "−", Btn.Minus);
            key(new RectangleF(224, 450, 36, 24), "+", Btn.Plus);
            key(new RectangleF(172, 486, 44, 24), "캡처", Btn.Capture);
            key(new RectangleF(224, 486, 44, 24), "홈", Btn.Home);

            Stick(150, 600, s.LX, s.LY, s.Has(Btn.LS));
            Stick(290, 600, s.RX, s.RY, s.Has(Btn.RS));
        }

        void Stick(float cx, float cy, float x, float y, bool clicked)
        {
            Dot(cx, cy, 46, CardHigh);
            float px = cx + Math.Max(-1f, Math.Min(1f, x)) * 24, py = cy - Math.Max(-1f, Math.Min(1f, y)) * 24;
            Dot(px, py, 22, clicked ? Primary : Tonal);
        }
    }
}
