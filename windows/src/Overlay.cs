using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LoadWatch
{
    static class TrayApp
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread]
        static void Main()
        {
            bool first;
            using (var instance = new Mutex(true, State.InstanceName, out first))
            {
                if (!first) return;
                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var overlay = new Overlay()) Application.Run(overlay);
            }
        }
    }

    sealed class Overlay : Form
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        const string Prefs = @"HKEY_CURRENT_USER\Software\LoadWatch";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly Color Paper = Color.FromArgb(24, 30, 38), Ink = Color.FromArgb(241, 245, 249),
            Muted = Color.FromArgb(177, 190, 204), Line = Color.FromArgb(55, 66, 78),
            Blue = Color.FromArgb(130, 185, 250);
        static readonly Color[] Levels = { Color.FromArgb(109, 221, 168), Color.FromArgb(255, 193, 98), Color.FromArgb(255, 126, 116) };
        readonly Font body = new Font("Malgun Gothic", 10, GraphicsUnit.Pixel),
            text = new Font("Malgun Gothic", 12, GraphicsUnit.Pixel),
            title = new Font("Malgun Gothic", 21, FontStyle.Bold, GraphicsUnit.Pixel);
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Queue<Snapshot> history = new Queue<Snapshot>();
        readonly Sampler sampler = new Sampler();
        readonly BackgroundWorker worker = new BackgroundWorker();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        ToolStripMenuItem visibleItem, detailItem, pinItem, passItem, startupItem, feedItem, dashboardItem;
        Snapshot latest;
        string message = "첫 측정 중…";
        bool detail, passThrough, quitting;
        volatile bool useFeed;
        float scale;
        int iconLevel = -2;

        static int Setting(string key, int fallback)
        {
            object value = Registry.GetValue(Prefs, key, fallback);
            return value is int ? (int)value : fallback;
        }

        internal Overlay()
        {
            Text = "LoadWatch";
            AccessibleName = Text;
            BackColor = Paper;
            ForeColor = Ink;
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            detail = Setting("Details", 1) != 0;
            useFeed = Setting("PcMonitor", 1) != 0;
            TopMost = Setting("TopMost", 1) != 0;
            SetPassThrough(Setting("ClickThrough", 0) != 0);
            ResizePanel();
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Setting("Left", area.Right - Width - 16), Setting("Top", area.Bottom - Height - 16));
            FitScreen();
            ResizeEnd += delegate { RememberPosition(); };
            BuildMenu();
            ContextMenuStrip = menu;
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleVisible(); };
            MouseDoubleClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleDetail(); };
            SetIcon(-1);
            tray.Text = "LoadWatch · 첫 측정 중";
            tray.Visible = true;
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            worker.DoWork += delegate(object sender, DoWorkEventArgs e) {
                Snapshot sample = sampler.Next(useFeed);
                if (sample != null) State.Save(sample);
                e.Result = sample;
            };
            worker.RunWorkerCompleted += Sampled;
            timer.Tick += delegate { if (!worker.IsBusy) worker.RunWorkerAsync(); };
            Shown += delegate { worker.RunWorkerAsync(); timer.Interval = 1000; timer.Start(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                if (passThrough) p.ExStyle |= 0x20 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
                return p;
            }
        }

        void SetPassThrough(bool enabled)
        {
            passThrough = enabled;
            // Opacity enables the layered window required for cross-process mouse pass-through.
            Opacity = enabled ? 0.90 : 1.0;
            UpdateStyles();
        }

        void BuildMenu()
        {
            visibleItem = (ToolStripMenuItem)menu.Items.Add("오버레이 표시", null, delegate { ToggleVisible(); });
            detailItem = (ToolStripMenuItem)menu.Items.Add("원인별 상세 보기", null, delegate { ToggleDetail(); });
            pinItem = (ToolStripMenuItem)menu.Items.Add("항상 위에 표시", null, delegate {
                TopMost = !TopMost;
                Registry.SetValue(Prefs, "TopMost", TopMost ? 1 : 0);
            });
            passItem = (ToolStripMenuItem)menu.Items.Add("클릭 통과", null, delegate {
                SetPassThrough(!passThrough);
                Registry.SetValue(Prefs, "ClickThrough", passThrough ? 1 : 0);
            });
            menu.Items.Add("주 모니터로 이동", null, delegate {
                var a = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(a.Right - Width - 16, a.Bottom - Height - 16);
                FitScreen(); RememberPosition(); Show();
            });
            feedItem = (ToolStripMenuItem)menu.Items.Add("WSL pc-monitor 연동", null, delegate {
                useFeed = !useFeed;
                Registry.SetValue(Prefs, "PcMonitor", useFeed ? 1 : 0);
            });
            dashboardItem = (ToolStripMenuItem)menu.Items.Add("pc-monitor 대시보드 열기", null,
                delegate { Process.Start(new ProcessStartInfo(PcMonitor.Dashboard) { UseShellExecute = true }); });
            menu.Items.Add(new ToolStripSeparator());
            startupItem = (ToolStripMenuItem)menu.Items.Add("로그인 시 시작", null, delegate {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (key.GetValue("LoadWatch") != null) key.DeleteValue("LoadWatch");
                    else key.SetValue("LoadWatch", "\"" + Application.ExecutablePath + "\"");
                }
            });
            menu.Items.Add("종료", null, delegate { quitting = true; Close(); });
            menu.Opening += delegate {
                visibleItem.Checked = Visible;
                detailItem.Checked = detail;
                pinItem.Checked = TopMost;
                passItem.Checked = passThrough;
                feedItem.Checked = useFeed;
                dashboardItem.Enabled = useFeed && latest != null && latest.pcMonitor != null;
                startupItem.Checked = Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, "LoadWatch", null) != null;
            };
        }

        void ResizePanel() { ClientSize = new Size((int)Math.Ceiling(324 * scale), (int)Math.Ceiling((detail ? 358 : 158) * scale)); }
        void ToggleVisible() { if (Visible) Hide(); else { FitScreen(); Show(); } }
        void ToggleDetail()
        {
            detail = !detail;
            Registry.SetValue(Prefs, "Details", detail ? 1 : 0);
            ResizePanel(); FitScreen(); Invalidate();
        }
        void FitScreen()
        {
            Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
        }
        void RememberPosition() { Registry.SetValue(Prefs, "Left", Left); Registry.SetValue(Prefs, "Top", Top); }
        void DisplayChanged(object sender, EventArgs e) { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)FitScreen); }

        void SetIcon(int level)
        {
            if (level == iconLevel) return;
            iconLevel = level;
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(level < 0 ? Muted : Levels[level]))
            using (var pen = new Pen(Paper, 3))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(brush, 1, 1, 30, 30);
                g.DrawLines(pen, new Point[] { new Point(5,18), new Point(10,18), new Point(14,10), new Point(18,22), new Point(22,15), new Point(27,15) });
                IntPtr handle = bmp.GetHicon();
                Icon old = tray.Icon;
                using (var borrowed = Icon.FromHandle(handle)) tray.Icon = (Icon)borrowed.Clone();
                DestroyIcon(handle);
                if (old != null) old.Dispose();
            }
        }

        void Sampled(object sender, RunWorkerCompletedEventArgs e)
        {
            if (quitting) { Close(); return; }
            if (e.Error != null || e.Result == null)
            {
                latest = null;
                history.Clear();
                message = e.Error == null ? "첫 측정 중…" : "측정 실패 · 다시 측정 중";
                tray.Text = "LoadWatch · " + message;
                SetIcon(-1);
                Invalidate();
                return;
            }
            var s = (Snapshot)e.Result;
            if (latest != null && latest.level != s.level)
                tray.ShowBalloonTip(3500, "LoadWatch · " + s.levelName, s.advice + " · " + s.reason, ToolTipIcon.Info);
            latest = s;
            history.Enqueue(s);
            DateTime cutoff = DateTime.UtcNow.AddMinutes(-3);
            while (history.Count > 0 && Stamp(history.Peek()) < cutoff) history.Dequeue();
            timer.Interval = 5000;
            SetIcon(s.level);
            tray.Text = String.Format("LoadWatch · {0} · CPU {1:F0}% · 메모리 {2:F0}%", s.levelName, s.cpuNow, s.memUsedGB / s.memTotalGB * 100);
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            AccessibleDescription = tray.Text + " · " + s.reason;
            Invalidate();
        }

        static DateTime Stamp(Snapshot s) { return System.Xml.XmlConvert.ToDateTime(s.updatedAt, System.Xml.XmlDateTimeSerializationMode.Utc); }

        void Label(Graphics g, string value, Font font, Color color, int x, int y, int width, bool right)
        {
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat { Alignment = right ? StringAlignment.Far : StringAlignment.Near,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(value, font, brush, new RectangleF(x, y, width, font.Height + 5), format);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var s = latest;
            if (s == null) { Label(g, message, title, Muted, 16, 16, 295, false); return; }
            Color accent = Levels[s.level];
            Label(g, s.levelName, title, accent, 14, 7, 90, false);
            Label(g, s.advice, text, Ink, 103, 15, 205, true);
            Label(g, s.reason, text, Muted, 15, 39, 295, false);
            Label(g, String.Format("CPU  {0:F0}%", s.cpuNow), text, Ink, 15, 69, 125, false);
            Label(g, String.Format("최근 3분   ·   30초 평균 {0:F0}%", s.cpu30s), body, Muted, 135, 72, 173, true);
            using (var line = new Pen(Line)) g.DrawLine(line, 16, 117, 308, 117);
            double end = Stamp(s).Ticks;
            var points = history.Select(p => new PointF(308 - (float)((end - Stamp(p).Ticks) / TimeSpan.TicksPerSecond / 180 * 292),
                116 - (float)p.cpuNow * 0.29f)).ToArray();
            if (points.Length > 1) using (var pen = new Pen(Blue, 1.8f)) g.DrawLines(pen, points);
            using (var dot = new SolidBrush(Blue)) g.FillEllipse(dot, 306, points[points.Length - 1].Y - 2, 4, 4);
            Label(g, "메모리", text, Muted, 15, 128, 80, false);
            Label(g, String.Format("{0:F1} / {1:F1} GB", s.memUsedGB, s.memTotalGB), text, Ink, 100, 128, 208, true);
            if (!detail) return;
            using (var pen = new Pen(Line)) { g.DrawLine(pen, 16, 158, 308, 158); g.DrawLine(pen, 16, 269, 308, 269); }
            Label(g, "부하 원인", text, Ink, 15, 169, 150, false);
            Label(g, "CPU", body, Muted, 165, 172, 59, true);
            Label(g, "메모리", body, Muted, 230, 172, 78, true);
            int y = 192;
            foreach (var row in s.groups.Take(3))
            {
                Label(g, row.label, text, Ink, 15, y, 152, false);
                Label(g, String.Format("{0:F1}%", row.cpu), text, Blue, 165, y, 59, true);
                Label(g, row.processes == 0 ? "—" : String.Format("{0:F1} GB", row.memoryGB), text, Muted, 230, y, 78, true);
                y += 23;
            }
            Label(g, "WSL  /  pc-monitor", text, Ink, 15, 279, 180, false);
            if (s.pcMonitor == null)
            {
                Label(g, useFeed ? "수집기 연결 없음" : "연동 꺼짐", text, Muted, 175, 279, 133, true);
                return;
            }
            Label(g, "STT " + Service(s, "svc.stt.up") + "  ·  봇 " + Service(s, "svc.bot.up"), body, Muted, 158, 282, 150, true);
            Label(g, "GPU  " + Metric(s, "gpu.util", "%") + "     VRAM  " + Metric(s, "gpu.vram_pct", "%"), text, Ink, 15, 306, 293, false);
            Label(g, "STT 세션  " + Metric(s, "stt.sessions", "") + " / " + Metric(s, "stt.max_sessions", "") +
                "     지연 p95  " + Metric(s, "stt.lag_p95_ms", " ms"), text, Ink, 15, 329, 293, false);
        }

        static string Service(Snapshot s, string key)
        {
            double value;
            return s.pcMonitor.TryGetValue(key, out value) ? (value == 1 ? "실행" : "중지") : "—";
        }
        static string Metric(Snapshot s, string key, string unit)
        {
            double value;
            return s.pcMonitor.TryGetValue(key, out value) ? value.ToString("0") + unit : "—";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            quitting = true;
            timer.Stop();
            if (worker.IsBusy && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            tray.Visible = false;
            Icon icon = tray.Icon;
            tray.Dispose();
            if (icon != null) icon.Dispose();
            timer.Dispose();
            if (!worker.IsBusy) sampler.Dispose();
            menu.Dispose();
            body.Dispose(); text.Dispose(); title.Dispose();
            base.OnFormClosed(e);
        }
    }
}
