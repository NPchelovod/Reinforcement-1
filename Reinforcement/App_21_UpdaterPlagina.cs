
using Autodesk.Revit.UI;

using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;

using System.IO;
using System.Linq;
using System.Reflection;

using System.Runtime.InteropServices;
namespace Reinforcement
{
    public static partial class UpdaterPlagina
    {
        //Запуск автообновления

        public static bool UpdaterIsStart = false;//запущен ли апдейтер
        public static void StartUpdateENS()
        {
            try
            {
                if (!App_Folders.isInitialize)
                {
                    App_Folders.Initializator();
                }

                if (!AutomaticUpdatesEnabled || App_Folders.IsExistProcessCurent(App_Folders.UpdaterNameProcess))
                    return;

                // --- 1. Выбираем папку-источник САМОГО апдейтера ---
                // --- выбор апдейтера оставляем здесь: exe нужно СКОПИРОВАТЬ и ЗАПУСТИТЬ,
                //     а «пока работает плагин» свежесть апдейтера уже не проверить. ---
                // Не-автор: только основной источник.
                // Автор:   свежайший из (main, admin), при равенстве — admin.
                string updaterSource = ChooseSource(
                    mainDir: App_Folders.UpdaterSourceDir,
                    adminDir: App_Folders.UpdaterSourceDirAvtor,
                    isAuthor: App_Folders.UserIsAvtor);

                if (updaterSource == null ||
                    (!File.Exists(Path.Combine(App_Folders.SourcePluginDir, "Reinforcement.dll")) &&
                     !(App_Folders.UserIsAvtor && File.Exists(Path.Combine(App_Folders.SourcePluginDirAvtor, "Reinforcement.dll")))))
                {
                    return;
                }

                // При недоступном источнике запуск Revit не зависит от обновлятора.
                App_Folders.CleanupTargetFolder(App_Folders.TargetPluginDir);
                CopyDirectory(updaterSource, App_Folders.TempUpdaterDir);

               
                if (!File.Exists(App_Folders.TempUpdaterExe))
                {
                    TaskDialog.Show("Ошибка обновления", "Не найден исполняемый файл обновления.");
                    return;
                }

                App_Folders.CleanupTargetFolder(App_Folders.TempUpdaterDir);

                int pid = Process.GetCurrentProcess().Id;
                

                // Первые семь аргументов работают и со старым UpdaterENS.exe.
                // Дальше передаём обе пары, чтобы перепроверить доступность после закрытия Revit.
                string arguments = string.Join(" ",
                    Quote(pid.ToString()),
                    Quote(App_Folders.SourcePluginDir),        // main
                    Quote(App_Folders.SourcePluginDirAvtor),   // admin (используется только если isAuthor=1)
                    Quote(App_Folders.TargetPluginDir),
                    Quote(App_Folders.BackupDir),
                    Quote(App_Folders.LogUpdaterFile),
                    Quote(App_Folders.UserIsAvtor ? "1" : "0"),
                    Quote(App_Folders.GetPluginSourceDirectory(App_Folders.CorporateUpdateRoot, isAdmin: false)),
                    Quote(App_Folders.GetPluginSourceDirectory(App_Folders.CorporateUpdateRoot, isAdmin: true)),
                    Quote(App_Folders.GetPluginSourceDirectory(App_Folders.AlternativeUpdateRoot, isAdmin: false)),
                    Quote(App_Folders.GetPluginSourceDirectory(App_Folders.AlternativeUpdateRoot, isAdmin: true)));

                using (var updater = Process.Start(new ProcessStartInfo
                {
                    FileName = App_Folders.TempUpdaterExe,
                    Arguments = arguments,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true,
                    UseShellExecute = false
                }))
                {
                    UpdaterIsStart = updater != null;
                }
            }
            catch (Exception ex)
            {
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





        private static string Quote(string s) => "\"" + s + "\"";
        /// <summary>
        /// Выбирает папку-источник.
        /// Не-автор  → только mainDir.
        /// Автор     → более свежая из mainDir / adminDir; при равных датах приоритет adminDir.
        /// Возвращает null, если ни одна из доступных папок не существует.
        /// </summary>
        private static string ChooseSource(string mainDir, string adminDir, bool isAuthor)
        {
            const string updaterName = "UpdaterENS.exe";
            bool mainOk = !string.IsNullOrWhiteSpace(mainDir) && File.Exists(Path.Combine(mainDir, updaterName));
            bool adminOk = isAuthor
                           && !string.IsNullOrWhiteSpace(adminDir)
                           && File.Exists(Path.Combine(adminDir, updaterName));

            if (!mainOk && !adminOk) return null;
            if (!adminOk) return mainDir;
            if (!mainOk) return adminDir;

            return File.GetLastWriteTimeUtc(Path.Combine(adminDir, updaterName)) >=
                   File.GetLastWriteTimeUtc(Path.Combine(mainDir, updaterName))
                ? adminDir
                : mainDir;
        }
        

        // Рекурсивное копирование директории с учётом дат изменения
        private static void CopyDirectory(string sourceDir, string targetDir)
        {
            if (!Directory.Exists(sourceDir))
                return;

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

           


