using System;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniMonitor
{
    // NVIDIA's public nvapi_interface.h and nvapi.h (NV_GPU_THERMAL_SETTINGS).
    // Physical handles also cover an Optimus GPU that owns no desktop display.
    internal sealed class NvidiaGpu : IDisposable
    {
        private const int AllSensors = 15, GpuCore = 1, IncompatibleVersion = -9;
        private readonly IntPtr[] devices = new IntPtr[64];
        private readonly Lifecycle initialize, unload;
        private readonly Enumerate enumerate;
        private readonly GetName getName;
        private readonly GetThermals getThermals;
        private bool initialized, disposed;
        private DateTime retryAfter;
        private int count;
        private int revision = 2;
        private IntPtr selected;

        internal string Name { get; private set; }

        internal NvidiaGpu()
        {
            try
            {
                initialize = Api<Lifecycle>(0x0150e828);
                unload = Api<Lifecycle>(0xd22bdd7e);
                enumerate = Api<Enumerate>(0xe5ac921f);
                getName = Api<GetName>(0xceee8e9f);
                getThermals = Api<GetThermals>(0xe3640a56);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (BadImageFormatException) { }
        }

        internal double? Read()
        {
            if (disposed || initialize == null || unload == null || enumerate == null || getThermals == null)
                return null;
            if (DateTime.UtcNow < retryAfter) return null;

            if (count == 0)
            {
                retryAfter = DateTime.UtcNow.AddSeconds(15);
                if (!initialized) initialized = initialize() == 0;
                if (!initialized) return null;

                int found;
                if (enumerate(devices, out found) != 0 || found <= 0 || found > devices.Length)
                    return null;
                count = found;
                retryAfter = DateTime.MinValue;
                selected = IntPtr.Zero;
            }

            for (int i = 0; i < count; i++)
            {
                if (devices[i] == IntPtr.Zero) continue;
                double? reading = ReadCore(devices[i]);
                if (reading.HasValue)
                {
                    if (selected != devices[i]) Select(devices[i]);
                    return reading;
                }
            }

            // Keep the device identifiable while a notebook powers it down.
            // Re-enumerate after sleep or a display driver reset.
            if (selected == IntPtr.Zero && devices[0] != IntPtr.Zero) Select(devices[0]);
            count = 0;
            retryAfter = DateTime.UtcNow.AddSeconds(15);
            return null;
        }

        private void Select(IntPtr device)
        {
            selected = device;
            Name = null;
            if (getName == null) return;
            var buffer = new byte[64];
            if (getName(device, buffer) != 0) return;
            string model = Encoding.ASCII.GetString(buffer).TrimEnd('\0').Trim();
            if (model.Length > 0) Name = model;
        }

        private double? ReadCore(IntPtr device)
        {
            var data = new ThermalSettings { Version = ThermalSettings.Bytes | (revision << 16) };
            int status = getThermals(device, AllSensors, ref data);
            if (status == IncompatibleVersion && revision == 2)
            {
                // The V1 and V2 sensor fields have identical sizes and offsets.
                revision = 1;
                data = new ThermalSettings { Version = ThermalSettings.Bytes | (revision << 16) };
                status = getThermals(device, AllSensors, ref data);
            }
            if (status != 0 || data.Count < 1 || data.Count > 3) return null;
            if (data.First.Valid) return data.First.Degrees;
            if (data.Count >= 2 && data.Second.Valid) return data.Second.Degrees;
            if (data.Count >= 3 && data.Third.Valid) return data.Third.Degrees;
            return null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (initialized) unload();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ThermalSettings
        {
            internal static readonly int Bytes = Marshal.SizeOf(typeof(ThermalSettings));
            internal int Version, Count;
            internal Sensor First, Second, Third;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Sensor
        {
            internal int Controller, Minimum, Maximum, Degrees, Target;
            internal bool Valid { get { return Target == GpuCore && Degrees > 0 && Degrees <= 130; } }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Lifecycle();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Enumerate([Out] IntPtr[] handles, out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetName(IntPtr device, [Out] byte[] name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetThermals(IntPtr device, int index, ref ThermalSettings data);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvapi64.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern IntPtr nvapi_QueryInterface(uint id);

        private static T Api<T>(uint id) where T : class
        {
            IntPtr address = nvapi_QueryInterface(id);
            return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(address, typeof(T)) as T;
        }
    }
}
