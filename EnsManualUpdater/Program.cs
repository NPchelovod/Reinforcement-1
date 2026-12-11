using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace EnsManualUpdater
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Проверка сборки без показа окна: "Обновлятор ENS.exe" --selftest
            if (args.Length > 0 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (var form = new MainForm())
                    {
                        return 0;
                    }
                }
                catch (Exception ex)
                {
                    try
                    {
                        File.WriteAllText(
                            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "selftest.error.txt"),
                            ex.ToString(), new UTF8Encoding(true));
                    }
                    catch
                    {
                    }
                    return 1;
                }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }

    /// <summary>
    /// Ручная установка версии плагина ENS BIM. Нужна тем, у кого не сработало
    /// автоматическое обновление: закрыть Revit, запустить этот exe, выбрать папку
    /// с версией (по умолчанию — общая папка на Y:) и нажать «Установить версию».
    /// </summary>
    internal sealed class MainForm : Form
    {
        private const string DefaultSourceFolder =
            @"Y:\Revit\_ЕС BIM_Плагин\0_Разработчику\ES_BIM_Плагин";

        private static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EnsManualUpdater");

        private readonly TextBox _sourceBox = new TextBox();
        private readonly TextBox _targetBox = new TextBox();
        private readonly Label _sourceInfo = new Label();
        private readonly Label _targetInfo = new Label();
        private readonly Label _status = new Label();
        private readonly TextBox _logBox = new TextBox();
        private readonly Button _installButton = new Button();
        private readonly Button _checkButton = new Button();
        private readonly Button _openTargetButton = new Button();

        private bool _busy;

        public MainForm()
        {
            BuildUi();
            LoadSettings();
            RefreshInfo();
        }

        // ==================================================================
        //  Интерфейс
        // ==================================================================

        private void BuildUi()
        {
            Text = "Обновлятор ENS";
            Width = 820;
            Height = 640;
            MinimumSize = new Size(720, 540);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.75f);
            Padding = new Padding(10);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 10
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // заголовок
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // подсказка
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // источник: подпись
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // приёмник: подпись
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58)); // версии
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50)); // кнопки
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44)); // статус
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // журнал

            var title = new Label
            {
                Text = "Обновлятор ENS",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 2)
            };
            root.Controls.Add(title, 0, 0);

            var subtitle = new Label
            {
                Text = "Ручная установка версии плагина ENS BIM. Перед установкой закройте Revit.",
                ForeColor = Color.DimGray,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 12)
            };
            root.Controls.Add(subtitle, 0, 1);

            root.Controls.Add(MakeCaption("Папка с версией (источник):"), 0, 2);
            root.Controls.Add(MakePathRow(_sourceBox, () => BrowseFolder(_sourceBox, "Выберите папку с версией плагина")), 0, 3);

            root.Controls.Add(MakeCaption("Куда установить (папка плагина Revit):"), 0, 4);
            root.Controls.Add(MakePathRow(_targetBox, () => BrowseFolder(_targetBox, "Выберите папку плагина Revit (ENSPlugin)")), 0, 5);

            var info = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 6, 0, 6)
            };
            info.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            info.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            _sourceInfo.AutoSize = true;
            _sourceInfo.Text = "В источнике: —";
            _targetInfo.AutoSize = true;
            _targetInfo.Text = "Установлено: —";
            info.Controls.Add(_sourceInfo, 0, 0);
            info.Controls.Add(_targetInfo, 0, 1);
            root.Controls.Add(info, 0, 6);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0, 2, 0, 6)
            };

            _checkButton.Text = "Проверить";
            _checkButton.Width = 110;
            _checkButton.Height = 34;
            _checkButton.Click += (s, e) => RefreshInfo();
            buttons.Controls.Add(_checkButton);

            _installButton.Text = "Установить версию";
            _installButton.Width = 190;
            _installButton.Height = 34;
            _installButton.Font = new Font("Segoe UI", 9.75f, FontStyle.Bold);
            _installButton.Click += async (s, e) => await InstallAsync();
            buttons.Controls.Add(_installButton);

            _openTargetButton.Text = "Открыть папку плагина";
            _openTargetButton.Width = 190;
            _openTargetButton.Height = 34;
            _openTargetButton.Click += (s, e) => OpenFolder(_targetBox.Text.Trim());
            buttons.Controls.Add(_openTargetButton);

            root.Controls.Add(buttons, 0, 7);

            _status.Dock = DockStyle.Fill;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Text = "Выберите папку с версией и нажмите «Установить версию».";
            _status.ForeColor = Color.DimGray;
            root.Controls.Add(_status, 0, 8);

            _logBox.Dock = DockStyle.Fill;
            _logBox.Multiline = true;
            _logBox.ReadOnly = true;
            _logBox.ScrollBars = ScrollBars.Vertical;
            _logBox.Font = new Font("Consolas", 9f);
            _logBox.BackColor = Color.White;
            root.Controls.Add(_logBox, 0, 9);

            Controls.Add(root);
        }

        private static Label MakeCaption(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Margin = new Padding(0, 8, 0, 4)
            };
        }

        private static Control MakePathRow(TextBox box, Action browse)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };

            var button = new Button
            {
                Text = "Обзор…",
                Dock = DockStyle.Right,
                Width = 100
            };
            button.Click += (s, e) => browse();

            box.Dock = DockStyle.Fill;

            panel.Controls.Add(box);
            panel.Controls.Add(button);
            return panel;
        }

        private void BrowseFolder(TextBox box, string description)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = description;
                dialog.ShowNewFolderButton = false;

                string current = box.Text.Trim();
                if (Directory.Exists(current))
                    dialog.SelectedPath = current;

                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    box.Text = dialog.SelectedPath;
                    RefreshInfo();
                }
            }
        }

        private void OpenFolder(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                {
                    MessageBox.Show(this, "Папка не найдена:\r\n" + folder,
                        "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + folder + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось открыть папку:\r\n" + ex.Message,
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _sourceBox.Enabled = !busy;
            _targetBox.Enabled = !busy;
            _checkButton.Enabled = !busy;
            _installButton.Enabled = !busy;
            _openTargetButton.Enabled = !busy;
            Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        }

        // ==================================================================
        //  Информация о версиях
        // ==================================================================

        private sealed class DllInfo
        {
            public bool Exists;
            public string Version;
            public DateTime Date;
            public long Size;
        }

        private static DllInfo ReadDll(string folder)
        {
            var info = new DllInfo();
            try
            {
                string path = Path.Combine(folder ?? "", "Reinforcement.dll");
                if (!File.Exists(path)) return info;

                var file = new FileInfo(path);
                info.Exists = true;
                info.Date = file.LastWriteTime;
                info.Size = file.Length;
                info.Version = FileVersionInfo.GetVersionInfo(path).FileVersion ?? "";
            }
            catch
            {
                info.Exists = false;
            }

            return info;
        }

        private void RefreshInfo()
        {
            var source = ReadDll(_sourceBox.Text.Trim());
            var target = ReadDll(_targetBox.Text.Trim());

            if (source.Exists)
            {
                _sourceInfo.Text = "В источнике: версия " + FormatVersion(source.Version) +
                                   " от " + source.Date.ToString("dd.MM.yyyy HH:mm") +
                                   " (" + FormatSize(source.Size) + ")";
                _sourceInfo.ForeColor = Color.Black;
            }
            else
            {
                _sourceInfo.Text = "В источнике: Reinforcement.dll не найден";
                _sourceInfo.ForeColor = Color.Firebrick;
            }

            if (target.Exists)
            {
                _targetInfo.Text = "Установлено: версия " + FormatVersion(target.Version) +
                                   " от " + target.Date.ToString("dd.MM.yyyy HH:mm") +
                                   " (" + FormatSize(target.Size) + ")";
                _targetInfo.ForeColor = Color.Black;
            }
            else
            {
                _targetInfo.Text = "Установлено: плагин не найден (будет установлен заново)";
                _targetInfo.ForeColor = Color.DarkOrange;
            }

            _installButton.Enabled = !_busy && source.Exists;
        }

        private static string FormatVersion(string version)
        {
            return string.IsNullOrWhiteSpace(version) ? "неизвестна" : version;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0";
            double mb = bytes / (1024.0 * 1024.0);
            return mb >= 1.0 ? mb.ToString("0.##") + " МБ" : (bytes / 1024.0).ToString("0") + " КБ";
        }

        // ==================================================================
        //  Установка
        // ==================================================================

        private async Task InstallAsync()
        {
            if (_busy) return;

            string source = _sourceBox.Text.Trim().Trim('"');
            string target = _targetBox.Text.Trim().Trim('"');

            if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
            {
                MessageBox.Show(this, "Папка с версией не найдена:\r\n" + source,
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!File.Exists(Path.Combine(source, "Reinforcement.dll")))
            {
                MessageBox.Show(this, "В выбранной папке нет Reinforcement.dll:\r\n" + source,
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string revitPids = GetRevitProcessIds();
            if (revitPids != null)
            {
                MessageBox.Show(this,
                    "Revit запущен (PID " + revitPids + ").\r\n\r\n" +
                    "Закройте Revit и повторите установку.",
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DllInfo src = ReadDll(source);
            DllInfo dst = ReadDll(target);

            if (dst.Exists && src.Date < dst.Date)
            {
                var answer = MessageBox.Show(this,
                    "В источнике версия старше установленной.\r\n\r\n" +
                    "Источник: " + src.Date.ToString("dd.MM.yyyy HH:mm") + "\r\n" +
                    "Установлено: " + dst.Date.ToString("dd.MM.yyyy HH:mm") + "\r\n\r\n" +
                    "Продолжить и заменить установленную версию?",
                    "Обновлятор ENS", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }

            var confirm = MessageBox.Show(this,
                "Установить версию:\r\n" + src.Date.ToString("dd.MM.yyyy HH:mm") +
                " (" + FormatVersion(src.Version) + ")\r\n\r\n" +
                "Куда: " + target + "\r\n\r\n" +
                "Продолжить?",
                "Установка версии", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirm != DialogResult.Yes) return;

            SetBusy(true);
            _status.ForeColor = Color.DimGray;
            _status.Text = "Установка…";
            _logBox.AppendText(Environment.NewLine + "=== Установка " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + " ===" + Environment.NewLine);
            Log("Источник: " + source);
            Log("Куда:     " + target);

            string error = null;
            int copied = 0;

            try
            {
                copied = await Task.Run(() => InstallCore(source, target, LogSafe));
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log("ОШИБКА: " + ex);
            }
            finally
            {
                SetBusy(false);
                RefreshInfo();
            }

            if (error == null)
            {
                SaveSettings();
                _status.ForeColor = Color.ForestGreen;
                _status.Text = "Установлено файлов: " + copied + ". Запустите Revit.";
                MessageBox.Show(this,
                    "Версия установлена (файлов: " + copied + ").\r\n\r\n" +
                    "Теперь запустите Revit.",
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = "Установка не завершена: " + error;
                MessageBox.Show(this,
                    "Не удалось установить версию:\r\n" + error + "\r\n\r\n" +
                    "Подробности — в журнале внизу окна.",
                    "Обновлятор ENS", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static int InstallCore(string source, string target, Action<string> log)
        {
            Directory.CreateDirectory(target);

            // Если плагин когда-то ставили MSI-установщиком (BuildPlugin), рядом с
            // папкой ENSPlugin лежит манифест Reinforcement.addin. При его отсутствии
            // Revit вообще не увидит плагин — восстанавливаем из встроенной копии.
            EnsureAddInManifest(target, log);

            // 1) Проверяем, что файлы не заняты (Revit мог остаться в фоне).
            List<string> sourceFiles = Directory.GetFiles(source, "*", SearchOption.AllDirectories).ToList();
            foreach (string file in sourceFiles)
            {
                string dst = Path.Combine(target, GetRelativePath(source, file));
                if (!File.Exists(dst)) continue;

                try
                {
                    using (new FileStream(dst, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                    }
                }
                catch (IOException)
                {
                    throw new IOException("Файл занят: " + dst + ". Закройте Revit и повторите.");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new IOException("Нет доступа к файлу: " + dst);
                }
            }

            // 2) Резервная копия текущей установки.
            string backup = BackupTarget(target, log);
            var created = new List<string>();

            try
            {
                int copied = 0;
                foreach (string file in sourceFiles)
                {
                    string relative = GetRelativePath(source, file);
                    string dst = Path.Combine(target, relative);

                    bool existed = File.Exists(dst);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));

                    File.Copy(file, dst, true);
                    RemoveZoneIdentifier(dst);

                    if (!existed) created.Add(dst);

                    copied++;
                    log("установлен: " + relative);
                }

                return copied;
            }
            catch
            {
                log("Откат к резервной копии…");
                Rollback(target, backup, created, log);
                throw;
            }
        }

        /// <summary>
        /// Если манифест Reinforcement.addin отсутствует рядом с папкой ENSPlugin —
        /// создаём его из встроенной копии. Существующий манифест не трогаем.
        /// </summary>
        private static void EnsureAddInManifest(string target, Action<string> log)
        {
            try
            {
                string targetRoot = target.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                if (!string.Equals(Path.GetFileName(targetRoot), "ENSPlugin", StringComparison.OrdinalIgnoreCase))
                    return;

                string addinsFolder = Path.GetDirectoryName(targetRoot);
                if (string.IsNullOrEmpty(addinsFolder) || !Directory.Exists(addinsFolder))
                    return;

                string manifestPath = Path.Combine(addinsFolder, "Reinforcement.addin");
                if (File.Exists(manifestPath)) return;

                using (System.IO.Stream stream = typeof(MainForm).Assembly
                    .GetManifestResourceStream("EnsManualUpdater.Reinforcement.addin"))
                {
                    if (stream == null) return;

                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        string content = reader.ReadToEnd();
                        File.WriteAllText(manifestPath, content, new UTF8Encoding(false));
                        log("создан манифест: " + manifestPath);
                    }
                }
            }
            catch (Exception ex)
            {
                log("не удалось проверить манифест Reinforcement.addin: " + ex.Message);
            }
        }

        /// <summary>Копия текущей папки плагина во временное хранилище.</summary>
        private static string BackupTarget(string target, Action<string> log)
        {
            if (!Directory.Exists(target)) return null;

            List<string> targetFiles = Directory.GetFiles(target, "*", SearchOption.AllDirectories).ToList();
            if (targetFiles.Count == 0) return null;

            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

            // 1) Обычное место. 2) Если туда нет доступа — TEMP.
            // Без резервной копии установку не начинаем: откатывать будет нечем.
            var roots = new List<string>();

            string overrideRoot = Environment.GetEnvironmentVariable("ENSMANUAL_BACKUP_ROOT");
            if (!string.IsNullOrWhiteSpace(overrideRoot))
                roots.Add(overrideRoot);

            roots.Add(Path.Combine(DataDir, "Backup"));
            roots.Add(Path.Combine(Path.GetTempPath(), "EnsManualUpdater_Backup"));

            Exception lastError = null;
            foreach (string root in roots)
            {
                try
                {
                    string backup = Path.Combine(root, stamp);

                    foreach (string file in targetFiles)
                    {
                        string relative = GetRelativePath(target, file);
                        string dst = Path.Combine(backup, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        File.Copy(file, dst, true);
                    }

                    log("Резервная копия: " + backup);
                    return backup;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            throw new IOException(
                "Не удалось создать резервную копию текущей установки: " +
                (lastError != null ? lastError.Message : "неизвестная ошибка") +
                ". Установка отменена.");
        }

        private static void Rollback(string target, string backup, List<string> created, Action<string> log)
        {
            try
            {
                foreach (string file in created)
                {
                    try
                    {
                        if (File.Exists(file)) File.Delete(file);
                    }
                    catch
                    {
                    }
                }

                if (string.IsNullOrEmpty(backup) || !Directory.Exists(backup)) return;

                foreach (string file in Directory.GetFiles(backup, "*", SearchOption.AllDirectories))
                {
                    string relative = GetRelativePath(backup, file);
                    string dst = Path.Combine(target, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(file, dst, true);
                }

                log("Откат выполнен.");
            }
            catch (Exception ex)
            {
                log("Откат не удался: " + ex.Message);
            }
        }

        private static string GetRelativePath(string basePath, string fullPath)
        {
            string root = Path.GetFullPath(basePath);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString()))
                root += Path.DirectorySeparatorChar;

            string full = Path.GetFullPath(fullPath);
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return full.Substring(root.Length);

            return Path.GetFileName(full);
        }

        // ==================================================================
        //  Вспомогательное
        // ==================================================================

        private static string GetRevitProcessIds()
        {
            try
            {
                var processes = Process.GetProcessesByName("Revit");
                if (processes.Length == 0) return null;

                string ids = string.Join(", ", processes.Select(p => p.Id.ToString()));
                foreach (var process in processes) process.Dispose();
                return ids;
            }
            catch
            {
                return null;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DeleteFile(string name);

        /// <summary>Снимает метку «скачано из интернета» с файла.</summary>
        private static void RemoveZoneIdentifier(string path)
        {
            try
            {
                DeleteFile(path + ":Zone.Identifier");
            }
            catch
            {
            }
        }

        private void Log(string message)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            if (_logBox.TextLength > 0) _logBox.AppendText(Environment.NewLine);
            _logBox.AppendText(line);
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.ScrollToCaret();

            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(Path.Combine(DataDir, "install.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private void LogSafe(string message)
        {
            if (IsDisposed) return;

            if (InvokeRequired)
            {
                try
                {
                    BeginInvoke(new Action<string>(LogSafe), message);
                }
                catch
                {
                }
                return;
            }

            Log(message);
        }

        // ==================================================================
        //  Настройки (последние папки)
        // ==================================================================

        private void LoadSettings()
        {
            string source = DefaultSourceFolder;
            string target = GetDefaultTarget();

            try
            {
                string path = Path.Combine(DataDir, "settings.txt");
                if (File.Exists(path))
                {
                    string[] lines = File.ReadAllLines(path);
                    if (lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0])) source = lines[0];
                    if (lines.Length > 1 && !string.IsNullOrWhiteSpace(lines[1])) target = lines[1];
                }
            }
            catch
            {
            }

            _sourceBox.Text = source;
            _targetBox.Text = target;
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllLines(Path.Combine(DataDir, "settings.txt"),
                    new[] { _sourceBox.Text.Trim(), _targetBox.Text.Trim() },
                    new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        /// <summary>
        /// Папка плагина: ищем уже установленную версию для 2024, 2023, 2022, 2021.
        /// </summary>
        private static string GetDefaultTarget()
        {
            string addins = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Autodesk", "Revit", "Addins");

            foreach (string year in new[] { "2024", "2023", "2022", "2021" })
            {
                string folder = Path.Combine(addins, year, "ENSPlugin");
                if (Directory.Exists(folder)) return folder;
            }

            return Path.Combine(addins, "2024", "ENSPlugin");
        }
    }
}
