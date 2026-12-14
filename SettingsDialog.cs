using System;
using System.Drawing;
using System.Windows.Forms;

namespace MiniMonitor
{
    internal sealed class SettingsDialog : Form
    {
        private static readonly Color Surface = Color.FromArgb(17, 24, 33);
        private static readonly Color Panel = Color.FromArgb(30, 42, 56);
        private static readonly Color Line = Color.FromArgb(48, 64, 82);
        private static readonly Color Muted = Color.FromArgb(165, 181, 200);
        private static readonly Color Mint = Color.FromArgb(92, 233, 193);
        private static readonly string[] Rows = { "CPU", "GPU", "ОЗУ" };

        private readonly Preferences preferences;
        private readonly NumericUpDown[] warm = new NumericUpDown[3];
        private readonly NumericUpDown[] hot = new NumericUpDown[3];
        private readonly Button[] chips = new Button[5];
        private readonly CheckBox autoCpu = new CheckBox();
        private readonly NumericUpDown opacity;
        private readonly ToolTip tips = new ToolTip();
        private readonly Font body = new Font("Segoe UI", 10);
        private readonly Font caption = new Font("Segoe UI Semibold", 10);
        private readonly Font heading = new Font("Segoe UI Semibold", 15);
        private readonly int autoWarm;
        private readonly int autoHot;
        private decimal manualWarm;
        private decimal manualHot;

        internal SettingsDialog(Preferences prefs, int? tjMax, string cpuName, string gpuName)
        {
            preferences = prefs;
            int reference = tjMax.GetValueOrDefault(100);
            autoWarm = Math.Max(1, Math.Min(119, reference - 20));
            autoHot = Math.Max(2, Math.Min(120, reference - 10));

            SuspendLayout();
            Text = "Настройки табло";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = body;
            BackColor = Surface;
            ForeColor = Color.FromArgb(239, 245, 252);
            ClientSize = new Size(560, 394);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            TopMost = true;

            AddLabel("Пороги и цвета", 20, 12, 430, 32, heading, ForeColor);
            AddLabel("Нажмите на цветной квадрат, чтобы изменить цвет.", 21, 45, 520, 23, body, Muted);
            AddLabel("Показатель", 21, 78, 230, 26, caption, Muted);
            AddLabel("Внимание", 292, 78, 92, 26, caption, Muted);
            AddLabel("Высокий", 421, 78, 86, 26, caption, Muted);
            AddChip(3, "Цвет предупреждения", 383, 79);
            AddChip(4, "Цвет высокого значения", 512, 79);
            AddRule(110);

            string cpuLabel = string.IsNullOrWhiteSpace(cpuName) ? "Поиск процессора…" : cpuName;
            string[] descriptions = { cpuLabel, gpuName, "Занято физической памяти" };
            for (int i = 0; i < Rows.Length; i++)
            {
                int y = 116 + i * 46;
                AddChip(i, "Цвет " + Rows[i], 24, y + 9);
                AddLabel(Rows[i], 58, y, 200, 21, caption, ForeColor);
                string text = descriptions[i] ?? "";
                Label detail = AddLabel(text, 58, y + 20, 225, 21, body, Muted);
                tips.SetToolTip(detail, i == 0 && cpuName != null ? cpuName : text);
                string unit = i == 2 ? "%" : "°C";
                int max = i == 2 ? 100 : 120;
                warm[i] = AddNumber(Rows[i] + ", внимание", 294, y + 9, 1, max);
                hot[i] = AddNumber(Rows[i] + ", высокий порог", 423, y + 9, 1, max);
                AddLabel(unit, 382, y + 8, 34, 26, body, Muted);
                AddLabel(unit, 511, y + 8, 34, 26, body, Muted);
            }

            autoCpu.SetBounds(24, 258, 515, 26);
            autoCpu.Text = tjMax.HasValue
                ? "Автопороги CPU  ·  TjMax " + reference + " °C, запас 20 и 10 °C"
                : "Автопороги CPU  ·  80 и 90 °C по умолчанию";
            autoCpu.ForeColor = Mint;
            autoCpu.CheckedChanged += ToggleCpuMode;
            Controls.Add(autoCpu);
            AddLabel("Непрозрачность фона", 21, 292, 270, 26, body, ForeColor);
            opacity = AddNumber("Непрозрачность фона", 423, 292, Preferences.MinOpacity, 100);
            AddLabel("%", 511, 291, 34, 26, body, Muted);
            AddRule(331);

            Button reset = AddButton("По умолчанию", 24, 144, Panel, ForeColor);
            reset.Click += delegate { LoadDraft(Preferences.Defaults()); };
            Button cancel = AddButton("Отмена", 303, 102, Panel, ForeColor);
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            Button save = AddButton("Сохранить", 416, 120, Mint, Surface);
            save.Click += SaveDraft;
            AcceptButton = save;

            LoadDraft(prefs);
            ResumeLayout(true);
        }

