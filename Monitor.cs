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
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyFileVersion("1.4.0.0")]

namespace MiniMonitor
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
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
        private Bitmap frame;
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
        private bool hoverMenu, hoverToggle, pressedToggle, passThrough, dragging, manualConnect;
        private volatile bool closing;
        private double lastReading;
        private int hintRow = -2;
        private Point offset, dragStart;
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
                else if (!cpu.NeedsSetup || !prefs.SetupTipShown)
                {
                    tray.ShowBalloonTip(4500, "Pulse · Датчик CPU", error, ToolTipIcon.Info);
                    if (cpu.NeedsSetup)
                    {
                        prefs.SetupTipShown = true;
                        prefs.Save();
                    }
                }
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
            ApplyLayout();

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
            if (message.Msg == DisplayChange && !closing && frame != null) ApplyLayout();
        }

        private void ApplyLayout()
        {
            Size logical = board.PanelSize;
            Size pixels = new Size((int)Math.Round(logical.Width * scale), (int)Math.Round(logical.Height * scale));
            if (frame == null || frame.Size != pixels)
            {
                var old = frame;
                frame = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format32bppPArgb);
                if (old != null) old.Dispose();
            }
            Point? saved = prefs.Mini ? prefs.MiniPosition ?? prefs.Position : prefs.Position;
            var screen = saved.HasValue ? Screen.FromPoint(saved.Value) : Screen.PrimaryScreen;
            Rectangle area = screen.WorkingArea;
            Point position = saved ?? new Point(area.Right - pixels.Width - 20, area.Top + 56);
            if (prefs.Mini && prefs.Anchor != MiniAnchor.Free)
            {
                int inset = (int)Math.Round(10 * scale);
                int x = prefs.Anchor == MiniAnchor.Left ? area.Left + inset : area.Right - pixels.Width - inset;
                position = new Point(x, area.Top + inset);
            }
            Bounds = new Rectangle(ClampToArea(position, pixels, area), pixels);
            RefreshFrame();
        }

        private void ChangeView(bool mini, MiniAnchor? corner = null)
        {
            HideHint();
            hoverMenu = hoverToggle = pressedToggle = false;
            if (!prefs.Mini) prefs.Position = Location;
            if (corner.HasValue)
            {
                prefs.Anchor = corner.Value;
                prefs.MiniPosition = Location;
            }
            prefs.Mini = mini;
            ApplyLayout();
            if (!Visible) Show();
            RefreshFrame();
            Save();
        }

        private Point Clamp(Point location)
        {
            return ClampToArea(location, Size, Screen.FromRectangle(new Rectangle(location, Size)).WorkingArea);
        }

        private static Point ClampToArea(Point location, Size size, Rectangle area)
        {
            return new Point(Math.Max(area.Left, Math.Min(location.X, area.Right - size.Width)),
                             Math.Max(area.Top, Math.Min(location.Y, area.Bottom - size.Height)));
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
            var mini = new ToolStripMenuItem("Мини-вид");
            mini.Click += delegate { ChangeView(!prefs.Mini); };
            var corners = new ToolStripMenuItem("Угол мини-окна");
            var left = new ToolStripMenuItem("Слева вверху", null, delegate { ChangeView(true, MiniAnchor.Left); });
            var right = new ToolStripMenuItem("Справа вверху", null, delegate { ChangeView(true, MiniAnchor.Right); });
            corners.DropDownItems.Add(left);
            corners.DropDownItems.Add(right);
            menu.Items.Add(mini);
            menu.Items.Add(corners);
            menu.Items.Add(new ToolStripSeparator());
            var configure = menu.Items.Add("Цвета и пороги…", null, delegate { Configure(); });
            var connect = menu.Items.Add("Подключить CPU", null, delegate
            {
                Reveal();
                manualConnect = true;
                cpu.Connect(cpu.NeedsSetup);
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
                mini.Checked = prefs.Mini;
                left.Checked = prefs.Mini && prefs.Anchor == MiniAnchor.Left;
                right.Checked = prefs.Mini && prefs.Anchor == MiniAnchor.Right;
                configure.Enabled = !args.Cancel;
                connect.Visible = !board.HasCpu;
                connect.Enabled = !cpu.Pending;
                connect.Text = cpu.Pending ? "Подключение CPU…" :
                    cpu.NeedsSetup ? "Подключить CPU (один раз)…" : "Подключить CPU";
                connect.ToolTipText = cpu.NeedsSetup
                    ? "Установить службу Pulse CPU для этого компьютера. Windows запросит подтверждение администратора."
                    : "Повторить опрос датчика процессора";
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
            if (prefs.Mini) prefs.MiniPosition = Location;
            else prefs.Position = Location;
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
            using (var g = Graphics.FromImage(frame)) board.Draw(g, scale, hoverMenu, hoverToggle);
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

        private Point Logical(Point p)
        {
            return new Point((int)(p.X / scale), (int)(p.Y / scale));
        }

        private bool InMenu(Point p) { return !prefs.Mini && Dashboard.Menu.Contains(Logical(p)); }
        private bool InToggle(Point p) { return (prefs.Mini ? Dashboard.Expand : Dashboard.Toggle).Contains(Logical(p)); }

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
            hint.ShowFor(this, hintRow, scale, board.Hint(hintRow), prefs.Colors[hintRow], prefs.Mini);
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            HideHint();
            pressedToggle = args.Button == MouseButtons.Left && InToggle(args.Location);
            if (args.Button != MouseButtons.Left || pressedToggle || InMenu(args.Location)) return;
            dragStart = Location;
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
            bool overMenu = InMenu(args.Location);
            bool overToggle = InToggle(args.Location);
            if (hoverMenu != overMenu || hoverToggle != overToggle)
            {
                hoverMenu = overMenu;
                hoverToggle = overToggle;
                RefreshFrame();
            }
            Cursor = overMenu || overToggle ? Cursors.Hand : Cursors.SizeAll;
            int row = board.SensorAt(Logical(args.Location));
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
            if (hoverMenu || hoverToggle) { hoverMenu = hoverToggle = false; RefreshFrame(); }
        }

        protected override void OnMouseCaptureChanged(EventArgs args)
        {
            base.OnMouseCaptureChanged(args);
            if (dragging && !Capture)
            {
                dragging = false;
                Location = Clamp(Location);
                if (!closing && Location != dragStart)
                {
                    if (prefs.Mini) prefs.Anchor = MiniAnchor.Free;
                    Save();
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs args)
        {
            base.OnMouseUp(args);
            if (pressedToggle && args.Button == MouseButtons.Left)
            {
                pressedToggle = false;
                if (InToggle(args.Location)) ChangeView(!prefs.Mini);
                return;
            }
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
