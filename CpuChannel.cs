using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace MiniMonitor
{
    // A single aligned 64-bit snapshot on x64. Clients can only read it and
    // signal that somebody still needs samples. No client data reaches HAWK.
    internal static class CpuChannel
    {
        internal const string ServiceName = "PulseCpuSensor";
        internal const string Channel = @"Global\Pulse.Cpu.Sensor.v1";
        internal const int StaleMs = 15000, IdleMs = 12000;
        internal const int Waiting = 0, Stale = -4;

        internal static long Encode(CoreData sample, int tick)
        {
            int temp = (int)Math.Round(sample.Hottest.Value * 100);
            int limit = sample.TjMax ?? 0;
            return ((long)tick << 32) | (uint)((sample.Kind << 24) | (limit << 16) | temp);
        }

        internal static int Decode(long word, int now, out CoreData sample)
        {
            sample = null;
            int status = unchecked((sbyte)(word >> 24));
            if (status <= 0) return status;
            if (unchecked((uint)(now - (int)(word >> 32))) > StaleMs) return Stale;
            int temp = (int)(word & 0xffff), limit = (int)((word >> 16) & 0xff);
            if (status > CpuProbe.Control || temp < 1 || temp > 13500) return CpuProbe.ReadError;
            sample = new CoreData {
                Hottest = temp / 100.0, Kind = status,
                TjMax = limit >= 55 && limit <= 125 ? (int?)limit : null
            };
            return status;
        }

        internal static long Read(string name)
        {
            // Reopen for each sample so a disconnected client can't keep an
            // old mapping alive across service restarts or resume from sleep.
            try
            {
                using (var pulse = EventWaitHandle.OpenExisting(name + ".Active", EventWaitHandleRights.Modify))
                using (var map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read))
                using (var view = map.CreateViewAccessor(0, sizeof(long), MemoryMappedFileAccess.Read))
                {
                    pulse.Set();
                    return view.ReadInt64(0);
                }
            }
            catch (WaitHandleCannotBeOpenedException) { return 0; }
            catch (FileNotFoundException) { return 0; }
        }
    }

    internal sealed class CpuPublisher : IDisposable
    {
        private readonly MemoryMappedFile map;
        private readonly MemoryMappedViewAccessor view;
        private readonly EventWaitHandle active;
        private int lastActive;

        internal CpuPublisher(string name, SecurityIdentifier owner)
        {
            var interactive = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
            var memory = new MemoryMappedFileSecurity();
            memory.AddAccessRule(new AccessRule<MemoryMappedFileRights>(owner, MemoryMappedFileRights.FullControl, AccessControlType.Allow));
            memory.AddAccessRule(new AccessRule<MemoryMappedFileRights>(interactive, MemoryMappedFileRights.Read, AccessControlType.Allow));
            var signal = new EventWaitHandleSecurity();
            signal.AddAccessRule(new EventWaitHandleAccessRule(owner, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            signal.AddAccessRule(new EventWaitHandleAccessRule(interactive, EventWaitHandleRights.Modify, AccessControlType.Allow));
            try
            {
                map = MemoryMappedFile.CreateNew(name, sizeof(long), MemoryMappedFileAccess.ReadWrite,
                    MemoryMappedFileOptions.None, memory, HandleInheritability.None);
                view = map.CreateViewAccessor(0, sizeof(long));
                bool created;
                active = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Active", out created, signal);
                if (!created) throw new IOException("CPU event already in use.");
                lastActive = Environment.TickCount;
            }
            catch { Dispose(); throw; }
        }

        internal bool HasClients(int now)
        {
            if (active.WaitOne(0)) lastActive = now;
            return unchecked((uint)(now - lastActive)) < CpuChannel.IdleMs;
        }

        internal void Publish(CoreData data) { view.Write(0, CpuChannel.Encode(data, Environment.TickCount)); }
        internal void Fail(int error) { view.Write(0, (long)(uint)(error << 24)); }

        public void Dispose()
        {
            if (active != null) active.Dispose();
            if (view != null) view.Dispose();
            if (map != null) map.Dispose();
        }
    }
}
