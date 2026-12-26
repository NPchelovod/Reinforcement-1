
using Autodesk.Revit.UI;

using System;
using System.Configuration;
using System.Diagnostics;

using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
namespace Reinforcement
{
    public static partial class UpdaterPlagina
    {
        // Имя и область должны совпадать с UpdaterENS.Program.MutexName.
        private const string WatcherName = "UpdaterENS_SingleInstance_7E1B4F6A";
        private const string PreparationName = WatcherName + "_Prepare";
        private static ProcessStartInfo cachedLaunch;

        internal static bool WatcherRunning()
        {
            if (!Mutex.TryOpenExisting(WatcherName, out var watcher)) return false;
            watcher.Dispose();
            return true;
        }

        internal static bool SupportsMultipleRevit()
        {
            if (!EventWaitHandle.TryOpenExisting(WatcherName + "_AllRevit", out var protocol)) return false;
            protocol.Dispose();
            return true;
        }

        // При штатном выходе не обращаемся к серверу и не открываем окон в Revit.
        // Если наблюдатель аварийно завершился, запускаем уже подготовленный EXE.
        internal static void EnsureWatcherAtShutdown()
        {
            try
            {
                var launch = cachedLaunch;
                if (launch == null || WatcherRunning() || !File.Exists(launch.FileName)) return;
                StartWatcher(launch, null);
            }
            catch (Exception ex) { Trace.WriteLine("UpdaterENS: " + ex.Message); }
        }

