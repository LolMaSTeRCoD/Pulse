using System;
using System.Runtime.InteropServices;

namespace MiniMonitor
{
    // AMD Display Library, installed alongside the Radeon display driver.
    internal sealed class AmdGpu : IDisposable
    {
        private const string Library = "atiadlxx.dll";
        private const int EdgeSensor = 8; // ADL_PMLOG_TEMPERATURE_EDGE, in degrees Celsius
        private const int SensorCount = 256;
        private const int EdgeSupported = 1 + 2 * EdgeSensor;
        private const int EdgeValue = EdgeSupported + 1;

        // ADLPMLogDataOutput contains the size in bytes, then (supported, value) pairs.
        private readonly int[] log = new int[1 + 2 * SensorCount];
        private static readonly Allocate Allocator = Marshal.AllocHGlobal;
        private IntPtr context;
        private int adapterIndex;
        private int controller = -1;
        private bool hasPmLog = true;
        private DateTime retryAfter;
        private bool disposed;

        internal string Name { get; private set; }

        internal AmdGpu()
        {
            Connect();
        }

        private void Connect()
        {
            retryAfter = DateTime.UtcNow.AddSeconds(15);
            try
            {
                IntPtr handle;
                if (ADL2_Main_Control_Create(Allocator, 0, out handle) != 0 || handle == IntPtr.Zero)
                    return;

                context = handle;
                int count;
                if (ADL2_Adapter_NumberOfAdapters_Get(context, out count) == 0 && count > 0 && count <= 128)
                {
                    var adapters = new AdapterInfo[count];
                    int bytes = count * Marshal.SizeOf(typeof(AdapterInfo));
                    if (ADL2_Adapter_AdapterInfo_Get(context, adapters, bytes) == 0)
                    {
                        foreach (var adapter in adapters)
                        {
                            if (adapter.Present == 0 || adapter.Vendor != 1002)
                                continue;
                            adapterIndex = adapter.Index;
                            controller = -1;
                            Name = (adapter.Name ?? "").Trim();
                            if (hasPmLog)
                            {
                                try { if (QueryEdge().HasValue) return; }
                                catch (EntryPointNotFoundException) { hasPmLog = false; }
                            }
                            if (FindLegacyController())
                                return;
                        }
                    }
                }
            }
            catch (DllNotFoundException) { retryAfter = DateTime.MaxValue; }
            catch (EntryPointNotFoundException) { retryAfter = DateTime.MaxValue; }
            catch (BadImageFormatException) { retryAfter = DateTime.MaxValue; }
            Disconnect();
        }

        // Older Radeon drivers expose thermal controllers via Overdrive 5.
        private bool FindLegacyController()
        {
            try
            {
                for (int i = 0; i < 10; i++)
                {
                    var info = new ControllerInfo { Size = Marshal.SizeOf(typeof(ControllerInfo)) };
                    if (ADL2_Overdrive5_ThermalDevices_Enum(context, adapterIndex, i, ref info) != 0)
                        break;
                    if (info.Domain != 1) continue;
                    controller = i;
                    if (QueryLegacy().HasValue) return true;
                }
            }
            catch (EntryPointNotFoundException) { }
            return false;
        }

        private double? QueryLegacy()
        {
            var sensor = new Temperature { Size = Marshal.SizeOf(typeof(Temperature)) };
            if (ADL2_Overdrive5_Temperature_Get(context, adapterIndex, controller, ref sensor) != 0 ||
                sensor.MilliDegrees < 1000 || sensor.MilliDegrees > 130000)
                return null;
            return sensor.MilliDegrees / 1000.0;
        }

        private double? QueryEdge()
        {
            log[0] = log.Length * sizeof(int);
            log[EdgeSupported] = 0;
            log[EdgeValue] = 0;
            if (ADL2_New_QueryPMLogData_Get(context, adapterIndex, log) != 0 || log[EdgeSupported] != 1)
                return null;

            int temperature = log[EdgeValue];
            if (temperature < 1 || temperature > 130)
                return null;
            return temperature;
        }

        internal double? Read()
        {
            lock (log)
            {
                if (disposed)
                    return null;
                if (context == IntPtr.Zero && DateTime.UtcNow >= retryAfter)
                    Connect();
                if (context == IntPtr.Zero)
                    return null;

                double? value = controller < 0 ? QueryEdge() : QueryLegacy();
                if (!value.HasValue)
                {
                    // Re-enumerate after a driver restart or a display change.
                    Disconnect();
                    retryAfter = DateTime.UtcNow.AddSeconds(3);
                }
                return value;
            }
        }

        private void Disconnect()
        {
            if (context == IntPtr.Zero)
                return;
            ADL2_Main_Control_Destroy(context);
            context = IntPtr.Zero;
        }

        public void Dispose()
        {
            lock (log)
            {
                disposed = true;
                Disconnect();
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct AdapterInfo
        {
            internal int Size, Index;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Udid;
            internal int Bus, Device, Function, Vendor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Display;
            internal int Present, Exists;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Driver;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string DriverExt;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Pnp;
            internal int DisplayIndex;
        }

        private delegate IntPtr Allocate(int bytes);

        [StructLayout(LayoutKind.Sequential)]
        private struct ControllerInfo { internal int Size, Domain, Index, Flags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Temperature { internal int Size, MilliDegrees; }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Overdrive5_ThermalDevices_Enum(IntPtr context, int index, int controller, ref ControllerInfo info);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Overdrive5_Temperature_Get(IntPtr context, int index, int controller, ref Temperature value);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Main_Control_Create(Allocate callback, int connectedOnly, out IntPtr context);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Main_Control_Destroy(IntPtr context);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int count);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_Adapter_AdapterInfo_Get(IntPtr context, [Out] AdapterInfo[] adapters, int bytes);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Library)]
        private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int index, [In, Out] int[] data);
    }
}
