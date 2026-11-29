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
        internal static readonly Color Paper = Color.FromArgb(24, 30, 38), Ink = Color.FromArgb(241, 245, 249),
            Muted = Color.FromArgb(177, 190, 204), Line = Color.FromArgb(55, 66, 78),
            Blue = Color.FromArgb(130, 185, 250);
        static readonly Color[] Levels = { Color.FromArgb(109, 221, 168), Color.FromArgb(255, 193, 98), Color.FromArgb(255, 126, 116) };
        readonly Font body = new Font("Malgun Gothic", 11, GraphicsUnit.Pixel),
            text = new Font("Malgun Gothic", 12, GraphicsUnit.Pixel),
            title = new Font("Malgun Gothic", 21, FontStyle.Bold, GraphicsUnit.Pixel);
        readonly NotifyIcon tray = new NotifyIcon();
        readonly LinkLabel showAll = new LinkLabel();
        Details analysis;
        const int PanelWidth = 404, CauseRows = 6, RowHeight = 22, RowTop = 276, TableEnd = RowTop + CauseRows * RowHeight + 34;
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Charts charts = new Charts();
        readonly Sampler sampler = new Sampler();
        readonly ActivityLog activities = new ActivityLog();
        readonly BackgroundWorker worker = new BackgroundWorker();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        ToolStripMenuItem visibleItem, detailItem, pinItem, passItem, startupItem, profileMenu, dashboardItem;
        ProfileCatalog catalog;
        Profile selected;
        Snapshot latest;
        string message = "첫 측정 중…";
        bool detail, passThrough, quitting;
        const int MinZoom = 50, MaxZoom = 150;
        float dpiScale;
        int zoom;
        float scale { get { return dpiScale * zoom / 100f; } }
        Font linkFont;
        int iconLevel = -2, iconCpu = -1;
        Bitmap panelImage;
        bool panelDirty = true, dragging, resizing, positioned;
        Point dragOrigin, windowOrigin;
        Size originalSize;
        int originalZoom;
        DateTime lastRecoveryNotice = DateTime.MinValue;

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
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics()) dpiScale = g.DpiX / 96f;
            zoom = Math.Max(MinZoom, Math.Min(MaxZoom, Setting("ZoomPercent", 100)));
            detail = Setting("Details", 1) != 0;
            catalog = ProfileCatalog.Read();
            activities.Restore();
            string saved = Registry.GetValue(Prefs, "Profile", null) as string;
            int legacy = Setting("PcMonitor", -1);
            string previous = null;
            if (saved == null && legacy == -1 && File.Exists(State.FilePath))
            {
                try { previous = State.Read(); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            string id = ProfileCatalog.InitialId(saved, legacy, previous);
            catalog.Items.TryGetValue(id, out selected);
            if (saved == null) Registry.SetValue(Prefs, "Profile", id);
            TopMost = Setting("TopMost", 1) != 0;
            SetPassThrough(Setting("ClickThrough", 0) != 0);
            showAll.LinkColor = showAll.VisitedLinkColor = Blue;
            showAll.ActiveLinkColor = Ink;
            showAll.LinkBehavior = LinkBehavior.HoverUnderline;
            showAll.TextAlign = ContentAlignment.MiddleRight;
            UpdateLinkFont();
            showAll.LinkClicked += delegate { ShowAnalysis(); };
            Controls.Add(showAll);
            ResizePanel();
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Setting("Left", area.Right - Width - 16), Setting("Top", area.Bottom - Height - 16));
            EnsureOnScreen();
            positioned = true;
            BuildMenu();
            ContextMenuStrip = menu;
            tray.ContextMenuStrip = menu;
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleVisible(); };
            MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && !OnGrip(e.Location)) ToggleDetail();
            };
            SetIcon(-1);
            tray.Text = "LoadWatch · 첫 측정 중";
            tray.Visible = true;
            SystemEvents.DisplaySettingsChanged += DisplayChanged;
            worker.DoWork += delegate(object sender, DoWorkEventArgs e) {
                Snapshot sample = sampler.Next();
                if (sample != null)
                {
                    var profile = (Profile)e.Argument;
                    if (profile != null) profile.Attach(sample, sampler.ByName);
                    activities.Record(sample, Stamp(sample.updatedAt));
                    State.Save(sample);
                }
                else activities.ResetBaseline();
                e.Result = sample;
            };
            worker.RunWorkerCompleted += Sampled;
            timer.Tick += delegate { if (!worker.IsBusy) worker.RunWorkerAsync(selected); };
            Shown += delegate { worker.RunWorkerAsync(selected); timer.Interval = 1000; timer.Start(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            // Keep keyboard input with the user's application while the panel is moved or clicked.
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // WM_MOUSEACTIVATE / MA_NOACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || passThrough) return;
            dragOrigin = PointToScreen(e.Location); windowOrigin = Location; dragging = false;
            resizing = OnGrip(e.Location);
            originalSize = ClientSize; originalZoom = zoom;
            Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Capture || e.Button != MouseButtons.Left)
            {
                Cursor = OnGrip(e.Location) ? Cursors.SizeNWSE : Cursors.Default;
                return;
            }
            Point now = PointToScreen(e.Location);
            var delta = new Size(now.X - dragOrigin.X, now.Y - dragOrigin.Y);
            var threshold = SystemInformation.DragSize;
            if (!dragging && Math.Abs(delta.Width) < threshold.Width / 2 && Math.Abs(delta.Height) < threshold.Height / 2) return;
            dragging = true;
            if (resizing)
            {
                double dx = delta.Width / (double)originalSize.Width, dy = delta.Height / (double)originalSize.Height;
                SetZoom((int)Math.Round(originalZoom * (1 + (Math.Abs(dx) >= Math.Abs(dy) ? dx : dy))));
            }
            else Location = windowOrigin + delta;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Capture = false;
            if (dragging)
            {
                if (resizing) Registry.SetValue(Prefs, "ZoomPercent", zoom);
                EnsureOnScreen(); RememberPosition();
            }
            resizing = dragging = false;
            Cursor = OnGrip(e.Location) ? Cursors.SizeNWSE : Cursors.Default;
        }

        bool OnGrip(Point point)
        {
            int side = (int)Math.Ceiling(16 * dpiScale);
            return ClientRectangle.Contains(point) && point.X >= ClientSize.Width - side && point.Y >= ClientSize.Height - side;
        }

        void UpdateLinkFont()
        {
            var old = linkFont;
            linkFont = new Font("Malgun Gothic", 8.25f * zoom / 100, GraphicsUnit.Point);
            showAll.Font = linkFont;
            if (old != null) old.Dispose();
        }

        void SetZoom(int requested)
        {
            int next = Math.Max(MinZoom, Math.Min(MaxZoom, requested));
            if (next == zoom) return;
            zoom = next;
            UpdateLinkFont(); ResizePanel(); RedrawPanel();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: overlay stays out of Alt+Tab.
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
            var sizeMenu = (ToolStripMenuItem)menu.Items.Add("오버레이 크기");
            foreach (int percent in new[] { MinZoom, 65, 75, 85, 100, 125, MaxZoom })
            {
                var item = (ToolStripMenuItem)sizeMenu.DropDownItems.Add(percent + "%", null, delegate {
                    SetZoom(percent);
                    Registry.SetValue(Prefs, "ZoomPercent", zoom);
                    EnsureOnScreen();
                });
                item.Tag = percent;
            }
            menu.Items.Add("부하 분석 열기", null, delegate { ShowAnalysis(); });
            pinItem = (ToolStripMenuItem)menu.Items.Add("항상 위에 표시", null, delegate {
                TopMost = !TopMost;
                Registry.SetValue(Prefs, "TopMost", TopMost ? 1 : 0);
            });
            passItem = (ToolStripMenuItem)menu.Items.Add("클릭 통과", null, delegate {
                SetPassThrough(!passThrough);
                Registry.SetValue(Prefs, "ClickThrough", passThrough ? 1 : 0);
            });
            menu.Items.Add("주 모니터로 이동", null, delegate {
                MoveToPrimary(); Show();
            });
            profileMenu = (ToolStripMenuItem)menu.Items.Add("관심 작업");
            BuildProfileMenu();
            dashboardItem = (ToolStripMenuItem)menu.Items.Add("프로필 대시보드 열기", null,
                delegate { if (selected != null && selected.dashboard != null) Open(selected.dashboard); });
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
                sizeMenu.Text = "오버레이 크기 (" + zoom + "%)";
                foreach (ToolStripMenuItem item in sizeMenu.DropDownItems) item.Checked = (int)item.Tag == zoom;
                detailItem.Checked = detail;
                pinItem.Checked = TopMost;
                passItem.Checked = passThrough;
                dashboardItem.Visible = selected != null && selected.dashboard != null;
                startupItem.Checked = Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, "LoadWatch", null) != null;
            };
        }

        void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Win32Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        }

        void BuildProfileMenu()
        {
            while (profileMenu.DropDownItems.Count > 0) profileMenu.DropDownItems[0].Dispose();
            AddProfileChoice(null);
            foreach (var p in catalog.Items.Values.OrderBy(p => p.name)) AddProfileChoice(p);
            profileMenu.DropDownItems.Add(new ToolStripSeparator());
            profileMenu.DropDownItems.Add("프로필 폴더 열기", null, delegate {
                Directory.CreateDirectory(ProfileCatalog.UserFolder);
                Open(ProfileCatalog.UserFolder);
            });
            profileMenu.DropDownItems.Add("프로필 다시 읽기", null, delegate {
                catalog = ProfileCatalog.Read();
                var saved = Registry.GetValue(Prefs, "Profile", "") as string;
                catalog.Items.TryGetValue(saved ?? "", out selected);
                BuildProfileMenu(); ResizePanel(); EnsureOnScreen(); RedrawPanel();
            });
            if (catalog.Errors.Count > 0)
                profileMenu.DropDownItems.Add("프로필 오류 보기", null, delegate {
                    MessageBox.Show(this, String.Join(Environment.NewLine, catalog.Errors), "프로필 오류");
                });
        }

        void AddProfileChoice(Profile profile)
        {
            var item = new ToolStripMenuItem(profile == null ? "기본 모니터" : profile.name);
            item.Checked = profile == selected;
            item.Click += delegate {
                selected = profile;
                Registry.SetValue(Prefs, "Profile", profile == null ? "" : profile.Id);
                foreach (var choice in profileMenu.DropDownItems.OfType<ToolStripMenuItem>())
                    choice.Checked = choice == item;
                if (profile != null && !detail) ToggleDetail();
                else { ResizePanel(); EnsureOnScreen(); RedrawPanel(); }
            };
            profileMenu.DropDownItems.Add(item);
        }

        void ResizePanel()
        {
            int height = 158;
            if (detail)
            {
                height = TableEnd;
                if (selected != null)
                    height += 36 + (selected.ProcessNames.Count > 0 ? 23 : 0) + (selected.fields.Length + 1) / 2 * 23;
            }
            Rectangle before = Bounds;
            ClientSize = new Size((int)Math.Ceiling(PanelWidth * scale), (int)Math.Ceiling(height * scale));
            // Shrinking a panel parked past the left or top edge can hide its last visible part.
            // Keep that edge in reach without jumping to another monitor.
            if (positioned && !resizing && !Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(Bounds)))
            {
                Rectangle screen = Screen.FromRectangle(before).Bounds;
                if (screen.IntersectsWith(before))
                    Location = new Point(Right <= screen.Left ? before.Right - Width : Left,
                        Bottom <= screen.Top ? before.Bottom - Height : Top);
                if (Location != before.Location) RememberPosition();
            }
            showAll.SetBounds((int)(231 * scale), (int)((TableEnd - 31) * scale), (int)(157 * scale), (int)(24 * scale));
            showAll.Visible = detail && latest != null;
        }
        void ShowAnalysis()
        {
            if (analysis == null || analysis.IsDisposed) analysis = new Details();
            if (latest != null) analysis.UpdateSample(latest, charts.Frames);
            if (!analysis.Visible) analysis.Show();
            analysis.Activate();
        }
        void ToggleVisible() { if (Visible) Hide(); else { EnsureOnScreen(); Show(); } }
        void ToggleDetail()
        {
            detail = !detail;
            Registry.SetValue(Prefs, "Details", detail ? 1 : 0);
            ResizePanel(); EnsureOnScreen(); RedrawPanel();
        }
        void EnsureOnScreen()
        {
            if (!Screen.AllScreens.Any(screen => screen.Bounds.IntersectsWith(Bounds))) MoveToPrimary();
        }
        void MoveToPrimary()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 16), Math.Max(area.Top, area.Bottom - Height - 16));
            RememberPosition();
        }
        void RememberPosition() { Registry.SetValue(Prefs, "Left", Left); Registry.SetValue(Prefs, "Top", Top); }
        void DisplayChanged(object sender, EventArgs e) { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)EnsureOnScreen); }

        void SetIcon(int level, int cpu = -1)
        {
            if (level == iconLevel && cpu == iconCpu) return;
            iconLevel = level;
            iconCpu = cpu;
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(level < 0 ? Muted : Levels[level]))
            using (var pen = new Pen(Paper, 3))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (cpu < 0)
                {
                    g.FillEllipse(brush, 1, 1, 30, 30);
                    g.DrawLines(pen, new Point[] { new Point(5,18), new Point(10,18), new Point(14,10), new Point(18,22), new Point(22,15), new Point(27,15) });
                }
                else
                {
                    g.FillRectangle(brush, 0, 2, 32, 28);
                    using (var digits = new Font("Segoe UI", cpu == 100 ? 15 : 21, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var ink = new SolidBrush(Paper))
                    using (var centered = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(cpu.ToString(), digits, ink, new RectangleF(-1, -1, 34, 33), centered);
                }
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
                showAll.Visible = false;
                charts.Clear();
                message = e.Error == null ? "첫 측정 중…" : "측정 실패 · 다시 측정 중";
                tray.Text = "LoadWatch · " + message;
                SetIcon(-1);
                if (analysis != null && !analysis.IsDisposed) analysis.Waiting(message);
                RedrawPanel();
                return;
            }
            var s = (Snapshot)e.Result;
            if (latest != null && latest.level != s.level)
            {
                bool recovery = s.level < latest.level;
                if (!recovery || DateTime.UtcNow - lastRecoveryNotice >= TimeSpan.FromMinutes(1))
                {
                    tray.ShowBalloonTip(3500, "LoadWatch · " + s.levelName, s.advice + " · " + s.reason, ToolTipIcon.Info);
                    if (recovery) lastRecoveryNotice = DateTime.UtcNow;
                }
            }
            latest = s;
            charts.Add(s);
            if (analysis != null && !analysis.IsDisposed && analysis.Visible && analysis.WindowState != FormWindowState.Minimized)
                analysis.UpdateSample(s, charts.Frames);
            showAll.Text = String.Format("전체 {0}개 보기 ›", s.groups.Count);
            showAll.Visible = detail;
            timer.Interval = 5000;
            SetIcon(s.level, (int)Math.Round(s.cpuNow));
            tray.Text = String.Format("LoadWatch · {0} · CPU {1:F0}% · 메모리 {2:F0}%", s.levelName, s.cpuNow, s.memUsedGB / s.memTotalGB * 100);
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            AccessibleDescription = tray.Text + " · " + s.reason;
            RedrawPanel();
        }

        internal static DateTime Stamp(string date) { return System.Xml.XmlConvert.ToDateTime(date, System.Xml.XmlDateTimeSerializationMode.Utc); }

        void Label(Graphics g, string value, Font font, Color color, int x, int y, int width, bool right)
        {
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat { Alignment = right ? StringAlignment.Far : StringAlignment.Near,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(value, font, brush, new RectangleF(x, y, width, font.Height + 5), format);
        }

        void RedrawPanel()
        {
            panelDirty = true;
            if (Visible) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (panelImage == null || panelImage.Size != ClientSize)
            {
                if (panelImage != null) panelImage.Dispose();
                panelImage = new Bitmap(ClientSize.Width, ClientSize.Height); panelDirty = true;
            }
            if (panelDirty)
            {
                using (var g = Graphics.FromImage(panelImage))
                using (var pen = new Pen(Line, dpiScale))
                {
                    DrawPanel(g);
                    g.ResetTransform();
                    float x = panelImage.Width - 3 * dpiScale, y = panelImage.Height - 3 * dpiScale;
                    for (int i = 4; i <= 10; i += 3) g.DrawLine(pen, x - i * dpiScale, y, x, y - i * dpiScale);
                }
                panelDirty = false;
            }
            e.Graphics.DrawImageUnscaled(panelImage, 0, 0);
        }

        void DrawPanel(Graphics g)
        {
            g.Clear(Paper);
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var s = latest;
            if (s == null) { Label(g, message, title, Muted, 16, 16, 295, false); return; }
            Color accent = Levels[s.level];
            Label(g, s.levelName, title, accent, 14, 7, 90, false);
            Label(g, s.advice, text, Ink, 103, 15, 285, true);
            Label(g, s.reason, text, Muted, 15, 39, 373, false);
            string arrow = s.trend == "상승" ? " ↑" : s.trend == "하락" ? " ↓" : "";
            Label(g, String.Format("CPU  {0:F0}%{1}", s.cpuNow, arrow), text, Ink, 15, 69, 125, false);
            Label(g, String.Format("메모리  {0:F0}%   ·   {1:F1} / {2:F1} GB", 100*s.memUsedGB/s.memTotalGB, s.memUsedGB, s.memTotalGB),
                text, Ink, 130, 69, 258, true);
            if (!detail)
            {
                Label(g, "최근 " + Charts.Duration(charts.Window(180)) + " CPU", body, Muted, 15, 96, 155, false);
                Label(g, String.Format("30초 평균 {0:F0}%", s.cpu30s), body, Muted, 180, 96, 208, true);
                charts.DrawArea(g, new RectangleF(16, 118, 372, 26), null, true, s.level == 0 ? Blue : accent);
                return;
            }
            int span = charts.Window(600);
            Label(g, "원인별 CPU  ·  최근 " + Charts.Duration(span), body, Muted, 15, 96, 225, false);
            Label(g, "━  메모리", body, Ink, 281, 96, 107, true);
            var plot = new RectangleF(49, 120, 339, 57);
            charts.DrawStack(g, plot);
            foreach (int v in new[] { 100, 80, 55 })
                Label(g, v + "%", body, Muted, 5, (int)Charts.HeightAt(plot, v) - 8, 39, true);
            Label(g, Charts.Duration(span) + " 전", body, Muted, 48, 180, 75, false);
            Label(g, Charts.Duration(span / 2), body, Muted, 209, 180, 66, false);
            Label(g, "지금", body, Muted, 328, 180, 60, true);
            for (int i = 0; i < charts.Leaders.Length + 2; i++)
            {
                bool named = i < charts.Leaders.Length;
                string name = named ? charts.Leaders[i] : i == charts.Leaders.Length ? "그 밖의 그룹" : "미귀속";
                Color color = named ? charts.GroupColor(name) : i == charts.Leaders.Length ? Charts.Other : Charts.Residual;
                int x = 16 + i % 3 * 126, top = 201 + i / 3 * 18;
                using (var marker = new SolidBrush(color)) g.FillRectangle(marker, x, top + 6, 7, 7);
                Label(g, name, body, Muted, x + 11, top, 110, false);
            }
            using (var pen = new Pen(Line)) g.DrawLine(pen, 16, 245, 388, 245);
            Label(g, "부하 원인", body, Muted, 15, 253, 145, false);
            Label(g, "CPU 추이", body, Muted, 170, 253, 85, false);
            Label(g, "CPU", body, Muted, 260, 253, 51, true);
            Label(g, "메모리", body, Muted, 318, 253, 70, true);
            int y = RowTop;
            foreach (var row in s.groups.Take(CauseRows))
            {
                var color = charts.GroupColor(row.label);
                using (var marker = new SolidBrush(color)) g.FillEllipse(marker, 16, y + 6, 6, 6);
                Label(g, row.label, text, Ink, 25, y, 142, false);
                charts.DrawArea(g, new RectangleF(171, y + 3, 80, 13), row.label, false, color);
                Label(g, String.Format("{0:F1}%", row.cpu), text, Ink, 260, y, 51, true);
                Label(g, row.MemoryText(), text, Muted, 318, y, 70, true);
                y += RowHeight;
            }
            Label(g, String.Format("미귀속 CPU   {0:F1}%p", s.unattributedCpu), body, Muted, 15, TableEnd - 26, 148, false);
            if (selected == null) return;
            using (var pen = new Pen(Line)) g.DrawLine(pen, 16, TableEnd, 388, TableEnd);
            Label(g, selected.name, body, Muted, 15, TableEnd + 10, 190, false);
            var focus = s.focus;
            if (focus == null || focus.id != selected.Id)
            {
                Label(g, "측정 중…", body, Muted, 285, TableEnd + 10, 103, true);
                return;
            }
            if (selected.endpoint != null && focus.metrics == null)
                Label(g, "수집기 연결 없음", body, Muted, 275, TableEnd + 10, 113, true);
            y = TableEnd + 33;
            if (focus.processes != null)
            {
                var p = focus.processes;
                Label(g, String.Format("프로세스 {0}개     CPU {1:F1}%     메모리 {2:F1} GB",
                    p.processes, p.cpu, p.memoryGB), text, Ink, 15, y, 293, false);
                y += 23;
            }
            for (int i = 0; i < selected.fields.Length; i++)
            {
                var field = selected.fields[i];
                int x = 15 + i % 2 * 193, top = y + i / 2 * 23;
                Label(g, field.label, text, Muted, x, top, 102, false);
                Label(g, field.Display(focus.metrics), text, Ink, x + 101, top, 79, true);
            }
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
            if (analysis != null) analysis.Dispose();
            if (panelImage != null) panelImage.Dispose();
            linkFont.Dispose();
            if (icon != null) icon.Dispose();
            timer.Dispose();
            if (!worker.IsBusy) sampler.Dispose();
            menu.Dispose();
            body.Dispose(); text.Dispose(); title.Dispose();
            base.OnFormClosed(e);
        }
    }
}
