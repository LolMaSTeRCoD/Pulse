using System;
using System.Collections.Generic;

namespace MiniMonitor
{
    internal sealed class CoreData
    {
        internal double? Hottest;
        internal int? TjMax;
        internal string Model { get; set; }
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

    internal static class CpuProbe
    {
        internal const int DriverUnavailable = -1, NoSensor = -2, ReadError = -3;
        internal const int Core = 1, Package = 2, Die = 3, Control = 4;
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