        private static void StartWatcher(ProcessStartInfo launch, string source)
        {
            // Отдельная короткая блокировка защищает кэш при одновременном старте
            // двух Revit. Ожидание закрытия и установка принадлежат только EXE.
            using (var gate = new Mutex(false, PreparationName))
            {
                bool acquired;
                try { acquired = gate.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                {
                    LastStartUpdateStatus = "Другой экземпляр Revit готовит обновление.";
                    return;
                }
                try
                {
                    if (WatcherRunning())
                    {
                        UpdaterIsStart = true;
                        LastStartUpdateStatus = "Используется уже запущенный UpdaterENS.";
                        return;
                    }
                    if (source != null)
                    {
                        CopyDirectory(source, launch.WorkingDirectory);
                        App_Folders.CleanupTargetFolder(App_Folders.TargetPluginDir);
                        App_Folders.CleanupTargetFolder(launch.WorkingDirectory);
                    }
                    if (!File.Exists(launch.FileName))
                        throw new FileNotFoundException("Не удалось подготовить UpdaterENS.exe.", launch.FileName);
                    using (var updater = Process.Start(launch))
                    {
                        if (updater == null) throw new InvalidOperationException("Windows не запустила UpdaterENS.exe.");
                    }
                    UpdaterIsStart = true;
                    LastStartUpdateStatus = "UpdaterENS запущен. Обновление после выхода из всех экземпляров Revit.";
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        public static bool UpdaterIsStart = false;//запущен ли апдейтер
        public static string LastStartUpdateError { get; private set; }
        public static string LastStartUpdateStatus { get; private set; }

        public static void StartUpdateENS() => StartUpdateENS(refreshSources: false);

        internal static void StartUpdateENS(bool refreshSources)
        {
            try
            {
                if (!App_Folders.isInitialize)
                {
                    App_Folders.Initializator();
                }

                LastStartUpdateError = null;
                if (!AutomaticUpdatesEnabled)
                {
                    cachedLaunch = null;
                    UpdaterIsStart = false;
                    LastStartUpdateStatus = "Автоматическое обновление отключено.";
                    return;
                }
                UpdaterIsStart = false;
                var pluginSource = refreshSources ? App_Folders.ResolvePluginSource() : App_Folders.PluginSourceAtStartup;
                string updaterSource = refreshSources ? App_Folders.ResolveUpdaterSource() : App_Folders.UpdaterSourceDirectoryAtStartup;
                if (pluginSource.Directory == null || updaterSource == null)
                {
                    LastStartUpdateStatus = pluginSource.Directory == null
                        ? "Источник Reinforcement.dll недоступен."
                        : "Источник UpdaterENS.exe недоступен.";
                    return;
                }

                // Разные источники EXE не используют общую копию зависимостей.
                string workingDirectory = GetUpdaterCacheDirectory(updaterSource);
                App_Folders.TempUpdaterExe = Path.Combine(workingDirectory, App_Folders.UpdaterFileName);
                var corporate = App_Folders.CorporatePluginDirectories;
                var alternative = App_Folders.AlternativePluginDirectories;
                var current = pluginSource.Corporate ? corporate : alternative;
                string backupDirectory = pluginSource.Corporate
                    ? Path.Combine(App_Folders.CorporateUpdateRoot, "RezervCopy")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Reinforcement", "RezervCopy");
                string logFile = Path.Combine(backupDirectory, App_Folders.UserName_MachineName + "_log.txt");

                int pid;
                using (var process = Process.GetCurrentProcess())
                    pid = process.Id;
                // Первые семь аргументов работают и со старым UpdaterENS.exe.
                // Дальше передаём обе пары, чтобы перепроверить доступность после закрытия Revit.
                string arguments = string.Join(" ",
                    Quote(pid.ToString()),
                    Quote(current.Main),
                    Quote(current.Admin),
                    Quote(App_Folders.TargetPluginDir),
                    Quote(backupDirectory),
                    Quote(logFile),
                    Quote(App_Folders.UserIsAvtor ? "1" : "0"),
                    Quote(corporate.Main),
                    Quote(corporate.Admin),
                    Quote(alternative.Main),
                    Quote(alternative.Admin));

                var launch = new ProcessStartInfo
                {
                    FileName = App_Folders.TempUpdaterExe,
                    WorkingDirectory = workingDirectory,
                    Arguments = arguments,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                StartWatcher(launch, updaterSource);
                cachedLaunch = launch;
            }
            catch (Exception ex)
            {
                UpdaterIsStart = false;
                LastStartUpdateError = ex.Message;
                LastStartUpdateStatus = "Запуск UpdaterENS завершился ошибкой.";
                AppErrors.LogError(ex);
                if (refreshSources) TaskDialog.Show("Ошибка запуска обновления", ex.Message);
            }
        }



        public static bool AutomaticUpdatesEnabled
        {
            get
            {
                string path = Assembly.GetExecutingAssembly().Location + ".config";
                if (!File.Exists(path)) return true;
                try
                {
                    var map = new ExeConfigurationFileMap { ExeConfigFilename = path };
                    var configuration = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
                    return !bool.TryParse(configuration.AppSettings.Settings["EnableAutomaticUpdates"]?.Value,
                        out bool enabled) || enabled;
                }
                catch (ConfigurationErrorsException) { return true; }
            }
        }





        private static string Quote(string value)
        {
            value = value ?? string.Empty;
            int endingSlashes = value.Length - value.TrimEnd('\\').Length;
            return "\"" + value + new string('\\', endingSlashes) + "\"";
        }

        private static string GetUpdaterCacheDirectory(string source)
        {
            string fullPath = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(fullPath));
                return Path.Combine(App_Folders.TempUpdaterDir, BitConverter.ToString(hash, 0, 12).Replace("-", ""));
            }
        }
        

        // Рекурсивное копирование директории с учётом дат изменения
        private static void CopyDirectory(string sourceDir, string targetDir)
        {
            string sourcePrefix = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string targetPrefix = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (targetPrefix.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выберите папку с UpdaterENS.exe вне общей папки временного кэша.");

            Directory.CreateDirectory(targetDir);

            foreach (var filePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string relativePath = GetRelativePath(sourceDir, filePath);
                string targetFilePath = Path.Combine(targetDir, relativePath);
                string targetFileDir = Path.GetDirectoryName(targetFilePath);
                Directory.CreateDirectory(targetFileDir);

                // Источник может смениться между основной и административной сборкой.
                if (!File.Exists(targetFilePath) ||
                    File.GetLastWriteTimeUtc(filePath) != File.GetLastWriteTimeUtc(targetFilePath) ||
                    new FileInfo(filePath).Length != new FileInfo(targetFilePath).Length)
                {
                    File.Copy(filePath, targetFilePath, overwrite: true);

                    // File.Copy переносит ADS вместе с файлом — снимаем метку сразу,
                    // чтобы не тащить «заражение» дальше по цепочке.
                    App_Folders.RemoveZoneIdentifier(targetFilePath);
                }
            }
        }
        // Вычисление относительного пути (для .NET Framework 4.8)
        private static string GetRelativePath(string basePath, string fullPath)
        {
            basePath = Path.GetFullPath(basePath);
            fullPath = Path.GetFullPath(fullPath);

            if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString()))
                basePath += Path.DirectorySeparatorChar;

            if (fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                return fullPath.Substring(basePath.Length);
            else
                throw new ArgumentException("fullPath is not inside basePath");
        }

        



        
    }


}
