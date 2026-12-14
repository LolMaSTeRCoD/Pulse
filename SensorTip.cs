using System;
using System.Drawing;
using System.Windows.Forms;

namespace MiniMonitor
{
    internal sealed class SensorTip : Form
    {
        private readonly Label title = new Label();
        private readonly Label body = new Label();
        private readonly Font heading = new Font("Segoe UI Semibold", 10f);
        private readonly Font text = new Font("Segoe UI", 9.5f);

        internal SensorTip()
        {
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.FromArgb(17, 24, 33);
            title.Font = heading;
            body.Font = text;
            body.ForeColor = Color.FromArgb(225, 235, 245);
            title.AutoSize = body.AutoSize = true;
            title.UseMnemonic = body.UseMnemonic = false;
            Controls.AddRange(new Control[] { title, body });
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW
                return cp;
            }
        }

        internal void ShowFor(Form panel, int row, float scale, string content, Color accent, bool mini)
        {
            var parts = content.Split(new[] { '\n' }, 2);
            int pad = (int)Math.Round(12 * scale);
            int gap = pad / 2;
            Rectangle screen = Screen.FromControl(panel).WorkingArea;
            title.MaximumSize = body.MaximumSize = new Size(Math.Min((int)(340 * scale), screen.Width - 2 * pad), 0);
            title.ForeColor = accent;
            title.Text = parts[0];
            body.Text = parts.Length > 1 ? parts[1] : "";
            title.Location = new Point(pad, pad - 2);
            body.Location = new Point(pad, title.Bottom + gap);
            ClientSize = new Size(Math.Max(title.Width, body.Width) + 2 * pad, body.Bottom + pad);
            int x = panel.Right + gap;
            if (x + Width > screen.Right) x = panel.Left - gap - Width;
            int y = panel.Top + (int)((Dashboard.Header + (row + .5) * Dashboard.RowHeight) * scale) - Height / 2;
            if (mini)
            {
                x = panel.Left + (int)((row + .5) * Dashboard.CellWidth * scale) - Width / 2;
                y = panel.Bottom + gap;
                if (y + Height > screen.Bottom) y = panel.Top - gap - Height;
            }
            Location = new Point(Math.Max(screen.Left, Math.Min(x, screen.Right - Width)),
                                 Math.Max(screen.Top, Math.Min(y, screen.Bottom - Height)));
            if (!Visible) Show(panel);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { heading.Dispose(); text.Dispose(); }
        }
    }
}
