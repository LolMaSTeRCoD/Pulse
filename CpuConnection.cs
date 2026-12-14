using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace MiniMonitor
{
    internal sealed class CpuConnection : IDisposable
    {
        private readonly Action<string> failed;
        private volatile bool closing, needsSetup;
        private int busy;
        private volatile CoreData latest;
        private volatile string detail;

        internal CpuConnection(Action<string> onFailure) { failed = onFailure; }
        internal CoreData Latest { get { return latest; } }
        internal string Detail { get { return detail; } }
        internal bool Pending { get { return Volatile.Read(ref busy) != 0 && latest == null; } }
        internal bool NeedsSetup { get { return needsSetup; } }

        internal void Connect(bool installRequested = false)
        {
            if (closing || Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            detail = "Подключение датчика CPU…";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try
                {
                    CoreData external = CoreTemp.Read();
                    while (external != null && !closing)
                    {
                        latest = external;
                        detail = "Core Temp";
                        Thread.Sleep(1000);
                        external = CoreTemp.Read();
                    }
                    latest = null;
                    if (!closing)
                    {
                        needsSetup = !Installed();
                        // Only the explicit menu command can enter the UAC path.
                        if (needsSetup && installRequested && !closing)
                        {
                            detail = "Подтвердите установку Pulse CPU в Windows…";
                            error = Install();
                            needsSetup = !Installed();
                        }
                        if (error == null && !closing)
                            error = needsSetup ? "Для температуры выберите «Подключить CPU» в меню Pulse. Подтверждение нужно один раз."
                                               : ObserveService();
                    }
                }
                catch (Win32Exception ex)
                {
                    error = ex.NativeErrorCode == 1223
                        ? "Установка отменена. Подключить CPU можно позднее через меню Pulse."
                        : "Не удалось подключить Pulse CPU. " + ex.Message;
                }
                catch (UnauthorizedAccessException) { error = "Нет доступа к Pulse CPU. Проверьте разрешения службы."; }
                catch (System.Security.SecurityException) { error = "Windows ограничила доступ к Pulse CPU."; }
                catch (IOException) { error = "Не удалось открыть компонент Pulse CPU. Повторите установку Pulse."; }
                catch (CryptographicException) { error = "Не удалось проверить установщик Pulse CPU."; }
                catch (InvalidOperationException ex)
                {
                    error = "Не удалось запустить службу Pulse CPU. " + ex.GetBaseException().Message;
                }
                finally
                {
                    latest = null;
                    detail = error;
                    Interlocked.Exchange(ref busy, 0);
                }
                if (!closing && error != null) failed(error);
            });
        }

        private static bool Installed()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + CpuChannel.ServiceName))
                return key != null;
        }

        internal static bool ValidSetup(Stream file)
        {
            using (var expected = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pulse.Setup.sha256"))
            using (var sha = SHA256.Create())
            {
                if (expected == null || expected.Length != 32) return false;
                foreach (byte b in sha.ComputeHash(file))
                    if (expected.ReadByte() != b) return false;
                return true;
            }
        }

        private static string Install()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "components", "Pulse-CPU-Setup.exe");
            if (!File.Exists(path)) return "Установщик Pulse CPU не найден. Установите Pulse или распакуйте ZIP целиком.";
            // Hold a read-only handle through elevation. Never elevate the dashboard
            // or an arbitrary helper found on PATH or in a user-selected directory.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!ValidSetup(file)) return "Установщик Pulse CPU изменён. Установите Pulse заново.";
                var info = new ProcessStartInfo(path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") {
                    Verb = "runas", UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory
                };
                using (var setup = Process.Start(info))
                {
                    if (setup == null) return "Windows не запустила установщик Pulse CPU.";
                    setup.WaitForExit();
                    if (setup.ExitCode != 0)
                        return "Pulse CPU не установлен. Код " + setup.ExitCode + ". Проверьте, нет ли предыдущей установки Pulse CPU.";
                }
            }
            return null;
        }

        private string ObserveService()
        {
            var sinceSample = Stopwatch.StartNew();
            long previous = 0;
            bool started = false;
            int starts = 0;
            using (var service = new ServiceController(CpuChannel.ServiceName))
            {
                while (!closing)
                {
                    service.Refresh();
                    switch (service.Status)
                    {
                        case ServiceControllerStatus.Stopped:
                            if (++starts > 2) return "Служба Pulse CPU остановилась. Проверьте установку компонента.";
                            try { service.Start(); }
                            catch (InvalidOperationException ex)
                            {
                                var native = ex.InnerException as Win32Exception;
                                if (native == null || native.NativeErrorCode != 1056) throw; // another session started it
                            }
                            break;
                        case ServiceControllerStatus.Running:
                            long word = CpuChannel.Read(CpuChannel.Channel);
                            CoreData sample;
                            int status = CpuChannel.Decode(word, Environment.TickCount, out sample);
                            if (status == CpuProbe.DriverUnavailable)
                                return "Драйвер HAWK недоступен. Закройте старый Pulse и повторите подключение.";
                            if (status == CpuProbe.NoSensor)
                                return "Датчик процессора не передал температуру. Можно повторить поиск.";
                            if (status == CpuProbe.ReadError) return "Ошибка опроса датчика CPU.";
                            if (sample != null && previous != word)
                            {
                                previous = word;
                                latest = sample;
                                started = true;
                                starts = 0;
                                detail = "Pulse CPU";
                                sinceSample.Restart();
                            }
                            break;
                    }
                    if (sinceSample.ElapsedMilliseconds >= CpuChannel.StaleMs)
                    {
                        latest = null;
                        detail = "Ожидание свежих показаний CPU…";
                    }
                    if (sinceSample.ElapsedMilliseconds >= 60000)
                        return "От датчика CPU нет новых данных в течение минуты. Повторите подключение.";
                    Thread.Sleep(started ? 1000 : 300);
                }
            }
            return null;
        }

        public void Dispose() { closing = true; }
    }
}
