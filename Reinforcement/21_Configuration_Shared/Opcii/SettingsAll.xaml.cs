using System;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Autodesk.Revit.UI;
using TextBox = System.Windows.Controls.TextBox;

namespace Reinforcement
{
    /// <summary>
    /// Окно настроек плагина. Немодальное: можно работать в Revit, не закрывая его.
    ///
    /// Вкладки:
    ///  • «Общие» — версия, обновление, рабочий набор (отдел), служебные
    ///    переключатели, текстовые данные;
    ///  • «Заполнения» — что заполнять автоматически (автор, согласование кубиков,
    ///    «№ кубика» по Id, ширина полки выноски) и параметры расчёта ширины полки;
    ///  • «Пути» — запасной источник обновления и общая рабочая папка.
    ///  • «Обновление» — запуск обновлятора и диагностика автозапуска.
    ///
    /// Числа на вкладке «Заполнения» и выбранный отдел сохраняются в файл
    /// (см. <see cref="PluginSettings"/>) и живут между запусками Revit.
    /// «Сохранить» применяет их и НЕ закрывает окно — так удобно подбирать
    /// коэффициент, глядя на выноску в модели.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private const string ManualUpdaterPath = @"Y:\Revit\_ЕС BIM_Плагин\Обновлятор ENS.exe";
        private Autodesk.Revit.DB.Document _document;
        private ExternalEvent _settingsEvent;
        private Action<UIApplication> _pendingRevitAction;
        private Action<string> _revitActionCompleted;

        public SettingsWindow() : this(null)
        {
        }

        /// <param name="document">
        /// Документ, в котором открыли окно настроек. К нему привязывается
        /// заполнение «№ кубика» = Id: в других документах нумерация не работает.
        /// </param>
        public SettingsWindow(Autodesk.Revit.DB.Document document)
        {
            _document = document;
            InitializeComponent();
            Loaded += SettingsWindow_Loaded;
            updaterTimer.Tick += (s, e) => RefreshLocalState();
            Closed += (sender, args) =>
            {
                updaterTimer.Stop();
                _settingsEvent?.Dispose();
                _settingsEvent = null;
                _pendingRevitAction = null;
                _revitActionCompleted = null;
            };
        }

        /// <summary>
        /// Переключить уже открытое окно на другой документ. Окно одно на сессию,
        /// а настройка «№ кубика» своя у каждого документа — галочка показывает
        /// состояние того документа, в котором окно вызвали.
        /// </summary>
        public void SetTargetDocument(Autodesk.Revit.DB.Document document)
        {
            _document = document;

            if (chkFillCubicNumber != null)
                chkFillCubicNumber.IsChecked = PluginSettings.IsCubicNumberEnabled(_document);

            // окно могли вызвать уже в другом документе — обновляем и путь в тексте
            if (txtData != null)
                txtData.Text = BuildTextData();
        }

        public static string GetDatePluginText => $"Плагин от: {GetStringFromDate(App_Folders.DatePluginDll)}, ПК_{App_Folders.UserName_MachineName}";

        public static string GetStringFromDate(DateTime date)
        {
            return date == DateTime.MinValue ? "дата неизвестна" : $"{date.ToLocalTime():d MMM yyyy, HH:mm}";
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // настройки могли поправить руками в файле — перечитываем
            PluginSettings.Reload();

            // ===== Общие =====
            chk_GroupPass.IsChecked = !AnyChangeClass.CorrectGroop;

            string status = !App_Folders.UserIsAvtor ? "Рядовой" : "Командир";
            txtPluginVersion.Text = $"ЕС BIM   •   {GetStringFromDate(App_Folders.DatePluginDll)}   •   {App_Folders.UserName_MachineName}   •   {status}";

            logErrorsShow.IsChecked = AppErrors.LookErrorsAdmin;
            chkUpdater.IsChecked = AnyChangeClass.AllUpdater;
            chkSkipDuringSync.IsChecked = PluginSettings.SkipDuringSynchronization;

            // ===== Рабочий набор (отдел) =====
            InitUserOtdel();

            // ===== Заполнения =====
            chkFillAuthor.IsChecked = PluginSettings.FillAuthor;
            chkFillCubic.IsChecked = PluginSettings.FillCubicApproval;
            // состояние именно для этого документа: в другой модели нумерация
            // могла быть не включена, тогда галочка здесь снята
            chkFillCubicNumber.IsChecked = PluginSettings.IsCubicNumberEnabled(_document);
            chkFillShelf.IsChecked = PluginSettings.FillShelfWidth;

            txtCorrection.Text = FormatNumber(PluginSettings.IsoCpeurWidthCorrection);
            txtExtra25.Text = FormatNumber(PluginSettings.ShelfExtra25mm);
            txtExtra35.Text = FormatNumber(PluginSettings.ShelfExtra35mm);

            chkAlwaysCheckWorksets.IsChecked = PluginSettings.AlwaysCheckWorksets;
            chkRemindEvery10Minutes.IsChecked = PluginSettings.RemindEvery10Minutes;
            chkCheckAllAddedElements.IsChecked = PluginSettings.CheckAllAddedElements;

            txtAlternativePluginFolder.Text = PluginSettings.AlternativePluginFolder;
            txtAlternativeUpdaterFolder.Text = PluginSettings.AlternativeUpdaterFolder;
            txtActivePluginFolder.Text = "Плагин   •   " + (App_Folders.PluginSourceAtStartup.Directory ?? "недоступен");
            txtActiveUpdaterFolder.Text = "Апдейтер   •   " + (App_Folders.UpdaterSourceDirectoryAtStartup ?? "недоступен");
            txtAlternativeMainFolder.Text = PluginSettings.AlternativeMainFolder;
            txtActiveMainFolder.Text = App_Folders.IsTempFolders
                ? "Общая папка недоступна. Статистика сохраняется локально."
                : "Общая папка   •   " + App_Folders.FolderMain;
            txtSettingsPath.Text = PluginSettings.FilePath ?? "Файл недоступен";

            ControlVersion(App_History.ReadData());
            OtherProp();
            sborStatAndErrors.IsChecked = StatUsers.SborStat;

            UpdateShelfPreview();
            if (tabUpdater.IsSelected) RefreshUpdaterState();
        }

