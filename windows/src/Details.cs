using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace LoadWatch
{
    sealed class Details : Form
    {
        readonly DataGridView grid = new DataGridView();
        readonly ListBox changes = new ListBox();
        readonly HistoryChart chart = new HistoryChart();
        readonly Label summary = new Label();
        readonly TextBox search = new TextBox();
        readonly TabControl tabs = new TabControl();
        List<Group> rows = new List<Group>();
        Snapshot latest;
        ChartFrame[] history = new ChartFrame[0];
        string selected, lastEvent;
        int sort = 1;
        bool descending = true, updating;

        internal Details()
        {
            Text = "LoadWatch · 부하 분석";
            Font = new Font("Malgun Gothic", 9);
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(440, 440);
            ClientSize = new Size(596, 590);
            var causes = new TabPage("부하 원인");
            var events = new TabPage("최근 변화");
            tabs.TabPages.Add(causes); tabs.TabPages.Add(events);
            tabs.Dock = DockStyle.Fill;
            Controls.Add(tabs);
            grid.Dock = DockStyle.Fill;
            grid.BackgroundColor = Overlay.Paper;
            grid.BorderStyle = BorderStyle.None;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.ReadOnly = grid.VirtualMode = true;
            grid.MultiSelect = grid.RowHeadersVisible = grid.EnableHeadersVisualStyles = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Overlay.Paper,
                ForeColor = Overlay.Muted, Font = Font, SelectionBackColor = Overlay.Paper, SelectionForeColor = Overlay.Muted };
            grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Overlay.Paper, ForeColor = Overlay.Ink,
                SelectionBackColor = Color.FromArgb(48, 68, 88), SelectionForeColor = Color.White, Font = Font };
            foreach (var name in new[] { "프로세스 그룹", "CPU", "메모리", "프로세스 수" })
            {
                int i = grid.Columns.Add(name, name);
                var column = grid.Columns[i];
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                column.FillWeight = i == 0 ? 48 : 18;
                column.SortMode = DataGridViewColumnSortMode.Programmatic;
                column.DefaultCellStyle.Alignment = column.HeaderCell.Style.Alignment = i == 0 ?
                    DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight;
                column.DefaultCellStyle.Padding = column.HeaderCell.Style.Padding = new Padding(6, 0, 8, 0);
            }
            grid.RowTemplate.Height = 25;
            grid.CellValueNeeded += delegate(object sender, DataGridViewCellValueEventArgs e) {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
                var g = rows[e.RowIndex];
                switch (e.ColumnIndex)
                {
                    case 0: e.Value = g.label; break;
                    case 1: e.Value = g.cpu.ToString("0.0") + "%"; break;
                    case 2: e.Value = g.MemoryText(); break;
                    case 3: e.Value = g.processes; break;
                }
            };
            grid.CurrentCellChanged += delegate {
                if (updating || grid.CurrentRow == null || grid.CurrentRow.Index >= rows.Count) return;
                selected = rows[grid.CurrentRow.Index].label; UpdateChart();
            };
            grid.ColumnHeaderMouseClick += delegate(object sender, DataGridViewCellMouseEventArgs e) {
                descending = sort == e.ColumnIndex ? !descending : e.ColumnIndex != 0;
                sort = e.ColumnIndex;
                RefreshRows();
            };
            summary.Dock = DockStyle.Bottom;
            summary.Height = 42;
            summary.TextAlign = ContentAlignment.MiddleLeft;
            summary.Padding = new Padding(10, 0, 10, 0);
            summary.ForeColor = Overlay.Muted; summary.BackColor = Overlay.Paper;
            chart.Dock = DockStyle.Top; chart.Height = 124;
            var searchBar = new Panel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(12, 4, 12, 5) };
            var searchLabel = new Label { Text = "그룹 찾기", Dock = DockStyle.Left, Width = 77,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Overlay.Muted };
            search.AccessibleName = searchLabel.Text;
            search.Dock = DockStyle.Fill;
            search.BorderStyle = BorderStyle.FixedSingle;
            search.BackColor = Color.FromArgb(36, 45, 55); search.ForeColor = Overlay.Ink;
            search.TextChanged += delegate { RefreshRows(); };
            searchBar.Controls.Add(search); searchBar.Controls.Add(searchLabel);
            causes.Controls.Add(grid); causes.Controls.Add(summary); causes.Controls.Add(searchBar); causes.Controls.Add(chart);
            events.BackColor = causes.BackColor = Overlay.Paper;
            changes.Dock = DockStyle.Fill;
            changes.BackColor = Overlay.Paper; changes.ForeColor = Overlay.Ink;
            changes.BorderStyle = BorderStyle.None;
            changes.IntegralHeight = false;
            events.Padding = new Padding(10);
            events.Controls.Add(changes);
        }

        internal void UpdateSample(Snapshot sample, ChartFrame[] samples)
        {
            latest = sample;
            history = samples;
            RefreshRows();
            summary.Text = String.Format("전체 CPU {0:F1}%    ·    프로세스 합계 {1:F1}%    ·    미귀속 {2:F1}%p",
                sample.cpuNow, sample.groups.Sum(g => g.cpu), sample.unattributedCpu);
            var ev = sample.events;
            string top = ev.Count == 0 ? "" : ev[0].at + ev[0].text;
            if (lastEvent == top) return;
            lastEvent = top;
            changes.BeginUpdate(); changes.Items.Clear();
            foreach (var item in ev) changes.Items.Add(Overlay.Stamp(item.at).ToLocalTime().ToString("HH:mm:ss") + "     " + item.text);
            if (ev.Count == 0) changes.Items.Add("아직 기록된 등급 변화나 지속된 높은 부하가 없습니다.");
            changes.EndUpdate();
        }

        internal void Waiting(string message)
        {
            latest = null; updating = true;
            rows.Clear(); grid.RowCount = 0;
            chart.SetHistory(null, new ChartFrame[0]);
            summary.Text = message;
            updating = false;
        }

        void RefreshRows()
        {
            if (latest == null) return;
            var groups = latest.groups.Where(g => g.label.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            IOrderedEnumerable<Group> order;
            if (sort == 0) order = descending ? groups.OrderByDescending(g => g.label) : groups.OrderBy(g => g.label);
            else
            {
                Func<Group, double> metric = g => sort == 1 ? g.cpu : sort == 2 ? g.memoryGB : g.processes;
                order = descending ? groups.OrderByDescending(metric) : groups.OrderBy(metric);
            }
            updating = true;
            int first = grid.FirstDisplayedScrollingRowIndex;
            rows = order.ThenBy(g => g.label).ToList();
            grid.RowCount = rows.Count;
            int index = rows.FindIndex(g => g.label == selected);
            if (rows.Count > 0)
            {
                index = Math.Max(0, index);
                selected = rows[index].label;
                if (grid.CurrentRow == null || grid.CurrentRow.Index != index) grid.CurrentCell = grid.Rows[index].Cells[0];
                if (first >= 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(first, rows.Count - 1);
            }
            else selected = null;
            foreach (DataGridViewColumn col in grid.Columns)
                col.HeaderCell.SortGlyphDirection = col.Index != sort ? SortOrder.None : descending ? SortOrder.Descending : SortOrder.Ascending;
            updating = false;
            grid.Invalidate(); UpdateChart();
        }

        void UpdateChart() { chart.SetHistory(selected, history); }
    }

    sealed class HistoryChart : Control
    {
        string label;
        ChartFrame[] samples = new ChartFrame[0];

        internal HistoryChart() { DoubleBuffered = true; BackColor = Overlay.Paper; ForeColor = Overlay.Ink; }
        internal void SetHistory(string name, ChartFrame[] history) { label = name; samples = history; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (samples.Length == 0 || label == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var end = samples[samples.Length - 1].Time;
            double span = Math.Max(30, Math.Min(600, (end - samples[0].Time).TotalSeconds));
            var start = end.AddSeconds(-span);
            var area = new Rectangle(14, 37, Math.Max(1, Width - 66), Math.Max(1, Height - 67));
            var values = samples.Select(s => {
                double cpu = s.Value(label);
                return new { At = s.Time, Cpu = cpu };
            }).Where(p => p.At >= start).ToArray();
            if (values.Length == 0) return;
            double max = Math.Max(5, Math.Ceiling(values.Max(p => p.Cpu) / 5) * 5);
            using (var ink = new SolidBrush(Overlay.Ink))
            using (var muted = new SolidBrush(Overlay.Muted))
            using (var guide = new Pen(Overlay.Line))
            using (var pen = new Pen(Overlay.Blue, 2))
            {
                g.DrawString(label + "   ·   CPU 추이", Font, ink, 12, 10);
                g.DrawString(max.ToString("0") + "%", Font, muted, area.Right + 5, area.Top - 8);
                g.DrawLine(guide, area.Left, area.Top, area.Right, area.Top);
                g.DrawLine(guide, area.Left, area.Bottom, area.Right, area.Bottom);
                PointF previous = PointF.Empty;
                var previousTime = DateTime.MinValue;
                foreach (var v in values)
                {
                    var point = new PointF(area.Left + area.Width * (float)((v.At - start).TotalSeconds / span),
                        area.Bottom - area.Height * (float)(v.Cpu / max));
                    if ((v.At - previousTime).TotalSeconds < 12) g.DrawLine(pen, previous, point);
                    previous = point; previousTime = v.At;
                }
                using (var dot = new SolidBrush(Overlay.Blue)) g.FillEllipse(dot, previous.X - 2, previous.Y - 2, 4, 4);
                string format = span < 60 ? "HH:mm:ss" : "HH:mm";
                g.DrawString(start.ToLocalTime().ToString(format), Font, muted, area.Left - 2, area.Bottom + 4);
                g.DrawString(end.ToLocalTime().ToString(format), Font, muted, area.Right - 34, area.Bottom + 4);
            }
        }
    }
}
