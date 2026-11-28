using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace LoadWatch
{
    sealed class ChartFrame
    {
        internal DateTime Time;
        internal double Cpu, Memory, Groups, Residual;
        internal readonly Dictionary<string, double> Values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        internal double Value(string group) { double value; return Values.TryGetValue(group, out value) ? value : 0; }
    }

    // Keep only history used for plotting. Full process tables and event lists belong to the current sample.
    sealed class Charts
    {
        readonly Queue<ChartFrame> frames = new Queue<ChartFrame>();
        readonly Dictionary<string, double> totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Color> colors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        static readonly Color[] Palette = { Color.FromArgb(99, 159, 226), Color.FromArgb(111, 194, 166),
            Color.FromArgb(206, 157, 218), Color.FromArgb(233, 183, 104) };
        internal static readonly Color Other = Color.FromArgb(107, 121, 140), Residual = Color.FromArgb(73, 81, 94);
        string[] leaders = new string[0];
        ChartFrame[] snapshot = new ChartFrame[0];
        bool paletteDirty;
        internal ChartFrame[] Frames { get { return snapshot ?? (snapshot = frames.ToArray()); } }
        internal string[] Leaders { get { UpdatePalette(); return leaders; } }

        internal void Clear() { frames.Clear(); totals.Clear(); colors.Clear(); snapshot = new ChartFrame[0]; leaders = new string[0]; paletteDirty = false; }

        internal void Add(Snapshot s)
        {
            var f = new ChartFrame { Time = Overlay.Stamp(s.updatedAt), Cpu = s.cpuNow,
                Memory = 100 * s.memUsedGB / s.memTotalGB, Residual = s.unattributedCpu };
            foreach (var g in s.groups)
            {
                f.Groups += g.cpu;
                if (g.cpu < 0.01) continue;
                f.Values[g.label] = g.cpu;
                double sum; totals.TryGetValue(g.label, out sum);
                totals[g.label] = sum + g.cpu;
            }
            frames.Enqueue(f);
            var cutoff = f.Time.AddMinutes(-10);
            while (frames.Count > 121 || frames.Peek().Time < cutoff)
            {
                foreach (var pair in frames.Dequeue().Values)
                {
                    double sum = totals[pair.Key] - pair.Value;
                    if (sum < 0.000001) totals.Remove(pair.Key);
                    else totals[pair.Key] = sum;
                }
            }
            snapshot = null; paletteDirty = true;
        }

        void UpdatePalette()
        {
            if (!paletteDirty) return;
            // Keep assigned colours and stack order stable while a group remains in the legend.
            var top = totals.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(4).Select(p => p.Key).ToArray();
            foreach (var gone in colors.Keys.Except(top, StringComparer.OrdinalIgnoreCase).ToArray()) colors.Remove(gone);
            foreach (var name in top)
                if (!colors.ContainsKey(name)) colors[name] = Palette.First(c => !colors.ContainsValue(c));
            leaders = top.OrderBy(n => Array.IndexOf(Palette, colors[n])).ToArray();
            paletteDirty = false;
        }

        internal Color GroupColor(string name)
        {
            UpdatePalette();
            Color color;
            return colors.TryGetValue(name, out color) ? color : Other;
        }

        internal static float HeightAt(RectangleF plot, double percent)
        {
            return plot.Bottom - (float)Math.Max(0, Math.Min(100, percent)) / 100 * plot.Height;
        }

        internal int Window(int maximum)
        {
            var f = Frames;
            return f.Length == 0 ? 30 : Math.Max(30, Math.Min(maximum, (int)Math.Ceiling((f[f.Length-1].Time - f[0].Time).TotalSeconds)));
        }

        internal static string Duration(int seconds)
        {
            if (seconds < 60) return seconds + "초";
            return (seconds / 60) + "분" + (seconds % 60 == 0 ? "" : " " + seconds % 60 + "초");
        }

        float X(RectangleF plot, ChartFrame frame, int seconds)
        {
            return plot.Right - plot.Width * (float)((Frames[Frames.Length - 1].Time - frame.Time).TotalSeconds / seconds);
        }

        internal void DrawArea(Graphics g, RectangleF plot, string group, bool compact, Color color)
        {
            if (Frames.Length == 0) return;
            int seconds = Window(compact ? 180 : 600);
            var start = Frames[Frames.Length - 1].Time.AddSeconds(-seconds);
            var samples = compact ? Frames.Where(f => f.Time >= start).ToArray() : Frames;
            double max = compact ? 100 : Math.Max(10, samples.Max(f => f.Value(group)));
            var line = samples.Select(f => new PointF(X(plot, f, seconds),
                HeightAt(plot, 100 * (compact ? f.Cpu : f.Value(group)) / max))).ToArray();
            using (var background = new SolidBrush(Color.FromArgb(37, 46, 57))) g.FillRectangle(background, plot);
            if (line.Length > 1)
            {
                using (var path = new GraphicsPath())
                using (var fill = new SolidBrush(Color.FromArgb(compact ? 85 : 160, color)))
                {
                    path.AddLines(line);
                    path.AddLine(line[line.Length-1].X, plot.Bottom, line[0].X, plot.Bottom);
                    path.CloseFigure(); g.FillPath(fill, path);
                }
                using (var pen = new Pen(color, compact ? 1.6f : 1f)) g.DrawLines(pen, line);
            }
            var end = line[line.Length - 1];
            using (var dot = new SolidBrush(color)) g.FillEllipse(dot, end.X - 1.7f, end.Y - 1.7f, 3.4f, 3.4f);
        }

        internal void DrawStack(Graphics g, RectangleF plot)
        {
            if (Frames.Length == 0) return;
            int n = Frames.Length;
            int seconds = Window(600);
            var bottom = new double[n];
            using (var background = new SolidBrush(Color.FromArgb(34, 42, 53))) g.FillRectangle(background, plot);
            for (int layer = 0; layer < Leaders.Length + 2; layer++)
            {
                var polygon = new PointF[n * 2];
                bool present = false;
                for (int i = 0; i < n; i++)
                {
                    var f = Frames[i];
                    double value = layer < Leaders.Length ? f.Value(Leaders[layer]) :
                        layer == Leaders.Length ? Math.Max(0, f.Groups - bottom[i]) : f.Residual;
                    float x = X(plot, f, seconds);
                    polygon[2 * n - 1 - i] = new PointF(x, HeightAt(plot, bottom[i]));
                    bottom[i] += value; present |= value >= 0.01;
                    polygon[i] = new PointF(x, HeightAt(plot, bottom[i]));
                }
                if (!present) continue;
                var color = layer < Leaders.Length ? GroupColor(Leaders[layer]) : layer == Leaders.Length ? Other : Residual;
                using (var brush = new SolidBrush(color))
                {
                    if (n > 1) g.FillPolygon(brush, polygon);
                    else g.FillRectangle(brush, plot.Right - 2, polygon[0].Y, 2, polygon[1].Y - polygon[0].Y);
                }
            }
            foreach (int boundary in new[] { 55, 80, 100 })
            {
                Color color = boundary == 55 ? Color.SandyBrown : boundary == 80 ? Color.LightCoral : Overlay.Muted;
                using (var pen = new Pen(Color.FromArgb(175, color), 0.8f) { DashStyle = DashStyle.Dash })
                    g.DrawLine(pen, plot.Left, HeightAt(plot, boundary), plot.Right, HeightAt(plot, boundary));
            }
            var memory = Frames.Select(f => new PointF(X(plot, f, seconds), HeightAt(plot, f.Memory))).ToArray();
            using (var pen = new Pen(Overlay.Ink, 1.6f))
            {
                if (n > 1) g.DrawLines(pen, memory);
                g.DrawLine(pen, plot.Right - 2, memory[n-1].Y, plot.Right, memory[n-1].Y);
            }
        }
    }
}
