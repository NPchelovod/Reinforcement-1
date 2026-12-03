using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Runtime.ConstrainedExecution;
using System.Globalization;
namespace UpdaterENS
{
    class Program
    {
        // Флаг, определяющий, нужно ли создавать резервные копии файлов.
        public static bool rezervCopy = false;

        // Максимальное число строк, которое хранится в лог-файле.
        // Страховочный лимит, чтобы файл не рос бесконечно.
        // Основное ограничение — по возрасту записей: 15 дней.
        private const int MaxLogLines = 50000;
        private const int LogRetentionDays = 15;
        const string mainDllName = "Reinforcement.dll";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFile(string lpFileName);

        // Аргументы: pid, sourceDir, targetDir, backupDir, [logFile]
        static void Main(string[] args)
        {
            // Single-instance lock.
            // Имя без префикса — мьютекс в рамках текущей сессии пользователя,
            // чего достаточно для нескольких окон Revit под одним логином.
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
                    // Предыдущий экземпляр упал, не освободив мьютекс.
                    acquired = true;
                }

                if (!acquired)
                {
                    Console.WriteLine("UpdaterENS is already running. Exiting.");
                    return;
                }

                try
                {
                    Run(args);
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static void Run(string[] args)
        {
            if (args.Length < 4)
            {
                Console.WriteLine("Usage (new): UpdaterENS.exe <pid> <mainSource> <adminSource> " +
                                  "<targetDir> <backupDir> <logFile> [isAuthor]");
                Console.WriteLine("Usage (old): UpdaterENS.exe <pid> <sourceDir> <targetDir> " +
                                  "<backupDir> [logFile]");
                return;
            }

            if (!int.TryParse(args[0], out int pid))
            {
                Console.WriteLine("Invalid PID");
                return;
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
                // --- Новый формат ---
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
                // --- Legacy ---
                // Старый плагин уже сам выбрал папку и передал её как args[1].
                // admin-папку и авторство он не знает — считаем, что не автор.
                legacyFormat = true;
                mainSourceDir = args[1];
                adminSourceDir = null;
                targetDir = args[2];
                backupDir = args[3];
                logFile = args.Length > 4 ? args[4] : null;
                isAuthor = false;
            }
            const string certSourceDir = @"Y:\Revit\_ЕС BIM_Плагин\0_Разработчику\Сертифицирование\Certs";
            //const string certSourceDir = @"Y:\Revit\_ЕС BIM_Плагин\3_Установка\Certs";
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
                    return;
                }

                WaitForOtherRevitProcessesIndefinitely(pid, logFile);
                // Даже после выхода процессов Windows может держать хендлы на dll
                // ещё несколько секунд. Даём ОС «дожать» это — иначе File.Replace
                // на первом же шаге упрётся в «file in use».
                if (!WaitForTargetDllsFree(targetDir, logFile))
                {
                    Log(logFile, "Target dlls remained locked. Aborting; will retry on next Revit launch.");
                    return;
                }
                // «Последний момент»: если за время работы Revit автор что-то
                // дописал в admin — здесь это увидим и учтём.
                // В legacy-режиме adminSourceDir == null → вернётся mainSourceDir.
                string sourceDir = ChoosePluginSource(mainSourceDir, adminSourceDir, isAuthor);

                if (sourceDir == null)
                {
                    Log(logFile, "No valid plugin source directory. Nothing to update.");
                    return;
                }

                Log(logFile, $"Resolved plugin source: {sourceDir}");

                int copied = CopyFilesAtomically(sourceDir, targetDir, backupDir, logFile);
                Log(logFile, $"Update completed. Files updated: {copied}");
            }
            catch (Exception ex)
            {
                Log(logFile, $"Fatal error: {ex.Message}");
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
                    Log(logFile, $"Waiting for process {pid} to exit...");
                    p.WaitForExit();
                }
            }
            catch (ArgumentException)
            {
                Log(logFile, $"Process {pid} not found. Assuming it's already closed.");
            }
        }

        /// <summary>
        /// Ждёт закрытия чужих процессов Revit без ограничения по времени.
        /// Логирует: первое обнаружение, изменение количества процессов
        /// и далее не чаще, чем раз в logIntervalSec (по умолчанию 5 минут).
        /// </summary>
        static void WaitForOtherRevitProcessesIndefinitely(int ownPid, string logFile)
        {
            const int pollIntervalMs = 5000;
            const int logIntervalSec = 6000;   // 5 минут — было 60

            bool loggedFirstTime = false;


            DateTime lastLog = DateTime.MinValue;
            int lastCount = -1;

            while (true)
            {
                Process[] others;
                try
                {
                    others = Process.GetProcessesByName("Revit")
                                    .Where(p => p.Id != ownPid)
                                    .ToArray();
                }
                catch (Exception ex)
                {
                    Log(logFile, $"Enum Revit processes failed: {ex.Message}");
                    return; // не смогли проверить — считаем, что свободно
                }

                int count = others.Length;

                if (count == 0)
                {
                    if (loggedFirstTime)
                        Log(logFile, "All Revit processes have exited. Proceeding with update.");
                    return;
                }

                bool shouldLog =
                    !loggedFirstTime ||
                    count != lastCount ||
                    (DateTime.Now - lastLog).TotalSeconds >= logIntervalSec;

                if (shouldLog)
                {
                    Log(logFile, $"Waiting for {count} other Revit process(es): " +
                                 string.Join(", ", others.Select(p => p.Id)));
                    lastLog = DateTime.Now;
                    loggedFirstTime = true;
                    lastCount = count;
                }

                foreach (var p in others) p.Dispose();
                Thread.Sleep(pollIntervalMs);
            }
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

        /// <summary>
        /// Добавка в начало файла, стары записи в низ сдвигаются
        /// </summary>
        /// <param name="logFile"></param>
        /// <param name="message"></param>
        static void Log(string logFile, string message)
        {
            Console.WriteLine(message);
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
        //static void TrimLogIfNeeded(string logFile)
        //{
        //    if (string.IsNullOrEmpty(logFile) || !File.Exists(logFile))
        //        return;

        //    try
        //    {
        //        var lines = File.ReadAllLines(logFile);
        //        if (lines.Length > MaxLogLines)
        //        {
        //            var lastLines = lines.Skip(lines.Length - MaxLogLines);
        //            File.WriteAllLines(logFile, lastLines);
        //            Console.WriteLine($"Log trimmed to last {MaxLogLines} lines.");
        //        }
        //    }
        //    catch { }
        //}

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

        /// <summary>
        /// Возвращает максимальную дату модификации файлов .dll или .exe в директории.
        /// Если файлов нет или директория не существует, возвращает DateTime.MinValue.
        /// </summary>
        private static DateTime GetDateTimeFolder(string sourceDir)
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
}