        internal void EnableRevitActions()
        {
            try
            {
                _settingsEvent = ExternalEvent.Create(new SettingsEventHandler(this));
                SetRevitActionsEnabled(true);
            }
            catch (Exception error)
            {
                txtUpdaterAction.Text = error.Message;
                txtExportErrorsStatus.Text = error.Message;
                AppErrors.LogError(error);
            }
        }

        private readonly System.Windows.Threading.DispatcherTimer updaterTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private string sourceInfo = "";
        private bool autoEnabled;

        private void SettingsTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, sender) || !IsLoaded) return;
            if (tabUpdater.IsSelected) RefreshUpdaterState();
            else updaterTimer.Stop();
        }

        private void RefreshUpdater_Click(object sender, RoutedEventArgs e) => RefreshUpdaterState();

        private async void RefreshUpdaterState()
        {
            if (!IsLoaded || !tabUpdater.IsSelected) return;
            if (!updaterTimer.IsEnabled) updaterTimer.Start();
            if (!btnRefreshUpdater.IsEnabled) return;
            btnRefreshUpdater.IsEnabled = false;
            txtCopyState.Text = "";
            txtVersionState.Text = "Проверяем доступность новой версии…";
            txtBuildDates.Text = "";
            sourceInfo = "";
            try
            {
                autoEnabled = UpdaterPlagina.AutomaticUpdatesEnabled;
                RefreshLocalState();
                // Сетевые обращения не выполняются в потоке интерфейса. Revit API здесь не нужен.
                var source = await System.Threading.Tasks.Task.Run(() =>
                {
                    var dll = App_Folders.ResolvePluginSource();
                    return new { dll.Directory, dll.DateUtc, dll.FromAdmin, dll.Corporate,
                        Exe = App_Folders.ResolveUpdaterSource(),
                        Installed = App_Folders.GetPluginDllTimeUtc(App_Folders.TargetPluginDir) };
                });
                if (!IsLoaded) return;
                string DateText(DateTime d) => d == DateTime.MinValue ? "нет данных" : d.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
                bool unavailable = source.DateUtc == DateTime.MinValue || source.Installed == DateTime.MinValue;
                bool newer = source.DateUtc > source.Installed;
                txtVersionState.Text = source.DateUtc == DateTime.MinValue ? "Источник плагина недоступен" :
                    source.Installed == DateTime.MinValue ? "Не удалось проверить установленный файл" :
                    newer ? "Доступно обновление" : "Новой версии нет";
                txtVersionState.Foreground = unavailable ? System.Windows.Media.Brushes.SaddleBrown :
                    newer ? System.Windows.Media.Brushes.SteelBlue : System.Windows.Media.Brushes.SeaGreen;
                txtBuildDates.Text = $"Установлено  {DateText(source.Installed)}     •     В источнике  {DateText(source.DateUtc)}" +
                    $"\nПоследняя проверка  {DateTime.Now:HH:mm:ss}";
                string channel = source.Directory == null ? "нет доступа" :
                    (source.Corporate ? "корпоративный" : "альтернативный") + (source.FromAdmin ? ", Admin" : ", основной");
                sourceInfo = $"Канал DLL  {channel}\nИсточник DLL  {source.Directory ?? "недоступен"}\nИсточник EXE  {source.Exe ?? "недоступен"}";
            }
            catch (Exception error)
            {
                txtVersionState.Text = "Проверка не завершена";
                txtBuildDates.Text = error.Message;
            }
            finally
            {
                btnRefreshUpdater.IsEnabled = true;
                if (IsLoaded && tabUpdater.IsSelected) RefreshLocalState();
            }
        }

        private static int[] SessionPids(string name, int session)
        {
            var list = Process.GetProcessesByName(name);
            try { return list.Where(p => p.SessionId == session).Select(p => p.Id).OrderBy(id => id).ToArray(); }
            finally { foreach (var p in list) p.Dispose(); }
        }

        private void RefreshLocalState()
        {
            try
            {
                int session, pid;
                using (var current = Process.GetCurrentProcess()) { session = current.SessionId; pid = current.Id; }
                var revits = SessionPids("Revit", session);
                var watchers = SessionPids(App_Folders.UpdaterNameProcess, session);
                bool active = UpdaterPlagina.WatcherRunning();
                bool multi = active && UpdaterPlagina.SupportsMultipleRevit();
                txtUpdaterProcess.Text = (active ? "Автообновление активно" :
                    autoEnabled ? "Апдейтер не запущен" : "Автообновление отключено") +
                    $"     •     Открыто экземпляров Revit  {revits.Length}";
                txtUpdaterAdvice.Text = active && !multi
                    ? "Апдейтер не подтвердил поддержку нескольких Revit. Проверьте версию UpdaterENS.exe у администратора."
                    : active
                    ? "Можно закрывать Revit в любом порядке. Если доступна новая версия, дождитесь окончания обновления перед выключением ПК."
                    : autoEnabled ? "Проверьте источники на вкладке «Пути» и запустите автообновление."
                    : "Автозапуск отключён в конфигурации плагина. Доступно ручное обновление.";
                txtUpdaterStartStatus.Text = "Запуск из этого Revit. " +
                    (UpdaterPlagina.LastStartUpdateStatus ?? "Нет данных.");
                txtUpdaterStartError.Text = UpdaterPlagina.LastStartUpdateError ?? "";
                btnStartUpdater.IsEnabled = !active && autoEnabled && _settingsEvent != null && _pendingRevitAction == null;
                string Ids(int[] ids) => ids.Length == 0 ? "нет" : string.Join(", ", ids);
                txtProcessIds.Text = $"Сеанс Windows  {session}     •     Этот Revit  {pid}\nRevit PID  {Ids(revits)}     •     UpdaterENS PID  {Ids(watchers)}";
                var journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ENS_Updater", "sessions.log");
                string mode = !active ? "нет процесса" : multi ? "до выхода из всех Revit" : "старый EXE или запуск ещё не завершён";
                var paths = $"Режим ожидания  {mode}\n" +
                    $"ПК  {Environment.MachineName}     •     Автозапуск  {(autoEnabled ? "включён" : "отключён")}\n" +
                    $"Установка  {App_Folders.TargetPluginDir}\nКэш EXE  {App_Folders.TempUpdaterExe ?? "нет данных"}\n" +
                    $"DLL при запуске  {App_Folders.PluginSourceAtStartup.Directory ?? "недоступен"}\n" +
                    $"EXE при запуске  {App_Folders.UpdaterSourceDirectoryAtStartup ?? "недоступен"}\n" +
                    $"Журнал  {journal}\n" + sourceInfo;
                if (txtUpdaterPaths.Text != paths) txtUpdaterPaths.Text = paths;
                var lines = File.Exists(journal) ? File.ReadLines(journal).Take(50).ToArray() : new string[0];
                var history = lines.Length == 0 ? "Пока нет записей. Журнал ведёт новая версия UpdaterENS." : string.Join("\r\n", lines);
                if (txtUpdaterHistory.Text != history) txtUpdaterHistory.Text = history;
                var last = lines.FirstOrDefault(l => l.Contains("Установлено файлов") || l.Contains("Ошибка") || l.Contains("Новой версии нет"));
                txtLastUpdate.Text = last == null ? "Завершённых проверок в журнале пока нет." :
                    "Последний результат  " + last.Split(new[] { ". Источник " }, StringSplitOptions.None)[0];
            }
            catch (Exception error) { txtUpdaterStartError.Text = "Ошибка диагностики. " + error.Message; }
        }

        private void CopyUpdater_Click(object sender, RoutedEventArgs e)
        {
            RefreshLocalState();
            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, new[] {
                    $"ЕС BIM   {DateTime.Now:dd.MM.yyyy HH:mm:ss}", txtVersionState.Text, txtBuildDates.Text,
                    txtUpdaterProcess.Text, txtUpdaterStartStatus.Text, txtUpdaterStartError.Text, txtUpdaterAction.Text,
                    txtManualUpdaterStatus.Text, txtProcessIds.Text, txtUpdaterPaths.Text, txtUpdaterHistory.Text
                }.Where(s => !string.IsNullOrWhiteSpace(s))));
                txtCopyState.Text = "Скопировано в буфер обмена. Отчёт содержит локальные и сетевые пути.";
            }
            catch (Exception error) { txtCopyState.Text = error.Message; }
        }

        private void OpenManualUpdater_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!File.Exists(ManualUpdaterPath))
                    throw new FileNotFoundException("Обновлятор недоступен по пути " + ManualUpdaterPath, ManualUpdaterPath);

                using (var process = Process.Start(new ProcessStartInfo
                {
                    FileName = ManualUpdaterPath,
                    WorkingDirectory = Path.GetDirectoryName(ManualUpdaterPath),
                    UseShellExecute = true
                }))
                {
                    txtManualUpdaterStatus.Text = "Передана команда открытия обновлятора.";
                }
            }
            catch (Exception error)
            {
                txtManualUpdaterStatus.Text = error.Message;
                AppErrors.LogError(error);
            }
        }

        private void StartUpdater_Click(object sender, RoutedEventArgs e)
        {
            txtUpdaterAction.Text = "Ожидание запуска в Revit…";
            RunRevitAction(_ => UpdaterPlagina.StartUpdateENS(refreshSources: true), error =>
            {
                txtUpdaterAction.Text = error ?? "";
                RefreshUpdaterState();
            });
        }

        private void ExportErrors_Click(object sender, RoutedEventArgs e)
        {
            txtExportErrorsStatus.Text = "Ожидание выгрузки в Revit…";
            RunRevitAction(application =>
            {
                RevitAPI.Initialize(application);
                FlushOut.ExportJournal();
            }, error => txtExportErrorsStatus.Text = error ?? "Команда «Выгрузить журнал» выполнена.");
        }

        private void RunRevitAction(Action<UIApplication> action, Action<string> completed)
        {
            if (_settingsEvent == null || _pendingRevitAction != null) return;

            _pendingRevitAction = action;
            _revitActionCompleted = completed;
            SetRevitActionsEnabled(false);
            try
            {
                ExternalEventRequest request = _settingsEvent.Raise();
                if (request == ExternalEventRequest.Accepted || request == ExternalEventRequest.Pending) return;
                FinishRevitAction("Revit не принял запрос. Повторите попытку.");
            }
            catch (Exception error)
            {
                FinishRevitAction(error.Message);
                AppErrors.LogError(error);
            }
        }

        private void FinishRevitAction(string error)
        {
            if (_settingsEvent == null) return;
            var completed = _revitActionCompleted;
            _pendingRevitAction = null;
            _revitActionCompleted = null;
            SetRevitActionsEnabled(true);
            completed?.Invoke(error);
        }

        private void SetRevitActionsEnabled(bool enabled)
        {
            btnStartUpdater.IsEnabled = enabled;
            btnExportErrors.IsEnabled = enabled;
        }

        private sealed class SettingsEventHandler : IExternalEventHandler
        {
            private readonly SettingsWindow window;

            internal SettingsEventHandler(SettingsWindow window)
            {
                this.window = window;
            }

            public void Execute(UIApplication application)
            {
                string error = null;
                try
                {
                    window._pendingRevitAction?.Invoke(application);
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                    AppErrors.LogError(exception);
                }
                finally
                {
                    window.Dispatcher.BeginInvoke(new Action(() => window.FinishRevitAction(error)));
                }
            }

            public string GetName() => "Команды окна настроек";
        }

        private void ControlVersion(UpdaterCheck.CheckResult check)
        {
            if (check.HasUpdate)
            {
                var release = App_History.NewVersion;
                txtNewVersion.Text = string.IsNullOrWhiteSpace(release?.Message)
                    ? $"Доступна сборка от {GetStringFromDate(check.NewestSourceDateLocal)}. Описание выпуска не найдено."
                    : $"Доступна {release.GetMessegeVersion()}";
                txtNewVersion.Foreground = System.Windows.Media.Brushes.SteelBlue;
            }
            else
            {
                var installed = App_History.OurVersion;
                string status = check.NewestSourceDateUtc == DateTime.MinValue
                    ? "Источник обновлений недоступен."
                    : "Версия новее не найдена.";
                txtNewVersion.Text = string.IsNullOrWhiteSpace(installed?.Message)
                    ? status
                    : status + "\nУстановлена " + installed.GetMessegeVersion();
                txtNewVersion.Foreground = System.Windows.Media.Brushes.DimGray;
            }

            txtNewVersion.Visibility = Visibility.Visible;
        }

        private void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var check = App_History.ReadData();
                ControlVersion(check);
                UpdaterCheck.GetResult(checkedUpdate: check);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        private void OtherProp()
        {
            //другие характеристика например доступность диска share
            if (App_Folders.IsTempFolders)
            {
                txtShareDostup.Text = "Общая папка недоступна. Статистика сохраняется локально.";
                txtShareDostup.Foreground = System.Windows.Media.Brushes.SaddleBrown;
                txtShareDostup.Visibility = Visibility.Visible;
            }

            txtData.Text = BuildTextData();
        }

        /// <summary>
        /// Текст для блока «Текстовые данные»: документ (путь берём из
        /// <see cref="RevitAPIDoc.GetDocumentInfo"/> — Folder и FullPath) и пути плагина.
        /// </summary>
        private string BuildTextData()
        {
            string documentText;
            try
            {
                documentText = BuildDocumentText();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                documentText = "Текущий документ: данные недоступны\r\n";
            }

            return documentText +
                   "\r\n" +
                   $"{GetDatePluginText}\r\n" +
                   $"Путь хранения текущего плагина: {App_Folders.TargetPluginDir}\r\n" +
                   $"Путь резервного хранения: {App_Folders.TempFolder}\r\n";
        }

        /// <summary>Путь к документу, в котором открыто окно настроек.</summary>
        private string BuildDocumentText()
        {
            if (_document == null || !_document.IsValidObject)
                return "Текущий документ: не открыт\r\n";

            DocumentInfo info = RevitAPIDoc.GetDocumentInfo(_document);
            if (info == null)
                return $"Текущий документ: {_document.Title}\r\n";

            if (!info.IsSaved)
                return $"Текущий документ: {info.Title} (не сохранён)\r\n";

            return "Текущий документ: " + info.FileName + "\r\n" +
                   "Папка документа: " + info.Folder + "\r\n" +
                   "Путь документа: " + info.FullPath + "\r\n";
        }

        // ====================================================================
        //  РАБОЧИЙ НАБОР (ОТДЕЛ)
        // ====================================================================

        /// <summary>
        /// Наполняет список отделов и показывает текущий выбор.
        /// Если в файле записано «инженер, но неизвестно какой», в списке ничего не
        /// выделено — человек должен выбрать конкретный отдел.
        /// </summary>
        private void InitUserOtdel()
        {
            if (cmbUserOtdel == null) return;

            cmbUserOtdel.ItemsSource = UserOtdelInfo.All;

            var current = PluginSettings.UserOtdel;
            if (!UserOtdelInfo.IsSelectable(current))
                current = App.EUserOtdel;   // могли применить без сохранения

            SelectUserOtdel(current);
            UpdateUserOtdelHint();
        }

        /// <summary>Выделяет в списке пункт с нужным отделом; None просто игнорируется.</summary>
        private void SelectUserOtdel(EUserOtdel value)
        {
            if (cmbUserOtdel == null || !UserOtdelInfo.IsSelectable(value)) return;

            foreach (var option in UserOtdelInfo.All)
            {
                if (option.Value != value) continue;

                cmbUserOtdel.SelectedItem = option;
                return;
            }
        }

        private void UserOtdel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateUserOtdelHint();
        }

        /// <summary>
        /// Подсказка справа от списка: что даёт выбранный отдел и запомнен ли он уже в файле.
        /// </summary>
        private void UpdateUserOtdelHint()
        {
            if (txtUserOtdelHint == null) return;

            var option = cmbUserOtdel == null
                ? null
                : cmbUserOtdel.SelectedItem as UserOtdelInfo.Option;

            var saved = PluginSettings.UserOtdel;

            string where;
            if (UserOtdelInfo.IsSelectable(saved))
                where = $"Сохранён отдел «{UserOtdelInfo.GetName(saved)}».";
            else if (saved == EUserOtdel.Engineer)
                where = "В файле записан «инженер (отдел не уточнён)» — выберите конкретный отдел.";
            else
                where = "Выберите отдел и нажмите «Сохранить».";

            txtUserOtdelHint.Text = option == null ? where : option.Hint + " " + where;
        }

        // ====================================================================
        //  СОХРАНЕНИЕ
        // ====================================================================

        private void BrowsePluginFolder_Click(object sender, RoutedEventArgs e)
            => BrowseFolder(txtAlternativePluginFolder, "Выберите папку с Reinforcement.dll.");

        private void BrowseUpdaterFolder_Click(object sender, RoutedEventArgs e)
            => BrowseFolder(txtAlternativeUpdaterFolder, "Выберите папку с UpdaterENS.exe.");

        private void BrowseMainFolder_Click(object sender, RoutedEventArgs e)
            => BrowseFolder(txtAlternativeMainFolder, "Выберите запасную общую папку ENS BIM.");

        private static void BrowseFolder(TextBox field, string description)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = description,
                ShowNewFolderButton = false
            })
            {
                if (PluginSettings.TryNormalizeFolderPath(field.Text, out string root))
                    dialog.SelectedPath = root;

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    field.Text = dialog.SelectedPath;
            }
        }

        private bool TryReadFolder(TextBox field, string description, out string folder)
        {
            if (PluginSettings.TryNormalizeFolderPath(field.Text, out folder)) return true;

            tabPaths.IsSelected = true;
            field.BringIntoView();
            field.Focus();
            txtStatus.Foreground = System.Windows.Media.Brushes.Red;
            txtStatus.Text = $"Укажите полный путь к {description} или оставьте поле пустым.";
            return false;
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            // 1) числовые поля — проверяем до применения, чтобы не записать мусор
            if (!TryReadNumbers(out double correction, out double extra25, out double extra35))
                return;

            if (!TryReadFolder(txtAlternativePluginFolder, "папке с Reinforcement.dll", out string pluginFolder) ||
                !TryReadFolder(txtAlternativeUpdaterFolder, "папке с UpdaterENS.exe", out string updaterFolder) ||
                !TryReadFolder(txtAlternativeMainFolder, "запасной общей папке", out string mainFolder))
                return;

            if (mainFolder.Length == 0) mainFolder = App_Folders.DefaultMainFolder;

            // ===== Общие (в пределах сессии, как и раньше) =====
            AnyChangeClass.CorrectGroop = chk_GroupPass.IsChecked != true;
            AnyChangeClass.AllUpdater = chkUpdater.IsChecked == true;
            PluginSettings.SkipDuringSynchronization = chkSkipDuringSync.IsChecked == true;
            AppErrors.LookErrorsAdmin = logErrorsShow.IsChecked == true;

            if (AnyChangeClass.AllUpdater && rePodpiska.IsChecked == true)
            {
                App.InitializedInvoker(RevitAPI.UiApplication);   //переподписываемся
            }
            StatUsers.SborStat = sborStatAndErrors.IsChecked == true;

            // ===== Заполнения (галочки живут в сессии, числа — в файле) =====
            PluginSettings.FillAuthor = chkFillAuthor.IsChecked == true;
            PluginSettings.FillCubicApproval = chkFillCubic.IsChecked == true;
            // «№ кубика» привязываем к документу, в котором открыто это окно:
            // в других документах нумерация не срабатывает.
            PluginSettings.SetCubicNumberForDocument(
                chkFillCubicNumber.IsChecked == true, _document);
            PluginSettings.FillShelfWidth = chkFillShelf.IsChecked == true;
            PluginSettings.IsoCpeurWidthCorrection = correction;
            PluginSettings.ShelfExtra25mm = extra25;
            PluginSettings.ShelfExtra35mm = extra35;

            // ===== Рабочий набор (отдел) — сохраняется в файл навсегда =====
            // App.EUserOtdel обновляем сразу: окно немодальное и часть логики читает
            // отдел во время работы. При следующем запуске Revit значение возьмёт из файла.
            var otdelOption = cmbUserOtdel == null
                ? null
                : cmbUserOtdel.SelectedItem as UserOtdelInfo.Option;
            if (otdelOption != null)
            {
                // Сменили свой отдел — забываем, по каким рабочим наборам уже
                // предупреждали: окно снова покажется как в первый раз.
                if (App.EUserOtdel != otdelOption.Value)
                    WorkNabor_Control.ResetWarningMemory();

                PluginSettings.UserOtdel = otdelOption.Value;
                App.EUserOtdel = otdelOption.Value;
            }

            bool previousAlwaysCheckWorksets = PluginSettings.AlwaysCheckWorksets;
            bool previousRemindEvery10Minutes = PluginSettings.RemindEvery10Minutes;
            bool previousCheckAllAddedElements = PluginSettings.CheckAllAddedElements;
            PluginSettings.AlwaysCheckWorksets = chkAlwaysCheckWorksets.IsChecked == true;
            PluginSettings.RemindEvery10Minutes = chkRemindEvery10Minutes.IsChecked == true;
            PluginSettings.CheckAllAddedElements = chkCheckAllAddedElements.IsChecked == true;

            string previousPluginFolder = PluginSettings.AlternativePluginFolder;
            string previousUpdaterFolder = PluginSettings.AlternativeUpdaterFolder;
            string previousMainFolder = PluginSettings.AlternativeMainFolder;
            PluginSettings.AlternativePluginFolder = pluginFolder;
            PluginSettings.AlternativeUpdaterFolder = updaterFolder;
            PluginSettings.AlternativeMainFolder = mainFolder;
            if (!PluginSettings.Save())
            {
                PluginSettings.AlwaysCheckWorksets = previousAlwaysCheckWorksets;
                PluginSettings.RemindEvery10Minutes = previousRemindEvery10Minutes;
                PluginSettings.CheckAllAddedElements = previousCheckAllAddedElements;
                PluginSettings.AlternativePluginFolder = previousPluginFolder;
                PluginSettings.AlternativeUpdaterFolder = previousUpdaterFolder;
                PluginSettings.AlternativeMainFolder = previousMainFolder;
                txtStatus.Foreground = System.Windows.Media.Brushes.Red;
                txtStatus.Text = "Не удалось записать файл настроек.";
                return;
            }
            txtAlternativePluginFolder.Text = pluginFolder;
            txtAlternativeUpdaterFolder.Text = updaterFolder;
            txtAlternativeMainFolder.Text = mainFolder;

            // показываем нормализованные значения (например, если ввели 1,5 вместо 1,092)
            txtCorrection.Text = FormatNumber(PluginSettings.IsoCpeurWidthCorrection);
            txtExtra25.Text = FormatNumber(PluginSettings.ShelfExtra25mm);
            txtExtra35.Text = FormatNumber(PluginSettings.ShelfExtra35mm);

            UpdateShelfPreview();
            UpdateUserOtdelHint();

            txtStatus.Foreground = System.Windows.Media.Brushes.Green;
            bool pathsChanged = !string.Equals(previousPluginFolder, pluginFolder, StringComparison.OrdinalIgnoreCase) ||
                                !string.Equals(previousUpdaterFolder, updaterFolder, StringComparison.OrdinalIgnoreCase) ||
                                !string.Equals(previousMainFolder, mainFolder, StringComparison.OrdinalIgnoreCase);
            txtStatus.Text = $"Сохранено в {DateTime.Now:HH:mm:ss}. " +
                             (pathsChanged ? "Новые пути будут проверены при следующем запуске Revit."
                                 : $"Отдел — {UserOtdelInfo.GetName(PluginSettings.UserOtdel)}.");
        }

        private void ResetFills_Click(object sender, RoutedEventArgs e)
        {
            // До сохранения редактируем только форму. Не сбрасываем нумерацию в других документах.
            chkFillAuthor.IsChecked = PluginSettings.DefaultFillAuthor;
            chkFillCubic.IsChecked = PluginSettings.DefaultFillCubicApproval;
            chkFillCubicNumber.IsChecked = false;
            chkFillShelf.IsChecked = PluginSettings.DefaultFillShelfWidth;
            txtCorrection.Text = FormatNumber(PluginSettings.DefaultIsoCpeurWidthCorrection);
            txtExtra25.Text = FormatNumber(PluginSettings.DefaultShelfExtra25mm);
            txtExtra35.Text = FormatNumber(PluginSettings.DefaultShelfExtra35mm);
            UpdateShelfPreview();

            txtStatus.Foreground = System.Windows.Media.Brushes.DimGray;
            txtStatus.Text = "Заполнения сброшены. Нажмите «Сохранить», чтобы применить изменения.";
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            // окно немодальное: DialogResult не используется, просто закрываем
            Close();
        }

        // ====================================================================
        //  ЧИСЛОВЫЕ ПОЛЯ
        // ====================================================================

        private void NumberBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            // цифры и один разделитель дробной части
            e.Handled = !e.Text.All(c => char.IsDigit(c) || c == '.' || c == ',');
        }

        private void NumberBox_LostFocus(object sender, RoutedEventArgs e)
        {
            var box = sender as System.Windows.Controls.TextBox;
            if (box == null) return;

            if (TryParseNumber(box.Text, out double value))
                box.Text = FormatNumber(value);
        }

        private void NumberBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateShelfPreview();
        }

        private static string FormatNumber(double value)
        {
            return value.ToString("0.######", CultureInfo.CurrentCulture);
        }

        private static bool TryParseNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            // принимаем и «1,09» и «1.09» независимо от текущей культуры
            string normalized = text.Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private bool TryReadNumbers(out double correction, out double extra25, out double extra35, bool showError = true)
        {
            bool Invalid(TextBox field, string message)
            {
                if (showError)
                {
                    tabFills.IsSelected = true;
                    field.BringIntoView();
                    field.Focus();
                    field.SelectAll();
                    txtStatus.Foreground = System.Windows.Media.Brushes.Firebrick;
                    txtStatus.Text = message;
                }
                return false;
            }

            extra25 = extra35 = 0;
            if (!TryParseNumber(txtCorrection.Text, out correction) || correction < 0.5 || correction > 2)
                return Invalid(txtCorrection, "Введите коэффициент ширины от 0,5 до 2.");
            if (!TryParseNumber(txtExtra25.Text, out extra25) || extra25 < 0 || extra25 > 20)
                return Invalid(txtExtra25, "Добавка для шрифта 2,5 мм должна быть от 0 до 20 мм.");
            if (!TryParseNumber(txtExtra35.Text, out extra35) || extra35 < 0 || extra35 > 20)
                return Invalid(txtExtra35, "Добавка для шрифта 3,5 мм должна быть от 0 до 20 мм.");
            return true;
        }

        private void UpdateShelfPreview()
        {
            if (gap35 == null || result35 == null || formula35 == null) return;
            void ClearPreview(string message)
            {
                txtShelfPreview.Text = message;
                bar25.Width = bar35.Width = new GridLength(0);
                gap25.Width = gap35.Width = new GridLength(1, GridUnitType.Star);
                result25.Text = result35.Text = "—";
                formula25.Text = formula35.Text = "";
            }

            if (!TryReadNumbers(out double factor, out double extra25, out double extra35, showError: false))
            {
                ClearPreview("Проверьте коэффициент и добавки. Допустимый диапазон указан под каждым полем.");
                return;
            }

            string sample = FontDiagnostics.ControlText;
            double text25 = FontDiagnostics.MeasureTextMm(sample, 2.5f, out string family);
            double text35 = FontDiagnostics.MeasureTextMm(sample, 3.5f);
            if (text25 <= 0 || text35 <= 0)
            {
                ClearPreview("Не удалось измерить ширину текста.");
                return;
            }

            double shelf25 = text25 * factor + extra25;
            double shelf35 = text35 * factor + extra35;
            double max = Math.Max(shelf25, shelf35);
            txtShelfPreview.Text = $"«{sample}»    •    " +
                (string.Equals(family, FontDiagnostics.RequestedFamily, StringComparison.OrdinalIgnoreCase)
                    ? family : $"Вместо {FontDiagnostics.RequestedFamily} используется {family}");
            result25.Text = $"{shelf25:0.00} мм";
            result35.Text = $"{shelf35:0.00} мм";
            formula25.Text = $"{text25:0.00} × {factor:0.######} + {extra25:0.###}";
            formula35.Text = $"{text35:0.00} × {factor:0.######} + {extra35:0.###}";
            bar25.Width = new GridLength(shelf25, GridUnitType.Star);
            gap25.Width = new GridLength(max - shelf25, GridUnitType.Star);
            bar35.Width = new GridLength(shelf35, GridUnitType.Star);
            gap35.Width = new GridLength(max - shelf35, GridUnitType.Star);
        }

        // ====================================================================
        //  ПРОЧЕЕ
        // ====================================================================

        private void HistoryButton_Click(object sender, RoutedEventArgs e)
        {
            var alVersions = App_History.UpdateAllVersion;
            if (alVersions == null) { return; }

            var listVersion = alVersions.UpdateStructVersion;
            if (listVersion == null || listVersion.Count == 0) { return; }

            var sb = new StringBuilder();
            sb.AppendLine("История версий плагина:");
            sb.AppendLine();

            int i = 1;
            foreach (var v in listVersion)
            {
                sb.AppendLine($"{i}. {v.GetMessegeVersion()}");
                sb.AppendLine();          // пустая строка между сообщениями
                i++;
            }

            var win = new HistoryWindow();
            win.SetText(sb.ToString());
            win.Owner = this;
            win.ShowDialog();
        }

        /// <summary>
        /// «Инструкция» — открывает тот же справочник по возможностям, что и кнопка
        /// на ленте («Сюрприз → Инструкция»).
        /// </summary>
        private void InstructionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!OpenInstructionCommand.TryOpenInstruction(out string error))
                {
                    MessageBox.Show(this, error, "Инструкция",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, "Не удалось открыть инструкцию:\r\n" + ex.Message,
                    "Инструкция", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// «Инструкция по обновлению» — открывает памятку по обновлению и установке
        /// («Прочти меня перед установкой.html»).
        /// </summary>
        private void UpdateInstructionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!OpenInstructionCommand.TryOpenUpdateInstruction(out string error))
                {
                    MessageBox.Show(this, error, "Инструкция по обновлению",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, "Не удалось открыть инструкцию по обновлению:\r\n" + ex.Message,
                    "Инструкция по обновлению", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CopyTextDataButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(txtData.Text))
                {
                    MessageBox.Show("Поле пустое — нечего копировать.",
                                    "Копирование", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Clipboard.SetText(txtData.Text);
                txtStatus.Foreground = System.Windows.Media.Brushes.SeaGreen;
                txtStatus.Text = "Данные документа и плагина скопированы.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось скопировать в буфер обмена: {ex.Message}",
                                "Копирование", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
