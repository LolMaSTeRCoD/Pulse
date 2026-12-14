using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using System.Windows.Forms;

namespace MiniMonitor
{
    // Only the sensor worker needs elevated access. The overlay and GPU keep
    // running while Windows waits for consent, or if no CPU sensor is exposed.
    internal sealed class CpuConnection : IDisposable
    {
        private readonly Action<string> failed;
        private volatile bool closing;
        private int busy;
        private volatile CoreData latest;
        private volatile string detail;

        internal CpuConnection(Action<string> onFailure) { failed = onFailure; }
        internal CoreData Latest { get { return latest; } }
        internal string Detail { get { return detail; } }
        internal bool Pending { get { return Volatile.Read(ref busy) != 0 && latest == null; } }

        // Some boards pause individual thermal reads during startup or resume.
        // A late sample should not tear down a working elevated reader.
        internal const int SignalGapMs = 15000, TimeoutMs = 60000;

        internal void Connect()
        {
            if (closing || Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            detail = "Подключение датчика CPU…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try
                {
                    // Reuse a valid, already running provider. Never launch an extra tray app.
                    CoreData external = CoreTemp.Read();
                    while (external != null && !closing)
                    {
                        latest = external;
                        detail = "Core Temp";
                        Thread.Sleep(1000);
                        external = CoreTemp.Read();
                    }
                    latest = null;
                    if (!closing) error = ObserveWorker();
                }
                catch (Win32Exception ex)
                {
                    error = ex.NativeErrorCode == 1223
                        ? "Windows отменила запуск. Для температуры CPU подтвердите запуск Pulse."
                        : "Windows не запустила датчик CPU. " + ex.Message;
                }
                catch (UnauthorizedAccessException) { error = "Нет доступа к датчику CPU."; }
                catch (IOException) { error = "Не удалось открыть канал датчика CPU."; }
                catch (InvalidOperationException) { error = "Модуль CPU завершил работу."; }
                finally
                {
                    latest = null;
                    detail = error;
                    Interlocked.Exchange(ref busy, 0);
                }
                if (!closing && error != null) failed(error);
            });
        }

        private string ObserveWorker()
        {
            Guid id = Guid.NewGuid();
            int pid;
            using (var self = Process.GetCurrentProcess()) pid = self.Id;
            string arguments = "--cpu-reader " + pid + " " + id.ToString("N");
            var info = new ProcessStartInfo(Application.ExecutablePath, arguments) {
                Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };
            detail = "Ожидание разрешения Windows…";
            using (var map = MemoryMappedFile.CreateNew(CpuProbe.MapName(id), CpuProbe.Bytes))
            using (var view = map.CreateViewAccessor())
            using (var worker = Process.Start(info))
            {
                if (worker == null) return "Не удалось запустить модуль CPU.";
                detail = "Поиск датчиков процессора…";
                var sinceSample = Stopwatch.StartNew();
                int? previousBeat = null;
                try
                {
                    while (!closing)
                    {
                        int status = view.ReadInt32(CpuProbe.Status);
                        if (status == CpuProbe.DriverUnavailable)
                            return "Windows не открыла драйвер HAWK. Проверьте доступ администратора.";
                        if (status == CpuProbe.NoSensor)
                            return "Датчик процессора не передал температуру. Можно повторить поиск.";
                        if (status == CpuProbe.ReadError)
                            return "Ошибка опроса процессора. Проверьте поддержку датчика и доступ к драйверу.";
                        if (status > 0)
                        {
                            int beat = view.ReadInt32(CpuProbe.Heartbeat);
                            float value = view.ReadSingle(CpuProbe.Temperature);
                            int limit = view.ReadInt32(CpuProbe.Limit);
                            if (beat != previousBeat && value > 0 && value <= 135)
                            {
                                previousBeat = beat;
                                sinceSample.Restart();
                                latest = new CoreData { Hottest = value, Kind = status,
                                    TjMax = limit >= 55 && limit <= 125 ? (int?)limit : null };
                                detail = "Pulse";
                            }
                            if (sinceSample.ElapsedMilliseconds >= SignalGapMs)
                            {
                                latest = null;
                                detail = "Жду свежих показаний CPU…";
                            }
                        }
                        if (sinceSample.ElapsedMilliseconds >= TimeoutMs)
                            return "От датчика CPU нет новых данных в течение минуты. Повторите подключение.";
                        if (worker.HasExited && view.ReadInt32(CpuProbe.Status) >= 0)
                            return "Модуль CPU завершил работу. Код " + worker.ExitCode + ".";
                        Thread.Sleep(250);
                    }
                    return null;
                }
                finally { view.Write(CpuProbe.Stop, 1); }
            }
        }

        public void Dispose() { closing = true; }
    }
}
