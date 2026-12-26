using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography.X509Certificates;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Windows.Forms;
using System.Drawing;
using System.Runtime.Serialization;                 // [DataContract]/[DataMember]
using System.Runtime.Serialization.Json;             // DataContractJsonSerializer, JsonReaderWriterFactory
using System.Text;                                   // Encoding для писателя

namespace UpdaterENS
{
    /// <summary>
    /// Ждём сигнал Windows от одного живого процесса. Пока он существует, обновлять
    /// всё равно нельзя. После каждого выхода заново получаем актуальный список.
    /// </summary>
    internal sealed class RevitProcesses
    {
        private readonly string name;
        private readonly int session;

        internal RevitProcesses(string processName)
        {
            name = processName;
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
        }

        private bool Find(out Process found)
        {
            found = null;
            Process[] snapshot = null;
            try
            {
                snapshot = Process.GetProcessesByName(name);
                foreach (var process in snapshot)
                {
                    if (process.SessionId != session) continue;
                    found = process;
                    break;
                }
                return true;
            }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
            finally
            {
                if (snapshot != null)
                    foreach (var process in snapshot)
                        if (process != found) process.Dispose();
            }
        }

        internal bool AnyRunning()
        {
            if (!Find(out var process)) return true; // Не удалось проверить — заменять нельзя.
            if (process == null) return false;
            process.Dispose();
            return true;
        }

        internal void WaitUntilClosed()
        {
            while (true)
            {
                if (Find(out var process))
                {
                    if (process == null) return;
                    using (process)
                    {
                        try
                        {
                            // Если PID успели переиспользовать, не ждём посторонний процесс.
                            using (var live = Process.GetProcessById(process.Id))
                            {
                                if (live.HasExited || !string.Equals(live.ProcessName, name, StringComparison.OrdinalIgnoreCase)
                                    || live.SessionId != session) continue;
                                live.WaitForExit();
                            }
                            continue;
                        }
                        catch (ArgumentException) { continue; } // Процесс уже завершился.
                        catch (InvalidOperationException) { continue; }
                        catch (System.ComponentModel.Win32Exception) { } // Например, иной уровень прав.
                    }
                }
                // Только если Windows временно не даёт перечислить процессы или открыть дескриптор.
                Thread.Sleep(250);
            }
        }
    }

    class Program
    {
        public static bool rezervCopy = false;

        private const int MaxLogLines = 50000;
        private const int LogRetentionDays = 15;
        const string mainDllName = "Reinforcement.dll";

        public static Action<string> ProgressCallback = null;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteFile(string lpFileName);

        public enum UpdateOutcome
        {
            Success,
            NothingToDo,
            Deferred,
            Failed
        }

        // Имя совпадает с предыдущими версиями. По умолчанию область mutex — сеанс Windows.
        internal const string MutexName = "UpdaterENS_SingleInstance_7E1B4F6A";
        internal static readonly RevitProcesses Hosts = new RevitProcesses("Revit");

