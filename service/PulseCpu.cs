using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using BlackSharp.Driver.Devices;
using BlackSharp.Driver.Models;
using BlackSharp.Hardware.CPU;
using BlackSharp.Hardware.CPU.Provider;

[assembly: AssemblyTitle("Pulse CPU")]
[assembly: AssemblyProduct("Pulse CPU")]
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyFileVersion("1.4.0.0")]

namespace MiniMonitor
{
    // Installed separately in Program Files. Only the Service Control Manager
    // may run the reader. No UI, file paths or user commands in this process.
    internal sealed class PulseCpu : ServiceBase
    {
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private Thread worker;

        private PulseCpu()
        {
            ServiceName = CpuChannel.ServiceName;
            AutoLog = false;
            CanShutdown = true;
        }

        private static void Main()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                if (!identity.IsSystem || Environment.UserInteractive) return;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Pulse CPU");
            if (!string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), expected, StringComparison.OrdinalIgnoreCase)) return;
            // BlackSharp extracts its signed driver relative to the working directory.
            Directory.SetCurrentDirectory(dir);
            AppDomain.CurrentDomain.AssemblyResolve += ResolveLibrary;
            using (var service = new PulseCpu()) ServiceBase.Run(service);
        }

        protected override void OnStart(string[] args)
        {
            worker = new Thread(Serve) { Name = "CPU sensor" };
            worker.Start();
        }

        protected override void OnShutdown() { OnStop(); }

        protected override void OnStop()
        {
            stop.Set();
            if (worker != null && worker != Thread.CurrentThread) worker.Join(25000);
        }

        private void Serve()
        {
            try
            {
                using (var channel = new CpuPublisher(CpuChannel.Channel,
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)))
                {
                    int error;
                    try { error = Observe(channel); }
                    catch (Exception) { error = CpuProbe.ReadError; }
                    if (error < 0)
                    {
                        channel.Fail(error);
                        stop.WaitOne(3500);
                    }
                }
            }
            catch (IOException) { ExitCode = 1; }
            catch (UnauthorizedAccessException) { ExitCode = 5; }
            finally
            {
                // Release the hardware and the mapping before the SCM reports Stopped.
                if (!stop.WaitOne(0)) ThreadPool.QueueUserWorkItem(delegate { Stop(); });
            }
        }

        private static Assembly ResolveLibrary(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name);
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name.Name + ".dll"))
            {
                if (stream == null) return null;
                using (var reader = new BinaryReader(stream))
                    return Assembly.Load(reader.ReadBytes(checked((int)stream.Length)));
            }
        }

        private int Observe(CpuPublisher output)
        {
            DriverDevice driver;
            DriverIoctlFailure? failure;
            if (!DriverDevice.TryOpen(out driver, out failure)) return CpuProbe.DriverUnavailable;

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
                while (!stop.WaitOne(0) && output.HasClients(Environment.TickCount))
                {
                    var reading = Read(processors);
                    if (reading.Hottest.HasValue)
                    {
                        misses = 0;
                        output.Publish(reading);
                    }
                    else if (++misses == 3)
                    {
                        processors = provider.DiscoverCPUHardware();
                    }
                    else if (misses >= 12)
                    {
                        return CpuProbe.NoSensor;
                    }
                    if (stop.WaitOne(1000)) break;
                }
                return 0;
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
}
