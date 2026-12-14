using System;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.Principal;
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

    private static void CpuService()
    {
        int tick = int.MaxValue - 2;
        var expected = new CoreData { Hottest = 63.25, Kind = CpuProbe.Package, TjMax = 93 };
        long data = CpuChannel.Encode(expected, tick);
        CoreData result;
        Check(CpuChannel.Decode(data, unchecked(tick + 15), out result) == CpuProbe.Package &&
              result.Hottest == 63.25 && result.TjMax == 93, "CPU sample across signed tick rollover");
        Check(CpuChannel.Decode(data, unchecked(tick + CpuChannel.StaleMs + 1), out result) == CpuChannel.Stale
              && result == null, "Never show a stale CPU sample");
        Check(CpuChannel.Decode(0, tick, out result) == CpuChannel.Waiting && result == null, "Service warming up");
        Check(CpuChannel.Decode(data | 0xffff, tick, out result) == CpuProbe.ReadError, "Reject corrupt temperature");
        string name = @"Local\Pulse.Test." + Guid.NewGuid().ToString("N");
        using (var current = WindowsIdentity.GetCurrent())
        {
            using (var sensor = new CpuPublisher(name, current.User))
            {
                sensor.Publish(expected);
                Check(CpuChannel.Decode(CpuChannel.Read(name), Environment.TickCount, out result) == CpuProbe.Package
                      && result.Hottest == 63.25, "Read a published CPU snapshot");
                int now = Environment.TickCount;
                Check(sensor.HasClients(now) && sensor.HasClients(unchecked(now + CpuChannel.IdleMs - 1))
                      && !sensor.HasClients(unchecked(now + CpuChannel.IdleMs)), "Stop sampling after last client leaves");
                foreach (int code in new[] { CpuProbe.DriverUnavailable, CpuProbe.NoSensor, CpuProbe.ReadError })
                {
                    sensor.Fail(code);
                    Check(CpuChannel.Decode(CpuChannel.Read(name), now, out result) == code && result == null,
                          "Forward driver status " + code);
                }
            }
            Check(CpuChannel.Read(name) == 0, "Release CPU channel on exit");
            using (var again = new CpuPublisher(name, current.User))
                Check(CpuChannel.Read(name) == 0, "Service restart cannot reuse old temperature");
        }
        string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "components", "Pulse-CPU-Setup.exe");
        using (var file = File.OpenRead(path))
            Check(CpuConnection.ValidSetup(file), "Bundled CPU installer matches pinned digest");
        using (var changed = new MemoryStream(new byte[] { 1, 2, 3 }))
            Check(!CpuConnection.ValidSetup(changed), "Reject replacement before elevation");
    }

    public static int Main()
    {
        CoreTempStartup();
        TemperatureSelection();
        DelayedSamples();
        MiniView();
        CpuService();
        return 0;
    }
}
