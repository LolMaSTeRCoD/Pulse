using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MiniMonitor
{
    // Windows SDK d3dkmthk.h. Available on drivers that publish WDDM 2.4 performance data.
    internal sealed class WindowsGpu : IDisposable
    {
        private enum Info
        {
            Registry = 8, Type = 15, PhysicalCount = 30, Performance = 62, Description = 65
        }

        [Flags]
        private enum AdapterType
        {
            Software = 4, HybridDiscrete = 16, HybridIntegrated = 32, IndirectDisplay = 64
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Enumeration
        {
            internal int Count;
            internal IntPtr Items;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdapterInfo
        {
            internal uint Handle, LuidLow, LuidHigh, Sources, Preferred;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Query
        {
            internal uint Handle;
            internal Info Type;
            internal IntPtr Data;
            internal int Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PerformanceData
        {
            internal uint PhysicalAdapterIndex;
            internal ulong MemoryFrequency, MaxFrequency, OverclockedFrequency, MemoryBandwidth, PcieBandwidth;
            internal uint FanRpm, Power, Temperature;
            internal byte PowerState;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("gdi32.dll")]
        private static extern int D3DKMTEnumAdapters2(ref Enumeration enumeration);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("gdi32.dll")]
        private static extern int D3DKMTQueryAdapterInfo(ref Query query);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("gdi32.dll")]
        private static extern int D3DKMTCloseAdapter(ref uint adapter);

        private sealed class Adapter
        {
            internal uint Handle;
            internal string Name;
            internal int Count;
            internal int Priority;
        }

        private readonly List<Adapter> adapters = new List<Adapter>();
        private readonly IntPtr buffer = Marshal.AllocHGlobal(4096 * sizeof(char));
        private static readonly int DataSize = Marshal.SizeOf(typeof(PerformanceData));
        private AdapterInfo[] handles;
        private DateTime retryAfter;
        private bool disposed;

        internal string Devices { get; private set; }
        internal string Name { get; private set; }
        internal bool IsDiscrete { get; private set; }

        internal WindowsGpu()
        {
            Devices = Name = string.Empty;
            Connect();
        }

        private bool Fetch(uint handle, Info type, int size)
        {
            var query = new Query { Handle = handle, Type = type, Data = buffer, Size = size };
            return D3DKMTQueryAdapterInfo(ref query) == 0;
        }

        private int Number(uint handle, Info type)
        {
            Marshal.WriteInt32(buffer, 0);
            return Fetch(handle, type, sizeof(int)) ? Marshal.ReadInt32(buffer) : 0;
        }

        private string Description(uint handle)
        {
            // DRIVER_DESCRIPTION contains 4096 WCHARs. Older drivers return four MAX_PATH strings.
            foreach (Info type in new[] { Info.Description, Info.Registry })
            {
                int length = type == Info.Description ? 4096 : 260;
                int size = length * sizeof(char) * (type == Info.Registry ? 4 : 1);
                Marshal.WriteInt16(buffer, 0);
                if (!Fetch(handle, type, size)) continue;
                string name = Marshal.PtrToStringUni(buffer, length).Split('\0')[0].Trim();
                if (name.Length > 0) return name;
            }
            return "GPU " + (adapters.Count + 1);
        }

        private void Connect()
        {
            Disconnect();
            retryAfter = DateTime.UtcNow.AddSeconds(15);
            try
            {
                var enumeration = new Enumeration();
                if (D3DKMTEnumAdapters2(ref enumeration) != 0 || enumeration.Count < 1 || enumeration.Count > 1024)
                    return;
                var items = new AdapterInfo[enumeration.Count];
                var pinned = GCHandle.Alloc(items, GCHandleType.Pinned);
                try
                {
                    enumeration.Items = pinned.AddrOfPinnedObject();
                    if (D3DKMTEnumAdapters2(ref enumeration) != 0) return;
                    handles = items;
                }
                finally { pinned.Free(); }

                for (int i = 0; i < enumeration.Count; i++)
                {
                    uint handle = items[i].Handle;
                    var flags = (AdapterType)Number(handle, Info.Type);
                    if ((flags & (AdapterType.Software | AdapterType.IndirectDisplay)) != 0) continue;
                    var adapter = new Adapter { Handle = handle, Name = Description(handle) };
                    int physical = Number(handle, Info.PhysicalCount);
                    adapter.Count = physical >= 1 && physical <= 64 ? physical : 1;
                    if ((flags & AdapterType.HybridDiscrete) != 0) adapter.Priority = 1;
                    if ((flags & AdapterType.HybridIntegrated) != 0) adapter.Priority = -1;
                    adapters.Add(adapter);
                }
                adapters.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                Devices = string.Join(", ", adapters.ConvertAll(a => a.Name));
                Name = adapters.Count > 0 ? adapters[0].Name : string.Empty;
            }
            catch (EntryPointNotFoundException) { retryAfter = DateTime.MaxValue; }
            catch (DllNotFoundException) { retryAfter = DateTime.MaxValue; }
        }

        internal double? Read()
        {
            lock (adapters)
            {
                if (disposed) return null;
                if (adapters.Count == 0 && DateTime.UtcNow >= retryAfter) Connect();
                foreach (Adapter adapter in adapters)
                {
                    for (int index = 0; index < adapter.Count; index++)
                    {
                        Marshal.StructureToPtr(new PerformanceData { PhysicalAdapterIndex = (uint)index }, buffer, false);
                        if (!Fetch(adapter.Handle, Info.Performance, DataSize)) continue;
                        var data = (PerformanceData)Marshal.PtrToStructure(buffer, typeof(PerformanceData));
                        if (data.PowerState == 0 || data.Temperature < 10 || data.Temperature > 1300) continue;
                        Name = adapter.Name;
                        IsDiscrete = adapter.Priority > 0;
                        return data.Temperature / 10.0;
                    }
                }
                // Re-enumerate after a driver reset, without reopening sleeping adapters every second.
                if (DateTime.UtcNow >= retryAfter) Connect();
                return null;
            }
        }

        private void Disconnect()
        {
            adapters.Clear();
            if (handles == null) return;
            foreach (var item in handles)
            {
                uint handle = item.Handle;
                if (handle != 0) D3DKMTCloseAdapter(ref handle);
            }
            handles = null;
        }

        public void Dispose()
        {
            lock (adapters)
            {
                if (disposed) return;
                disposed = true;
                Disconnect();
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
