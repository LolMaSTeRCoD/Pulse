using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Pulse")]
[assembly: AssemblyProduct("Pulse")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace MiniMonitor
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--cpu-reader")
            {
                Environment.ExitCode = CpuProbe.Run(args);
                return;
            }
            bool first;
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MiniMonitor.Show.v1", out first))
            {
                if (!first)
                {
                    wake.Set();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var overlay = new MonitorForm(wake)) Application.Run(overlay);
            }
        }
    }

    internal sealed class MonitorForm : Form
    {
        private const int ExtendedStyle = -20, Transparent = 0x20, Layered = 0x80000;
        private const int ToolWindow = 0x80, NoActivate = 0x08000000;
        private const int MouseActivate = 0x21, DisplayChange = 0x7e;
        private readonly Preferences prefs = Preferences.Load();
        private readonly Dashboard board;
        private readonly Bitmap frame;
        private bool perPixel = true;
        private readonly EventWaitHandle wake;
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly CpuConnection cpu;
        private readonly SensorTip hint = new SensorTip();
        private readonly System.Windows.Forms.Timer hoverDelay = new System.Windows.Forms.Timer { Interval = 280 };
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly ManualResetEvent stopSampling = new ManualResetEvent(false);
        private Thread sampler;
        private IntPtr foreground;
        private readonly float scale;
        private bool hovering, passThrough, dragging, manualConnect;
        private volatile bool closing;
        private double lastReading;
        private int hintRow = -2;
        private Point offset;
        private SettingsDialog settings;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        internal MonitorForm(EventWaitHandle showRequest)
        {
            wake = showRequest;
            board = new Dashboard(prefs);
            cpu = new CpuConnection(error => Post(delegate
            {
                if (closing) return;
                board.Connecting = false;
                board.CpuStatus = error;
                RefreshFrame();
                if (manualConnect)
                    MessageBox.Show(this, error, "Pulse · Подключение CPU", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else tray.ShowBalloonTip(4500, "Pulse · Датчик CPU", error, ToolTipIcon.Info);
                manualConnect = false;
            }));
            Text = "Пульс • Температуры и память";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = TopMost = true;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(17, 24, 33);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            ClientSize = new Size((int)Math.Round(Dashboard.Width * scale), (int)Math.Round(Dashboard.Height * scale));
            frame = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = Clamp(prefs.Position ?? new Point(area.Right - Width - 20, area.Top + 56));

            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            tray = new NotifyIcon { Icon = Icon, Text = "Пульс", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += delegate(object sender, MouseEventArgs args)
            {
                if (args.Button == MouseButtons.Left) Reveal();
            };
            BuildMenu();
            hoverDelay.Tick += delegate
            {
                hoverDelay.Stop();
                ShowHint();
            };
            VisibleChanged += delegate { if (!Visible) HideHint(); };
            timer.Tick += delegate
            {
                if (wake.WaitOne(0)) Reveal();
                IntPtr current = GetForegroundWindow();
                if (current != foreground && Visible && settings == null && !menu.Visible)
                {
                    foreground = current;
                    RaiseWithoutFocus();
                }
                double time = clock.Elapsed.TotalSeconds;
                if (time - lastReading > 4 && lastReading > 0)
                {
                    board.Update(new Readings(), time);
                    tray.Text = board.TrayText();
                    RefreshFrame();
                }
            };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= ToolWindow | NoActivate | Layered;
                if (passThrough) cp.ExStyle |= Transparent;
                return cp;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == MouseActivate)
            {
                message.Result = (IntPtr)3; // MA_NOACTIVATE keeps the foreground game focused.
                return;
            }
            base.WndProc(ref message);
            if (message.Msg == DisplayChange && !closing) Location = Clamp(Location);
        }

        private Point Clamp(Point location)
        {
            Rectangle area = Screen.FromRectangle(new Rectangle(location, Size)).WorkingArea;
            return new Point(Math.Max(area.Left, Math.Min(location.X, area.Right - Width)),
                             Math.Max(area.Top, Math.Min(location.Y, area.Bottom - Height)));
        }

        private void Reveal()
        {
            if (settings != null) { settings.Activate(); return; }
            SetPassThrough(false);
            Location = Clamp(Location);
            if (!Visible) Show();
            RefreshFrame();
            RaiseWithoutFocus();
        }

        private void RaiseWithoutFocus()
        {
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13); // TOPMOST, keep position, size and focus
        }

        private void SetPassThrough(bool enabled)
        {
            passThrough = enabled;
            int style = GetWindowLong(Handle, ExtendedStyle);
            int updated = enabled ? style | Transparent | Layered : style & ~Transparent;
            if (updated != style) SetWindowLong(Handle, ExtendedStyle, updated);
            if (enabled)
            {
                HideHint();
                tray.ShowBalloonTip(2500, "Клики проходят сквозь табло",
                    "Нажмите значок «Пульс» возле часов, чтобы снова перетаскивать табло.", ToolTipIcon.Info);
            }
        }

        private void BuildMenu()
        {
            menu.ShowImageMargin = false;
            menu.ShowCheckMargin = true;
            var configure = menu.Items.Add("Цвета и пороги…", null, delegate { Configure(); });
            var connect = menu.Items.Add("Подключить CPU", null, delegate
            {
                Reveal();
                manualConnect = true;
                cpu.Connect();
                board.Connecting = cpu.Pending;
                RefreshFrame();
            });
            menu.Items.Add(new ToolStripSeparator());
            var transparent = new ToolStripMenuItem("Пропускать клики");
            transparent.Click += delegate { SetPassThrough(!passThrough); };
            menu.Items.Add(transparent);
            var toggle = menu.Items.Add("Скрыть табло", null, delegate { if (Visible) Hide(); else Reveal(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход из «Пульса»", null, delegate { Close(); });
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs args)
            {
                args.Cancel = settings != null;
                HideHint();
                configure.Enabled = !args.Cancel;
                connect.Visible = !board.HasCpu;
                connect.Enabled = !cpu.Pending;
                connect.Text = cpu.Pending ? "Подключение CPU…" : "Подключить CPU";
                transparent.Checked = passThrough;
                transparent.Enabled = Visible;
                toggle.Text = Visible ? "Скрыть табло" : "Показать табло";
            };
        }

        private void Configure()
        {
            if (settings != null) return;
            using (settings = new SettingsDialog(prefs, board.Limit, board.CpuName, board.GpuName))
            {
                settings.StartPosition = FormStartPosition.CenterScreen;
                if (settings.ShowDialog(this) == DialogResult.OK)
                {
                    if (!perPixel) Opacity = Math.Min(.999, prefs.OpacityPercent / 100.0);
                    Save();
                    RefreshFrame();
                }
            }
            settings = null;
        }

        private void Save()
        {
            prefs.Position = Location;
            if (!prefs.Save()) tray.ShowBalloonTip(3000, "Пульс", "Не удалось сохранить настройки.", ToolTipIcon.Warning);
        }

        protected override void OnShown(EventArgs args)
        {
            base.OnShown(args);
            RefreshFrame();
            timer.Start();
            sampler = new Thread(SampleLoop) { IsBackground = true, Name = "Sensor sampling" };
            sampler.Start();
            cpu.Connect();
            ThreadPool.QueueUserWorkItem(delegate
            {
                HardwareInfo hardware = HardwareInfo.Detect();
                Post(delegate
                {
                    board.SetHardware(hardware);
                    if (hint.Visible) ShowHint();
                });
            });
        }

        private void Post(Action action)
        {
            if (closing) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { if (!closing) throw; }
        }

        private void SampleLoop()
        {
            using (var gpu = new GpuSensor())
            {
                while (!closing)
                {
                    double stamp = clock.Elapsed.TotalSeconds;
                    Readings data = Readings.Poll(gpu, cpu.Latest);
                    Post(delegate
                    {
                        if (closing || clock.Elapsed.TotalSeconds - stamp > 3) return;
                        lastReading = stamp;
                        board.Connecting = cpu.Pending;
                        board.CpuStatus = cpu.Detail;
                        board.Update(data, stamp);
                        if (board.HasCpu) manualConnect = false;
                        tray.Text = board.TrayText();
                        if (Visible) RefreshFrame();
                        if (hint.Visible) ShowHint();
                    });
                    int delay = (int)(1000 - (clock.Elapsed.TotalSeconds - stamp) * 1000);
                    if (stopSampling.WaitOne(Math.Max(100, delay))) break;
                }
            }
        }

        private void RefreshFrame()
        {
            if (!Visible || closing) return;
            using (var g = Graphics.FromImage(frame)) board.Draw(g, scale, hovering);
            if (perPixel && LayeredPanel.Present(Handle, frame)) return;
            if (perPixel)
            {
                // Classic compositing fallback for sessions that reject layered bitmaps.
                perPixel = false;
                Opacity = Math.Min(.999, prefs.OpacityPercent / 100.0);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            if (frame != null) args.Graphics.DrawImageUnscaled(frame, 0, 0);
        }

        private bool InMenu(Point p)
        {
            return Dashboard.Menu.Contains((int)(p.X / scale), (int)(p.Y / scale));
        }

        private void HideHint()
        {
            hoverDelay.Stop();
            hintRow = -2;
            hint.Hide();
        }

        private void ShowHint()
        {
            if (hintRow < 0 || hintRow > 2 || passThrough || dragging || !Visible ||
                menu.Visible || settings != null || !Bounds.Contains(Cursor.Position)) return;
            hint.ShowFor(this, hintRow, scale, board.Hint(hintRow), prefs.Colors[hintRow]);
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            HideHint();
            if (args.Button != MouseButtons.Left || InMenu(args.Location)) return;
            offset = args.Location;
            dragging = Capture = true;
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            if (dragging && Capture)
            {
                Point pointer = PointToScreen(args.Location);
                Location = new Point(pointer.X - offset.X, pointer.Y - offset.Y);
                return;
            }
            bool inside = InMenu(args.Location);
            if (hovering != inside) { hovering = inside; RefreshFrame(); }
            Cursor = inside ? Cursors.Hand : Cursors.SizeAll;
            int row = (int)Math.Floor((args.Y / scale - Dashboard.Header) / Dashboard.RowHeight);
            if (row != hintRow)
            {
                bool active = hint.Visible;
                HideHint();
                hintRow = row;
                if (active) ShowHint();
                else if (row >= 0 && row < 3) hoverDelay.Start();
            }
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            base.OnMouseLeave(args);
            HideHint();
            if (hovering) { hovering = false; RefreshFrame(); }
        }

        protected override void OnMouseCaptureChanged(EventArgs args)
        {
            base.OnMouseCaptureChanged(args);
            if (dragging && !Capture)
            {
                dragging = false;
                Location = Clamp(Location);
                if (!closing) Save();
            }
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            base.OnMouseUp(args);
            if (dragging)
            {
                Capture = false;
                return;
            }
            if (args.Button == MouseButtons.Right || (args.Button == MouseButtons.Left && InMenu(args.Location)))
            {
                HideHint();
                menu.Show(this, args.Location);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closing)
            {
                closing = true;
                cpu.Dispose();
                stopSampling.Set();
                if (sampler == null || sampler.Join(350)) stopSampling.Dispose();
                timer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                hoverDelay.Dispose();
                hint.Dispose();
                frame.Dispose();
                board.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
