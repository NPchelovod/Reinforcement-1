using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Windows.Forms;
using System.Drawing;
namespace UpdaterENS
{
    class Program
    {
        // Флаг, определяющий, нужно ли создавать резервные копии файлов.
        public static bool rezervCopy = false;

        private const int MaxLogLines = 50000;
        private const int LogRetentionDays = 15;
        const string mainDllName = "Reinforcement.dll";

        // UI-хук: каждое сообщение Log дублируется в окно (если оно есть).
        public static Action<string> ProgressCallback = null;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFile(string lpFileName);

        public enum UpdateOutcome
        {
            Success,      // файлы обновлены
            NothingToDo,  // уже актуально
            Failed        // надо повторить
        }

        [STAThread]
        static void Main(string[] args)
        {
            const string MutexName = "UpdaterENS_SingleInstance_7E1B4F6A";

            bool createdNew;
            using (var mutex = new Mutex(initiallyOwned: false, name: MutexName, createdNew: out createdNew))
            {
                bool acquired;
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.Zero, exitContext: false);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    Console.WriteLine("UpdaterENS is already running. Exiting.");
                    return;
                }

                try
                {
                    if (args.Length < 4)
                    {
                        MessageBox.Show(
                            "UpdaterENS: не переданы параметры командной строки.",
                            "ENS BIM Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    if (!int.TryParse(args[0], out int pid))
                    {
                        MessageBox.Show(
                            "UpdaterENS: неверный PID процесса Revit.",
                            "ENS BIM Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    // --- 1. Ждём завершения Revit БЕЗ показа окна ---
                    try
                    {
                        using (var p = Process.GetProcessById(pid))
                        {
                            p.WaitForExit();
                        }
                    }
                    catch (ArgumentException)
                    {
                        // Процесс уже завершён — идём дальше.
                    }

                    // --- 2. Проверяем, есть ли что обновлять ---
                    if (!IsUpdateNeeded(args))
                    {
                        // Если обновлять нечего — тихо выходим, окно НЕ показываем.
                        return;
                    }

                    // --- 3. Обновление нужно — показываем окно ---
                    System.Windows.Forms.Application.EnableVisualStyles();
                    System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

                    using (var form = new UpdateForm(args))
                    {
                        System.Windows.Forms.Application.Run(form);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"UI error: {ex.Message}. Falling back to console mode.");
                    try
                    {
                        RunUpdate(args);
                    }
                    catch (Exception ex2)
                    {
                        Console.WriteLine($"Fatal: {ex2.Message}");
                    }
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }
        public static bool IsUpdateNeeded(string[] args)
        {
            if (args.Length < 4) return false;
            if (!int.TryParse(args[0], out _)) return false;

            string mainSourceDir, adminSourceDir, targetDir;
            bool isAuthor;

            if (args.Length >= 6)
            {
                mainSourceDir = args[1];
                adminSourceDir = args[2];
                targetDir = args[3];
                isAuthor = args.Length > 6 && args[6] == "1";
            }
            else
            {
                mainSourceDir = args[1];
                adminSourceDir = null;
                targetDir = args[2];
                isAuthor = false;
            }

            string sourceDir = ChoosePluginSource(mainSourceDir, adminSourceDir, isAuthor);
            if (sourceDir == null) return false;
            if (PathsEqual(sourceDir, targetDir)) return false;

            DateTime sourceMaxUtc = GetMaxFileTimeUtc(sourceDir);
            DateTime targetMaxUtc = GetMaxFileTimeUtc(targetDir);

            if (sourceMaxUtc <= targetMaxUtc) return false;

            string srcMain = Path.Combine(sourceDir, mainDllName);
            string dstMain = Path.Combine(targetDir, mainDllName);

            if (File.Exists(srcMain))
            {
                bool mainDllNewer = !File.Exists(dstMain) ||
                    File.GetLastWriteTimeUtc(srcMain) > File.GetLastWriteTimeUtc(dstMain);
                if (!mainDllNewer) return false;
            }

            return true;
        }
        /// <summary>
        /// Выполняет полный цикл обновления. Возвращает исход.
        /// Статусы пишутся в лог и в ProgressCallback (если задан).
        /// </summary>
        public static UpdateOutcome RunUpdate(string[] args)
        {
            if (args.Length < 4)
            {
                Log(null, "Invalid arguments.");
                return UpdateOutcome.Failed;
            }

            if (!int.TryParse(args[0], out int pid))
            {
                Log(null, "Invalid PID.");
                return UpdateOutcome.Failed;
            }

            string mainSourceDir;
            string adminSourceDir;
            string targetDir;
            string backupDir;
            string logFile;
            bool isAuthor;
            bool legacyFormat;

            if (args.Length >= 6)
            {
                legacyFormat = false;
                mainSourceDir = args[1];
                adminSourceDir = args[2];
                targetDir = args[3];
                backupDir = args[4];
                logFile = args[5];
                isAuthor = args.Length > 6 && args[6] == "1";
            }
            else
            {
                legacyFormat = true;
                mainSourceDir = args[1];
                adminSourceDir = null;
                targetDir = args[2];
                backupDir = args[3];
                logFile = args.Length > 4 ? args[4] : null;
                isAuthor = false;
            }

            const string certSourceDir = @"Y:\Revit\_ЕС BIM_Плагин\0_Разработчику\Сертифицирование\Certs";
            EnsureCertificate(certSourceDir, logFile);

            TrimLogIfNeeded(logFile);

            Log(logFile, $"Update started at {DateTime.Now}. Waiting for process {pid} to exit...");
            Log(logFile, $"Format: {(legacyFormat ? "LEGACY" : "NEW")}");
            Log(logFile, $"Mode  : {(isAuthor ? "AUTHOR" : "USER")}");
            Log(logFile, $"Main source : {mainSourceDir}");
            if (!string.IsNullOrEmpty(adminSourceDir))
                Log(logFile, $"Admin source: {adminSourceDir}");
            Log(logFile, $"Target      : {targetDir}");
            Log(logFile, $"Backup      : {backupDir} (enabled={rezervCopy})");

            try
            {
                WaitForProcessExit(pid, logFile);
                Thread.Sleep(3000);

                if (PathsEqual(mainSourceDir, targetDir) ||
                    (!string.IsNullOrEmpty(adminSourceDir) && PathsEqual(adminSourceDir, targetDir)))
                {
                    Log(logFile, "Source equals target. Aborting.");
                    return UpdateOutcome.Failed;
                }

                if (!WaitForOtherRevitProcesses(pid, logFile))
                {
                    Log(logFile, "Обновление прервано: остались открытые окна Revit.");
                    return UpdateOutcome.Failed;
                }

                if (!WaitForTargetDllsFree(targetDir, logFile))
                {
                    Log(logFile, "Target dlls remained locked after retries. Aborting.");
                    return UpdateOutcome.Failed;
                }

                string sourceDir = ChoosePluginSource(mainSourceDir, adminSourceDir, isAuthor);

                if (sourceDir == null)
                {
                    Log(logFile, "No valid plugin source directory. Nothing to update.");
                    return UpdateOutcome.Failed;
                }

                Log(logFile, $"Resolved plugin source: {sourceDir}");

                int copied = CopyFilesAtomically(sourceDir, targetDir, backupDir, logFile);
                Log(logFile, $"Update completed. Files updated: {copied}");

                return copied == 0 ? UpdateOutcome.NothingToDo : UpdateOutcome.Success;
            }
            catch (Exception ex)
            {
                Log(logFile, $"Fatal error: {ex.Message}");
                return UpdateOutcome.Failed;
            }
        }
        static void Log(string logFile, string message)
        {
            Console.WriteLine(message);
            try { ProgressCallback?.Invoke(message); } catch { }

            if (!string.IsNullOrEmpty(logFile))
            {
                try
                {
                    string line = $"{DateTime.Now}: {message}\n";
                    string existing = File.Exists(logFile) ? File.ReadAllText(logFile) : "";
                    File.WriteAllText(logFile, line + existing);
                }
                catch { }
            }
        }
      

        private static string ChoosePluginSource(string mainDir, string adminDir, bool isAuthor)
        {
            bool mainOk = !string.IsNullOrWhiteSpace(mainDir) && Directory.Exists(mainDir);
            bool adminOk = isAuthor
                           && !string.IsNullOrWhiteSpace(adminDir)
                           && Directory.Exists(adminDir);

            if (!mainOk && !adminOk) return null;
            if (!adminOk) return mainDir;
            if (!mainOk) return adminDir;

            DateTime mainTime = GetMaxFileTimeUtc(mainDir);//GetDateTimeFolder
            DateTime adminTime = GetMaxFileTimeUtc(adminDir);

            return adminTime > mainTime ? adminDir : mainDir;
        }
        // -------------------------------------------------------------------
        // Ожидания
        // -------------------------------------------------------------------

        static void WaitForProcessExit(int pid, string logFile)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    Log(logFile, $"Ожидание закрытия процесса {pid}...");
                    p.WaitForExit();
                }
            }
            catch (ArgumentException)
            {
                Log(logFile, $"Процесс {pid} не найден. Считаем, что он уже закрыт.");
            }
        }

        /// <summary>
        /// Ждёт закрытия чужих процессов Revit (максимум 15 попыток).
        /// Если не дождались — возвращает false, чтобы UI показал кнопку "Повторить".
        /// </summary>
        static bool WaitForOtherRevitProcesses(int ownPid, string logFile)
        {
            const int maxAttempts = 15;
            int attempt = 0;

            while (attempt < maxAttempts)
            {
                attempt++;
                Process[] others;
                try
                {
                    others = Process.GetProcessesByName("Revit")
                                    .Where(p => p.Id != ownPid)
                                    .ToArray();
                }
                catch (Exception ex)
                {
                    Log(logFile, $"Ошибка получения списка процессов Revit: {ex.Message}");
                    return true;
                }

                int count = others.Length;

                if (count == 0)
                {
                    if (attempt > 1)
                        Log(logFile, "Все процессы Revit закрыты. Продолжаем обновление.");
                    return true;
                }

                int delaySec = attempt <= 5 ? 10 : 30;

                Log(logFile, $"Ожидание закрытия другого процесса Revit: " +
                             string.Join(", ", others.Select(p => p.Id)) +
                             $". Попытка {attempt}/{maxAttempts}. Повтор через {delaySec} сек...");

                foreach (var p in others) p.Dispose();

                Thread.Sleep(delaySec * 1000);
            }

            Log(logFile, "Другие процессы Revit так и не были закрыты (исчерпаны все попытки).");
            return false;
        }
        /// <summary>
        /// Проверяет, что все .dll в target-папке доступны для записи.
        /// Если что-то залочено — ждёт с интервалами 3, 9, 15, 25, 50 секунд.
        /// Возвращает true, если все dll освободились; false — если попытки исчерпаны.
        /// </summary>
        static bool WaitForTargetDllsFree(string targetDir, string logFile)
        {
            

            for (int attempt = 0; attempt <= delaysSec.Length; attempt++)
            {
                List<string> locked;
                try
                {
                    locked = Directory
                        .GetFiles(targetDir, "*.dll", SearchOption.AllDirectories)
                        .Where(f => !IsFileWritable(f))
                        .ToList();
                }
                catch (Exception ex)
                {
                    Log(logFile, $"WaitForTargetDllsFree scan error: {ex.Message}");
                    return true; // не смогли проверить — не блокируем обновление
                }

                if (locked.Count == 0)
                {
                    Log(logFile, "All target dll are writable.");
                    return true;
                }

                if (attempt == delaysSec.Length)
                {
                    Log(logFile, $"Still locked after retries: {string.Join(", ", locked)}");
                    return false;
                }

                int delay = delaysSec[attempt];
                Log(logFile, $"{locked.Count} target dll(s) still locked. " +
                             $"Retry in {delay} s... ({string.Join(", ", locked.Select(Path.GetFileName))})");
                Thread.Sleep(delay * 1000);
            }
            return false;
        }
        // -------------------------------------------------------------------
        // Копирование
        // -------------------------------------------------------------------

        static int CopyFilesAtomically(string sourceDir, string targetDir, string backupDir, string logFile = null)
        {
            if (!Directory.Exists(sourceDir))
                throw new DirectoryNotFoundException($"Source directory not found: {sourceDir}");

            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            sourceDir = Path.GetFullPath(sourceDir);
            targetDir = Path.GetFullPath(targetDir);
            backupDir = Path.GetFullPath(backupDir);


            CleanupOldTempFolders(targetDir, logFile);


            // 1. Гейт на уровне папки: обновляемся ТОЛЬКО если target-плагин СТАРЕЕ источника.
            // 1.dll/exe; отбор файлов — по !=. Раньше было: Триггер обновления — только DLL.
            //    Если хоть одна .dll в source новее (или её нет в target) — обновляем ВСЁ.
            //    Если все .dll одинаковые/старые — не делаем ничего.
           
            // Требуем, чтобы source был новее НЕ ТОЛЬКО по максимуму,
            // но и по "главной" dll плагина — это надёжнее от случайных touch'ей.
           
            DateTime sourceMaxUtc = GetMaxFileTimeUtc(sourceDir);
            DateTime targetMaxUtc = GetMaxFileTimeUtc(targetDir);

            // Гейт 1: плагин в source должен быть новее по максимуму.
            if (sourceMaxUtc <= targetMaxUtc)
            {
                Log(logFile,
                    $"No update needed: target plugin ({targetMaxUtc:u}) " +
                    $"is not older than source ({sourceMaxUtc:u}).");
                return 0;
            }

            // Гейт 2 (страховка от случайного touch): если главная dll есть в source —
            // она тоже должна быть новее, иначе считаем, что это не реальное обновление.
            string srcMain = Path.Combine(sourceDir, mainDllName);
            string dstMain = Path.Combine(targetDir, mainDllName);

            if (File.Exists(srcMain))
            {
                bool mainDllNewer =
                    !File.Exists(dstMain) ||
                    File.GetLastWriteTimeUtc(srcMain) > File.GetLastWriteTimeUtc(dstMain);

                if (!mainDllNewer)
                {
                    Log(logFile,
                        $"No update needed: main dll is not newer " +
                        $"(src={File.GetLastWriteTimeUtc(srcMain):u}, dst={File.GetLastWriteTimeUtc(dstMain):u}).");
                    return 0;
                }
            }
            // srcMain отсутствует → не блокируем, доверяем гейту по максимуму.
            // Сразу после проверки shouldUpdate = true, до стейджинга.
            // Снимаем зону с источника, если есть права. Не критично, если не получится —
            // staging всё равно вычистится по ходу.
            try
            {
                int srcCleaned = 0, srcFailed = 0;
                foreach (var f in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    if (RemoveZoneIdentifierVerified(f, null)) srcCleaned++;
                    else srcFailed++;
                }
                Log(logFile, $"Source zone cleanup: cleaned={srcCleaned}, failed={srcFailed}");
            }
            catch (Exception ex)
            {
                Log(logFile, $"Source zone cleanup skipped: {ex.Message}");
            }



            // 2. Раз обновляемся — берём ВСЕ файлы, но в список замены попадут
            //    только те, у которых дата модификации отличается от целевой
            //    (в любую сторону — свежее или старее), либо которых нет в target.
            var filesToUpdate = new List<string>();

            foreach (var sourceFilePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string relative = GetRelativePath(sourceDir, sourceFilePath);
                string targetFilePath = Path.Combine(targetDir, relative);

                if (!File.Exists(targetFilePath))
                {
                    filesToUpdate.Add(relative);
                    continue;
                }

                DateTime srcTime = File.GetLastWriteTimeUtc(sourceFilePath);
                DateTime dstTime = File.GetLastWriteTimeUtc(targetFilePath);

                // Даты совпадают — считаем файл идентичным, пропускаем.
                if (srcTime == dstTime)//if (srcTime > dstTime)
                    continue;

                filesToUpdate.Add(relative);
            }

            if (filesToUpdate.Count == 0)
            {
                Log(logFile, "Trigger fired, but all files have matching timestamps. Nothing to copy.");
                return 0;
            }

            Log(logFile, $"Files to update: {filesToUpdate.Count}");

            // 3. Staging внутри целевого диска — чтобы File.Replace был атомарным.
            string tempSubdir = Path.Combine(targetDir, $".update_tmp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempSubdir);

            foreach (var relative in filesToUpdate)
            {
                string sourceFilePath = Path.Combine(sourceDir, relative);
                string tempFilePath = Path.Combine(tempSubdir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(tempFilePath));
                File.Copy(sourceFilePath, tempFilePath, overwrite: true);
                // Ключевая точка: снимаем зону ЗДЕСЬ, а не после замены.
                // После этого любые File.Replace/File.Move понесут в target
                // уже «чистый» файл.
                RemoveZoneIdentifierVerified(tempFilePath, logFile);
                Log(logFile, $"Staged: {relative}");
            }
            // 4. Замена. Сначала DLL — они критичны.
            //    Если хоть одна DLL не заменилась, остальные файлы не трогаем:
            //    лучше остаться на старой версии целиком, чем получить рассинхрон
            //    "старая dll + новый xml/config".
            var dllFiles = new List<string>();
            var otherFiles = new List<string>();

            foreach (var relative in filesToUpdate)
            {
                if (relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    dllFiles.Add(relative);
                else
                    otherFiles.Add(relative);
            }

            // Главная сборка плагина — первой. Остальные — по алфавиту,
            // чтобы порядок замены был стабильным и предсказуемым.
            
            dllFiles = dllFiles
            .OrderBy(f => string.Equals(Path.GetFileName(f), mainDllName,
                                        StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

            otherFiles = otherFiles
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
            // 4. Замена.
            int updated = 0;
            int dllFailed = 0;
            string failedDll = null;
            // 4a. DLL
            foreach (var relative in dllFiles)
            {
                string tempFilePath = Path.Combine(tempSubdir, relative);
                string targetFilePath = Path.Combine(targetDir, relative);
                string backupFilePath = Path.Combine(backupDir, relative);

                if (TrySwapFile(tempFilePath, targetFilePath, backupFilePath, relative, logFile))
                {
                    updated++;
                }
                else
                {
                    dllFailed++; //хотя бы не расширяем «полу-состояние» дальше.
                    failedDll = relative;
                    Log(logFile,
                        $"Stopping dll replacement: '{relative}' failed. " +
                        $"Remaining {dllFiles.Count - updated - dllFailed} dll(s) will not be touched.");
                    
                    break;
                }
            }
            // 4b. Остальные файлы — только если все DLL заменились успешно.
            if (dllFailed == 0)
            {
                foreach (var relative in otherFiles)
                {
                    string tempFilePath = Path.Combine(tempSubdir, relative);
                    string targetFilePath = Path.Combine(targetDir, relative);
                    string backupFilePath = Path.Combine(backupDir, relative);

                    if (TrySwapFile(tempFilePath, targetFilePath, backupFilePath, relative, logFile))
                        updated++;
                }
            }
            else
            {
                Log(logFile,
               $"Skipped {otherFiles.Count} non-dll file(s): " +
               $"dll '{failedDll}' could not be replaced. " +
               "Plugin left on the previous version to avoid version mismatch.");
            }
            // 4c. Финальная страховка по всему target.
            int zoneFailed = 0;
            try
            {
                foreach (var file in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
                {
                    // Не трогаем staging-подпапку — её сейчас удалим.
                    if (file.StartsWith(tempSubdir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!RemoveZoneIdentifierVerified(file, logFile))
                        zoneFailed++;
                }

                Log(logFile, zoneFailed == 0
                    ? "Zone.Identifier stripped from target folder."
                    : $"Zone.Identifier cleanup: {zoneFailed} file(s) still blocked!");
            }
            catch (Exception ex)
            {
                Log(logFile, $"Zone.Identifier cleanup error: {ex.Message}");
            }
            // 5. Уборка.
            try
            {
                if (Directory.Exists(tempSubdir))
                {
                    Directory.Delete(tempSubdir, recursive: true);
                    Log(logFile, "Temporary folder deleted.");
                }
            }
            catch (Exception ex)
            {
                Log(logFile, $"Failed to delete temp folder: {ex.Message} " +
                             "Left for manual cleanup.");
            }

            return updated;
        }
        const int maxAttempts = 12;
        static bool TrySwapFile(string tempFilePath, string targetFilePath,
                                string backupFilePath, string relativePath, string logFile)
        {
            
            int attempt = 0;

            while (attempt < maxAttempts)
            {
                attempt++;

                if (!File.Exists(targetFilePath))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targetFilePath));
                        File.Move(tempFilePath, targetFilePath);
                        RemoveZoneIdentifierVerified(targetFilePath, logFile); ;
                        Log(logFile, $"Added: {relativePath}");
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Log(logFile, $"[{relativePath}] move (new file) attempt {attempt}: {ex.Message}");
                        SleepBackoff(attempt, logFile);
                        continue;
                    }
                }

                if (!IsFileWritable(targetFilePath))
                {
                    Log(logFile, $"[{relativePath}] still locked by another process (attempt {attempt}).");
                    SleepBackoff(attempt, logFile);
                    continue;
                }

                try
                {
                    string backupForReplace = null;
                    if (rezervCopy)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(backupFilePath));
                        if (File.Exists(backupFilePath))
                            File.Delete(backupFilePath);
                        backupForReplace = backupFilePath;
                    }

                    File.Replace(tempFilePath, targetFilePath,
                                 destinationBackupFileName: backupForReplace,
                                 ignoreMetadataErrors: true);
                    RemoveZoneIdentifierVerified(targetFilePath, logFile); ;   // ← добавить
                    Log(logFile, $"Replaced: {relativePath} (attempt {attempt})");
                    return true;
                }
                catch (Exception exReplace)
                {
                    Log(logFile, $"[{relativePath}] File.Replace attempt {attempt} failed: {exReplace.Message}");
                }

                string sideBak = targetFilePath + ".old_" + Guid.NewGuid().ToString("N");
                bool originalRenamed = false;
                try
                {
                    File.Move(targetFilePath, sideBak);
                    originalRenamed = true;

                    File.Move(tempFilePath, targetFilePath);
                    RemoveZoneIdentifierVerified(targetFilePath, logFile); ;   // ← добавить
                    try { File.Delete(sideBak); } catch { }

                    Log(logFile, $"Renamed-swap: {relativePath} (attempt {attempt})");
                    return true;
                }
                catch (Exception exMove)
                {
                    Log(logFile, $"[{relativePath}] rename-swap attempt {attempt} failed: {exMove.Message}");

                    try
                    {
                        if (originalRenamed && !File.Exists(targetFilePath) && File.Exists(sideBak))
                        {
                            File.Move(sideBak, targetFilePath);
                            Log(logFile, $"[{relativePath}] original restored.");
                        }
                        else if (File.Exists(sideBak))
                        {
                            File.Delete(sideBak);
                        }
                    }
                    catch (Exception exRestore)
                    {
                        Log(logFile, $"[{relativePath}] !!! FAILED TO RESTORE: {exRestore.Message}");
                    }

                    SleepBackoff(attempt, logFile);
                }
            }

            Log(logFile, $"Giving up on '{relativePath}' after {maxAttempts} attempts. " +
                         "Original file kept in place.");
            return false;
        }
        /// <summary>
        /// Удаляет альтернативный поток Zone.Identifier у файла.
        /// В .NET Framework File.Delete НЕ поддерживает ADS-пути ("file:stream")
        /// — он бросает NotSupportedException. Поэтому используем Win32 DeleteFile,
        /// который с этим форматом работает.
        /// Возвращает true, если поток отсутствует или успешно удалён.
        /// </summary>
        static bool RemoveZoneIdentifierVerified(string filePath, string logFile = null)
        {
            if (string.IsNullOrEmpty(filePath))
                return true;

            string zonePath = filePath + ":Zone.Identifier";

            // ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3 — потока нет, это норма.
            const int ERROR_FILE_NOT_FOUND = 2;
            const int ERROR_PATH_NOT_FOUND = 3;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (DeleteFile(zonePath))
                    return true; // поток был и удалён

                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
                    return true; // потока не было — тоже успех

                if (attempt == 3)
                {
                    try
                    {
                        Log(logFile,
                            $"RemoveZoneIdentifier FAILED for '{filePath}': Win32 error {err}");
                    }
                    catch { }
                    return false;
                }

                Thread.Sleep(150);
            }
            return false;
        }