        // Короткий локальный журнал доступен из настроек даже при отказе сетевого диска.
        internal static void Record(string message)
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ENS_Updater");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "sessions.log");
                var previous = File.Exists(path) ? File.ReadLines(path).Take(49).ToArray() : new string[0];
                var entry = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "  " +
                    message.Replace('\n', ' ').Replace('\r', ' ');
                File.WriteAllLines(path, new[] { entry }.Concat(previous), Encoding.UTF8);
            }
            catch (Exception ex) { Trace.WriteLine(ex.Message); }
        }

        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length < 4 || !int.TryParse(args[0], out int pid) || pid <= 0)
            {
                MessageBox.Show("Не переданы параметры обновления или неверен PID Revit.",
                    "ENS BIM Updater", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (var mutex = new Mutex(false, MutexName))
            {
                try { if (!mutex.WaitOne(0)) return; }
                catch (AbandonedMutexException) { } // После сбоя право владения уже получено.

                try
                {
                    // PID родителя остаётся для журнала. Время жизни обновления определяют
                    // все Revit текущего сеанса, в том числе открытые после запуска EXE.
                    using (var protocol = new EventWaitHandle(true, EventResetMode.ManualReset, MutexName + "_AllRevit"))
                        Watch(args, pid);
                }
                catch (Exception ex)
                {
                    // Не запускать вторую установку из catch в обход проверки Revit.
                    Record("Ошибка наблюдения за Revit. " + ex.Message);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private static void Watch(string[] args, int pid)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            while (true)
            {
                using (var current = Process.GetCurrentProcess())
                    Record($"Ожидание выхода из Revit. Инициатор PID {pid}, сеанс {current.SessionId}, UpdaterENS PID {current.Id}.");
                Hosts.WaitUntilClosed();
                var check = Task.Run(() => IsUpdateNeeded(args));
                // Быстрый ответ "актуально" не требует окна. Медленная сетевая папка
                // не должна задерживать первое сообщение пользователю.
                ((IAsyncResult)check).AsyncWaitHandle.WaitOne(250);
                if (Hosts.AnyRunning()) continue;
                if (check.Status == TaskStatus.RanToCompletion && !check.Result)
                {
                    Record("Новой версии нет.");
                    if (Hosts.AnyRunning()) continue;
                    break;
                }

                using (var form = new UpdateForm(args, check))
                {
                    Application.Run(form);
                    if (form.Deferred) continue;
                }
                if (!Hosts.AnyRunning()) break;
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

            string sourceDir = ChoosePluginSource(args, mainSourceDir, adminSourceDir, isAuthor);
            if (sourceDir == null)
            {
                throw new IOException("Источник обновления недоступен.");
            }
            return !PathsEqual(sourceDir, targetDir) && HasNewerMainDll(sourceDir, targetDir);
        }

        public static UpdateOutcome RunUpdate(string[] args, CancellationToken token = default(CancellationToken))
        {
            if (args.Length < 4) { Log(null, "Invalid arguments."); return UpdateOutcome.Failed; }
            if (!int.TryParse(args[0], out int pid)) { Log(null, "Invalid PID."); return UpdateOutcome.Failed; }

            string mainSourceDir, adminSourceDir, targetDir, backupDir, logFile;
            bool isAuthor, legacyFormat;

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

            if (Hosts.AnyRunning()) return UpdateOutcome.Deferred;
            logFile = ResolveLogFile(logFile);
            Record("Начато обновление. Подробный журнал " + (logFile ?? "недоступен"));
            TrimLogIfNeeded(logFile);

            Log(logFile, $"Update started at {DateTime.Now}. Revit closed (launcher PID {pid}).");
            Log(logFile, $"Format: {(legacyFormat ? "LEGACY" : "NEW")}");
            Log(logFile, $"Mode  : {(isAuthor ? "AUTHOR" : "USER")}");
            Log(logFile, $"Main source : {mainSourceDir}");
            if (!string.IsNullOrEmpty(adminSourceDir))
                Log(logFile, $"Admin source: {adminSourceDir}");
            Log(logFile, $"Target      : {targetDir}");
            Log(logFile, "Rollback    : включён (локально, .rollback_tmp_* рядом с целью)");
            Log(logFile, $"Backup copy : {backupDir} (enabled={rezervCopy})");

            try
            {
                if (Hosts.AnyRunning()) return UpdateOutcome.Deferred;

                string sourceDir = ChoosePluginSource(args, mainSourceDir, adminSourceDir, isAuthor);
                if (sourceDir == null)
                {
                    Record("Ошибка. Источник с Reinforcement.dll недоступен.");
                    Log(logFile, "Источник с Reinforcement.dll недоступен.");
                    return UpdateOutcome.Failed;
                }
                if (PathsEqual(sourceDir, targetDir) || !HasNewerMainDll(sourceDir, targetDir))
                    return UpdateOutcome.NothingToDo;

                if (!WaitForTargetDllsFree(targetDir, logFile, token))
                {
                    if (Hosts.AnyRunning()) return UpdateOutcome.Deferred;
                    Record("Ошибка доступа к DLL в " + targetDir);
                    Log(logFile, "Не удалось получить доступ к файлам плагина.");
                    return UpdateOutcome.Failed;
                }

                if (Hosts.AnyRunning()) return UpdateOutcome.Deferred;
                const string certSourceDir = @"Y:\Revit\_ЕС BIM_Плагин\0_Разработчику\Сертифицирование\Certs";
                if (Directory.Exists(certSourceDir)) EnsureCertificate(certSourceDir, logFile);

                if (Hosts.AnyRunning()) return UpdateOutcome.Deferred;
                Log(logFile, $"Resolved plugin source: {sourceDir}");

                List<string> updatedFiles;
                ProgressCallback?.Invoke("Подготовка файлов…");
                int copied = CopyFilesAtomically(sourceDir, targetDir, backupDir,
                                                 out updatedFiles, logFile, token);
                if (copied < 0) return UpdateOutcome.Deferred;
                Log(logFile, $"Update completed. Files updated: {copied}");

                if (copied > 0)
                {
                    Record($"Установлено файлов {copied}. Источник {sourceDir}. Назначение {targetDir}");
                    SaveUpdateInfoJson(logFile, sourceDir, targetDir,
                                       copied, updatedFiles, isAuthor, pid);
                }

                return copied == 0 ? UpdateOutcome.NothingToDo : UpdateOutcome.Success;
            }
            catch (OperationCanceledException)
            {
                Log(logFile, "Update cancelled by user.");
                return UpdateOutcome.Failed;
            }
            catch (Exception ex)
            {
                Record("Ошибка установки. " + ex.Message);
                Log(logFile, $"Fatal error: {ex.Message}");
                return UpdateOutcome.Failed;
            }
        }

        private static string ResolveLogFile(string requestedPath)
        {
            if (!string.IsNullOrWhiteSpace(requestedPath))
            {
                try
                {
                    string path = Path.GetFullPath(requestedPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (File.Open(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { }
                    return path;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
            }

            string localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ENS_Updater");
            try
            {
                Directory.CreateDirectory(localDir);
                return Path.Combine(localDir, "UpdaterENS.log");
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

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

        // -------------------------------------------------------------------
        // Ожидания (с поддержкой отмены)
        // -------------------------------------------------------------------

        /// <summary>
        /// Проверяет, что все .dll в target-папке доступны для записи.
        /// Прерывается при отмене token.
        /// </summary>
        static bool WaitForTargetDllsFree(string targetDir, string logFile,
                                  CancellationToken token = default(CancellationToken))
        {
            for (int attempt = 0; attempt <= delaysSec.Length; attempt++)
            {
                if (Hosts.AnyRunning()) return false;
                List<string> locked;
                try
                {
                    locked = Directory
                        .GetFiles(targetDir, "*.dll", SearchOption.AllDirectories)
                        .Where(f => !IsFileWritable(f))
                        .ToList();
                }
                catch (DirectoryNotFoundException)
                {
                    return !Directory.Exists(targetDir);
                }
                catch (Exception ex)
                {
                    Log(logFile, $"WaitForTargetDllsFree scan error: {ex.Message}");
                    return false;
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

                ProgressCallback?.Invoke("Windows ещё освобождает файлы плагина. Повторим автоматически…");
                int delay = delaysSec[attempt];
                Log(logFile, $"{locked.Count} target dll(s) still locked. " +
                             $"Retry in {delay} s... ({string.Join(", ", locked.Select(Path.GetFileName))})");

                try
                {
                    for (int i = 0; i < delay; ++i)
                    {
                        SleepInterruptible(1000, token);
                        if (Hosts.AnyRunning()) return false;
                    }
                }
                catch (OperationCanceledException)
                {
                    Log(logFile, "Ожидание освобождения dll отменено.");
                    return false;
                }
            }
            return false;
        }

        // -------------------------------------------------------------------
        // Копирование
        // -------------------------------------------------------------------

        static int CopyFilesAtomically(
         string sourceDir, string targetDir, string backupDir,
         out List<string> updatedFilesList,                          // <-- НОВОЕ
         string logFile = null,
         CancellationToken token = default(CancellationToken))
        {
            updatedFilesList = new List<string>();                       // <-- НОВОЕ
            if (!Directory.Exists(sourceDir))
                throw new DirectoryNotFoundException($"Source directory not found: {sourceDir}");

            if (!Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            sourceDir = Path.GetFullPath(sourceDir);
            targetDir = Path.GetFullPath(targetDir);
            backupDir = Path.GetFullPath(backupDir);

            CleanupOldTempFolders(targetDir, logFile);

            if (!HasNewerMainDll(sourceDir, targetDir))
            {
                Log(logFile, "Reinforcement.dll в источнике отсутствует или не новее установленной.");
                return 0;
            }

            var filesToUpdate = new List<string>();

            foreach (var sourceFilePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                string relative = GetRelativePath(sourceDir, sourceFilePath);
                string targetFilePath = Path.Combine(targetDir, relative);

                if (!File.Exists(targetFilePath))
                {
                    filesToUpdate.Add(relative);
                    continue;
                }

                DateTime srcTime = File.GetLastWriteTimeUtc(sourceFilePath);
                DateTime dstTime = File.GetLastWriteTimeUtc(targetFilePath);

                if (srcTime == dstTime && new FileInfo(sourceFilePath).Length == new FileInfo(targetFilePath).Length)
                    continue;

                filesToUpdate.Add(relative);
            }

            if (filesToUpdate.Count == 0)
            {
                Log(logFile, "Trigger fired, but all files have matching timestamps. Nothing to copy.");
                return 0;
            }

            Log(logFile, $"Files to update: {filesToUpdate.Count}");

            string tempSubdir = Path.Combine(targetDir, $".update_tmp_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempSubdir);

            foreach (var relative in filesToUpdate)
            {
                token.ThrowIfCancellationRequested();
                string sourceFilePath = Path.Combine(sourceDir, relative);
                string tempFilePath = Path.Combine(tempSubdir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(tempFilePath));
                File.Copy(sourceFilePath, tempFilePath, overwrite: true);
                RemoveZoneIdentifierVerified(tempFilePath, logFile);
                Log(logFile, $"Staged: {relative}");
            }

            var dllFiles = new List<string>();
            var otherFiles = new List<string>();

            foreach (var relative in filesToUpdate)
            {
                if (relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    dllFiles.Add(relative);
                else
                    otherFiles.Add(relative);
            }

            dllFiles = dllFiles
                .OrderBy(f => string.Equals(Path.GetFileName(f), mainDllName,
                                            StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            otherFiles = otherFiles
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Копирование с сервера может длиться минуты. Последняя проверка
            // непосредственно перед заменой. При повторном запуске ждём снова.
            if (Hosts.AnyRunning())
            {
                try { Directory.Delete(tempSubdir, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Log(logFile, "Revit запущен снова. Установка отложена.");
                return -1;
            }

            ProgressCallback?.Invoke("Установка файлов плагина…");
            // Копии заменяемых файлов для отката. Держим локально, в папке плагина
            // (тот же том, что и цель): бэкап на шаре ненадёжен — если она недоступна,
            // File.Replace вообще не сможет записать копию, и обновление сорвётся.
            string rollbackDir = Path.Combine(targetDir, $".rollback_tmp_{Guid.NewGuid():N}");
            var replacedFiles = new List<ReplacedFile>();

            string failedFile = null;

            foreach (var relative in dllFiles.Concat(otherFiles))
            {
                string tempFilePath = Path.Combine(tempSubdir, relative);
                string targetFilePath = Path.Combine(targetDir, relative);
                string rollbackFilePath = Path.Combine(rollbackDir, relative);
                string backupFilePath = Path.Combine(backupDir, relative);

                bool hadOriginal = File.Exists(targetFilePath);

                if (TrySwapFile(tempFilePath, targetFilePath, rollbackFilePath, backupFilePath,
                                relative, logFile, token))
                {
                    replacedFiles.Add(new ReplacedFile(relative, hadOriginal));
                    updatedFilesList.Add(relative);
                }
                else
                {
                    // File.Replace может переместить оригинал в backup и затем вернуть ошибку.
                    if (hadOriginal && (File.Exists(rollbackFilePath) || !File.Exists(targetFilePath)))
                        replacedFiles.Add(new ReplacedFile(relative, hadOriginal: true));
                    failedFile = relative;
                    break;
                }
            }

            // ---- Сбой посреди замены: возвращаем уже заменённые файлы на место ----
            if (failedFile != null)
            {
                int restored = RollbackFiles(targetDir, rollbackDir, replacedFiles, logFile);
                bool fullyRestored = restored == replacedFiles.Count;

                if (fullyRestored)
                {
                    try { if (Directory.Exists(rollbackDir)) Directory.Delete(rollbackDir, recursive: true); }
                    catch { }
                }
                else
                {
                    Log(logFile,
                        $"!!! Не все файлы удалось вернуть. Копии оставлены в '{rollbackDir}' — " +
                        "восстановите вручную или переустановите плагин.");
                }

                updatedFilesList.Clear();

                string recovery = fullyRestored
                    ? "Плагин возвращён к предыдущей версии."
                    : $"Откат неполный. Копии для восстановления находятся в «{rollbackDir}».";
                throw new InvalidOperationException($"Не удалось заменить «{failedFile}». {recovery} " +
                    $"Восстановлено файлов: {restored} из {replacedFiles.Count}.");
            }

            int updated = replacedFiles.Count;

            // Старые DLL сохраняем локально навсегда: новая сборка может оказаться
            // плохой, и откатиться будет нечем. На шару ничего не пишем.
            string localBackup = KeepLocalDllBackup(rollbackDir, targetDir, logFile);
            if (!string.IsNullOrEmpty(localBackup))
                Log(logFile, $"Local dll backup kept: {localBackup}");

            // Рабочие копии для откката больше не нужны — из них уже забрали DLL.
            try
            {
                bool originalDllsPresent = replacedFiles.Any(file => file.HadOriginal &&
                    file.Relative.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
                if (originalDllsPresent && string.IsNullOrEmpty(localBackup))
                {
                    Log(logFile, $"Рабочие копии DLL оставлены в «{rollbackDir}».");
                }
                else if (Directory.Exists(rollbackDir))
                {
                    Directory.Delete(rollbackDir, recursive: true);
                    Log(logFile, "Rollback folder deleted.");
                }
            }
            catch (Exception ex)
            {
                Log(logFile, $"Failed to delete rollback folder: {ex.Message}");
            }

            int zoneFailed = 0;
            try
            {
                foreach (var file in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
                {
                    if (file.StartsWith(tempSubdir, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (file.StartsWith(rollbackDir, StringComparison.OrdinalIgnoreCase))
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

        /// <summary>Что уже заменено в целевой папке — нужно для откката.</summary>
        private struct ReplacedFile
        {
            public readonly string Relative;
            /// <summary>true — файл был и лежит копией в rollback; false — файл новый, откат = удалить.</summary>
            public readonly bool HadOriginal;

            public ReplacedFile(string relative, bool hadOriginal)
            {
                Relative = relative;
                HadOriginal = hadOriginal;
            }
        }

        /// <summary>
        /// Возвращает ранее заменённые файлы из копий в <paramref name="rollbackDir"/>.
        /// Идём в обратном порядке — так состояние отккатывается к исходному.
        /// Возвращает число успешно восстановленных файлов.
        /// </summary>
        static int RollbackFiles(string targetDir, string rollbackDir,
                                 List<ReplacedFile> replaced, string logFile)
        {
            if (replaced == null || replaced.Count == 0) return 0;

            Log(logFile, $"Rolling back {replaced.Count} file(s)...");

            int restored = 0;

            for (int i = replaced.Count - 1; i >= 0; i--)
            {
                ReplacedFile item = replaced[i];
                string targetFilePath = Path.Combine(targetDir, item.Relative);
                string rollbackFilePath = Path.Combine(rollbackDir, item.Relative);

                try
                {
                    if (item.HadOriginal)
                    {
                        if (!File.Exists(rollbackFilePath))
                        {
                            Log(logFile, $"!!! Cannot roll back '{item.Relative}': copy is missing.");
                            continue;
                        }

                        File.Copy(rollbackFilePath, targetFilePath, overwrite: true);
                        RemoveZoneIdentifierVerified(targetFilePath, logFile);
                    }
                    else
                    {
                        // файла раньше не было — убираем новый
                        if (File.Exists(targetFilePath)) File.Delete(targetFilePath);
                    }

                    restored++;
                    Log(logFile, $"Rolled back: {item.Relative}");
                }
                catch (Exception ex)
                {
                    Log(logFile, $"!!! FAILED to roll back '{item.Relative}': {ex.Message}");
                }
            }

            return restored;
        }

        /// <summary>
        /// Необязательная копия на шару (rezervCopy). Ошибка здесь не должна срывать
        /// обновление: локальная копия для откката уже есть.
        /// </summary>
        static void KeepExternalBackup(string rollbackFilePath, string backupFilePath,
                                       string relativePath, string logFile)
        {
            if (!rezervCopy) return;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(backupFilePath));
                if (File.Exists(backupFilePath)) File.Delete(backupFilePath);
                File.Copy(rollbackFilePath, backupFilePath);
            }
            catch (Exception ex)
            {
                Log(logFile, $"[{relativePath}] external backup skipped: {ex.Message}");
            }
        }

        // -------------------------------------------------------------------
        // Локальный бэкап старых dll
        // -------------------------------------------------------------------

        /// <summary>Сколько последних наборов бэкапа храним для одной папки плагина.</summary>
        private const int LocalBackupSetsToKeep = 3;

        /// <summary>
        /// Складывает локально старые версии заменённых dll:
        /// <c>%LOCALAPPDATA%\UpdaterENS\Backup\&lt;имя папки плагина&gt;\&lt;ГГГГ-ММ-ДД_ЧЧ-ММ-СС&gt;</c>.
        /// Храним последние <see cref="LocalBackupSetsToKeep"/> наборов, более старые удаляем.
        /// На шару ничего не пишем.
        /// Возвращает путь к набору или null, если сохранять нечего.
        /// </summary>
        static string KeepLocalDllBackup(string rollbackDir, string targetDir, string logFile)
        {
            try
            {
                if (string.IsNullOrEmpty(rollbackDir) || !Directory.Exists(rollbackDir)) return null;

                var dllFiles = Directory.GetFiles(rollbackDir, "*.dll", SearchOption.AllDirectories);
                if (dllFiles.Length == 0) return null;

                string backupRoot = GetLocalBackupRoot(targetDir);
                Directory.CreateDirectory(backupRoot);

                string setName = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string setDir = Path.Combine(backupRoot, setName);

                // две сборки в одну секунду — не перезаписываем предыдущую
                if (Directory.Exists(setDir))
                    setDir = Path.Combine(backupRoot, setName + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));

                int saved = 0;

                foreach (string file in dllFiles)
                {
                    try
                    {
                        string relative = GetRelativePath(rollbackDir, file);
                        string dest = Path.Combine(setDir, relative);

                        Directory.CreateDirectory(Path.GetDirectoryName(dest));

                        // Copy, а не Move: папка плагина может быть на другом томе
                        File.Copy(file, dest, overwrite: true);
                        saved++;
                    }
                    catch (Exception ex)
                    {
                        Log(logFile, $"Local backup: cannot save '{file}': {ex.Message}");
                    }
                }

                if (saved != dllFiles.Length)
                {
                    try { if (Directory.Exists(setDir)) Directory.Delete(setDir, recursive: true); } catch { }
                    Log(logFile, $"Local dll backup incomplete: saved {saved} of {dllFiles.Length}.");
                    return null;
                }

                Log(logFile, $"Local dll backup: {saved} file(s) -> {setDir}");

                CleanupOldLocalBackups(backupRoot, logFile);
                return setDir;
            }
            catch (Exception ex)
            {
                Log(logFile, $"Local dll backup failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Папка локальных бэкапов для конкретной папки плагина.
        /// По умолчанию <c>%LOCALAPPDATA%\UpdaterENS\Backup\&lt;имя папки плагина&gt;</c>.
        /// Корень можно переопределить переменной окружения
        /// <c>UPDATERENS_BACKUP_ROOT</c> — например, чтобы держать копии на другом диске.
        /// </summary>
        static string GetLocalBackupRoot(string targetDir)
        {
            string name = "plugin";
            try
            {
                string full = Path.GetFullPath(targetDir)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                string folderName = Path.GetFileName(full);
                if (!string.IsNullOrEmpty(folderName)) name = folderName;
            }
            catch { }

            string overridden = Environment.GetEnvironmentVariable("UPDATERENS_BACKUP_ROOT");
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                try { return Path.Combine(Path.GetFullPath(overridden), name); }
                catch { /* кривой путь — падаем на путь по умолчанию */ }
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "UpdaterENS", "Backup", name);
        }

        /// <summary>Оставляет только последние наборы локального бэкапа.</summary>
        static void CleanupOldLocalBackups(string backupRoot, string logFile)
        {
            try
            {
                var sets = Directory.GetDirectories(backupRoot)
                    .OrderByDescending(d => Directory.GetCreationTime(d))
                    .ToList();

                for (int i = LocalBackupSetsToKeep; i < sets.Count; i++)
                {
                    try
                    {
                        Directory.Delete(sets[i], recursive: true);
                        Log(logFile, $"Deleted old local backup: {sets[i]}");
                    }
                    catch (Exception ex)
                    {
                        Log(logFile, $"Failed to delete old local backup '{sets[i]}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log(logFile, $"Local backup cleanup failed: {ex.Message}");
            }
        }

        const int maxAttempts = 12;

        /// <summary>
        /// Ставит новый файл на место старого, сохраняя копию старого в
        /// <paramref name="rollbackFilePath"/> — по ней вызывающий откатит обновление,
        /// если следующий файл заменить не удастся.
        /// </summary>
        static bool TrySwapFile(string tempFilePath, string targetFilePath, string rollbackFilePath,
                        string backupFilePath, string relativePath, string logFile,
                        CancellationToken token = default(CancellationToken))
        {
            int attempt = 0;

            while (attempt < maxAttempts)
            {
                if (token.IsCancellationRequested) return false;
                attempt++;

                if (!File.Exists(targetFilePath))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targetFilePath));
                        File.Move(tempFilePath, targetFilePath);
                        RemoveZoneIdentifierVerified(targetFilePath, logFile);
                        Log(logFile, $"Added: {relativePath}");
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Log(logFile, $"[{relativePath}] move (new file) attempt {attempt}: {ex.Message}");
                        try { SleepBackoff(attempt, logFile, token); }
                        catch (OperationCanceledException) { Log(logFile, $"[{relativePath}] cancelled."); return false; }
                        continue;
                    }
                }

                if (!IsFileWritable(targetFilePath))
                {
                    Log(logFile, $"[{relativePath}] still locked by another process (attempt {attempt}).");
                    try { SleepBackoff(attempt, logFile, token); }
                    catch (OperationCanceledException) { Log(logFile, $"[{relativePath}] cancelled."); return false; }
                    continue;
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(rollbackFilePath));
                    File.Replace(tempFilePath, targetFilePath,
                                 destinationBackupFileName: rollbackFilePath,
                                 ignoreMetadataErrors: true);
                    RemoveZoneIdentifierVerified(targetFilePath, logFile);
                    KeepExternalBackup(rollbackFilePath, backupFilePath, relativePath, logFile);
                    Log(logFile, $"Replaced: {relativePath} (attempt {attempt})");
                    return true;
                }
                catch (Exception exReplace)
                {
                    Log(logFile, $"[{relativePath}] File.Replace attempt {attempt} failed: {exReplace.Message}");
                    if (File.Exists(rollbackFilePath) || !File.Exists(targetFilePath)) return false;

                    try { SleepBackoff(attempt, logFile, token); }
                    catch (OperationCanceledException) { Log(logFile, $"[{relativePath}] cancelled."); return false; }
                }
            }

            Log(logFile, $"Giving up on '{relativePath}' after {maxAttempts} attempts.");
            return false;
        }

        /// <summary>
        /// Удаляет альтернативный поток Zone.Identifier у файла.
        /// </summary>
        static bool RemoveZoneIdentifierVerified(string filePath, string logFile = null)
        {
            if (string.IsNullOrEmpty(filePath))
                return true;

            string zonePath = filePath + ":Zone.Identifier";

            const int ERROR_FILE_NOT_FOUND = 2;
            const int ERROR_PATH_NOT_FOUND = 3;

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                if (DeleteFile(zonePath))
                    return true;

                int err = Marshal.GetLastWin32Error();
                if (err == ERROR_FILE_NOT_FOUND || err == ERROR_PATH_NOT_FOUND)
                    return true;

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

        static void SleepBackoff(int attempt, string logFile, CancellationToken token = default(CancellationToken))
        {
            int idx = Math.Min(Math.Max(attempt - 1, 0), delaysSec.Length - 1);
            int delayMs = delaysSec[idx] * 1000;

            Log(logFile, $"Retrying in {delayMs / 1000} s...");
            SleepInterruptible(delayMs, token);
        }

        /// <summary>
        /// Спит ms миллисекунд, но прерывается при отмене token.
        /// Если отменено — бросает OperationCanceledException.
        /// </summary>
        static void SleepInterruptible(int ms, CancellationToken token = default(CancellationToken))
        {
            if (ms <= 0) return;

            if (token.CanBeCanceled)
            {
                if (token.WaitHandle.WaitOne(ms))
                    throw new OperationCanceledException(token);
            }
            else
            {
                Thread.Sleep(ms);
            }
        }

        // -------------------------------------------------------------------
        // Служебное
        // -------------------------------------------------------------------

        static void CleanupOldTempFolders(string targetDir, string logFile = null)
        {
            // Каталоги .rollback_tmp_* могут содержать единственную копию оригиналов.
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

        private static string ChoosePluginSource(string[] args, string mainDir, string adminDir, bool isAuthor)
        {
            if (args.Length < 11)
                return ChoosePluginSource(mainDir, adminDir, isAuthor);

            return ChoosePluginSource(args[7], args[8], isAuthor)
                ?? ChoosePluginSource(args[9], args[10], isAuthor);
        }

        private static string ChoosePluginSource(string mainDir, string adminDir, bool isAuthor)
        {
            DateTime mainTime = GetMainDllTimeUtc(mainDir);
            DateTime adminTime = isAuthor ? GetMainDllTimeUtc(adminDir) : DateTime.MinValue;

            if (mainTime == DateTime.MinValue && adminTime == DateTime.MinValue) return null;
            return adminTime >= mainTime ? adminDir : mainDir;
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
                bool previousKept = true;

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
                        if (previousKept)
                            kept.Add(line);
                    }
                }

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
            }
        }

        private static bool TryParseLogTimestamp(string line, out DateTime timestamp)
        {
            timestamp = DateTime.MinValue;

            if (string.IsNullOrEmpty(line))
                return false;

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

        private static bool HasNewerMainDll(string sourceDir, string targetDir)
            => GetMainDllTimeUtc(sourceDir) > GetMainDllTimeUtc(targetDir);

        private static DateTime GetMainDllTimeUtc(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return DateTime.MinValue;
            var mainDll = new FileInfo(Path.Combine(dir, mainDllName));
            return mainDll.Exists ? mainDll.LastWriteTimeUtc : DateTime.MinValue;
        }

        /// <summary>Путь к JSON-файлу статистики рядом с логом: <logDir>\Json\<имя_лога>.json</summary>
        public static string GetUpdateInfoJsonPath(string logFile)
        {
            if (string.IsNullOrEmpty(logFile)) return null;
            string logDir = Path.GetDirectoryName(logFile);
            if (string.IsNullOrEmpty(logDir)) return null;
            string logName = Path.GetFileNameWithoutExtension(logFile);
            return Path.Combine(logDir, "Json", logName + ".json");
        }

        /// <summary>Сохраняет JSON со сведениями об установке. Вызывать только при удачном апдейте.</summary>
        public static void SaveUpdateInfoJson(
            string logFile,
            string sourceDir,
            string targetDir,
            int filesUpdated,
            List<string> updatedFiles,
            bool isAuthor,
            int pid)
        {
            if (string.IsNullOrEmpty(logFile)) return;

            try
            {
                string jsonPath = GetUpdateInfoJsonPath(logFile);
                if (jsonPath == null) return;

                Directory.CreateDirectory(Path.GetDirectoryName(jsonPath));

                var now = DateTime.Now;
                var utcNow = DateTime.UtcNow;

                string fileVer = "", prodVer = "";
                try
                {
                    string mainDllPath = Path.Combine(targetDir, mainDllName);
                    if (File.Exists(mainDllPath))
                    {
                        var vi = FileVersionInfo.GetVersionInfo(mainDllPath);
                        fileVer = vi.FileVersion ?? "";
                        prodVer = vi.ProductVersion ?? "";
                    }
                }
                catch { }

                string updaterVer = "";
                try { updaterVer = typeof(Program).Assembly.GetName().Version?.ToString() ?? ""; } catch { }

                var info = new UpdateInfo
                {
                    InstalledDate = now.ToString("yyyy-MM-dd"),
                    InstalledTime = now.ToString("HH:mm:ss"),
                    InstalledAtLocal = now.ToString("yyyy-MM-ddTHH:mm:ss"),
                    InstalledAtUtc = utcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    MainDllVersion = fileVer,
                    MainDllFileVersion = fileVer,
                    MainDllProductVersion = prodVer,
                    UpdaterVersion = updaterVer,
                    FilesUpdated = filesUpdated,
                    SourceDir = sourceDir,
                    TargetDir = targetDir,
                    UserName = Environment.UserName,
                    MachineName = Environment.MachineName,
                    IsAuthor = isAuthor,
                    RevitPid = pid.ToString(),
                    UpdatedFiles = updatedFiles?.ToArray() ?? new string[0]
                };

                var ser = new DataContractJsonSerializer(typeof(UpdateInfo));
                using (var ms = new MemoryStream())
                {
                    // pretty-print с отступами — удобно смотреть глазами
                    using (var writer = JsonReaderWriterFactory.CreateJsonWriter(
                               ms, Encoding.UTF8, ownsStream: true, indent: true, indentChars: "  "))
                    {
                        ser.WriteObject(writer, info);
                        writer.Flush();
                    }
                    File.WriteAllBytes(jsonPath, ms.ToArray());
                }

                Log(logFile, $"Update info JSON saved: {jsonPath}");
            }
            catch (Exception ex)
            {
                Log(logFile, $"Failed to save update info JSON: {ex.Message}");
            }
        }
    }

    // ===================================================================
    //  Форма обновления
    // ===================================================================
    public sealed class UpdateForm : Form
    {
        private readonly string[] args;
        private readonly Task<bool> check;
        private readonly Label title = new Label();
        private readonly Label detail = new Label();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Button retry = new Button();
        private readonly Button close = new Button();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private bool busy = true;
        internal bool Deferred { get; private set; }

        internal UpdateForm(string[] args, Task<bool> check)
        {
            this.args = args;
            this.check = check;
            Text = "Обновление ЕС BIM";
            Font = new Font("Segoe UI", 10f);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(488, 196);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            TopMost = true;
            BackColor = Color.White;

            title.SetBounds(24, 20, 440, 36);
            title.Font = new Font(Font.FontFamily, 14f, FontStyle.Bold);
            title.ForeColor = Color.FromArgb(18, 64, 96);
            title.Text = "Проверяем обновления ЕС BIM";
            detail.SetBounds(24, 66, 440, 70);
            detail.Text = "Все экземпляры Revit закрыты. Проверяем версию плагина…";
            progress.SetBounds(24, 149, 440, 8);
            progress.Style = ProgressBarStyle.Marquee;
            retry.SetBounds(174, 140, 168, 36);
            retry.Text = "Повторить попытку";
            retry.Click += async (s, e) => await InstallAsync();
            close.SetBounds(352, 140, 112, 36);
            close.Text = "Закрыть";
            close.Click += (s, e) => Close();
            close.Visible = retry.Visible = false;
            Controls.AddRange(new Control[] { title, detail, progress, retry, close });
            timer.Tick += (s, e) =>
            {
                // Окно ошибки, оставленное открытым, не должно мешать следующему сеансу.
                if (!retry.Visible || Program.Hosts.AnyRunning()) Finish(retry.Visible);
            };
            FormClosed += (s, e) => timer.Dispose();
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                await Task.Yield();
                bool needed = await check;
                if (Program.Hosts.AnyRunning()) { Finish(true); return; }
                if (!needed) { Program.Record("Новой версии нет."); Finish(false); return; }
                await InstallAsync();
            }
            catch (Exception ex) { Program.Record("Ошибка проверки. " + ex.Message); ShowFailure(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }

        private void Finish(bool deferred)
        {
            Deferred = deferred;
            busy = false;
            Close();
        }

        private async Task InstallAsync()
        {
            timer.Stop();
            busy = true;
            TopMost = true;
            close.Visible = retry.Visible = false;
            progress.Visible = true;
            title.Text = "Начато обновление ЕС BIM";
            const string notice = "\r\nНе запускайте Revit и не выключайте компьютер.";
            detail.Text = "Проверяем файлы плагина…" + notice;
            var ui = new Progress<string>(text => { if (busy && !IsDisposed) detail.Text = text + notice; });
            Program.ProgressCallback = ((IProgress<string>)ui).Report;
            Program.UpdateOutcome result;
            try { result = await Task.Run(() => Program.RunUpdate(args)); }
            catch (Exception ex) { Program.Record("Ошибка установки. " + ex.Message); result = Program.UpdateOutcome.Failed; }
            finally { Program.ProgressCallback = null; }

            if (result == Program.UpdateOutcome.Deferred) { Program.Record("Revit запущен снова. Установка отложена."); Finish(true); return; }
            if (result == Program.UpdateOutcome.Failed) { ShowFailure(); return; }
            if (result == Program.UpdateOutcome.NothingToDo) Program.Record("Новой версии нет.");
            busy = false;
            progress.Visible = false;
            title.Text = result == Program.UpdateOutcome.Success
                ? "ЕС BIM обновлён" : "Установлена актуальная версия";
            detail.Text = "Можно запускать Revit или выключить компьютер.\r\nОкно закроется автоматически.";
            timer.Interval = 1800;
            timer.Start();
        }

        private void ShowFailure()
        {
            if (Program.Hosts.AnyRunning()) { Finish(true); return; }
            busy = false;
            TopMost = false;
            progress.Visible = false;
            title.Text = "Не удалось обновить ЕС BIM";
            detail.Text = "Проверьте подключение к папке обновлений и доступ к файлам плагина. Затем повторите попытку.";
            close.Visible = retry.Visible = true;
            timer.Interval = 1000;
            timer.Start();
        }
    }
    [DataContract]
    public class UpdateInfo
    {
        [DataMember(Name = "installedDate", Order = 1)] public string InstalledDate { get; set; }   // "2024-12-10"
        [DataMember(Name = "installedTime", Order = 2)] public string InstalledTime { get; set; }   // "15:30:45"
        [DataMember(Name = "installedAtLocal", Order = 3)] public string InstalledAtLocal { get; set; }
        [DataMember(Name = "installedAtUtc", Order = 4)] public string InstalledAtUtc { get; set; }

        [DataMember(Name = "mainDllVersion", Order = 5)] public string MainDllVersion { get; set; }
        [DataMember(Name = "mainDllFileVersion", Order = 6)] public string MainDllFileVersion { get; set; }
        [DataMember(Name = "mainDllProductVersion", Order = 7)] public string MainDllProductVersion { get; set; }
        [DataMember(Name = "updaterVersion", Order = 8)] public string UpdaterVersion { get; set; }

        [DataMember(Name = "filesUpdated", Order = 9)] public int FilesUpdated { get; set; }
        [DataMember(Name = "sourceDir", Order = 10)] public string SourceDir { get; set; }
        [DataMember(Name = "targetDir", Order = 11)] public string TargetDir { get; set; }

        [DataMember(Name = "userName", Order = 12)] public string UserName { get; set; }
        [DataMember(Name = "machineName", Order = 13)] public string MachineName { get; set; }
        [DataMember(Name = "isAuthor", Order = 14)] public bool IsAuthor { get; set; }
        [DataMember(Name = "revitPid", Order = 15)] public string RevitPid { get; set; }
        [DataMember(Name = "updatedFiles", Order = 16)] public string[] UpdatedFiles { get; set; }
    }
}
