using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MiniMonitor
{
    // Static inventory, read once off the UI and sampling threads.
    internal sealed class HardwareInfo
    {
        internal string CpuModel { get; private set; }
        internal string CpuDetails { get; private set; }
        internal string MemoryDetails { get; private set; }
        internal string GpuModels { get; private set; }

        private readonly List<AdapterDescription> adapters = new List<AdapterDescription>();

        internal static HardwareInfo Detect()
        {
            var info = new HardwareInfo();
            info.ReadCpu();
            info.MemoryDetails = ReadMemory();
            info.ReadAdapters();
            return info;
        }

        private static List<T> Query<T>(string query, Func<ManagementObject, T> project)
        {
            var rows = new List<T>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT " + query))
                {
                    searcher.Options.Timeout = TimeSpan.FromSeconds(3);
                    searcher.Options.Rewindable = false;
                    using (var results = searcher.Get())
                    {
                        foreach (ManagementObject row in results)
                            using (row) rows.Add(project(row));
                    }
                }
            }
            // A partial set of modules or processors would give a false total.
            catch (ManagementException) { rows.Clear(); }
            catch (COMException) { rows.Clear(); }
            catch (UnauthorizedAccessException) { rows.Clear(); }
            catch (InvalidOperationException) { rows.Clear(); }
            return rows;
        }

        private static string Clean(object value)
        {
            string text = Regex.Replace(Convert.ToString(value).Trim(), @"\s+", " ");
            return Regex.IsMatch(text, @"^(unknown|not specified|default string|to be filled by o\.e\.m\.|none|0+)$",
                RegexOptions.IgnoreCase) ? "" : text;
        }

        private void ReadCpu()
        {
            var cpus = Query("Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor", row => new {
                Name = Clean(row["Name"]).Replace("(R)", "").Replace("(TM)", "").Replace(" CPU ", " "),
                Cores = Convert.ToInt32(row["NumberOfCores"]),
                Threads = Convert.ToInt32(row["NumberOfLogicalProcessors"])
            });
            CpuModel = string.Join(", ", cpus.Select(c => c.Name).Where(n => n.Length > 0).Distinct());
            var details = new List<string>();
            if (cpus.Count > 1) details.Add("Процессоры " + cpus.Count);
            if (cpus.Count > 0 && cpus.All(c => c.Cores > 0)) details.Add("Ядра " + cpus.Sum(c => c.Cores));
            if (cpus.Count > 0 && cpus.All(c => c.Threads > 0)) details.Add("Потоки " + cpus.Sum(c => c.Threads));
            CpuDetails = string.Join("  ·  ", details);
        }

        private static readonly Dictionary<int, string> MemoryTypes = new Dictionary<int, string> {
            {18,"DDR"}, {19,"DDR2"}, {20,"DDR2 FB-DIMM"}, {24,"DDR3"}, {26,"DDR4"},
            {27,"LPDDR"}, {28,"LPDDR2"}, {29,"LPDDR3"}, {30,"LPDDR4"}, {34,"DDR5"},
            {35,"LPDDR5"}, {38,"LPDDR6"}
        };

        private static string MemoryType(ManagementObject row)
        {
            int code = Convert.ToInt32(row["SMBIOSMemoryType"]);
            if (code < 3) code = Convert.ToInt32(row["MemoryType"]);
            string technology;
            if (!MemoryTypes.TryGetValue(code, out technology)) return "";
            int speed = Convert.ToInt32(row["ConfiguredClockSpeed"]);
            return speed > 0 && speed != 65535 ? technology + "-" + speed : technology;
        }

        private static string Capacity(double bytes)
        {
            const double mib = 1024 * 1024;
            return bytes < 1024 * mib ? (bytes / mib).ToString("0.#") + " МиБ" :
                (bytes / (1024 * mib)).ToString("0.#") + " ГиБ";
        }

        private static string ReadMemory()
        {
            var modules = Query("Capacity, SMBIOSMemoryType, MemoryType, ConfiguredClockSpeed, " +
                "PartNumber, Manufacturer FROM Win32_PhysicalMemory", row => new {
                    Bytes = Convert.ToDouble(row["Capacity"]),
                    Type = MemoryType(row),
                    Model = (Clean(row["Manufacturer"]) + " " + Clean(row["PartNumber"])).Trim()
                });
            if (modules.Count == 0) return "";
            var details = new List<string>();
            if (modules.All(m => m.Bytes > 0))
            {
                string total = Capacity(modules.Sum(m => m.Bytes));
                if (modules.Count > 1 && modules.All(m => m.Bytes == modules[0].Bytes))
                    total += " (" + modules.Count + " × " + Capacity(modules[0].Bytes) + ")";
                else if (modules.Count > 1) total += "  ·  Модули " + modules.Count;
                details.Add(total);
            }
            details.AddRange(modules.Select(m => m.Type).Where(t => t.Length > 0).Distinct());
            string models = string.Join(", ", modules.Select(m => m.Model).Where(n => n.Length > 0).Distinct().Take(2));
            string summary = string.Join("  ·  ", details);
            if (models.Length == 0) return summary;
            return summary.Length > 0 ? summary + "\n" + models : models;
        }

        private static string ModelKey(string model)
        {
            string key = Regex.Replace(model.ToUpperInvariant(), @"\((R|TM)\)|[^A-Z0-9]", "");
            return Regex.Replace(key, @"^(NVIDIA|AMD|INTEL)", "");
        }

        internal string GpuDetails(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string key = ModelKey(name);
            var matches = adapters.Where(a => ModelKey(a.Description) == key).ToList();
            if (matches.Count != 1) return "";
            var adapter = matches[0];
            ulong bytes = adapter.DedicatedVideoMemory.ToUInt64();
            if (bytes > 0) return "Выделенная видеопамять " + Capacity(bytes);
            return adapter.SharedSystemMemory.ToUInt64() > 0 ? "Использует системную память" : "";
        }

        private void ReadAdapters()
        {
            try { EnumerateAdapters(); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            catch (COMException) { }
            var names = adapters.Select(a => a.Description).ToList();
            if (names.Count == 0)
                names = Query("Name FROM Win32_VideoController", row => Clean(row["Name"]));
            GpuModels = string.Join(", ", names.Where(n => n.Length > 0).Distinct());
        }

        // DXGI_ADAPTER_DESC1 uses SIZE_T for VRAM; WMI AdapterRAM truncates at 4 GiB.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct AdapterDescription
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
            internal uint VendorId, DeviceId, SubSysId, Revision;
            internal UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            internal uint LuidLow, LuidHigh, Flags;
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1(IntPtr adapter, out AdapterDescription description);

        private static T Method<T>(IntPtr instance, int slot) where T : class
        {
            IntPtr method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return Marshal.GetDelegateForFunctionPointer(method, typeof(T)) as T;
        }

        private void EnumerateAdapters()
        {
            var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            IntPtr factory;
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero) return;
            try
            {
                var enumerate = Method<EnumAdapters1>(factory, 12); // IDXGIFactory1
                for (uint index = 0; ; index++)
                {
                    IntPtr adapter;
                    if (enumerate(factory, index, out adapter) < 0 || adapter == IntPtr.Zero) break;
                    try
                    {
                        var describe = Method<GetDesc1>(adapter, 10); // IDXGIAdapter1
                        AdapterDescription description;
                        const int software = 2;
                        if (describe(adapter, out description) >= 0 && (description.Flags & software) == 0 &&
                            !string.IsNullOrWhiteSpace(description.Description))
                            adapters.Add(description);
                    }
                    finally { Marshal.Release(adapter); }
                }
            }
            finally { Marshal.Release(factory); }
        }
    }
}
