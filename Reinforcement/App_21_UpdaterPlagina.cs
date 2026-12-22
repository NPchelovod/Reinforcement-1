
using Autodesk.Revit.UI;

using System;
using System.Configuration;
using System.Diagnostics;

using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
namespace Reinforcement
{
    public static partial class UpdaterPlagina
    {
        //Запуск автообновления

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

                if (!AutomaticUpdatesEnabled)
                {
                    LastStartUpdateStatus = "Автоматическое обновление отключено.";
                    return;
                }
                if (App_Folders.IsExistProcessCurent(App_Folders.UpdaterNameProcess))
                {
                    LastStartUpdateStatus = "Процесс UpdaterENS уже запущен.";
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
                CopyDirectory(updaterSource, workingDirectory);
                App_Folders.TempUpdaterExe = Path.Combine(workingDirectory, App_Folders.UpdaterFileName);
                if (!File.Exists(App_Folders.TempUpdaterExe))
                    throw new FileNotFoundException("Не удалось подготовить исполняемый файл обновления.", App_Folders.TempUpdaterExe);

                App_Folders.CleanupTargetFolder(App_Folders.TargetPluginDir);
                App_Folders.CleanupTargetFolder(workingDirectory);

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

                using (var updater = Process.Start(new ProcessStartInfo
                {
                    FileName = App_Folders.TempUpdaterExe,
                    WorkingDirectory = workingDirectory,
                    Arguments = arguments,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                }))
                {
                    if (updater == null) throw new InvalidOperationException("Windows не запустила UpdaterENS.exe.");

                    UpdaterIsStart = true;
                    LastStartUpdateError = null;
                    LastStartUpdateStatus = "Процесс UpdaterENS запущен.";
                }
            }
            catch (Exception ex)
            {
                UpdaterIsStart = false;
                LastStartUpdateError = ex.Message;
                LastStartUpdateStatus = "Запуск UpdaterENS завершился ошибкой.";
                AppErrors.LogError(ex);
                TaskDialog.Show("Ошибка запуска обновления", ex.Message);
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

           


