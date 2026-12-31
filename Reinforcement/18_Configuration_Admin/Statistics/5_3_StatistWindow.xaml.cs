using System;
using System.Data;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
namespace Reinforcement
{
    public class StringSortElement
    {
        public double ValSort1 = 0; //возможные сортировочные значения
        public double ValSort2 = 0;
        public double ValSort3 = 0;

        public string NameValSort1 = "A"; public string NameValSort2 = "B"; public string NameValSort3 = "C";

        public string Text = "";// основной текст

    }

    public partial class StatistWindow : Window
    {
        public StatistWindow()
        {
            InitializeComponent();
            Loaded += SettingsWindow_Loaded;
            Closed += (s, e) => { StatLoad = null; stringSortElements.Clear(); };
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            // Здесь загружаем сохранённые настройки в поля.
            InitReportKinds();
            InitTextReportKinds();      // ← добавлено
            FiltersChanged(this, e);
        }
        // Экземпляр-поставщик. Создаётся по кнопке «Загрузить статистику».
        public StatLoad StatLoad { get; private set; }
        


        private void SaveButtonCSV_Click(object sender, RoutedEventArgs e)
        {
            bool hasRows = stringSortElements != null && stringSortElements.Count > 0;
            string textReport = ReportTextBox == null ? null : ReportTextBox.Text;
            bool hasText = !string.IsNullOrWhiteSpace(textReport);

            if (!hasRows && !hasText)
            {
                MessageBox.Show(this,
                    "Нечего сохранять: сначала нажмите «Показать текст» или «Даты плагина».",
                    "Экспорт",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "CSV для Excel (*.csv)|*.csv|Текст (*.txt)|*.txt",
                FileName = hasRows
                    ? $"stats_users_{DateTime.Now:yyyyMMdd_HHmm}.csv"
                    : $"stats_{DateTime.Now:yyyyMMdd_HHmm}.txt"
            };

            if (dlg.ShowDialog() != true)
                return;

            try
            {
                if (!hasRows)
                {
                    // «Показать текст» не заполняет таблицу — сохраняем сам текст отчёта.
                    File.WriteAllText(dlg.FileName, textReport, new UTF8Encoding(true));
                    MessageBox.Show(this, "Готово.", "Экспорт",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var sb = new StringBuilder();

                // Заголовок — берём имена полей из первого элемента
                // (если имена одинаковые для всех, этого достаточно)
                var first = stringSortElements[0];
                sb.AppendLine(string.Join(";",
                    StatCsv.Escape(first.NameValSort1),
                    StatCsv.Escape(first.NameValSort2),
                    StatCsv.Escape(first.NameValSort3),
                    "Текст"));

                foreach (var el in stringSortElements)
                {
                    string safeText = el.Text.Replace(';', ',');
                    sb.AppendLine(string.Join(";",
                        el.ValSort1.ToString(CultureInfo.InvariantCulture),
                        el.ValSort2.ToString(CultureInfo.InvariantCulture),
                        el.ValSort3.ToString(CultureInfo.InvariantCulture),
                        StatCsv.Escape(safeText)));
                }

                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                MessageBox.Show(this, "Готово.", "Экспорт",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Ошибка сохранения",
                                MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        /// <summary>
        /// «Сохранить FB Json» — файл настроек экспорта FutureBIM.
        ///
        /// После «Загрузить статистику» мы знаем пути ко всем моделям, поэтому задачу
        /// можно собрать целиком: объект → модели → вид «Navisworks» и имена NWC-файлов.
        /// Пути выгрузки (RVT/NWC/IFC) сознательно оставляем пустыми: из статистики
        /// они не следуют — она знает, откуда модель, но не куда её складывать.
        /// </summary>
        private void SaveButtonFB_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (StatLoad == null || StatLoad.DictFileDataLook == null || StatLoad.DictFileDataLook.Count == 0)
                {
                    MessageBox.Show(this,
                        "Сначала нажмите «Загрузить статистику» — из неё берутся пути к моделям.",
                        "FB Json",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                List<string> modelPaths = StatLoad.DictFileDataLook.Keys
                    .Where(FbJsonBuilder.IsModelPath)
                    // «Задания»/«_Задания» — служебные ИОС-модели: в статистике они есть,
                    // но в FB Json (экспорт в Navisworks) не нужны.
                    .Where(p => !FbJsonBuilder.IsTaskModelPath(p))
                    .ToList();

                if (modelPaths.Count == 0)
                {
                    MessageBox.Show(this,
                        "В загруженной статистике нет путей к моделям Revit — сохранять нечего.",
                        "FB Json",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                FbJsonRoot root = FbJsonBuilder.Build(modelPaths);

                // Окно: вкладка на объект, внутри — его модели и поля «куда выгружать».
                var window = new FbJsonWindow(root) { Owner = this };
                if (window.ShowDialog() != true) return;

                MessageBox.Show(this,
                    "Готово. Файл сохранён:\r\n" + window.SavedPath + "\r\n\r\n" +
                    FbJsonBuilder.Describe(root),
                    "FB Json",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, ex.Message, "Ошибка сохранения FB Json",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void InitReportKinds()
        {
            var items = new List<KeyValuePair<ReportKind, string>>
                {
                    new KeyValuePair<ReportKind, string>(ReportKind.UserActivity, "Активность пользователей"),
                    new KeyValuePair<ReportKind, string>(ReportKind.UsersPluginVersion, "Пользователь × Дата плагина (версии)"),
                    new KeyValuePair<ReportKind, string>(ReportKind.UsersPerFilePerDay,  "Пользователи × Файлы × Дни"),
                    new KeyValuePair<ReportKind, string>(ReportKind.ClicksPerFilePerDay, "Клики × Файлы × Дни"),
                    new KeyValuePair<ReportKind, string>(ReportKind.UsersPerDay,         "Пользователи × Дни"),
                    new KeyValuePair<ReportKind, string>(ReportKind.FilesPerUser,        "Файлы × Пользователи")
                };

            ReportKindCombo.ItemsSource = items;
            ReportKindCombo.DisplayMemberPath = "Value";
            ReportKindCombo.SelectedValuePath = "Key";

            ReportKindCombo.SelectedValue = ReportKind.UserActivity;
        }
        private ReportKind CurrentKind =>
            ReportKindCombo.SelectedValue is ReportKind k
                ? k
                : ReportKind.UsersPerFilePerDay;

        private void ReportKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (StatLoad != null)
                StatLoad.Kind = CurrentKind;
        }

        private void FiltersChanged(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            StatLoad = null;
            HtmlButton.IsEnabled = false;
            ReportTextBox.Clear();
            stringSortElements.Clear();
            StatusText.Text = "Выберите период и нажмите «Загрузить статистику».";
            StatusText.ToolTip = null;
            StatusText.Foreground = System.Windows.Media.Brushes.SlateGray;
        }

        private async void LoadStat_Click(object sender, RoutedEventArgs e)
        {
            FiltersChanged(this, e);
            int days = DaysBack, exclude = DaysFreshBack;
            if (days > 0 && exclude >= days)
            {
                StatusText.Text = "Число исключённых дней должно быть меньше выбранного периода.";
                return;
            }
            bool server = ServerOnlyCheck.IsChecked == true, history = HistoryCheck.IsChecked == true;
            try
            {
                Layout.IsEnabled = false;
                StatusText.Text = history ? "Читаю текущие файлы и архив…" : "Читаю текущие файлы…";
                var data = await System.Threading.Tasks.Task.Run(
                    () => new StatLoad(server, days, exclude, includeHistory: history));
                if (!IsLoaded) return;

                bool warning = !data.HasData || data.LastLoadError != null;
                StatusText.Foreground = warning ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.Teal;
                StatusText.ToolTip = data.LastLoadError ?? data.FolderPathStatistics;
                StatusText.Text = $"{data.Period}   •   Пользователей: {data.Users.Count()}   •   Моделей: {data.DictFileDataLook.Count}" +
                    $"   •   JSON: {data.LoadedFilesCount} (архив: {data.ArchiveFilesCount})" +
                    $"   •   Пропущено: {data.SkippedFilesCount}   •   Копий: {data.DuplicateFilesCount}";
                if (!data.HasData)
                {
                    ReportTextBox.Text = data.LastLoadError ?? "За выбранный период и тип моделей нет данных.";
                    return;
                }
                StatLoad = data;
                HtmlButton.IsEnabled = true;
                ReportTextBox.Text = BuildTextReport(data, CurrentTextKind);
                if (data.LastLoadError != null) StatusText.Text += "   •   Подробности при наведении";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка загрузки.";
                MessageBox.Show(this, ex.Message, "Статистика", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { Layout.IsEnabled = true; }
        }

        private void SaveHtml_Click(object sender, RoutedEventArgs e)
        {
            if (StatLoad == null || !StatLoad.HasData) return;
            var dialog = new SaveFileDialog
            {
                Title = "Сохранить статистику пользователей",
                Filter = "Страница HTML (*.html)|*.html",
                FileName = $"Статистика_{DateTime.Now:yyyyMMdd_HHmm}.html"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                StatHtml.Save(StatLoad, dialog.FileName);
                if (MessageBox.Show(this, "Отчёт сохранён. Открыть в браузере?", "Статистика",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName)
                        { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Экспорт HTML", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Подпись под заголовком таблицы: откуда данные и за какой период.
        /// Без неё непонятно, на чём построен отчёт.
        /// </summary>
        private string BuildSubtitle()
        {
            if (StatLoad == null) return null;

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(StatLoad.FolderPathStatistics))
                parts.Add("Данные: " + StatLoad.FolderPathStatistics);
            parts.Add(StatLoad.Period);
            parts.Add(StatLoad.IncludeHistory ? $"из архива: {StatLoad.ArchiveFilesCount}" : "без архива");
            parts.Add(StatLoad.ServerOnly ? "только серверные модели" : "все модели");
            parts.Add($"файлов: {StatLoad.DictFileDataLook.Count}");
            parts.Add($"пользователей: {StatLoad.Users.Count()}");

            return string.Join("; ", parts);
        }

        private void GetStatistics_Click(object sender, RoutedEventArgs e)
        {
            if (StatLoad == null)
            {
                MessageBox.Show(this,
                    "Сначала нажмите «Загрузить статистику».",
                    "Статистика",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Обновляем выбранный вид на актуальный из ComboBox
            StatLoad.Kind = CurrentKind;

            DataTable table;
            try
            {
                table = StatLoad.GetDataTable();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Ошибка построения таблицы:\r\n" + ex.Message, "Статистика",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (table == null || table.Columns.Count == 0 || table.Rows.Count == 0)
            {
                MessageBox.Show(this,
                    "Нет данных для отображения.",
                    "Статистика",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var window = new StatisticsWindow(table, $"Статистика: {ReportKindCombo.Text}", BuildSubtitle());

            // Привязываем как дочернее к текущему окну — корректно через Handle
            new WindowInteropHelper(window).Owner = new WindowInteropHelper(this).Handle;

            window.Show();
        }
        private void InitTextReportKinds()
        {
            var items = new List<KeyValuePair<TextReportKind, string>>
    {
        new KeyValuePair<TextReportKind, string>(TextReportKind.Summary, "Краткая сводка"),
        new KeyValuePair<TextReportKind, string>(TextReportKind.ByUsers, "По пользователям"),
        new KeyValuePair<TextReportKind, string>(TextReportKind.ByFiles, "По файлам"),
        new KeyValuePair<TextReportKind, string>(TextReportKind.ByDays,  "По дням"),
        new KeyValuePair<TextReportKind, string>(TextReportKind.PluginVersions, "Даты плагина (версии)"),
        new KeyValuePair<TextReportKind, string>(TextReportKind.Nominations, "Номинации")
    };

            TextReportKindCombo.ItemsSource = items;
            TextReportKindCombo.DisplayMemberPath = "Value";
            TextReportKindCombo.SelectedValuePath = "Key";
            TextReportKindCombo.SelectedIndex = 0;
        }

        // ==== Даты плагина по всем пользователям ====

        /// <summary>
        /// Показывает версии плагина (даты сборки) по всем загруженным пользователям:
        /// текст в поле отчёта + таблица в отдельном окне, где видно, у кого старая версия.
        /// </summary>
        private void PluginDates_Click(object sender, RoutedEventArgs e)
        {
            if (StatLoad == null)
            {
                MessageBox.Show(this,
                    "Сначала нажмите «Загрузить статистику».",
                    "Даты плагина",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var report = PluginVersions.BuildReport(StatLoad.LookUsersList);
                if (report.Rows.Count == 0)
                {
                    MessageBox.Show(this,
                        "Нет загруженных пользователей: версии плагина показывать не для кого.",
                        "Даты плагина",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // текст — чтобы можно было сразу скопировать/сохранить
                ReportTextBox.Text = PluginVersions.ToText(report);
                ReportTextBox.ScrollToHome();
                stringSortElements = new List<StringSortElement>();

                var table = PluginVersions.ToTable(report);
                string title = $"Даты плагина: записей {report.Rows.Count}, " +
                               $"устарели {report.Outdated}, без даты {report.Unknown}";
                if (report.HasNewerThanLocal)
                    title += " — у других версия новее вашей!";

                string subtitle = $"Моя версия: {PluginVersions.FormatPluginDate(report.LocalPluginDate)}; " +
                                  $"самая свежая у пользователей: {report.FreshestText}";

                var window = new StatisticsWindow(table, title, subtitle);
                new WindowInteropHelper(window).Owner = new WindowInteropHelper(this).Handle;
                window.Show();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "Ошибка построения отчёта о версиях:\r\n" + ex,
                    "Даты плагина",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Сразу сохраняет таблицу «Пользователь — ПК — дата плагина — статус» в CSV.
        /// Нужно, чтобы отправить руководителю список тех, кто не обновился.
        /// </summary>
        private void ExportPluginDates_Click(object sender, RoutedEventArgs e)
        {
            if (StatLoad == null)
            {
                MessageBox.Show(this,
                    "Сначала нажмите «Загрузить статистику».",
                    "Даты плагина",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var report = PluginVersions.BuildReport(StatLoad.LookUsersList);
                if (report.Rows.Count == 0)
                {
                    MessageBox.Show(this,
                        "Нет загруженных пользователей: выгружать нечего.",
                        "Даты плагина",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var dlg = new SaveFileDialog
                {
                    Filter = "CSV для Excel (*.csv)|*.csv|Все файлы (*.*)|*.*",
                    FileName = $"plugin_dates_{DateTime.Now:yyyyMMdd_HHmm}.csv"
                };

                if (dlg.ShowDialog() != true)
                    return;

                int rows = StatCsv.Save(PluginVersions.ToTable(report), dlg.FileName);

                MessageBox.Show(this,
                    $"Сохранено строк: {rows}.\r\n{dlg.FileName}\r\n\r\n" +
                    $"Актуальных: {report.Actual}; устарели: {report.Outdated}; без даты: {report.Unknown}.",
                    "Даты плагина",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Ошибка выгрузки",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private TextReportKind CurrentTextKind =>
            TextReportKindCombo.SelectedValue is TextReportKind k
                ? k
                : TextReportKind.Summary;
        private void ShowTextStat_Click(object sender, RoutedEventArgs e)
        {
            if (StatLoad == null)
            {
                MessageBox.Show(this,
                    "Сначала нажмите «Загрузить статистику».",
                    "Текстовая статистика",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                ReportTextBox.Text = BuildTextReport(StatLoad, CurrentTextKind);
                ReportTextBox.ScrollToHome(); // в начало
            }
            catch (Exception ex)
            {
                ReportTextBox.Text = "Ошибка формирования текста:\r\n" + ex;
            }
        }
        private List<StringSortElement> stringSortElements { get; set; } = new List<StringSortElement>();
        private string BuildTextReport(StatLoad load, TextReportKind kind)
        {
            var sb = new StringBuilder();

            if (load.DictFileDataLook == null || load.DictFileDataLook.Count == 0)
                return "Нет загруженных данных.";

            // Набор строк для «Сохранить CSV» всегда относится к последнему построенному отчёту
            stringSortElements = new List<StringSortElement>();

            switch (kind)
            {
                case TextReportKind.Summary:
                    {
                        sb.AppendLine("=== КРАТКАЯ СВОДКА ===");
                        sb.AppendLine($"Файлов:        {load.DictFileDataLook.Count}");
                        sb.AppendLine($"Пользователей: {load.Users.Count()}");
                        sb.AppendLine($"Только серверные: {(load.ServerOnly ? "да" : "нет")}");
                        sb.AppendLine();
                        sb.AppendLine("Файл                                | Пользователей | Кликов");
                        sb.AppendLine(new string('-', 72));
                        foreach (var kv in load.DictFileDataLook)
                        {
                            int users = kv.Value.UserNames.Count;
                            int clicks = kv.Value.DatesProjectCountClick.Values.Sum();
                            sb.AppendLine($"{Trunc(kv.Value.FileName, 34),-34} | {users,13} | {clicks,6}");
                        }

                        // версии плагина — коротко, подробности по кнопке «Даты плагина»
                        var versions = PluginVersions.BuildReport(load.LookUsersList);
                        sb.AppendLine();
                        sb.AppendLine($"Версии плагина: актуальных {versions.Actual}, устарели {versions.Outdated}, " +
                                      $"без даты {versions.Unknown}. Самая свежая: {versions.FreshestText}");
                        if (versions.HasNewerThanLocal)
                            sb.AppendLine("! У других пользователей есть версия новее вашей.");

                        // сколько человек на каждой версии — самое важное в сводке
                        if (versions.Groups.Count > 0)
                        {
                            sb.AppendLine();
                            sb.AppendLine("Кто на какой версии (свежие сверху):");
                            foreach (var group in versions.Groups)
                            {
                                sb.AppendLine($"  {group.DateText,-22} — {group.Count,3} чел.");
                            }
                        }
                        break;
                    }

                case TextReportKind.ByUsers:
                    {

                        // 1. Сначала собираем все элементы в список
                        stringSortElements = new List<StringSortElement>();

                        // версии плагина — чтобы в карточке пользователя было видно, какой у него плагин
                        var versionReport = PluginVersions.BuildReport(load.LookUsersList);

                        foreach (var user in load.Users)
                        {
                            var days = user.SelectMany(s => s.DictDateDocStats)
                                .GroupBy(d => d.Key).ToList();
                            var top3Dates = days.Select(d => new
                            {
                                Date = d.Key,
                                Sum = d.Sum(part => part.Value.Values.Sum(doc => doc.TotalOps))
                            }).OrderByDescending(d => d.Sum).Take(3).ToList();
                            var models = days.SelectMany(d => d).SelectMany(d => d.Value)
                                .GroupBy(doc => doc.Key).ToList();
                            var top3Houses = models.Select(g => new
                            {
                                Address = g.Key, TotalVisits = g.Sum(x => x.Value.TotalOps)
                            }).OrderByDescending(x => x.TotalVisits).Take(3).ToList();
                            int totalFiles = models.Count;
                            int totalClicks = models.Sum(g => g.Sum(x => x.Value.TotalOps));
                            var versions = string.Join(", ", user.Select(s => PluginVersions.DescribeVersion(versionReport, s)).Distinct());

                            var element = new StringSortElement
                            {
                                ValSort1 = totalClicks, // по этому полю будем сортировать
                                Text = $"Пользователь: {user.Key}\n" +
                               $"  Дней: {days.Count}\n" +
                               $"  Файлов: {totalFiles}\n" +
                               $"  Кликов: {totalClicks}\n" +
                               $"  Версия плагина: {versions}\n" +
                               "  Модели с наибольшим числом операций:\n"
                            };

                            if (top3Houses.Count == 0)
                            {
                                element.Text += "    (нет данных)\n";
                            }
                            else
                            {
                                foreach (var h in top3Houses)
                                {
                                    element.Text += $"    {h.Address} — {h.TotalVisits} операций\n";
                                }
                            }

                            element.Text += "  Дни с наибольшим числом операций:\n";
                            if (top3Dates.Count == 0)
                            {
                                element.Text += "    (нет данных)\n";
                            }
                            else
                            {
                                foreach (var d in top3Dates)
                                {
                                    string dateWrite = DateRus(d.Date);
                                    element.Text += $"    {dateWrite} — {d.Sum} операций\n";
                                }
                            }

                            stringSortElements.Add(element);
                        }
                        // 2. Сортируем по кликам (по убыванию)
                        sb.AppendLine("=== ПО ПОЛЬЗОВАТЕЛЯМ ===");
                        stringSortElements.Sort((a, b) => b.ValSort1.CompareTo(a.ValSort1));
                        foreach (var el in stringSortElements)
                        {
                            sb.Append(el.Text); // уже содержит переносы строк
                            sb.AppendLine();    // дополнительная пустая строка между пользователями
                        }
                        break;
                    }

                case TextReportKind.ByFiles:
                    {
                        sb.AppendLine("=== ПО ФАЙЛАМ ===");
                        foreach (var kv in load.DictFileDataLook)
                        {
                            var f = kv.Value;
                            sb.AppendLine($"{f.FileName}");
                            sb.AppendLine($"{f.FolderProject}");
                            sb.AppendLine($"  Пользователи: {string.Join(", ", f.UserNames)}");
                            sb.AppendLine($"  Дней активности: {f.DatesUsers.Count}");
                            sb.AppendLine($"  Кликов всего:    {f.DatesProjectCountClick.Values.Sum()}");
                            sb.AppendLine();
                        }
                        break;
                    }

                case TextReportKind.ByDays:
                    {
                        sb.AppendLine("=== ПО ДНЯМ ===");
                        var allDates = load.DictFileDataLook.Values
                            .SelectMany(f => f.DatesUsers.Keys)
                            .Distinct()
                            .OrderBy(d => d);

                        foreach (var d in allDates)
                        {
                            int users = load.DictFileDataLook.Values
                                .Where(f => f.DatesUsers.ContainsKey(d))
                                .SelectMany(f => f.DatesUsers[d])
                                .Distinct().Count();
                            int clicks = load.DictFileDataLook.Values
                                .Where(f => f.DatesProjectCountClick.ContainsKey(d))
                                .Sum(f => f.DatesProjectCountClick[d]);

                            sb.AppendLine($"{d:dd.MM.yyyy}: пользователей {users,3}, кликов {clicks,5}");
                        }
                        break;
                    }

                case TextReportKind.PluginVersions:
                    {
                        var report = PluginVersions.BuildReport(load.LookUsersList);
                        sb.Append(PluginVersions.ToText(report));

                        // заполняем и набор для «Сохранить CSV Текст»: сначала самые отстающие
                        stringSortElements = new List<StringSortElement>();
                        foreach (var row in report.Rows)
                        {
                            stringSortElements.Add(new StringSortElement
                            {
                                ValSort1 = row.LagDays,
                                Text = $"{row.UserName} | ПК {row.Machine} | {row.VersionText} | " +
                                       $"{PluginVersions.StatusText(report, row)}"
                            });
                        }
                        stringSortElements.Sort((a, b) => b.ValSort1.CompareTo(a.ValSort1));
                        break;
                    }

                case TextReportKind.Nominations:
                    {
                        // «Кто больше всех создаёт / копирует / наблюдает» — уже посчитано в StatLoad.
                        if (load.Nominations == null || load.Nominations.Count == 0)
                        {
                            load.BuildAnalytics();
                        }
                        sb.Append(load.GetNominationsReport());
                        stringSortElements = new List<StringSortElement>();
                        break;
                    }
            }

            return sb.ToString();
        }
        public static string DateRus(DateTime date)
        {
            return date.ToString("dd MMM, ddd, yyyy", new CultureInfo("ru-RU"));
        }
        
        private static string Trunc(string s, int n)
            => string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s.Substring(0, n - 1) + "…");

        private int DaysBack
        {
            get
            {
                if (int.TryParse(DaysBackBox.Text, out int n) && n > 0)
                    return n;
                return 0; // 0 = без ограничения по дате
            }
        }
        private int DaysFreshBack
        {
            get
            {
                if (int.TryParse(DaysFreshBackBox.Text, out int n) && n > 0)
                    return n;
                return 0; // 0 = без ограничения по дате
            }
        }


        private void DaysBackBox_PreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
        {
            e.Handled = !e.Text.All(char.IsDigit);
        }

        private void DaysBackBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(DaysBackBox.Text, out int n) || n < 0)
                DaysBackBox.Text = "100";
            else if (n > 3650)
                DaysBackBox.Text = "3650";
        }

        /// <summary>
        /// Проверка поля «Исключить свежих N дней». Раньше метод читал DaysBackBox,
        /// поэтому проверялось не то поле и в DaysBackBox попадало «3650».
        /// </summary>
        private void DaysOutBackBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(DaysFreshBackBox.Text, out int n) || n < 0)
                DaysFreshBackBox.Text = "0";
            else if (n > 3650)
                DaysFreshBackBox.Text = "3650";
        }
    }
}