        static void RemoveZoneIdentifier(string filePath)
        {
            RemoveZoneIdentifierVerified(filePath, null);
        }
        static bool IsFileWritable(string path)
        {
            if (!File.Exists(path)) return true;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open,
                                               FileAccess.ReadWrite, FileShare.None))
                {
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        // 3, 9, 15, 25, 50 с — и далее всегда 50 с.
        public static int[] delaysSec = { 3, 9, 15, 25, 50 };
        static void SleepBackoff(int attempt, string logFile)
        {
            
            
            int idx = Math.Min(Math.Max(attempt - 1, 0), delaysSec.Length - 1);
            int delayMs = delaysSec[idx] * 1000;

            Log(logFile, $"Retrying in {delayMs / 1000} s...");
            Thread.Sleep(delayMs);
        }

        // -------------------------------------------------------------------
        // Служебное
        // -------------------------------------------------------------------

        static void CleanupOldTempFolders(string targetDir, string logFile = null)
        {
            try
            {
                foreach (var dir in Directory.GetDirectories(targetDir, ".update_tmp_*", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        Directory.Delete(dir, recursive: true);
                        Log(logFile, $"Deleted old temp folder: {dir}");
                    }
                    catch (Exception ex)
                    {
                        Log(logFile, $"Failed to delete '{dir}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log(logFile, $"Error scanning for old temp folders: {ex.Message}");
            }
        }

        static string GetRelativePath(string basePath, string fullPath)
        {
            basePath = Path.GetFullPath(basePath);
            fullPath = Path.GetFullPath(fullPath);

            if (!basePath.EndsWith(Path.DirectorySeparatorChar.ToString()))
                basePath += Path.DirectorySeparatorChar;

            if (!fullPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Path '{fullPath}' is not inside '{basePath}'.");

            return fullPath.Substring(basePath.Length);
        }

        static bool PathsEqual(string p1, string p2)
        {
            string f1 = Path.GetFullPath(p1).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string f2 = Path.GetFullPath(p2).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(f1, f2, StringComparison.OrdinalIgnoreCase);
        }

       
        static void TrimLogIfNeeded(string logFile)
        {
            if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile))
                return;

            try
            {
                var lines = File.ReadAllLines(logFile);
                if (lines.Length == 0)
                    return;

                DateTime cutoff = DateTime.Now.AddDays(-LogRetentionDays);
                var kept = new List<string>(lines.Length);
                bool previousKept = true; // строки в файле: новые сверху → старые снизу

                foreach (var line in lines)
                {
                    DateTime ts;

                    if (TryParseLogTimestamp(line, out ts))
                    {
                        previousKept = ts >= cutoff;
                        if (previousKept)
                            kept.Add(line);
                    }
                    else
                    {
                        // Продолжение записи (например, вывод certutil) —
                        // тянем за предыдущей строкой.
                        if (previousKept)
                            kept.Add(line);
                    }
                }

                // Страховочный лимит по количеству строк.
                if (kept.Count > MaxLogLines)
                    kept = kept.Take(MaxLogLines).ToList();

                if (kept.Count != lines.Length)
                {
                    File.WriteAllLines(logFile, kept);
                    Console.WriteLine(
                        $"Log trimmed: kept {kept.Count} line(s), retention {LogRetentionDays} days.");
                }
            }
            catch
            {
                // Лог не критичен — не роняем обновление из-за ошибки обрезки.
            }
        }
        private static bool TryParseLogTimestamp(string line, out DateTime timestamp)
        {
            timestamp = DateTime.MinValue;

            if (string.IsNullOrEmpty(line))
                return false;

            // Формат строки: "01.12.2026 12:10:09: Сообщение"
            // Ищем ": " после времени, а не первое двоеточие в самой дате/времени.
            int idx = line.IndexOf(": ", StringComparison.Ordinal);
            if (idx <= 0)
                return false;

            string prefix = line.Substring(0, idx);

            string[] formats =
            {
            "dd.MM.yyyy H:mm:ss",
            "dd.MM.yyyy HH:mm:ss"
          };

            return DateTime.TryParseExact(
                       prefix,
                       formats,
                       CultureInfo.CurrentCulture,
                       DateTimeStyles.AssumeLocal,
                       out timestamp)
                   || DateTime.TryParseExact(
                       prefix,
                       formats,
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.AssumeLocal,
                       out timestamp)
                   || DateTime.TryParse(
                       prefix,
                       CultureInfo.CurrentCulture,
                       DateTimeStyles.AssumeLocal,
                       out timestamp);
        }
     

        // -------------------------------------------------------------------
        // Сертификат
        // -------------------------------------------------------------------

        private static bool IsCertTrusted(string subjectCn)
        {
            try
            {
                using (var store = new X509Store(StoreName.TrustedPublisher, StoreLocation.CurrentUser))
                {
                    store.Open(OpenFlags.ReadOnly);
                    foreach (var cert in store.Certificates)
                    {
                        if (cert.Subject.IndexOf($"CN={subjectCn}", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool CopyCertFolder(string sourceDir, string targetDir, string logFile)
        {
            try
            {
                if (!Directory.Exists(sourceDir))
                {
                    Log(logFile, $"Cert source dir not found: {sourceDir}");
                    return false;
                }

                if (!Directory.Exists(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                    Log(logFile, $"Created: {targetDir}");
                }

                foreach (var srcFile in Directory.GetFiles(sourceDir))
                {
                    string fileName = Path.GetFileName(srcFile);
                    string destFile = Path.Combine(targetDir, fileName);

                    if (fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
                    {
                        Log(logFile, $"Skipped (private key): {fileName}");
                        continue;
                    }

                    if (!File.Exists(destFile))
                    {
                        File.Copy(srcFile, destFile, overwrite: false);
                        Log(logFile, $"Copied: {fileName}");
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Log(logFile, $"Copy error: {ex.Message}");
                return false;
            }
        }

        private static int RunCertutil(string arguments, string logFile)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "certutil.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.StandardOutputEncoding = System.Text.Encoding.GetEncoding(866);
                psi.StandardErrorEncoding = System.Text.Encoding.GetEncoding(866);

                using (var p = Process.Start(psi))
                {
                    string stdout = p.StandardOutput.ReadToEnd();
                    string stderr = p.StandardError.ReadToEnd();

                    if (!p.WaitForExit(30000))
                    {
                        try { p.Kill(); } catch { }
                        Log(logFile, $"certutil timed out: {arguments}");
                        return -1;
                    }

                    Log(logFile, $"certutil (exit={p.ExitCode}): {arguments}");
                    if (!string.IsNullOrWhiteSpace(stdout))
                        Log(logFile, $"  out: {stdout.Trim()}");
                    if (!string.IsNullOrWhiteSpace(stderr))
                        Log(logFile, $"  err: {stderr.Trim()}");

                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Log(logFile, $"certutil launch error: {ex.Message}");
                return -1;
            }
        }

        private static void EnsureCertificate(string certSourceDir, string logFile)
        {
            const string targetDir = @"C:\Certs";
            const string certSubjectCn = "MyRevitPlugin";
            const string cerFileName = "MyRevitPlugin.cer";

            if (IsCertTrusted(certSubjectCn))
            {
                Log(logFile, $"Certificate '{certSubjectCn}' already trusted. Skipping.");
                return;
            }

            Log(logFile, $"Certificate '{certSubjectCn}' not found. Installing...");

            if (!CopyCertFolder(certSourceDir, targetDir, logFile))
            {
                Log(logFile, "Certificate installation aborted: copy failed.");
                return;
            }

            string cerPath = Path.Combine(targetDir, cerFileName);
            if (!File.Exists(cerPath))
            {
                Log(logFile, $"CER file not found: {cerPath}");
                return;
            }

            int rc1 = RunCertutil($"-user -addstore -f \"Root\" \"{cerPath}\"", logFile);
            int rc2 = RunCertutil($"-user -addstore -f \"TrustedPublisher\" \"{cerPath}\"", logFile);

            if (rc1 != 0 || rc2 != 0)
            {
                Log(logFile, "WARNING: certutil reported errors. Revit may still prompt.");
            }

            if (IsCertTrusted(certSubjectCn))
                Log(logFile, "Certificate installed and verified.");
            else
                Log(logFile, "Certificate installation could not be verified.");
        }

       
        private static DateTime GetMaxFileTimeUtc(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return DateTime.MinValue;

            return new[] { "*.dll", "*.exe" }
                .SelectMany(mask => Directory.EnumerateFiles(dir, mask, SearchOption.AllDirectories))
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();
        }


    }
    public class UpdateForm : Form
    {
        private readonly string[] args;
        private Label statusLabel;
        private Button retryButton;
        private Button closeButton;
        private volatile bool updateInProgress = false;
        private bool allowClose = false;

        public UpdateForm(string[] args)
        {
            this.args = args;
            BuildUi();
        }

        private void BuildUi()
        {
            Text = "ENS BIM Updater";
            Size = new Size(560, 320);
            MinimumSize = new Size(520, 260);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ControlBox = false;          // пока идёт обновление — нельзя закрыть
            TopMost = true;
            ShowInTaskbar = true;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9.75f);

            statusLabel = new System.Windows.Forms.Label
            {
                Left = 15,
                Top = 15,
                Width = 510,
                Height = 200,
                Text = "Начато обновление ENS BIM...",
                AutoSize = false,
                Font = new Font("Segoe UI", 10f),
            };
            Controls.Add(statusLabel);

            retryButton = new Button
            {
                Text = "Повторить попытку",
                Left = 15,
                Top = 230,
                Width = 245,
                Height = 38,
                Visible = false,
            };
            retryButton.Click += (s, e) => StartUpdate();
            Controls.Add(retryButton);

            closeButton = new Button
            {
                Text = "Закрыть",
                Left = 280,
                Top = 230,
                Width = 245,
                Height = 38,
                Visible = false,
            };
            closeButton.Click += (s, e) =>
            {
                allowClose = true;
                Close();
            };
            Controls.Add(closeButton);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartUpdate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (updateInProgress && !allowClose)
            {
                // Не даём случайно прервать обновление.
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        private void StartUpdate()
        {
            updateInProgress = true;
            allowClose = false;
            retryButton.Visible = false;
            closeButton.Visible = false;
            ControlBox = false;
            statusLabel.Text = "Начато обновление ENS BIM...\r\n\r\nПодготовка...";

            Program.ProgressCallback = msg =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired)
                {
                    try { BeginInvoke(new Action(() => SetStatus(msg))); } catch { }
                    return;
                }
                SetStatus(msg);
            };

            var thread = new Thread(() =>
            {
                Program.UpdateOutcome outcome;
                try
                {
                    outcome = Program.RunUpdate(args);
                }
                catch (Exception ex)
                {
                    try { Program.ProgressCallback?.Invoke($"Fatal: {ex.Message}"); } catch { }
                    outcome = Program.UpdateOutcome.Failed;
                }

                try
                {
                    BeginInvoke(new Action(() => OnUpdateCompleted(outcome)));
                }
                catch { /* форма уже закрыта */ }
            })
            {
                IsBackground = true,
                Name = "UpdateWorker"
            };
            thread.Start();
        }

        private void SetStatus(string msg)
        {
            // Обрезаем слишком длинные строки — статусное поле небольшое.
            if (msg.Length > 400) msg = msg.Substring(0, 400) + "…";
            statusLabel.Text = "Обновление ENS BIM...\r\n\r\n" + msg;
        }

        private void OnUpdateCompleted(Program.UpdateOutcome outcome)
        {
            updateInProgress = false;
            allowClose = true;

            if (outcome == Program.UpdateOutcome.Success ||
                outcome == Program.UpdateOutcome.NothingToDo)
            {
                statusLabel.Text = outcome == Program.UpdateOutcome.Success
                    ? "Обновление ENS BIM успешно завершено.\r\n\r\nОкно закроется автоматически..."
                    : "Обновление не требуется — установлена актуальная версия.\r\n\r\nОкно закроется автоматически...";

                var timer = new System.Windows.Forms.Timer { Interval = 1800 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    allowClose = true;
                    Close();
                };
                timer.Start();
            }
            else
            {
                statusLabel.Text =
                    "Не удалось загрузить обновление ENS BIM.\r\n\r\n" +
                    "Чтобы повторить:\r\n" +
                    "  1. Закройте все остальные окна Revit.\r\n" +
                    "  2. Нажмите «Повторить попытку».\r\n\r\n" +
                    "Подробности — в лог-файле.\r\n" +
                    "Пока окно открыто, обновление можно запустить заново.";

                retryButton.Visible = true;
                closeButton.Visible = true;
                ControlBox = true;
            }
        }
    }
}