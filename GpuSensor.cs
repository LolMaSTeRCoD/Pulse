using System;

namespace MiniMonitor
{
    internal sealed class GpuSensor : IDisposable
    {
        private readonly WindowsGpu windows = new WindowsGpu();
        private readonly NvidiaGpu nvidia = new NvidiaGpu();
        private AmdGpu amd;
        private bool disposed;
        internal string Name { get; private set; }
        internal string Details { get; private set; }

        internal double? Read()
        {
            if (disposed) return null;

            // A laptop's rendering adapter may have no physical display connected.
            double? nvTemp = nvidia.Read();
            if (nvTemp.HasValue)
                return Select(nvTemp, nvidia.Name ?? "NVIDIA", "NVIDIA NVAPI");

            double? windowsTemp = windows.Read();
            if (windowsTemp.HasValue && windows.IsDiscrete)
                return Select(windowsTemp, windows.Name, "Windows WDDM");

            if (amd == null) amd = new AmdGpu();
            double? amdTemp = amd.Read();
            if (amdTemp.HasValue)
                return Select(amdTemp, amd.Name, "AMD ADL");
            if (windowsTemp.HasValue)
                return Select(windowsTemp, windows.Name, "Windows WDDM");

            Name = !string.IsNullOrWhiteSpace(windows.Devices) ? windows.Devices :
                nvidia.Name ?? amd.Name ?? "Видеокарта не определена";
            Details = "Температура недоступна. Опрос продолжается.";
            return null;
        }

        private double? Select(double? temperature, string name, string source)
        {
            Name = name;
            Details = "Температура GPU  ·  " + source;
            if (windows.Devices.Contains(", ")) Details += "\nОбнаружены " + windows.Devices;
            return temperature;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (amd != null) amd.Dispose();
            nvidia.Dispose();
            windows.Dispose();
        }
    }
}
