using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace MiniMonitor
{
    internal sealed class CoreData
    {
        internal double? Hottest;
        internal int? TjMax;
        internal string Model;
        internal int Kind = CpuProbe.Core;
        internal string Label
        {
            get
            {
                switch (Kind)
                {
                    case CpuProbe.Die: return "Температура кристалла";
                    case CpuProbe.Package: return "Температура CPU Package";
                    case CpuProbe.Control: return "Управляющая температура Tctl";
                    default: return "Самое горячее ядро";
                }
            }
        }
    }

    internal static class CoreTemp
    {
        // Core Temp SDK, the legacy CORE_TEMP_SHARED_DATA layout.
        private const int Limits = 256 * sizeof(uint);
        private const int CoreCount = Limits + 128 * sizeof(uint);
        private const int Temperatures = CoreCount + 2 * sizeof(uint);
        private const int Model = Temperatures + 260 * sizeof(float);
        private const int Fahrenheit = Model + 100;
        private const int DistanceToMax = Fahrenheit + 1;

        internal static CoreData Read()
        {
            return Read("CoreTempMappingObject") ?? Read(@"Global\CoreTempMappingObject");
        }

        private static CoreData Read(string name)
        {
            // Reopen each time so an exited producer cannot leave a frozen reading.
            try
            {
                using (var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
                using (var view = map.CreateViewAccessor(0, DistanceToMax + 1, MemoryMappedFileAccess.Read))
                    return Decode(view);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        internal static CoreData Decode(MemoryMappedViewAccessor view)
        {
            int cores = view.ReadInt32(CoreCount);
            int sockets = view.ReadInt32(CoreCount + 4);
            if (cores < 1 || cores > 256 || sockets < 1 || sockets > 128 || cores * sockets > 256)
                return null;

            var result = new CoreData();
            byte[] name = new byte[100];
            view.ReadArray(Model, name, 0, name.Length);
            result.Model = Encoding.ASCII.GetString(name).Split('\0')[0].Trim();
            bool inFahrenheit = view.ReadByte(Fahrenheit) != 0;
            bool difference = view.ReadByte(DistanceToMax) != 0;
            for (int socket = 0; socket < sockets; socket++)
            {
                int limit = view.ReadInt32(Limits + socket * 4);
                if (inFahrenheit && limit > 130)
                    limit = (int)Math.Round((limit - 32) / 1.8);
                bool validLimit = limit >= 55 && limit <= 125;
                if (validLimit && (!result.TjMax.HasValue || result.TjMax > limit))
                    result.TjMax = limit;
                for (int i = 0; i < cores; i++)
                {
                    double value = view.ReadSingle(Temperatures + (cores * socket + i) * 4);
                    if (inFahrenheit) value = (value - (difference ? 0 : 32)) / 1.8;
                    if (difference && !validLimit) continue;
                    if (difference) value = limit - value;
                    if (value > 0 && value <= 135 && (!result.Hottest.HasValue || result.Hottest < value))
                        result.Hottest = value;
                }
            }
            return result.Hottest.HasValue ? result : null;
        }
    }

    internal sealed class Readings
    {
        internal CoreData Cpu;
        internal string GpuName;
        internal string GpuDetails;
        internal double? Gpu;
        internal double? Ram;
        internal string RamDetail;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            internal uint Size, Load;
            internal ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        internal static Readings Poll(GpuSensor gpu, CoreData cpu)
        {
            var data = new Readings {
                Cpu = cpu, Gpu = gpu.Read(), GpuName = gpu.Name, GpuDetails = gpu.Details
            };
            var memory = new MemoryStatus { Size = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (GlobalMemoryStatusEx(ref memory) && memory.Total > 0 && memory.Available <= memory.Total)
            {
                double used = memory.Total - memory.Available;
                data.Ram = 100.0 * used / memory.Total;
                const double gib = 1024.0 * 1024 * 1024;
                data.RamDetail = string.Format("Занято {0:F1} из {1:F1} ГиБ", used / gib, memory.Total / gib);
            }
            return data;
        }
    }
}
