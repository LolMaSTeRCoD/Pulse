using System;
using System.Drawing;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace MiniMonitor
{
    internal enum MiniAnchor { Right, Left, Free }

    internal sealed class Preferences
    {
        internal bool CpuAuto = true;
        internal int[] Warm = { 80, 80, 85 };
        internal int[] Hot = { 90, 90, 95 };
        internal Color[] Colors = {
            Color.FromArgb(92,233,193), Color.FromArgb(107,184,255), Color.FromArgb(197,155,255),
            Color.FromArgb(255,190,76), Color.FromArgb(255,95,100)
        };
        internal const int MinOpacity = 30;
        internal int OpacityPercent = 72;
        internal Point? Position;
        internal bool Mini;
        internal Point? MiniPosition;
        internal MiniAnchor Anchor = MiniAnchor.Right;

        private static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MiniMonitor");
        private static readonly string FileName = Path.Combine(Folder, "settings.xml");

        internal static Preferences Defaults() { return new Preferences(); }

        internal int Threshold(int row, int? limit, bool critical)
        {
            if (row == 0 && CpuAuto)
                return (limit ?? 100) - (critical ? 10 : 20);
            return critical ? Hot[row] : Warm[row];
        }

        internal int ColorIndex(int row, double? value, int? limit)
        {
            if (value >= Threshold(row, limit, true)) return 4;
            if (value >= Threshold(row, limit, false)) return 3;
            return row;
        }

        internal bool SetupTipShown { get; set; }

        internal static Preferences Load()
        {
            var result = Defaults();
            if (!File.Exists(FileName)) return result;
            try
            {
                var root = XElement.Load(FileName);
                int? x = (int?)root.Attribute("x"), y = (int?)root.Attribute("y");
                if (x.HasValue && y.HasValue) result.Position = new Point(x.Value, y.Value);
                result.Mini = (bool?)root.Attribute("mini") ?? false;
                result.SetupTipShown = (bool?)root.Attribute("cpuSetupTip") ?? false;
                int? mx = (int?)root.Attribute("miniX"), my = (int?)root.Attribute("miniY");
                if (mx.HasValue && my.HasValue) result.MiniPosition = new Point(mx.Value, my.Value);
                MiniAnchor anchor;
                if (Enum.TryParse((string)root.Attribute("miniAnchor"), out anchor) && Enum.IsDefined(typeof(MiniAnchor), anchor))
                    result.Anchor = anchor;
                result.CpuAuto = (bool?)root.Attribute("auto") ?? true;
                // The previous version stored 96 even when only the position changed.
                int? opacity = (int?)root.Attribute("backgroundOpacity");
                int? oldOpacity = (int?)root.Attribute("opacity");
                if (!opacity.HasValue && oldOpacity != 96) opacity = oldOpacity;
                result.OpacityPercent = Math.Max(MinOpacity, Math.Min(100, opacity ?? result.OpacityPercent));
                for (int i = 0; i < 3; i++)
                {
                    int low = (int?)root.Attribute("warm" + i) ?? result.Warm[i];
                    int high = (int?)root.Attribute("hot" + i) ?? result.Hot[i];
                    if (low < 1 || low >= high || high > (i == 2 ? 100 : 120)) continue;
                    result.Warm[i] = low;
                    result.Hot[i] = high;
                }
                for (int i = 0; i < result.Colors.Length; i++)
                {
                    int rgb = (int?)root.Attribute("rgb" + i) ?? result.Colors[i].ToArgb();
                    result.Colors[i] = Color.FromArgb(255, Color.FromArgb(rgb));
                }
                return result;
            }
            catch (XmlException) { return Defaults(); }
            catch (FormatException) { return Defaults(); }
            catch (OverflowException) { return Defaults(); }
            catch (IOException) { return Defaults(); }
            catch (UnauthorizedAccessException) { return Defaults(); }
        }

        internal bool Save()
        {
            var root = new XElement("monitor", new XAttribute("auto", CpuAuto), new XAttribute("backgroundOpacity", OpacityPercent));
            root.SetAttributeValue("mini", Mini);
            root.SetAttributeValue("cpuSetupTip", SetupTipShown);
            root.SetAttributeValue("miniAnchor", Anchor);
            if (MiniPosition.HasValue)
            {
                root.SetAttributeValue("miniX", MiniPosition.Value.X);
                root.SetAttributeValue("miniY", MiniPosition.Value.Y);
            }
            if (Position.HasValue)
            {
                root.SetAttributeValue("x", Position.Value.X);
                root.SetAttributeValue("y", Position.Value.Y);
            }
            for (int i = 0; i < 3; i++)
            {
                root.SetAttributeValue("warm" + i, Warm[i]);
                root.SetAttributeValue("hot" + i, Hot[i]);
            }
            for (int i = 0; i < Colors.Length; i++)
                root.SetAttributeValue("rgb" + i, Colors[i].ToArgb());

            try
            {
                Directory.CreateDirectory(Folder);
                string pending = FileName + ".new";
                root.Save(pending);
                if (File.Exists(FileName)) File.Replace(pending, FileName, null);
                else File.Move(pending, FileName);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
