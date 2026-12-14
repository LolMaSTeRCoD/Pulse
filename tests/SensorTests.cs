using System;
using System.Drawing;
using System.IO.MemoryMappedFiles;
using MiniMonitor;

internal static class SensorTests
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("OK " + name);
    }

    private static void CoreTempStartup()
    {
        using (var map = MemoryMappedFile.CreateNew(null, 4096))
        using (var view = map.CreateViewAccessor())
        {
            Check(CoreTemp.Decode(view) == null, "Uninitialized shared memory");
            view.Write(1536, 2);
            view.Write(1540, 1);
            view.Write(1024, 100);
            Check(CoreTemp.Decode(view) == null, "Running provider without samples");
            view.Write(1544, 41.0f);
            view.Write(1548, 46.5f);
            Check(CoreTemp.Decode(view).Hottest == 46.5, "First valid sample after startup");
        }
    }

    private static void TemperatureSelection()
    {
        var intel = new CpuSample();
        intel.Add("CPU/0/Core/0/Temperature/DistanceToTarget", 50);
        intel.Add("CPU/0/Core/0/Temperature", 50);
        intel.Add("CPU/0/Core/1/Temperature", 61);
        intel.Add("CPU/0/Temperature/Package", 64);
        var reading = intel.Result();
        Check(reading.Hottest == 61 && reading.TjMax == 100, "Match TjMax on the same core");
        var amd = new CpuSample();
        amd.Add("CPU/0/Temperature/Tctl", 85);
        amd.Add("CPU/0/Temperature/Tdie", 65);
        Check(amd.Result().Hottest == 65, "Prefer die temperature to control temperature");
        var invalid = new CpuSample();
        invalid.Add("CPU/0/Temperature/DistanceToTarget", 33);
        invalid.Add("CPU/0/Temperature/Package", double.NaN);
        Check(!invalid.Result().Hottest.HasValue, "Reject invalid and non-temperature inputs");
    }

    private static void DelayedSamples()
    {
        var history = new History();
        history.Add(0, 50);
        for (int i = 1; i <= 6; i++) history.Add(i, 50, false);
        history.Add(6.9, 60);
        Check(history.Points.Count == 2 && history.Average == 55, "Ignore repeats during a delayed read");
        history.Add(30, null);
        Check(history.Average == 60 && history.Current == null, "30-second moving window");
        history.Add(37, null);
        Check(history.Average == null, "No stale average");
        using (var panel = new Dashboard(Preferences.Defaults()))
        {
            var sample = new Readings { Cpu = new CoreData { Hottest = 50 }, Gpu = 42, Ram = 30 };
            panel.Update(sample, 0);
            panel.Update(sample, 6.9);
            Check(panel.HasCpu && panel.Hint(0).Contains("6 с"), "Show the age of the last sample");
            panel.Update(new Readings(), 16);
            Check(!panel.HasCpu, "Missing reading");
            sample.Cpu = new CoreData { Hottest = 57 };
            panel.Update(sample, 17);
            Check(panel.HasCpu && panel.TrayText().Contains("57°C"), "Resume without restarting");
        }
    }

    private static void MiniView()
    {
        var prefs = Preferences.Defaults();
        using (var panel = new Dashboard(prefs))
        {
            panel.Update(new Readings { Cpu = new CoreData { Hottest = 103 }, Gpu = 95, Ram = 100 }, 0);
            var fullSize = panel.PanelSize;
            var before = panel.TrayText();
            Check(panel.SensorAt(new Point(60, 69)) == 1, "Full view uses vertical sensor rows");
            prefs.Mini = true;
            Check(panel.PanelSize.Height == 32 && panel.PanelSize.Height < fullSize.Height, "Single-line view");
            for (int i = 0; i < 3; i++)
                Check(panel.SensorAt(new Point(Dashboard.CellWidth * i + 35, 16)) == i, "Mini sensor " + i);
            Check(panel.SensorAt(new Point(Dashboard.Expand.Left, 16)) == -1, "Expand button excludes sensor tips");
            using (var image = new Bitmap(panel.PanelSize.Width, panel.PanelSize.Height))
            using (var g = Graphics.FromImage(image))
            {
                panel.Draw(g, 1, false, false);
                Check(image.GetPixel(6, 16).R > image.GetPixel(6, 16).B, "Mini alert tint");
            }
            prefs.Mini = false;
            Check(panel.PanelSize == fullSize && before == panel.TrayText(), "Expand retains readings");
        }
    }

    public static int Main()
    {
        CoreTempStartup();
        TemperatureSelection();
        DelayedSamples();
        MiniView();
        return 0;
    }
}
