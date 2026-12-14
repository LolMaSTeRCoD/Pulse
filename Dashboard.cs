using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MiniMonitor
{
    internal sealed class History
    {
        internal const int Seconds = 30;
        internal struct Sample
        {
            internal double Time, Value;
        }

        internal readonly Queue<Sample> Points = new Queue<Sample>();
        internal double? Current;
        internal double? Average;
        private double sum;

        internal void Add(double time, double? value, bool fresh = true)
        {
            Current = value;
            while (Points.Count > 0 && time - Points.Peek().Time >= Seconds)
                sum -= Points.Dequeue().Value;
            if (fresh && value.HasValue)
            {
                Points.Enqueue(new Sample { Time = time, Value = value.Value });
                sum += value.Value;
            }
            Average = Points.Count == 0 ? (double?)null : sum / Points.Count;
        }
    }

    internal sealed class Dashboard : IDisposable
    {
        internal const int Width = 236, Height = 116;
        internal const int Header = 25, RowHeight = 29;
        internal const int CellWidth = 84, MiniHeight = 32, MiniWidth = 3 * CellWidth + 32;
        internal static readonly Rectangle Menu = new Rectangle(Width - 34, 0, 34, Header);
        internal static readonly Rectangle Toggle = new Rectangle(Width - 62, 0, 28, Header);
        internal static readonly Rectangle Expand = new Rectangle(3 * CellWidth, 0, 32, MiniHeight);
        private readonly Preferences prefs;
        private readonly History[] series = { new History(), new History(), new History() };
        private readonly string[] labels = { "CPU", "GPU", "ОЗУ" };
        private readonly Font small = new Font("Segoe UI", 11.5f, GraphicsUnit.Pixel);
        private readonly Font label = new Font("Segoe UI Semibold", 13f, GraphicsUnit.Pixel);
        private readonly Font number = new Font("Segoe UI Semibold", 16.5f, GraphicsUnit.Pixel);
        private readonly Font compact = new Font("Segoe UI Semibold", 15f, GraphicsUnit.Pixel);
        private readonly Font mean = new Font("Segoe UI", 13f, GraphicsUnit.Pixel);
        private static readonly Color Soft = Color.FromArgb(201, 215, 230);
        private static readonly Color Divider = Color.FromArgb(45, 58, 72);
        private double now;
        private string lastGpu, gpuDetails, cpuLabel;
        private CoreData lastCpu;
        private double cpuStamp;
        private HardwareInfo hardware;
        internal bool Connecting { get; set; }
        internal string CpuStatus { get; set; }

        internal int? Limit { get; private set; }
        internal string CpuName { get; private set; }
        internal string GpuName { get; private set; }
        internal string Memory { get; private set; }
        internal bool HasCpu { get { return series[0].Current.HasValue; } }

        internal Dashboard(Preferences options) { prefs = options; }

        internal Size PanelSize
        {
            get { return prefs.Mini ? new Size(MiniWidth, MiniHeight) : new Size(Width, Height); }
        }

        internal int SensorAt(Point point)
        {
            if (!new Rectangle(Point.Empty, PanelSize).Contains(point)) return -1;
            if (prefs.Mini) return Expand.Contains(point) ? -1 : point.X / CellWidth;
            if (point.Y < Header || point.Y >= Header + RowHeight * 3) return -1;
            return (point.Y - Header) / RowHeight;
        }

        internal void SetHardware(HardwareInfo detected)
        {
            hardware = detected;
            if (!string.IsNullOrEmpty(hardware.CpuModel)) CpuName = hardware.CpuModel;
            if (string.IsNullOrEmpty(GpuName)) GpuName = hardware.GpuModels;
        }

        internal void Update(Readings readings, double time)
        {
            now = time;
            if (readings.Cpu != null)
            {
                Limit = readings.Cpu.TjMax;
                cpuLabel = readings.Cpu.Label;
                if (string.IsNullOrWhiteSpace(CpuName)) CpuName = readings.Cpu.Model;
            }
            if (readings.Gpu.HasValue)
            {
                if (lastGpu != readings.GpuName) series[1] = new History();
                lastGpu = readings.GpuName;
            }
            if (!string.IsNullOrWhiteSpace(readings.GpuName))
                GpuName = readings.Gpu.HasValue || hardware == null || string.IsNullOrEmpty(hardware.GpuModels)
                    ? readings.GpuName : hardware.GpuModels;
            gpuDetails = readings.GpuDetails;
            Memory = readings.RamDetail;
            bool newCpu = readings.Cpu != lastCpu;
            if (newCpu) cpuStamp = time;
            lastCpu = readings.Cpu;
            series[0].Add(time, lastCpu == null ? null : lastCpu.Hottest, newCpu);
            series[1].Add(time, readings.Gpu);
            series[2].Add(time, readings.Ram);
        }

        private static string Value(int row, double? v)
        {
            if (!v.HasValue) return "—";
            return Math.Round(v.Value, MidpointRounding.AwayFromZero) + (row == 2 ? "%" : "°C");
        }

        internal string TrayText()
        {
            return "CPU " + Value(0, series[0].Current) + "    GPU " + Value(1, series[1].Current)
                + "    ОЗУ " + Value(2, series[2].Current);
        }

        internal string Hint(int row)
        {
            var lines = new List<string>();
            if (row == 0)
            {
                lines.Add(string.IsNullOrEmpty(CpuName) ? "Процессор" : CpuName);
                if (hardware != null) lines.Add(hardware.CpuDetails);
                if (HasCpu)
                {
                    lines.Add(cpuLabel);
                    if (now - cpuStamp >= 2)
                        lines.Add("Последний замер " + (int)(now - cpuStamp) + " с назад");
                }
                else
                {
                    lines.Add(CpuStatus);
                    if (!Connecting) lines.Add("ПКМ → Подключить CPU");
                }
            }
            else if (row == 1)
            {
                lines.Add(string.IsNullOrEmpty(GpuName) ? "Видеокарта" : GpuName);
                if (hardware != null) lines.Add(hardware.GpuDetails(GpuName));
                lines.Add(gpuDetails ?? "Ожидание данных видеокарты");
            }
            else if (row == 2)
            {
                lines.Add("Оперативная память");
                if (hardware != null) lines.Add(hardware.MemoryDetails);
                lines.Add(Memory);
            }
            else return "";
            if (series[row].Current.HasValue)
            {
                string unit = row == 2 ? "%" : " °C";
                lines.Add("Подсветка от " + prefs.Threshold(row, Limit, false) + " и " +
                    prefs.Threshold(row, Limit, true) + unit);
            }
            lines.RemoveAll(string.IsNullOrWhiteSpace);
            return string.Join("\n", lines);
        }

        internal static GraphicsPath Outline(RectangleF box, float r)
        {
            var path = new GraphicsPath();
            float d = 2 * r;
            path.AddArc(box.Left, box.Top, d, d, 180, 90);
            path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
            path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
            path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void Text(Graphics g, string text, Font font, Color c, float x, float y, StringAlignment align)
        {
            using (var brush = new SolidBrush(c))
            using (var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, brush, x, y, format);
        }

        internal void Draw(Graphics g, float scale, bool hoverMenu, bool hoverToggle)
        {
            g.Clear(Color.Transparent);
            g.ScaleTransform(scale, scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var background = new SolidBrush(Color.FromArgb(prefs.OpacityPercent * 255 / 100, 13, 20, 29)))
            using (var edge = new Pen(Color.FromArgb(140, 79, 96, 115)))
            using (var frame = Outline(new RectangleF(.5f, .5f, PanelSize.Width - 1, PanelSize.Height - 1), 10))
            {
                g.FillPath(background, frame);
                g.DrawPath(edge, frame);
            }
            DrawToggle(g, hoverToggle);
            if (prefs.Mini) DrawMini(g);
            else DrawFull(g, hoverMenu);
            g.ResetTransform();
        }

        private void DrawToggle(Graphics g, bool hover)
        {
            Rectangle button = prefs.Mini ? Expand : Toggle;
            int x = button.Left + button.Width / 2;
            int y = button.Height / 2;
            int dy = prefs.Mini ? 2 : -2;
            if (hover)
            {
                using (var fill = new SolidBrush(Color.FromArgb(48, Color.White)))
                using (var path = Outline(new Rectangle(x - 11, y - 9, 22, 18), 5))
                    g.FillPath(fill, path);
            }
            using (var pen = new Pen(hover ? Color.White : Soft, 1.7f) { LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new Point(x - 5, y - dy), new Point(x, y + dy), new Point(x + 5, y - dy) });
        }

        private int ColorIndex(int row)
        {
            double? value = series[row].Current;
            if (value.HasValue) value = Math.Round(value.Value, MidpointRounding.AwayFromZero);
            return prefs.ColorIndex(row, value, Limit);
        }

        private string CurrentValue(int row)
        {
            return row == 0 && Connecting && !HasCpu ? "…" : Value(row, series[row].Current);
        }

        private void DrawMini(Graphics g)
        {
            const int y = MiniHeight / 2;
            using (var divider = new Pen(Color.FromArgb(95, 145, 162, 184)))
            {
                for (int row = 0; row < 3; row++)
                {
                    int x = row * CellWidth;
                    int index = ColorIndex(row);
                    Color tint = series[row].Current.HasValue ? prefs.Colors[index] : Soft;
                    if (index > 2)
                    {
                        using (var fill = new SolidBrush(Color.FromArgb(44, tint)))
                        using (var path = Outline(new Rectangle(x + 3, 4, CellWidth - 6, MiniHeight - 8), 6))
                            g.FillPath(fill, path);
                    }
                    Text(g, labels[row], small, Soft, x + 21, y, StringAlignment.Center);
                    Text(g, CurrentValue(row), compact, tint, x + 56, y, StringAlignment.Center);
                    g.DrawLine(divider, x + CellWidth, 8, x + CellWidth, MiniHeight - 8);
                }
            }
        }

        private void DrawFull(Graphics g, bool hover)
        {
            using (var brush = new SolidBrush(Color.FromArgb(119, 139, 161)))
            {
                for (int i = 0; i < 5; i++)
                    for (int j = 0; j < 2; j++)
                        g.FillEllipse(brush, 13 + i * 5, 9 + j * 5, 2.4f, 2.4f);
            }
            Text(g, "Сейчас", small, Soft, 89, 13, StringAlignment.Center);
            Text(g, "Ср. " + History.Seconds + " с", small, Soft, 143, 13, StringAlignment.Center);
            using (var brush = new SolidBrush(hover ? Color.White : Soft))
                for (int i = 0; i < 3; i++)
                    g.FillEllipse(brush, Width - 25 + i * 6, 11, 3.4f, 3.4f);
            using (var divider = new Pen(Divider))
                g.DrawLine(divider, 10, Header - 1, Width - 10, Header - 1);
            for (int row = 0; row < 3; row++)
            {
                int y = Header + 15 + row * RowHeight;
                History history = series[row];
                int index = ColorIndex(row);
                Color tint = prefs.Colors[index];
                if (index > 2)
                {
                    using (var fill = new SolidBrush(Color.FromArgb(34, tint)))
                    using (var path = Outline(new RectangleF(5, y - 13, Width - 10, 26), 6))
                        g.FillPath(fill, path);
                }
                g.TranslateTransform(-5, 0);
                Icon(g, row, y, history.Current.HasValue ? tint : Soft);
                g.TranslateTransform(5, 0);
                Text(g, labels[row], label, Color.FromArgb(240, 245, 250), 30, y, StringAlignment.Near);
                Text(g, CurrentValue(row), number, history.Current.HasValue ? tint : Soft, 89, y, StringAlignment.Center);
                Text(g, Value(row, history.Average), mean, Soft, 143, y, StringAlignment.Center);
                Chart(g, history, y, tint);
            }
        }

        private static void Icon(Graphics g, int row, int y, Color tint)
        {
            using (var p = new Pen(tint, 1.45f) { LineJoin = LineJoin.Round })
            {
                if (row == 0)
                {
                    g.DrawRectangle(p, 17, y - 6, 12, 12);
                    g.DrawRectangle(p, 21, y - 2, 4, 4);
                    for (int i = -3; i <= 3; i += 3)
                    {
                        g.DrawLine(p, 23 + i, y - 8, 23 + i, y - 6);
                        g.DrawLine(p, 23 + i, y + 6, 23 + i, y + 8);
                        g.DrawLine(p, 15, y + i, 17, y + i);
                        g.DrawLine(p, 29, y + i, 31, y + i);
                    }
                }
                else if (row == 1)
                {
                    g.DrawRectangle(p, 15, y - 5, 16, 10);
                    g.DrawEllipse(p, 18, y - 2.5f, 5, 5);
                    g.DrawLine(p, 26, y - 2, 28, y - 2);
                    g.DrawLine(p, 26, y + 1, 28, y + 1);
                    g.DrawLine(p, 18, y + 7, 25, y + 7);
                }
                else
                {
                    g.DrawRectangle(p, 15, y - 5, 16, 9);
                    for (int i = 18; i < 30; i += 5)
                    {
                        g.DrawLine(p, i, y - 2, i, y + 1);
                        g.DrawLine(p, i, y + 4, i, y + 7);
                    }
                }
            }
        }

        private void Chart(Graphics g, History history, int y, Color tint)
        {
            if (!history.Current.HasValue) return;
            double min = history.Current.Value, max = min;
            foreach (History.Sample s in history.Points)
            {
                min = Math.Min(min, s.Value);
                max = Math.Max(max, s.Value);
            }
            double span = Math.Max(10, max - min);
            double mid = (max + min) / 2;
            double previousTime = double.NegativeInfinity;
            PointF previous = PointF.Empty;
            using (var pen = new Pen(Color.FromArgb(185, tint), 1.5f))
            using (var fill = new SolidBrush(tint))
            using (var axis = new Pen(Divider))
            {
                const int end = Width - 14, chartWidth = 47;
                g.DrawLine(axis, end - chartWidth, y, end, y);
                foreach (History.Sample s in history.Points)
                {
                    float x = end - (float)(now - s.Time) * chartWidth / History.Seconds;
                    var next = new PointF(x, y - (float)((s.Value - mid) * 16 / span));
                    if (s.Time - previousTime < 1.8) g.DrawLine(pen, previous, next);
                    previous = next;
                    previousTime = s.Time;
                }
                g.FillEllipse(fill, previous.X - 2.2f, previous.Y - 2.2f, 4.4f, 4.4f);
            }
        }

        public void Dispose()
        {
            small.Dispose();
            label.Dispose();
            number.Dispose();
            compact.Dispose();
            mean.Dispose();
        }
    }
}
