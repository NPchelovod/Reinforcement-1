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
        internal static string AlternativeUpdateRoot { get; private set; } = string.Empty;
        public static string UpdateRoot { get; private set; } = CorporateUpdateRoot;
        public static string UpdaterSourceDir => Path.Combine(UpdateRoot, "UpdaterENS");
        public static string UpdaterSourceDirAvtor => Path.Combine(UpdateRoot, "UpdaterENS_Admin");

        public static string SourcePluginDir => GetPluginSourceDirectory(UpdateRoot, isAdmin: false);
        public static string SourcePluginDirAvtor => GetPluginSourceDirectory(UpdateRoot, isAdmin: true);

        public static string BackupDir => Path.Combine(UpdateRoot, "RezervCopy");
        public static string LogUpdaterFile;
        public static string UpdaterNameProcess = "UpdaterENS";

        private static string GetAlternativeUpdateRoot()
        {
            string savedRoot = PluginSettings.AlternativeUpdateRoot;
            if (!string.IsNullOrEmpty(savedRoot)) return savedRoot;

            string configured = Environment.GetEnvironmentVariable("ENS_UPDATE_ROOT");
            return PluginSettings.TryNormalizeFolderPath(configured, out string envRoot) ? envRoot : string.Empty;
        }

        internal static string ResolveUpdateRoot(string corporateRoot, string alternativeRoot, bool isAuthor)
        {
            if (string.IsNullOrEmpty(alternativeRoot) ||
                GetPluginDllTimeUtc(GetPluginSourceDirectory(corporateRoot, isAdmin: false)) != DateTime.MinValue ||
                (isAuthor && GetPluginDllTimeUtc(GetPluginSourceDirectory(corporateRoot, isAdmin: true)) != DateTime.MinValue))
                return corporateRoot;

            return alternativeRoot;
        }

        internal static string GetPluginSourceDirectory(string root, bool isAdmin)
            => string.IsNullOrEmpty(root) ? string.Empty : Path.Combine(root, isAdmin ? "ES_BIM_Плагин_Admin" : "ES_BIM_Плагин");

        internal static DateTime GetPluginDllTimeUtc(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return DateTime.MinValue;

            var file = new FileInfo(Path.Combine(directory, "Reinforcement.dll"));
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
                AlternativeUpdateRoot = GetAlternativeUpdateRoot();
                UpdateRoot = ResolveUpdateRoot(CorporateUpdateRoot, AlternativeUpdateRoot, UserIsAvtor);
                TempFolder = Path.GetTempPath();
                TempUpdaterDir = Path.Combine(TempFolder, "ENS_Updater");
                TempUpdaterExe = Path.Combine(TempUpdaterDir, "UpdaterENS.exe");
                LogUpdaterFile = Path.Combine(BackupDir,
                    $"{Environment.UserName}_{Environment.MachineName}_log.txt");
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
