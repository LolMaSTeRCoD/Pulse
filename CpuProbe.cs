using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Security.Principal;
using BlackSharp.Driver.Devices;
using BlackSharp.Driver.Models;
using BlackSharp.Hardware.CPU;
using BlackSharp.Hardware.CPU.Provider;

namespace MiniMonitor
{
    // The worker only publishes readings. It accepts no device commands from the UI.
    internal static class CpuProbe
    {
        internal const int Status = 0, Temperature = 4, Limit = 8, Heartbeat = 12, Stop = 16, Bytes = 20;
        internal const int DriverUnavailable = -1, NoSensor = -2, ReadError = -3;
        internal const int Core = 1, Package = 2, Die = 3, Control = 4;

        internal static string MapName(Guid id) { return @"Local\Pulse.Cpu." + id.ToString("N"); }

        internal static Assembly ResolveLibrary(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name);
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name.Name + ".dll"))
            {
                if (stream == null) return null;
                using (var reader = new BinaryReader(stream))
                    return Assembly.Load(reader.ReadBytes(checked((int)stream.Length)));
            }
        }

        internal static int Run(string[] args)
        {
            int pid;
            Guid id;
            if (args.Length != 3 || !int.TryParse(args[1], out pid) || !Guid.TryParseExact(args[2], "N", out id))
                return 1;
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                return 2;
            try
            {
                using (var parent = Process.GetProcessById(pid))
                using (var map = MemoryMappedFile.OpenExisting(MapName(id), MemoryMappedFileRights.ReadWrite))
                using (var view = map.CreateViewAccessor(0, Bytes))
                {
                    if (parent.HasExited || view.ReadInt32(Stop) != 0) return 0;
                    AppDomain.CurrentDomain.AssemblyResolve += ResolveLibrary;
                    try { Observe(parent, view); }
                    catch (Exception)
                    {
                        view.Write(Status, ReadError);
                        return 3;
                    }
                }
                return 0;
            }
            catch (ArgumentException) { return 1; }
            catch (IOException) { return 1; }
            catch (UnauthorizedAccessException) { return 2; }
            catch (System.ComponentModel.Win32Exception) { return 2; }
        }

        private static void Observe(Process parent, MemoryMappedViewAccessor view)
        {
            DriverDevice driver;
            DriverIoctlFailure? failure;
            if (!DriverDevice.TryOpen(out driver, out failure))
            {
                view.Write(Status, DriverUnavailable);
                return;
            }

            using (driver)
            {
                var options = new CPUHardwareProviderOptions {
                    IncludeTemperatureSensors = true, IncludeLoadSensors = false,
                    IncludeDetailedLoadSensors = false, IncludeClockSensors = false,
                    IncludeRatioSensors = false, IncludeVoltageSensors = false,
                    IncludePowerSensors = false, IncludeEnergySensors = false,
                    IncludeResidencySensors = false, IncludeStatusSensors = false,
                    IncludeAmdPmtSensors = false, IncludeIntelLastLevelCacheMisses = false
                };
                var provider = new CPUHardwareProvider(driver, options);
                var processors = provider.DiscoverCPUHardware();
                int misses = 0;
                while (!parent.HasExited && view.ReadInt32(Stop) == 0)
                {
                    var reading = Read(processors);
                    if (reading.Hottest.HasValue)
                    {
                        misses = 0;
                        view.Write(Temperature, (float)reading.Hottest.Value);
                        view.Write(Limit, reading.TjMax ?? 0);
                        view.Write(Heartbeat, Environment.TickCount);
                        view.Write(Status, reading.Kind);
                    }
                    else if (++misses == 3)
                    {
                        processors = provider.DiscoverCPUHardware();
                    }
                    else if (misses >= 12)
                    {
                        view.Write(Status, NoSensor);
                        return;
                    }
                    if (parent.WaitForExit(1000)) return;
                }
            }
        }

        private static CoreData Read(IReadOnlyList<CPUHardware> processors)
        {
            var result = new CoreData();
            foreach (var processor in processors)
            {
                processor.Refresh();
                if (!processor.LastRefreshSucceeded) continue;
                var sample = new CpuSample();
                foreach (var sensor in processor.Sensors)
                    if (sensor.Value.HasValue) sample.Add(sensor.ID, sensor.Value.Value);
                var candidate = sample.Result();
                if (!candidate.Hottest.HasValue) continue;
                if (candidate.TjMax.HasValue && (!result.TjMax.HasValue || candidate.TjMax < result.TjMax))
                    result.TjMax = candidate.TjMax;
                if (!result.Hottest.HasValue || candidate.Hottest > result.Hottest)
                {
                    result.Hottest = candidate.Hottest;
                    result.Kind = candidate.Kind;
                }
            }
            return result;
        }
    }

    internal sealed class CpuSample
    {
        private double? maximum, package, die, control;
        private readonly Dictionary<string, double> distances = new Dictionary<string, double>();
        private readonly Dictionary<string, double> temperatures = new Dictionary<string, double>();

        internal void Add(string id, double value)
        {
            if (string.IsNullOrEmpty(id) || double.IsNaN(value) || value < 0 || value > 135) return;
            const string delta = "/Temperature/DistanceToTarget";
            if (id.EndsWith(delta, StringComparison.Ordinal))
            {
                distances[id.Substring(0, id.Length - delta.Length)] = value;
                return;
            }
            if (value == 0) return;
            if (id.EndsWith("/Temperature", StringComparison.Ordinal) && id.Contains("/Core/"))
                temperatures[id.Substring(0, id.Length - "/Temperature".Length)] = value;
            if (id.EndsWith("/Temperature/MaximumCore", StringComparison.Ordinal) ||
                (id.Contains("/Core/") && id.EndsWith("/Temperature", StringComparison.Ordinal)))
                maximum = Math.Max(maximum ?? 0, value);
            else if (id.EndsWith("/Temperature/Package", StringComparison.Ordinal))
            {
                package = value;
                temperatures[id.Substring(0, id.Length - "/Temperature/Package".Length)] = value;
            }
            else if (id.EndsWith("/Temperature/Tdie", StringComparison.Ordinal) ||
                     id.EndsWith("/Temperature/TctlTdie", StringComparison.Ordinal)) die = value;
            else if (id.EndsWith("/Temperature/Tctl", StringComparison.Ordinal)) control = value;
        }

        internal CoreData Result()
        {
            var data = new CoreData();
            if (maximum.HasValue) { data.Hottest = maximum; data.Kind = CpuProbe.Core; }
            else if (die.HasValue) { data.Hottest = die; data.Kind = CpuProbe.Die; }
            else if (package.HasValue) { data.Hottest = package; data.Kind = CpuProbe.Package; }
            else if (control.HasValue) { data.Hottest = control; data.Kind = CpuProbe.Control; }
            // Only combine readings from the same physical core or package.
            foreach (var pair in distances)
            {
                double value;
                if (!temperatures.TryGetValue(pair.Key, out value)) continue;
                double limit = value + pair.Value;
                if (limit >= 55 && limit <= 125 && (!data.TjMax.HasValue || limit < data.TjMax))
                    data.TjMax = (int)Math.Round(limit);
            }
            return data;
        }
    }
}
