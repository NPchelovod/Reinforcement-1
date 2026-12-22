using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;


namespace Reinforcement
{
    public static class App_Folders
    {
        //тут все глобальные пути и параметры
        //Автообновление самого плагина из папки в Share

        public static DateTime InitialTimeCurrentSessia = DateTime.MinValue;//начало текущей секции открытия ревита
        public static DateTime DatePluginDll = DateTime.MinValue;//дата обновления плагина

        public static Version Version = null;
        public static string VersionString = null;

        public static string TempFolder = null;//временная папка куда можно всякое сохранять

        public static string TempUpdaterDir = null;//временная папка с апдейтером плагина
        public static string TempUpdaterExe=null;
        public static string UserName = Environment.UserName;
        public static string MachineName = Environment.MachineName;
        public static string UserName_MachineName = $"{Environment.UserName}_{Environment.MachineName}";//имя пользователя ПК

        public static string TargetPluginDir;// текущая папка плагина)

        internal const string CorporateUpdateRoot = @"Y:\Revit\_ЕС BIM_Плагин\0_Разработчику";
        internal const string PluginFolderName = "ES_BIM_Плагин";
        internal const string UpdaterFolderName = "UpdaterENS";
        internal const string PluginFileName = "Reinforcement.dll";
        internal const string UpdaterFileName = "UpdaterENS.exe";
        internal static string AlternativePluginDirectory { get; private set; } = string.Empty;
        internal static string AlternativeUpdaterDirectory { get; private set; } = string.Empty;
        internal static (string Directory, DateTime DateUtc, bool FromAdmin, bool Corporate) PluginSourceAtStartup { get; private set; }
        internal static string UpdaterSourceDirectoryAtStartup { get; private set; }
        public static string UpdaterNameProcess = "UpdaterENS";

        internal static (string Main, string Admin) CorporatePluginDirectories =>
            GetReleaseDirectories(CorporateUpdateRoot, PluginFolderName);

        internal static (string Main, string Admin) AlternativePluginDirectories =>
            GetAlternativeDirectories(AlternativePluginDirectory, PluginFolderName);

        internal static string GetUpdateSubfolder(string root, string name)
            => string.IsNullOrEmpty(root) ? string.Empty : Path.Combine(root, name);

        private static (string Main, string Admin) GetReleaseDirectories(string root, string folderName)
            => (GetUpdateSubfolder(root, folderName), GetUpdateSubfolder(root, folderName + "_Admin"));

        private static (string Main, string Admin) GetAlternativeDirectories(string directory, string folderName)
        {
            // Для прежней структуры публикации сохраняем административную сборку рядом с основной.
            string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string admin = string.Equals(Path.GetFileName(trimmed), folderName, StringComparison.OrdinalIgnoreCase)
                ? trimmed + "_Admin" : string.Empty;
            return (directory, admin);
        }

        internal static (string Directory, DateTime DateUtc, bool FromAdmin, bool Corporate) ResolvePluginSource()
            => ResolveUpdateSource(CorporatePluginDirectories, AlternativePluginDirectories, PluginFileName, UserIsAvtor);

        internal static string ResolveUpdaterSource() => ResolveUpdateSource(
            GetReleaseDirectories(CorporateUpdateRoot, UpdaterFolderName),
            GetAlternativeDirectories(AlternativeUpdaterDirectory, UpdaterFolderName),
            UpdaterFileName, UserIsAvtor).Directory;

        internal static (string Directory, DateTime DateUtc, bool FromAdmin, bool Corporate) ResolveUpdateSource(
            (string Main, string Admin) corporate, (string Main, string Admin) alternative,
            string fileName, bool isAuthor)
        {
            var preferred = FindNewestSource(corporate, fileName, isAuthor);
            if (preferred.Directory != null)
                return (preferred.Directory, preferred.DateUtc, preferred.FromAdmin, true);

            var fallback = FindNewestSource(alternative, fileName, isAuthor);
            return (fallback.Directory, fallback.DateUtc, fallback.FromAdmin, false);
        }

        private static (string Directory, DateTime DateUtc, bool FromAdmin) FindNewestSource(
            (string Main, string Admin) directories, string fileName, bool isAuthor)
        {
            DateTime main = GetUpdateFileTimeUtc(directories.Main, fileName);
            DateTime admin = isAuthor ? GetUpdateFileTimeUtc(directories.Admin, fileName) : DateTime.MinValue;
            if (main == DateTime.MinValue && admin == DateTime.MinValue)
                return (null, DateTime.MinValue, false);
            return admin >= main ? (directories.Admin, admin, true) : (directories.Main, main, false);
        }

