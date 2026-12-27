// benben-pet v1.0 - Muse 专属桌宠「笨笨」
// Architecture follows the desktop-pet pattern used by claudia-pet /
// CrossPet / dsh-pet (transparent layered window + state machine +
// character sprites + local state file), implemented from scratch in
// WinForms so it needs no WebView2 and does not depend on any other
// pet program. Original code and artwork; see README for credits.
//
// State bridge (Muse -> pet): write a pose name, optionally
// "pose|bubble text", into %USERPROFILE%\.benben\state.txt
// Chat bridge (pet -> Muse): user messages are appended to
// %USERPROFILE%\.benben\chat.txt and copied to the clipboard while
// the Muse window is brought to front; replies Muse writes to
// %USERPROFILE%\.benben\reply.txt appear in the chat window.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BenbenPet
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        public const string Version = "1.0.0";

        [STAThread]
        static void Main()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext((IntPtr)(-4)))
                    SetProcessDPIAware();
            }
            catch { try { SetProcessDPIAware(); } catch { } }

            bool created;
            using (Mutex m = new Mutex(true, "benben-pet-single", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new PetForm());
            }
        }
    }

    public class PetForm : Form
    {
        // ---------- interop ----------
        [StructLayout(LayoutKind.Sequential)]
        struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        struct SIZE { public int CX, CY; }
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }
        delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
            ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc,
            int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        const int WS_EX_LAYERED = 0x80000;
        const int WS_EX_TRANSPARENT = 0x20;
        const int WS_EX_TOOLWINDOW = 0x80;
        const int GWL_EXSTYLE = -20;
        const int GWLP_HWNDPARENT = -8;
        const int WM_NCHITTEST = 0x84;
        const int HTTRANSPARENT = -1;

        // ---------- settings (public for SettingsForm) ----------
        public double ScaleFactor = 1.0;
        public double OpacityFactor = 1.0;
        public bool ClickThrough = false;
        public bool Locked = false;
        public bool PhysicsOn = true;
        public string Mode = "desktop";       // desktop | muse
        public string TopPolicy = "always";   // always | fullscreen | never
        public int IdleSeconds = 30;
        public readonly string DataDir;
        public string StateFile { get { return Path.Combine(DataDir, "state.txt"); } }
        public string ChatFile { get { return Path.Combine(DataDir, "chat.txt"); } }
        public string ReplyFile { get { return Path.Combine(DataDir, "reply.txt"); } }

        // ---------- state ----------
        readonly Dictionary<string, Image> sprites = new Dictionary<string, Image>();
        readonly Dictionary<string, string[]> lines = new Dictionary<string, string[]>();
        readonly Random rng = new Random();
        DateTime stateFileTime = DateTime.MinValue;
        string pose = "idle";
        DateTime poseUntil = DateTime.MaxValue;
        string bubbleText = "";
        DateTime bubbleUntil = DateTime.MinValue;
        DateTime lastInteract = DateTime.Now;
        DateTime nextIdleAction = DateTime.Now.AddSeconds(25);
        bool sleeping = false;

        PointF pos;                 // current window position (physical px)
        PointF desktopPos;          // saved desktop-mode position
        PointF museRel = new PointF(24, -320); // offset from Muse window left/bottom
        bool hasDesktopPos = false;
        IntPtr museHwnd = IntPtr.Zero;
        Rectangle museRect = Rectangle.Empty;
        bool museVisible = false;
        DateTime lastMuseScan = DateTime.MinValue;

        bool dragging = false, flying = false, dragMoved = false;
        Point dragOffset;
        PointF targetPos, velocity;
        Point lastMouse, mouseDownPos;
        DateTime lastMouseTime, mouseDownTime, lastClickTime = DateTime.MinValue;
        DateTime pendingChatAt = DateTime.MaxValue;
        double squash = 0, squashVel = 0, anger = 0, bobPhase = 0;
        int lastShakeDir = 0;

        Bitmap canvas;
        NotifyIcon tray;
        System.Windows.Forms.Timer timer;
        int tickCount = 0;
        ChatForm chatForm;
        SettingsForm settingsForm;
        bool hiddenByFullscreen = false;

        public int WinW { get { return (int)(215 * ScaleFactor); } }
        public int WinH { get { return (int)(290 * ScaleFactor); } }

        public PetForm()
        {
            DataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".benben");
            Directory.CreateDirectory(DataDir);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Text = "笨笨";

            LoadSprites();
            LoadLines();
            LoadSettings();

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (!hasDesktopPos)
                desktopPos = new PointF(wa.Right - WinW - 24, wa.Bottom - WinH - 8);
            pos = desktopPos;
            targetPos = pos;
            Location = new Point((int)pos.X, (int)pos.Y);
            Size = new Size(WinW, WinH);
            ApplyMode();

            ContextMenuStrip = BuildMenu();
            BuildTray();

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 33; // ~30fps, light on CPU
            timer.Tick += OnTick;
            timer.Start();

            Greet();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        void LoadSprites()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
            string[] names = { "idle", "blink", "thinking", "reading", "working",
                "happy", "sleepy", "dizzy", "sulking", "drag", "landing", "asking" };
            foreach (string n in names)
            {
                string p = Path.Combine(dir, n + ".png");
                if (File.Exists(p))
                    using (FileStream fs = File.OpenRead(p))
                        sprites[n] = Image.FromStream(fs);
            }
        }

        void LoadLines()
        {
            lines["idle"] = new[] { "在呢在呢", "有什么要笨笨做的吗？", "今天也一起加油", "点我就能聊天哦" };
            lines["thinking"] = new[] { "让我想想…", "嗯……这个有意思", "在理思路，稍等" };
            lines["reading"] = new[] { "翻一翻…", "我看看这里写了什么" };
            lines["working"] = new[] { "敲键盘中…", "在干活啦", "执行！" };
            lines["happy"] = new[] { "嘿嘿…", "好耶", "搞定啦～", "（蹭蹭）" };
            lines["sleepy"] = new[] { "哈啊……", "有点困了", "zZz" };
            lines["dizzy"] = new[] { "别、别晃了……", "头好晕…" };
            lines["sulking"] = new[] { "……", "笨笨生气了，没空理你。", "哼。" };
            lines["asking"] = new[] { "这个要你来决定～", "等你回复哦", "能帮笨笨选一下吗？" };
            lines["drag"] = new[] { "诶诶诶——", "放我下来啦", "飞起来了！" };
            lines["landing"] = new[] { "哎哟…", "落地啦", "下次轻一点嘛" };
            lines["wake"] = new[] { "唔…醒了醒了", "早呀…诶" };
        }

        string Pick(string key)
        {
            string[] arr;
            if (!lines.TryGetValue(key, out arr) || arr.Length == 0) return "";
            return arr[rng.Next(arr.Length)];
        }

        // ---------- settings persistence ----------
        void LoadSettings()
        {
            try
            {
                string f = Path.Combine(DataDir, "settings.txt");
                if (!File.Exists(f)) return;
                Dictionary<string, string> kv = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(f))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) kv[line.Substring(0, i)] = line.Substring(i + 1);
                }
                string v;
                if (kv.TryGetValue("scale", out v)) ScaleFactor = double.Parse(v);
                if (kv.TryGetValue("opacity", out v)) OpacityFactor = double.Parse(v);
                if (kv.TryGetValue("through", out v)) ClickThrough = v == "1";
                if (kv.TryGetValue("physics", out v)) PhysicsOn = v == "1";
                if (kv.TryGetValue("mode", out v)) Mode = v;
                if (kv.TryGetValue("top", out v)) TopPolicy = v;
                if (kv.TryGetValue("idle", out v)) IdleSeconds = int.Parse(v);
                if (kv.TryGetValue("version", out v) && v == "2" &&
                    kv.TryGetValue("locked", out v)) Locked = v == "1";
                float x, y;
                if (kv.TryGetValue("dx", out v) && float.TryParse(v, out x) &&
                    kv.TryGetValue("dy", out v) && float.TryParse(v, out y))
                { desktopPos = new PointF(x, y); hasDesktopPos = true; }
                if (kv.TryGetValue("mx", out v) && float.TryParse(v, out x) &&
                    kv.TryGetValue("my", out v) && float.TryParse(v, out y))
                    museRel = new PointF(x, y);
            }
            catch { }
        }

        public void SaveSettings()
        {
            try
            {
                string text =
                    "version=2\n" +
                    "scale=" + ScaleFactor + "\n" +
                    "opacity=" + OpacityFactor + "\n" +
                    "through=" + (ClickThrough ? "1" : "0") + "\n" +
                    "locked=" + (Locked ? "1" : "0") + "\n" +
                    "physics=" + (PhysicsOn ? "1" : "0") + "\n" +
                    "mode=" + Mode + "\n" +
                    "top=" + TopPolicy + "\n" +
                    "idle=" + IdleSeconds + "\n" +
                    "dx=" + desktopPos.X + "\ndy=" + desktopPos.Y + "\n" +
                    "mx=" + museRel.X + "\nmy=" + museRel.Y + "\n";
                File.WriteAllText(Path.Combine(DataDir, "settings.txt"), text);
            }
            catch { }
        }

        // ---------- position modes ----------
        public void ApplyMode()
        {
            if (Mode == "muse")
            {
                // Owned by the Muse window: always above it, but other
                // applications can cover both; minimizing Muse hides
                // her immediately, restoring brings her back.
                TopMost = false;
                ScanMuseWindow();
                AttachToMuse();
            }
            else
            {
                if (IsHandleCreated)
                    SetWindowLongPtr(Handle, GWLP_HWNDPARENT, IntPtr.Zero);
                Visible = true;
                TopMost = TopPolicy != "never";
                pos = desktopPos;
                targetPos = pos;
            }
            SaveSettings();
            Render();
        }

        void ScanMuseWindow()
        {
            lastMuseScan = DateTime.Now;
            IntPtr found = IntPtr.Zero;
            Rectangle foundRect = Rectangle.Empty;
            EnumWindows(delegate(IntPtr hwnd, IntPtr lp)
            {
                if (hwnd == Handle || !IsWindowVisible(hwnd)) return true;
                StringBuilder sb = new StringBuilder(256);
                GetWindowText(hwnd, sb, 256);
                string title = sb.ToString();
                if (title.IndexOf("Muse", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
                RECT r;
                if (!GetWindowRect(hwnd, out r)) return true;
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w < 400 || h < 300) return true;
                // exclude browsers showing a Muse web page when possible:
                // prefer a window whose process name also mentions Muse.
                uint pid; GetWindowThreadProcessId(hwnd, out pid);
                try
                {
                    string pname = Process.GetProcessById((int)pid).ProcessName;
                    if (pname.IndexOf("chrome", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pname.IndexOf("msedge", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        pname.IndexOf("firefox", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
                catch { }
                found = hwnd;
                foundRect = new Rectangle(r.Left, r.Top, w, h);
                return false;
            }, IntPtr.Zero);
            museHwnd = found;
            museRect = foundRect;
            museVisible = found != IntPtr.Zero && !IsIconic(found);
        }

        void AttachToMuse()
        {
            if (!IsHandleCreated || museHwnd == IntPtr.Zero) return;
            if (GetWindowLongPtr(Handle, GWLP_HWNDPARENT) != museHwnd)
                SetWindowLongPtr(Handle, GWLP_HWNDPARENT, museHwnd);
        }

        bool ForegroundIsMuse()
        {
            IntPtr fg = GetForegroundWindow();
            return fg == museHwnd || fg == Handle ||
                (chatForm != null && fg == chatForm.Handle) ||
                (settingsForm != null && fg == settingsForm.Handle);
        }

        bool ForegroundIsFullscreen()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle) return false;
            RECT r;
            if (!GetWindowRect(fg, out r)) return false;
            Screen s = Screen.FromHandle(fg);
            return r.Left <= s.Bounds.Left && r.Top <= s.Bounds.Top &&
                   r.Right >= s.Bounds.Right && r.Bottom >= s.Bounds.Bottom;
        }

        Rectangle BoundsArea()
        {
            if (Mode == "muse" && museVisible) return museRect;
            return Screen.FromPoint(
                new Point((int)pos.X + WinW / 2, (int)pos.Y + WinH / 2)).WorkingArea;
        }

        // ---------- menu / tray ----------
        ContextMenuStrip BuildMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem chat = new ToolStripMenuItem("和笨笨聊天");
            chat.Click += delegate { OpenChat(); };
            menu.Items.Add(chat);

            ToolStripMenuItem pat = new ToolStripMenuItem("摸摸头");
            pat.Click += delegate { Pat(); };
            menu.Items.Add(pat);

            ToolStripMenuItem actions = new ToolStripMenuItem("动作");
            string[][] acts = {
                new[] { "待机", "idle" }, new[] { "思考", "thinking" },
                new[] { "看书", "reading" }, new[] { "干活", "working" },
                new[] { "举手", "asking" }, new[] { "开心", "happy" },
                new[] { "困了", "sleepy" }, new[] { "晕乎乎", "dizzy" },
                new[] { "赌气", "sulking" },
            };
            foreach (string[] a in acts)
            {
                string p = a[1];
                ToolStripMenuItem item = new ToolStripMenuItem(a[0]);
                item.Click += delegate
                {
                    sleeping = false;
                    SetPose(p, p == "idle" ? 0 : 6);
                    Say(Pick(p), 3);
                    Touch();
                };
                actions.DropDownItems.Add(item);
            }
            menu.Items.Add(actions);

            ToolStripMenuItem modeItem = new ToolStripMenuItem("位置模式");
            ToolStripMenuItem mDesktop = new ToolStripMenuItem("桌面上");
            ToolStripMenuItem mMuse = new ToolStripMenuItem("Muse 窗口里");
            mDesktop.Checked = Mode == "desktop";
            mMuse.Checked = Mode == "muse";
            mDesktop.Click += delegate { Mode = "desktop"; ApplyMode(); RefreshMenus(); };
            mMuse.Click += delegate
            {
                Mode = "muse"; ApplyMode(); RefreshMenus();
                if (!museVisible) Say("没找到 Muse 窗口，先待在桌面上", 4);
            };
            modeItem.DropDownItems.Add(mDesktop);
            modeItem.DropDownItems.Add(mMuse);
            menu.Items.Add(modeItem);

            ToolStripMenuItem sizes = new ToolStripMenuItem("大小");
            double[] scales = { 0.75, 1.0, 1.4 };
            string[] scaleNames = { "小", "中", "大" };
            for (int i = 0; i < scales.Length; i++)
            {
                double s = scales[i];
                ToolStripMenuItem item = new ToolStripMenuItem(scaleNames[i]);
                item.Checked = Math.Abs(ScaleFactor - s) < 0.01;
                item.Click += delegate
                {
                    ScaleFactor = s;
                    Size = new Size(WinW, WinH);
                    SaveSettings(); Render(); RefreshMenus();
                };
                sizes.DropDownItems.Add(item);
            }
            menu.Items.Add(sizes);

            ToolStripMenuItem lockItem = new ToolStripMenuItem("固定位置");
            lockItem.Checked = Locked;
            lockItem.Click += delegate
            {
                Locked = !Locked;
                flying = false; velocity = new PointF(0, 0);
                Say(Locked ? "好，笨笨就待在这里" : "可以拖我啦", 2.5);
                SaveSettings(); RefreshMenus();
            };
            menu.Items.Add(lockItem);

            ToolStripMenuItem home = new ToolStripMenuItem("回到默认位置");
            home.Click += delegate { GoHome(); };
            menu.Items.Add(home);

            ToolStripMenuItem settings = new ToolStripMenuItem("设置…");
            settings.Click += delegate { OpenSettings(); };
            menu.Items.Add(settings);

            ToolStripMenuItem hide = new ToolStripMenuItem("暂时隐藏");
            hide.Click += delegate { Hide(); };
            menu.Items.Add(hide);

            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { SaveSettings(); Application.Exit(); };
            menu.Items.Add(exit);
            return menu;
        }

        void RefreshMenus()
        {
            ContextMenuStrip = BuildMenu();
            if (tray != null) tray.ContextMenuStrip = BuildMenu();
        }

        void BuildTray()
        {
            tray = new NotifyIcon();
            tray.Text = "笨笨";
            tray.ContextMenuStrip = BuildMenu();
            tray.Visible = true;
            try
            {
                Image idle;
                if (sprites.TryGetValue("idle", out idle))
                    using (Bitmap bmp = new Bitmap(idle, 32, 32))
                        tray.Icon = Icon.FromHandle(bmp.GetHicon());
            }
            catch { }
            tray.DoubleClick += delegate { Show(); Activate(); };
        }

        void GoHome()
        {
            if (Mode == "muse")
            {
                museRel = new PointF(24, -WinH - 16);
            }
            else
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                desktopPos = new PointF(wa.Right - WinW - 24, wa.Bottom - WinH - 8);
                pos = desktopPos; targetPos = pos;
            }
            flying = false;
            SaveSettings(); Render();
        }

        public void OpenChat()
        {
            if (chatForm == null || chatForm.IsDisposed)
                chatForm = new ChatForm(this);
            chatForm.ShowNear(new Point((int)pos.X, (int)pos.Y), WinW);
            Touch();
        }

        public void OpenSettings()
        {
            if (settingsForm == null || settingsForm.IsDisposed)
                settingsForm = new SettingsForm(this);
            settingsForm.Show();
            settingsForm.Activate();
        }

        public void BringMuseToFront()
        {
            ScanMuseWindow();
            if (museHwnd != IntPtr.Zero) SetForegroundWindow(museHwnd);
        }

        // ---------- behaviour ----------
        void Touch() { lastInteract = DateTime.Now; }

        public void Say(string text, double seconds)
        {
            if (string.IsNullOrEmpty(text)) return;
            bubbleText = text;
            bubbleUntil = DateTime.Now.AddSeconds(seconds);
        }

        public void SetPose(string name, double seconds)
        {
            if (!sprites.ContainsKey(name)) name = "idle";
            pose = name;
            poseUntil = seconds <= 0 ? DateTime.MaxValue
                                     : DateTime.Now.AddSeconds(seconds);
        }

        void Greet()
        {
            int h = DateTime.Now.Hour;
            string g;
            if (h >= 5 && h < 11) g = "早上好～笨笨已经醒啦";
            else if (h >= 11 && h < 14) g = "中午啦，记得吃饭哦";
            else if (h >= 14 && h < 18) g = "下午茶时间～";
            else if (h >= 18 && h < 23) g = "晚上好，今天辛苦啦";
            else g = "这么晚了，我陪着你";
            Say(g, 4);
        }

        public void Pat()
        {
            Touch();
            if (sleeping)
            {
                sleeping = false;
                SetPose("happy", 3);
                Say(Pick("wake"), 3);
                return;
            }
            if (anger > 40)
            {
                anger = Math.Max(0, anger - 34);
                if (anger <= 10) { SetPose("happy", 3); Say("……这次就原谅你。", 3); }
                else { SetPose("sulking", 3); Say("……再摸一下。", 2.5); }
                return;
            }
            squashVel += 0.06;
            SetPose("happy", 2.5);
            Say(Pick("happy"), 2.5);
        }

        // ---------- mouse ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            dragging = true;
            dragMoved = false;
            flying = false;
            dragOffset = new Point(e.X, e.Y);
            mouseDownTime = DateTime.Now;
            mouseDownPos = Cursor.Position;
            lastMouse = Cursor.Position;
            lastMouseTime = DateTime.Now;
            velocity = new PointF(0, 0);
            Touch();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging || Locked) return;
            Point cur = Cursor.Position;
            if (Math.Abs(cur.X - mouseDownPos.X) + Math.Abs(cur.Y - mouseDownPos.Y) > 6)
                dragMoved = true;
            if (!dragMoved) return;
            DateTime now = DateTime.Now;
            double dt = Math.Max(1, (now - lastMouseTime).TotalMilliseconds);
            velocity = new PointF(
                (float)((cur.X - lastMouse.X) / dt * 16),
                (float)((cur.Y - lastMouse.Y) / dt * 16));
            int dir = Math.Sign(cur.X - lastMouse.X);
            if (dir != 0 && lastShakeDir != 0 && dir != lastShakeDir &&
                Math.Abs(cur.X - lastMouse.X) > 14)
                anger = Math.Min(100, anger + 9);
            if (dir != 0) lastShakeDir = dir;
            lastMouse = cur;
            lastMouseTime = now;
            targetPos = new PointF(cur.X - dragOffset.X, cur.Y - dragOffset.Y);
            if (!PhysicsOn) pos = targetPos;
            Touch();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || !dragging) return;
            dragging = false;
            double held = (DateTime.Now - mouseDownTime).TotalMilliseconds;

            if (!dragMoved && held < 400)
            {
                // click: chat; double-click: pat. Delay chat briefly so a
                // second click can turn it into a pat instead.
                DateTime now = DateTime.Now;
                if ((now - lastClickTime).TotalMilliseconds < 350)
                {
                    pendingChatAt = DateTime.MaxValue;
                    lastClickTime = DateTime.MinValue;
                    Pat();
                }
                else
                {
                    lastClickTime = now;
                    pendingChatAt = now.AddMilliseconds(320);
                }
                return;
            }
            if (Locked) return;

            if (anger >= 75) { SetPose("sulking", 6); Say(Pick("sulking"), 4); }
            else if (anger >= 40) { SetPose("dizzy", 4); Say(Pick("dizzy"), 3); }

            if (PhysicsOn && (Math.Abs(velocity.X) > 3 || velocity.Y < -3))
            {
                flying = true;
            }
            else
            {
                velocity = new PointF(0, 0);
                if (pose == "drag") SetPose("idle", 0);
                RememberPosition();
            }
        }

        void RememberPosition()
        {
            if (Mode == "muse" && museVisible)
                museRel = new PointF(pos.X - museRect.Left, pos.Y - museRect.Bottom);
            else
                desktopPos = pos;
            SaveSettings();
        }

        // ---------- main loop ----------
        void OnTick(object sender, EventArgs e)
        {
            tickCount++;
            DateTime now = DateTime.Now;

            if (pendingChatAt != DateTime.MaxValue && now >= pendingChatAt)
            {
                pendingChatAt = DateTime.MaxValue;
                OpenChat();
            }

            // Muse-window attach mode
            if (Mode == "muse")
            {
                // Fast path every frame (~33ms): direct iconic/rect check
                // on the known Muse window, so minimize/restore reacts
                // immediately. Full window scan only every 2s or when
                // the handle is gone.
                if (museHwnd != IntPtr.Zero && IsWindow(museHwnd))
                {
                    museVisible = !IsIconic(museHwnd);
                    RECT r;
                    if (museVisible && GetWindowRect(museHwnd, out r))
                        museRect = new Rectangle(r.Left, r.Top,
                            r.Right - r.Left, r.Bottom - r.Top);
                    if ((now - lastMuseScan).TotalMilliseconds > 2000)
                    { ScanMuseWindow(); AttachToMuse(); }
                }
                else
                {
                    ScanMuseWindow();
                    AttachToMuse();
                }
                // Shown whenever the Muse window exists and is not
                // minimized, regardless of which app is in front.
                if (Visible != museVisible) Visible = museVisible;
                if (museVisible && !dragging && !flying)
                {
                    pos = new PointF(museRect.Left + museRel.X,
                                     museRect.Bottom + museRel.Y);
                    targetPos = pos;
                }
            }
            else
            {
                bool hideForFullscreen =
                    TopPolicy == "fullscreen" && ForegroundIsFullscreen();
                if (hideForFullscreen && Visible)
                {
                    Visible = false;
                    hiddenByFullscreen = true;
                }
                else if (!hideForFullscreen && hiddenByFullscreen)
                {
                    Visible = true;
                    hiddenByFullscreen = false;
                }
                if (!hideForFullscreen && TopPolicy == "always" && !TopMost)
                    TopMost = true;
            }

            Rectangle area = BoundsArea();
            float floor = area.Bottom - WinH;
            float leftWall = area.Left;
            float rightWall = area.Right - WinW;
            float ceil = area.Top;

            if (dragging && dragMoved && !Locked)
            {
                if (PhysicsOn)
                {
                    pos.X += (targetPos.X - pos.X) * 0.35f;
                    pos.Y += (targetPos.Y - pos.Y) * 0.35f;
                }
                if (pose != "drag" && sprites.ContainsKey("drag"))
                    SetPose("drag", 0);
            }
            else if (flying && PhysicsOn && !Locked)
            {
                velocity.Y += 0.7f;
                pos.X += velocity.X;
                pos.Y += velocity.Y;
                if (pos.X < leftWall) { pos.X = leftWall; velocity.X = -velocity.X * 0.55f; }
                if (pos.X > rightWall) { pos.X = rightWall; velocity.X = -velocity.X * 0.55f; }
                if (pos.Y < ceil) { pos.Y = ceil; velocity.Y = -velocity.Y * 0.4f; }
                if (pos.Y >= floor)
                {
                    pos.Y = floor;
                    if (Math.Abs(velocity.Y) > 6)
                    {
                        squashVel += Math.Min(0.16, Math.Abs(velocity.Y) * 0.012);
                        if (Math.Abs(velocity.Y) > 11)
                        {
                            SetPose("landing", 1.6);
                            Say(Pick("landing"), 2.5);
                        }
                        velocity.Y = -velocity.Y * 0.38f;
                        velocity.X *= 0.7f;
                    }
                    else
                    {
                        velocity.Y = 0;
                        velocity.X *= 0.8f;
                        if (Math.Abs(velocity.X) < 0.4f)
                        {
                            flying = false;
                            velocity = new PointF(0, 0);
                            if (pose == "drag") SetPose("idle", 0);
                            RememberPosition();
                        }
                    }
                }
            }
            else if (PhysicsOn && !Locked && !dragging &&
                     Mode == "desktop" && pos.Y < floor - 1 &&
                     (now - lastInteract).TotalSeconds > 0.2)
            {
                flying = true;
                velocity = new PointF(0, 0);
            }

            // clamp inside Muse window while attached
            if (Mode == "muse" && museVisible)
            {
                pos.X = Math.Max(leftWall, Math.Min(rightWall, pos.X));
                pos.Y = Math.Max(ceil, Math.Min(floor, pos.Y));
            }

            // squash spring
            squashVel = squashVel * 0.82 - squash * 0.22;
            squash += squashVel;
            squash = Math.Max(-0.18, Math.Min(0.3, squash));

            if (!dragging && anger > 0 && pose != "sulking")
                anger = Math.Max(0, anger - 0.08);

            if (now > poseUntil && !sleeping)
            {
                pose = "idle";
                poseUntil = DateTime.MaxValue;
            }

            if (!sleeping && (now - lastInteract).TotalMinutes > 10)
            {
                sleeping = true;
                SetPose("sleepy", 0);
                Say("zZz", 5);
            }

            if (!sleeping && !dragging && !flying && pose == "idle" &&
                now > nextIdleAction)
            {
                string[] idleActs = { "thinking", "reading", "working", "happy", "sleepy", "asking" };
                string act = idleActs[rng.Next(idleActs.Length)];
                SetPose(act, 5);
                Say(Pick(act), 3);
                nextIdleAction = now.AddSeconds(
                    IdleSeconds * (0.7 + rng.NextDouble() * 0.6));
            }

            if (tickCount % 30 == 0) PollStateFile();

            bobPhase += 0.08;
            Location = new Point((int)pos.X, (int)pos.Y);
            if (Visible) Render();
        }

        void PollStateFile()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                DateTime t = File.GetLastWriteTime(StateFile);
                if (t <= stateFileTime) return;
                stateFileTime = t;
                string raw = File.ReadAllText(StateFile).Trim();
                string wanted = raw, custom = null;
                int bar = raw.IndexOf('|');
                if (bar > 0)
                {
                    wanted = raw.Substring(0, bar).Trim();
                    custom = raw.Substring(bar + 1).Trim();
                }
                wanted = wanted.ToLowerInvariant();
                if (sprites.ContainsKey(wanted))
                {
                    sleeping = wanted == "sleepy";
                    double hold = (wanted == "happy" || wanted == "dizzy" ||
                        wanted == "sulking" || wanted == "landing") ? 6 : 0;
                    SetPose(wanted, hold);
                    Say(custom != null && custom.Length > 0 ? custom : Pick(wanted), 4);
                    Touch();
                    if (wanted == "happy" && tray != null)
                        tray.ShowBalloonTip(3000, "笨笨", "任务完成啦～",
                            ToolTipIcon.Info);
                }
            }
            catch { }
        }

        public string ConnectionStatus()
        {
            try
            {
                if (!File.Exists(StateFile)) return "尚未收到 Muse 状态";
                DateTime t = File.GetLastWriteTime(StateFile);
                return "上次状态同步：" + t.ToString("HH:mm:ss") +
                       "（" + File.ReadAllText(StateFile).Trim() + "）";
            }
            catch { return "状态文件读取失败"; }
        }

        // ---------- rendering ----------
        void Render()
        {
            if (!IsHandleCreated) return;
            int w = WinW, h = WinH;
            if (canvas == null || canvas.Width != w || canvas.Height != h)
            {
                if (canvas != null) canvas.Dispose();
                canvas = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            }
            using (Graphics g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.TextRenderingHint =
                    System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                if (DateTime.Now < bubbleUntil && bubbleText.Length > 0)
                {
                    float bw = w - 12 * (float)ScaleFactor;
                    float bh = 40 * (float)ScaleFactor;
                    float bx = 6 * (float)ScaleFactor, by = 4 * (float)ScaleFactor;
                    using (GraphicsPath path = RoundedRect(bx, by, bw, bh, 12 * (float)ScaleFactor))
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(240, 255, 255, 255)))
                    using (Pen border = new Pen(Color.FromArgb(90, 150, 220), 1.6f))
                    {
                        g.FillPath(fill, path);
                        g.DrawPath(border, path);
                    }
                    using (Font font = new Font("Microsoft YaHei UI", 10.5f * (float)ScaleFactor))
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(40, 55, 80)))
                    {
                        StringFormat sf = new StringFormat();
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString(bubbleText, font, tb,
                            new RectangleF(bx + 5, by + 2, bw - 10, bh - 4), sf);
                    }
                }

                string drawPose = pose;
                // blink: brief eyes-closed swap while idling
                if (pose == "idle" && sprites.ContainsKey("blink"))
                {
                    double cycle = (DateTime.Now.TimeOfDay.TotalMilliseconds % 3400);
                    if (cycle < 150) drawPose = "blink";
                }
                Image img;
                if (!sprites.TryGetValue(drawPose, out img))
                    sprites.TryGetValue("idle", out img);
                if (img != null)
                {
                    float areaH = h - 50 * (float)ScaleFactor;
                    float areaW = w - 6 * (float)ScaleFactor;
                    float ratio = Math.Min(areaW / img.Width, areaH / img.Height);
                    float dw = img.Width * ratio;
                    float dh = img.Height * ratio;
                    bool calm = !dragging && !flying;
                    float bob = calm ? (float)Math.Sin(bobPhase) * 2.5f * (float)ScaleFactor : 0;
                    float breath = calm ? 1f + (float)Math.Sin(bobPhase * 0.7) * 0.012f : 1f;
                    float drawW = dw * (1f + (float)squash * 0.7f);
                    float drawH = dh * breath * (1f - (float)squash);
                    float dx = (w - drawW) / 2f;
                    float dy = h - drawH - 3 * (float)ScaleFactor + bob;
                    g.DrawImage(img, dx, dy, drawW, drawH);
                }
            }
            PushLayered(canvas);
        }

        static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90);
            p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
            p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        void PushLayered(Bitmap bmp)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            IntPtr old = SelectObject(memDc, hBitmap);
            try
            {
                POINT dst = new POINT { X = Left, Y = Top };
                POINT src = new POINT { X = 0, Y = 0 };
                SIZE size = new SIZE { CX = bmp.Width, CY = bmp.Height };
                BLENDFUNCTION blend = new BLENDFUNCTION
                {
                    BlendOp = 0,
                    BlendFlags = 0,
                    SourceConstantAlpha =
                        (byte)Math.Max(30, Math.Min(255, 255 * OpacityFactor)),
                    AlphaFormat = 1
                };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size,
                    memDc, ref src, 0, ref blend, 2);
            }
            finally
            {
                SelectObject(memDc, old);
                DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && canvas != null && !ClickThrough)
            {
                int x = (short)(m.LParam.ToInt32() & 0xFFFF);
                int y = (short)((m.LParam.ToInt32() >> 16) & 0xFFFF);
                int cx = x - Left, cy = y - Top;
                if (cx >= 0 && cy >= 0 && cx < canvas.Width && cy < canvas.Height &&
                    canvas.GetPixel(cx, cy).A < 20)
                {
                    m.Result = (IntPtr)HTTRANSPARENT;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyClickThrough();
            Render();
        }

        public void ApplyClickThrough()
        {
            if (!IsHandleCreated) return;
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            if (ClickThrough) ex |= WS_EX_TRANSPARENT;
            else ex &= ~WS_EX_TRANSPARENT;
            SetWindowLong(Handle, GWL_EXSTYLE, ex);
        }

        public void ApplyAppearance()
        {
            Size = new Size(WinW, WinH);
            ApplyClickThrough();
            SaveSettings();
            Render();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            base.OnFormClosing(e);
        }
    }

    // ---------- chat window ----------
    public class ChatForm : Form
    {
        readonly PetForm pet;
        readonly RichTextBox history;
        readonly TextBox input;
        DateTime replyTime = DateTime.MinValue;
        readonly System.Windows.Forms.Timer poll;

        public ChatForm(PetForm pet)
        {
            this.pet = pet;
            Text = "和笨笨聊天";
            Size = new Size(360, 480);
            MinimumSize = new Size(300, 360);
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Font = new Font("Microsoft YaHei UI", 10f);
            BackColor = Color.FromArgb(245, 249, 255);

            history = new RichTextBox();
            history.ReadOnly = true;
            history.BorderStyle = BorderStyle.None;
            history.BackColor = Color.White;
            history.Dock = DockStyle.Fill;
            history.Font = new Font("Microsoft YaHei UI", 10.5f);

            Label note = new Label();
            note.Text = "消息会同步到 Muse 主窗口（共享上下文），笨笨的回复也会出现在这里。";
            note.Dock = DockStyle.Top;
            note.Height = 34;
            note.ForeColor = Color.FromArgb(90, 110, 140);
            note.Padding = new Padding(8, 6, 8, 0);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 52;
            input = new TextBox();
            input.Multiline = true;
            input.Dock = DockStyle.Fill;
            input.Font = new Font("Microsoft YaHei UI", 11f);
            Button send = new Button();
            send.Text = "发送";
            send.Dock = DockStyle.Right;
            send.Width = 72;
            send.Click += delegate { Send(); };
            bottom.Controls.Add(input);
            bottom.Controls.Add(send);

            Controls.Add(history);
            Controls.Add(bottom);
            Controls.Add(note);

            input.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    Send();
                }
            };

            Append("笨笨", "我在这儿～想聊什么，或者让我帮你做什么？");

            poll = new System.Windows.Forms.Timer();
            poll.Interval = 1000;
            poll.Tick += delegate { PollReply(); };
            poll.Start();
        }

        public void ShowNear(Point petPos, int petWidth)
        {
            Rectangle wa = Screen.FromPoint(petPos).WorkingArea;
            int x = petPos.X - Width - 10;
            if (x < wa.Left) x = petPos.X + petWidth + 10;
            int y = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, petPos.Y - 120));
            Location = new Point(x, y);
            Show();
            Activate();
            input.Focus();
        }

        void Append(string who, string text)
        {
            history.AppendText(who + "：" + text + "\n\n");
            history.SelectionStart = history.TextLength;
            history.ScrollToCaret();
        }

        void Send()
        {
            string text = input.Text.Trim();
            if (text.Length == 0) return;
            input.Clear();
            Append("你", text);
            try
            {
                File.AppendAllText(pet.ChatFile,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + text + "\n");
                Clipboard.SetText(text);
            }
            catch { }
            pet.SetPose("thinking", 0);
            pet.Say("收到啦，我去处理～", 3);
            pet.BringMuseToFront();
            Append("笨笨", "（已同步到 Muse 主窗口，粘贴发送即可；我处理时会切换桌宠姿态）");
        }

        void PollReply()
        {
            try
            {
                if (!File.Exists(pet.ReplyFile)) return;
                DateTime t = File.GetLastWriteTime(pet.ReplyFile);
                if (t <= replyTime) return;
                bool first = replyTime == DateTime.MinValue;
                replyTime = t;
                if (first) return;
                string text = File.ReadAllText(pet.ReplyFile).Trim();
                if (text.Length > 0) Append("笨笨", text);
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // hide instead of dispose so history survives
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnFormClosing(e);
        }
    }

    // ---------- settings ----------
    public class SettingsForm : Form
    {
        readonly PetForm pet;

        public SettingsForm(PetForm pet)
        {
            this.pet = pet;
            Text = "笨笨桌宠设置";
            Size = new Size(520, 460);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 10f);

            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.TabPages.Add(BuildAppearance());
            tabs.TabPages.Add(BuildInteraction());
            tabs.TabPages.Add(BuildPosition());
            tabs.TabPages.Add(BuildConnection());
            tabs.TabPages.Add(BuildGeneral());
            tabs.TabPages.Add(BuildAbout());
            Controls.Add(tabs);
        }

        static Label MakeLabel(string text, int y)
        {
            Label l = new Label();
            l.Text = text;
            l.Location = new Point(20, y);
            l.AutoSize = true;
            return l;
        }

        TabPage BuildAppearance()
        {
            TabPage page = new TabPage("外观");
            page.Controls.Add(MakeLabel("角色大小", 24));
            TrackBar size = new TrackBar();
            size.Minimum = 60; size.Maximum = 160;
            size.Value = (int)(pet.ScaleFactor * 100);
            size.Location = new Point(20, 48);
            size.Width = 420;
            size.TickFrequency = 10;
            size.ValueChanged += delegate
            {
                pet.ScaleFactor = size.Value / 100.0;
                pet.ApplyAppearance();
            };
            page.Controls.Add(size);

            page.Controls.Add(MakeLabel("透明度", 110));
            TrackBar opacity = new TrackBar();
            opacity.Minimum = 40; opacity.Maximum = 100;
            opacity.Value = (int)(pet.OpacityFactor * 100);
            opacity.Location = new Point(20, 134);
            opacity.Width = 420;
            opacity.TickFrequency = 10;
            opacity.ValueChanged += delegate
            {
                pet.OpacityFactor = opacity.Value / 100.0;
                pet.ApplyAppearance();
            };
            page.Controls.Add(opacity);

            page.Controls.Add(MakeLabel(
                "形象：笨笨（浅冰蓝长卷发 · M 蝴蝶结 · 白外套格子裙）\n" +
                "素材位于程序目录 assets 文件夹，替换同名 PNG 即可换装。", 200));
            return page;
        }

        TabPage BuildInteraction()
        {
            TabPage page = new TabPage("互动");
            CheckBox physics = new CheckBox();
            physics.Text = "物理效果（弹簧拖动、抛掷、回弹）";
            physics.Checked = pet.PhysicsOn;
            physics.Location = new Point(20, 24);
            physics.AutoSize = true;
            physics.CheckedChanged += delegate
            { pet.PhysicsOn = physics.Checked; pet.SaveSettings(); };
            page.Controls.Add(physics);

            CheckBox through = new CheckBox();
            through.Text = "鼠标穿透（点击落到后面的窗口）";
            through.Checked = pet.ClickThrough;
            through.Location = new Point(20, 56);
            through.AutoSize = true;
            through.CheckedChanged += delegate
            {
                pet.ClickThrough = through.Checked;
                pet.ApplyAppearance();
            };
            page.Controls.Add(through);

            CheckBox locked = new CheckBox();
            locked.Text = "固定位置（不能拖动）";
            locked.Checked = pet.Locked;
            locked.Location = new Point(20, 88);
            locked.AutoSize = true;
            locked.CheckedChanged += delegate
            { pet.Locked = locked.Checked; pet.SaveSettings(); };
            page.Controls.Add(locked);

            page.Controls.Add(MakeLabel("闲置动作间隔（秒）", 128));
            NumericUpDown idle = new NumericUpDown();
            idle.Minimum = 10; idle.Maximum = 300;
            idle.Value = pet.IdleSeconds;
            idle.Location = new Point(20, 152);
            idle.ValueChanged += delegate
            { pet.IdleSeconds = (int)idle.Value; pet.SaveSettings(); };
            page.Controls.Add(idle);

            page.Controls.Add(MakeLabel(
                "单击：打开聊天　双击：摸摸头　拖动：移动/抛掷\n" +
                "来回晃她会生气，摸头可以哄好。透明区域自动穿透。", 200));
            return page;
        }

        TabPage BuildPosition()
        {
            TabPage page = new TabPage("位置");
            RadioButton desktop = new RadioButton();
            desktop.Text = "桌面上（独立悬浮，可跨显示器）";
            desktop.Checked = pet.Mode == "desktop";
            desktop.Location = new Point(20, 24);
            desktop.AutoSize = true;
            RadioButton muse = new RadioButton();
            muse.Text = "Muse 窗口里（附着主窗口，跟随移动/最小化）";
            muse.Checked = pet.Mode == "muse";
            muse.Location = new Point(20, 56);
            muse.AutoSize = true;
            desktop.CheckedChanged += delegate
            { if (desktop.Checked) { pet.Mode = "desktop"; pet.ApplyMode(); } };
            muse.CheckedChanged += delegate
            { if (muse.Checked) { pet.Mode = "muse"; pet.ApplyMode(); } };
            page.Controls.Add(desktop);
            page.Controls.Add(muse);

            page.Controls.Add(MakeLabel("桌面模式置顶策略", 100));
            ComboBox top = new ComboBox();
            top.DropDownStyle = ComboBoxStyle.DropDownList;
            top.Items.AddRange(new object[] { "始终置顶", "全屏时让开", "不置顶" });
            top.SelectedIndex = pet.TopPolicy == "always" ? 0
                : pet.TopPolicy == "fullscreen" ? 1 : 2;
            top.Location = new Point(20, 126);
            top.Width = 220;
            top.SelectedIndexChanged += delegate
            {
                pet.TopPolicy = top.SelectedIndex == 0 ? "always"
                    : top.SelectedIndex == 1 ? "fullscreen" : "never";
                pet.ApplyMode();
            };
            page.Controls.Add(top);

            page.Controls.Add(MakeLabel(
                "两种模式的位置分别保存，重启后自动恢复。\n" +
                "Muse 窗口模式默认在窗口左下角，可在窗口内自由拖动。", 170));
            return page;
        }

        TabPage BuildConnection()
        {
            TabPage page = new TabPage("接入 Muse");
            Label status = MakeLabel(pet.ConnectionStatus(), 24);
            page.Controls.Add(status);
            Button refresh = new Button();
            refresh.Text = "刷新状态";
            refresh.Location = new Point(20, 56);
            refresh.Click += delegate { status.Text = pet.ConnectionStatus(); };
            page.Controls.Add(refresh);

            Button chat = new Button();
            chat.Text = "打开聊天窗口";
            chat.Location = new Point(140, 56);
            chat.Click += delegate { pet.OpenChat(); };
            page.Controls.Add(chat);

            page.Controls.Add(MakeLabel(
                "联动方式：Muse 通过本地状态文件同步工作姿态\n" +
                "（思考/读文件/干活/完成/出错），桌宠聊天消息同步到\n" +
                "Muse 主窗口共享上下文。不索取账号密码，不联网。", 100));
            return page;
        }

        TabPage BuildGeneral()
        {
            TabPage page = new TabPage("通用");
            CheckBox autostart = new CheckBox();
            autostart.Text = "开机自启";
            autostart.Checked = Autostart.IsEnabled();
            autostart.Location = new Point(20, 24);
            autostart.AutoSize = true;
            autostart.CheckedChanged += delegate
            { Autostart.Set(autostart.Checked); };
            page.Controls.Add(autostart);

            Button data = new Button();
            data.Text = "打开数据文件夹";
            data.Location = new Point(20, 60);
            data.AutoSize = true;
            data.Click += delegate
            {
                try { Process.Start("explorer.exe", pet.DataDir); } catch { }
            };
            page.Controls.Add(data);

            page.Controls.Add(MakeLabel(
                "托盘图标双击可叫回隐藏的桌宠，右键菜单与桌宠一致。\n" +
                "配置保存在 %USERPROFILE%\\.benben\\settings.txt。", 110));
            return page;
        }

        TabPage BuildAbout()
        {
            TabPage page = new TabPage("关于");
            page.Controls.Add(MakeLabel(
                "benben-pet v" + Program.Version + "\n\n" +
                "Muse 专属桌宠「笨笨」。框架思路参考 claudia-pet /\n" +
                "CrossPet / dsh-pet（MIT），代码与角色素材为原创实现，\n" +
                "不依赖其他桌宠程序，不修改它们的文件。\n\n" +
                "更新方式：用新版源码重新运行 build.bat 即可。", 24));
            return page;
        }
    }

    static class Autostart
    {
        const string KeyPath =
            @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "benben-pet";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                    return k != null && k.GetValue(Name) != null;
            }
            catch { return false; }
        }

        public static void Set(bool enabled)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (enabled)
                        k.SetValue(Name, "\"" + Application.ExecutablePath + "\"");
                    else
                        k.DeleteValue(Name, false);
                }
            }
            catch { }
        }
    }
}