        private void LoadDraft(Preferences source)
        {
            autoCpu.Checked = false;
            for (int i = 0; i < Rows.Length; i++)
            {
                warm[i].Value = source.Warm[i];
                hot[i].Value = source.Hot[i];
            }
            for (int i = 0; i < chips.Length; i++)
                chips[i].BackColor = source.Colors[i];
            opacity.Value = source.OpacityPercent;
            autoCpu.Checked = source.CpuAuto;
        }

        private void ToggleCpuMode(object sender, EventArgs e)
        {
            if (autoCpu.Checked)
            {
                manualWarm = warm[0].Value;
                manualHot = hot[0].Value;
            }
            warm[0].Value = autoCpu.Checked ? autoWarm : manualWarm;
            hot[0].Value = autoCpu.Checked ? autoHot : manualHot;
            warm[0].Enabled = hot[0].Enabled = !autoCpu.Checked;
        }

        private void SaveDraft(object sender, EventArgs e)
        {
            for (int i = 0; i < Rows.Length; i++)
            {
                if (warm[i].Value >= hot[i].Value)
                {
                    MessageBox.Show(this, "Для " + Rows[i] + " порог «Внимание» должен быть ниже высокого порога.",
                        "Проверьте пороги", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    warm[i].Focus();
                    return;
                }
            }

            preferences.CpuAuto = autoCpu.Checked;
            for (int i = 0; i < Rows.Length; i++)
            {
                bool automatic = i == 0 && autoCpu.Checked;
                preferences.Warm[i] = (int)(automatic ? manualWarm : warm[i].Value);
                preferences.Hot[i] = (int)(automatic ? manualHot : hot[i].Value);
            }
            for (int i = 0; i < chips.Length; i++)
                preferences.Colors[i] = chips[i].BackColor;
            preferences.OpacityPercent = (int)opacity.Value;
            DialogResult = DialogResult.OK;
        }

        private Label AddLabel(string text, int x, int y, int width, int height, Font font, Color color)
        {
            var label = new Label
            {
                Text = text, Font = font, ForeColor = color, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
            };
            label.SetBounds(x, y, width, height);
            Controls.Add(label);
            return label;
        }

        private void AddRule(int y)
        {
            var rule = new Panel { BackColor = Line };
            rule.SetBounds(24, y, 512, 1);
            Controls.Add(rule);
        }

        private NumericUpDown AddNumber(string name, int x, int y, int min, int max)
        {
            var field = new NumericUpDown
            {
                AccessibleName = name, Minimum = min, Maximum = max,
                BackColor = Panel, ForeColor = ForeColor, BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Center
            };
            field.SetBounds(x, y, 80, 26);
            Controls.Add(field);
            return field;
        }

        private void AddChip(int index, string name, int x, int y)
        {
            var chip = new Button { AccessibleName = name, Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat };
            chip.SetBounds(x, y, 24, 24);
            chip.FlatAppearance.BorderColor = Muted;
            chip.Click += delegate
            {
                using (var picker = new ColorDialog { FullOpen = true, Color = chip.BackColor })
                {
                    if (picker.ShowDialog(this) == DialogResult.OK)
                        chip.BackColor = picker.Color;
                }
            };
            chips[index] = chip;
            tips.SetToolTip(chip, name);
            Controls.Add(chip);
        }

        private Button AddButton(string text, int x, int width, Color background, Color foreground)
        {
            var button = new Button
            {
                Text = text, Font = caption, Cursor = Cursors.Hand, FlatStyle = FlatStyle.Flat,
                BackColor = background, ForeColor = foreground
            };
            button.SetBounds(x, 345, width, 34);
            button.FlatAppearance.BorderSize = 0;
            Controls.Add(button);
            return button;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                tips.Dispose();
                heading.Dispose();
                caption.Dispose();
                body.Dispose();
            }
        }
    }
}
