using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace LiraSapr.Core
{
    public sealed class AccoreRunResult
    {
        public bool MarkerFound;
        public string Marker = string.Empty;
        public string Report = string.Empty;
        public bool DwgSaved;
        public bool TimedOut;
        public bool StartedOk = true;
        public string StartError = string.Empty;
        public string Log = string.Empty;
        public int ExitCode = int.MinValue;

        public string ShortLog(int maxChars)
        {
            if (string.IsNullOrEmpty(Log)) return string.Empty;
            return Log.Length <= maxChars ? Log : Log.Substring(Log.Length - maxChars);
        }
    }

    /// <summary>
    /// Запуск accoreconsole.exe (ядро AutoCAD): открывает копию шаблона, выполняет
    /// сгенерированный LISP-скрипт, сохраняет чертёж. Признак завершения — файл-маркер,
    /// который пишет сам LISP (accoreconsole.exe после скрипта не закрывается).
    /// </summary>
    public static class AccoreConsoleRunner
    {
        public static AccoreRunResult Run(
            string accoreConsolePath,
            string dwgPath,
            string scriptPath,
            string markerPath,
            string reportPath,
            int timeoutMs,
            Action<string> log)
        {
            var result = new AccoreRunResult();

            if (!File.Exists(accoreConsolePath))
            {
                result.StartedOk = false;
                result.StartError = "Не найден accoreconsole.exe: " + accoreConsolePath;
                return result;
            }
            if (!File.Exists(dwgPath))
            {
                result.StartedOk = false;
                result.StartError = "Не найден файл чертежа: " + dwgPath;
                return result;
            }
            if (!File.Exists(scriptPath))
            {
                result.StartedOk = false;
                result.StartError = "Не найден скрипт: " + scriptPath;
                return result;
            }

            SafeDelete(markerPath);
            SafeDelete(reportPath);

            DateTime startUtc = DateTime.UtcNow;
            var logBuilder = new StringBuilder();

            var psi = new ProcessStartInfo
            {
                FileName = accoreConsolePath,
                Arguments = "/i \"" + dwgPath + "\" /s \"" + scriptPath + "\"",
                WorkingDirectory = Path.GetDirectoryName(dwgPath) ?? Environment.CurrentDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            try
            {
                psi.StandardOutputEncoding = Encoding.GetEncoding(866);
                psi.StandardErrorEncoding = Encoding.GetEncoding(866);
            }
            catch
            {
                // кодировка не критична — это только журнал
            }

            Process process = null;
            try
            {
                process = Process.Start(psi);
            }
            catch (Exception ex)
            {
                result.StartedOk = false;
                result.StartError = "Не удалось запустить accoreconsole.exe: " + ex.Message;
                return result;
            }

            if (process == null)
            {
                result.StartedOk = false;
                result.StartError = "accoreconsole.exe не запустился.";
                return result;
            }

            var logLock = new object();
            process.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                lock (logLock) logBuilder.AppendLine(e.Data);
            };
            process.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                lock (logLock) logBuilder.AppendLine(e.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (log != null) log("accoreconsole запущен: " + Path.GetFileName(dwgPath));

            var stopwatch = Stopwatch.StartNew();
            bool exited = false;
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(markerPath))
                {
                    result.MarkerFound = true;
                    break;
                }
                if (process.HasExited)
                {
                    exited = true;
                    break;
                }
                Thread.Sleep(200);
            }

            result.TimedOut = !result.MarkerFound && !exited && stopwatch.ElapsedMilliseconds >= timeoutMs;

            // даём файловым буферам закрыться
            Thread.Sleep(150);

            if (result.MarkerFound)
            {
                // LISP уже записал отчёт и сохранил чертёж — приложение можно закрывать
                TryKill(process);
            }
            else
            {
                TryKill(process);
            }

            try
            {
                if (process.HasExited) result.ExitCode = process.ExitCode;
            }
            catch
            {
                // ignore
            }

            lock (logLock) result.Log = logBuilder.ToString();

            if (File.Exists(markerPath))
            {
                try { result.Marker = File.ReadAllText(markerPath, Encoding.UTF8).Trim(); }
                catch { result.Marker = "?"; }
            }

            if (File.Exists(reportPath))
            {
                try { result.Report = File.ReadAllText(reportPath, Encoding.GetEncoding(1251)).Trim(); }
                catch
                {
                    try { result.Report = File.ReadAllText(reportPath, Encoding.UTF8).Trim(); }
                    catch { result.Report = "?"; }
                }
            }

            try
            {
                var info = new FileInfo(dwgPath);
                result.DwgSaved = info.Exists && info.LastWriteTimeUtc >= startUtc.AddSeconds(-2);
            }
            catch
            {
                result.DwgSaved = false;
            }

            if (log != null)
            {
                log(string.Format("accoreconsole: {0} за {1:0.0} с, маркер={2}, чертёж сохранён={3}",
                    exited ? "вышел" : "закрыт", stopwatch.Elapsed.TotalSeconds,
                    result.MarkerFound ? result.Marker : "нет", result.DwgSaved));
            }

            return result;
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (process == null) return;
                if (!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(8000);
                }
            }
            catch
            {
                // ignore
            }
        }

        private static void SafeDelete(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
            }
            catch
            {
                // ignore
            }
        }
    }
}