        internal static string GetUpdateHistoryDirectory(string sourceDirectory, bool corporate)
        {
            if (corporate || string.IsNullOrEmpty(sourceDirectory))
                return CorporateUpdateRoot;

            string trimmed = sourceDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = Path.GetFileName(trimmed);
            return string.Equals(name, PluginFolderName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, PluginFolderName + "_Admin", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(trimmed) ?? sourceDirectory
                : sourceDirectory;
        }

        internal static DateTime GetPluginDllTimeUtc(string directory) => GetUpdateFileTimeUtc(directory, PluginFileName);

        private static DateTime GetUpdateFileTimeUtc(string directory, string fileName)
        {
            if (string.IsNullOrEmpty(directory)) return DateTime.MinValue;

            var file = new FileInfo(Path.Combine(directory, fileName));
            return file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
        }

        // Общая рабочая папка и её подкаталоги.
        internal const string DefaultMainFolder = CorporateUpdateRoot;
        public static string FolderMain { get; private set; } = DefaultMainFolder;

        public static string FolderStatistics => Path.Combine(FolderMain, "_statistics");
        public static string FolderTemp = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static string FolderStatisticsTemp = Path.Combine(FolderTemp, "_statistics");

        internal static (string Folder, bool Available) ResolveMainFolder(string primary, string alternative)
        {
            if (Directory.Exists(primary)) return (primary, true);

            if (!string.IsNullOrEmpty(alternative) &&
                !string.Equals(primary.TrimEnd('\\', '/'), alternative.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(alternative))
                return (alternative, true);

            return (primary, false);
        }


        //статистика удаленных элеметов
        public static string FolderStatisticsDelIds => Path.Combine(FolderStatistics, "_delElements");
        public static string FolderStatisticsDelIdsTemp => Path.Combine(FolderStatisticsTemp, "_delElements");

        //статистика ошибок Error
        public static string FolderStatisticsErrors=> Path.Combine(FolderStatistics, "_failures");
        public static string FolderStatisticsErrorsTemp => Path.Combine(FolderStatisticsTemp, "_failures");





        public static volatile bool IsTempFolders = false;
        

        // --- Контроль рабочего времени ---
        public static string UserTimeSourceDir =
            @"Y:\ГОСТЕВЫЕ\КОНСТРУКТОРЫ\Ерухаева Ирина\Индивидуальный табель\контроль рабочего времени";

        public static string UserTimeProcessPrefix = "WpfControlUserTime";


        //Для статистики ошибок
        public static string FolderErrorsLog => Path.Combine(FolderStatistics, "_errors");
        public static string FolderErrorsLogTemp => Path.Combine(FolderStatisticsTemp, "_errors");

        public static HashSet<string> Avtors = new HashSet<string> { "KVinogradov","kvinogradov", "KBocharov", "KReimer", "KZubakhina", "Npchelovod" };

        public static HashSet<string> IscludePCName = new HashSet<string> { "CALC" };
        public static bool IsExcludedPCName => IscludePCName.Contains(MachineName);

        public static volatile bool UserIsAvtor=false;



        public const string Password = "kerulen";
        public static volatile bool UserIsAdmin=false;//введен ли Пароль



        public static bool isInitialize =false;
        public static void Initializator()
        {
            if(isInitialize) { return; }
            InitialTimeCurrentSessia = DateTime.Now;

            // PluginSettings читает файл через FolderTemp. Выбираем папку после статической
            // инициализации, до запуска обновлятора и служб, которые сохраняют данные.
            var mainFolder = ResolveMainFolder(DefaultMainFolder, PluginSettings.AlternativeMainFolder);
            FolderMain = mainFolder.Folder;
            IsTempFolders = !mainFolder.Available;
            if (mainFolder.Available && !string.Equals(FolderMain, DefaultMainFolder, StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.CreateDirectory(FolderStatistics); }
                catch (IOException ex) { AppErrors.LogError(ex); }
                catch (UnauthorizedAccessException ex) { AppErrors.LogError(ex); }
            }

            // 1. Дата установленной Reinforcement.dll
            try
            {
                if (string.IsNullOrEmpty(TargetPluginDir))
                {
                    var loc = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(loc))
                        TargetPluginDir = Path.GetDirectoryName(loc);
                }
                DateTime dllTime = GetPluginDllTimeUtc(TargetPluginDir);
                DatePluginDll = dllTime == DateTime.MinValue ? dllTime : dllTime.ToLocalTime();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                DatePluginDll = DateTime.MinValue;
            }
            // 5. Пользователь/машина/автор
            try
            {
                UserName = Environment.UserName;
                MachineName = Environment.MachineName;
                UserName_MachineName = $"{UserName}_{MachineName}";
                if (!string.IsNullOrEmpty(UserName))
                {
                    if (Avtors.Contains(UserName))
                    {
                        UserIsAvtor = true;
                    }
                }
            }
            catch (Exception ex) { AppErrors.LogError(ex); }

            // 2. Пути temp / updater
            try
            {
                TempFolder = Path.GetTempPath();
                TempUpdaterDir = Path.Combine(TempFolder, "ENS_Updater");
                PluginSettings.TryNormalizeFolderPath(Environment.GetEnvironmentVariable("ENS_UPDATE_ROOT"), out string envRoot);
                AlternativePluginDirectory = string.IsNullOrEmpty(PluginSettings.AlternativePluginFolder)
                    ? GetUpdateSubfolder(envRoot, PluginFolderName) : PluginSettings.AlternativePluginFolder;
                AlternativeUpdaterDirectory = string.IsNullOrEmpty(PluginSettings.AlternativeUpdaterFolder)
                    ? GetUpdateSubfolder(envRoot, UpdaterFolderName) : PluginSettings.AlternativeUpdaterFolder;
                PluginSourceAtStartup = ResolvePluginSource();
                UpdaterSourceDirectoryAtStartup = ResolveUpdaterSource();
            }
            catch (Exception ex) { AppErrors.LogError(ex); }

            // 4. Версия (безопасно, но пусть будет)
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                Version = asm.GetName().Version;
                VersionString = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            }
            catch (Exception ex) { AppErrors.LogError(ex); }

            

            isInitialize = true;   // ← выставляем всегда в конце
        }



        public static DateTime GetLatestFileTime(string directoryPath)
        {
            if (string.IsNullOrEmpty(directoryPath) || !Directory.Exists(directoryPath))
                return DateTime.MinValue;

            try
            {
                var extensions = new[] { ".dll", ".exe" };
                var max = DateTime.MinValue;

                foreach (var p in Directory.EnumerateFiles(directoryPath, "*",
                                                           SearchOption.TopDirectoryOnly))
                {
                    if (!extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var t = File.GetLastWriteTime(p);
                        if (t > max) max = t;
                    }
                    catch { /* файл исчез между итерациями — пропускаем */ }
                }
                return max;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return DateTime.MinValue;
            }
        }

        //возврат рекомендуемого имени транзакции


        /// <summary>
        /// Разовая очистка целевой папки плагина от альтернативного потока Zone.Identifier.
        /// Вызывать из App.OnStartup ДО любой другой логики — лечит машины,
        /// на которых ранее остались «заражённые» файлы (HRESULT 0x80131515).
        /// </summary>
        /// 
        public static void CleanupTargetFolder(string folder)
        {
            try
            {

                RemoveZoneIdentifiersRecursively(folder);
            }
            catch (Exception ex)
            {
                try { AppErrors.LogError(ex); } catch { }
            }
        }
        public static bool IsExistProcessCurent(string updaterNameProcess)
        {
            //сейчас уже запущен данный процесс
            try
            {
                var procs = Process.GetProcessesByName(updaterNameProcess);
                bool running = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                return running;
            }
            catch
            {
                // Если не смогли узнать — считаем, что не запущен (лучше попробовать,
                // чем вообще не обновляться; второй уровень защиты — мьютекс в самом апдейтере).
                return false;
            }
        }
        /// <summary>
        /// Максимальная дата модификации .dll / .exe в директории (рекурсивно).
        /// DateTime.MinValue, если ничего не найдено / директории нет.
        /// </summary>
        public static DateTime GetDateTimeFolder(string sourceDir)
        {
            if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                return DateTime.MinValue;

            var max = new[] { "*.dll", "*.exe" }
                .SelectMany(mask => Directory.EnumerateFiles(sourceDir, mask, SearchOption.AllDirectories))
                .Select(File.GetLastWriteTime)
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();

            return max;
        }

        // Рекурсивное удаление альтернативного потока Zone.Identifier чтобы не показывать предупреждение «Этот файл получен из другой зоны»;
        /// Не бросает исключений. Безопасно вызывать на любой существующей папке.
        /// </summary>
        private static void RemoveZoneIdentifiersRecursively(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return;

            foreach (var filePath in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
                RemoveZoneIdentifier(filePath);
        }


        /// <summary>
        /// Удаляет альтернативный поток Zone.Identifier у одного файла.
        /// Никогда не бросает исключений.
        /// </summary>
        public static void RemoveZoneIdentifier(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            try
            {
                DeleteFile(filePath + ":Zone.Identifier");
                // Возвращаемое значение и GetLastWin32Error нас здесь не интересуют —
                // нас устраивает и «удалено», и «потока не было».
            }
            catch { }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteFile(string lpFileName);
    }
}
