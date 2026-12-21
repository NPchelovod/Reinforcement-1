using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace Reinforcement
{
    internal sealed class ArmSpecificationWindowState
    {
        public ArmSpecificationData Data;
        public bool IsStale;
        public List<string> Marks;
        public string Section;
        public HashSet<string> ExcludedSchedules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Окно «Спецификация арматуры и ВРС конструкции».
    /// <para>
    /// Порядок работы: окно открывается сразу (без чтения модели) →
    /// «Загрузить данные» читает 2D-арматуру из проекта → в «Настройках»
    /// отмечаем нужные марки конструкций (можно несколько) и раздел →
    /// спецификация и ВРС пересобираются в памяти.
    /// </para>
    /// </summary>
    public partial class ArmSpecificationWindow : Window
    {
        private const string AllSectionsLabel = "(все разделы)";
        private static readonly Brush LoadNeededBrush = new SolidColorBrush(Color.FromRgb(166, 37, 37));

        private ArmSpecificationData _data;
        private ArmSpecificationWindowState _state;
        private Func<Action, bool> _queueRead;
        private Func<Action<int, int>, Func<bool>, ArmSpecificationData> _readDocument;
        private Action<ArmSpecificationData, IEnumerable<string>> _readPublished;
        private readonly List<string> _warnings = new List<string>();
        private readonly List<ArmMarkItem> _markItems = new List<ArmMarkItem>();
        private readonly HashSet<string> _excludedSchedules = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _updatingScheduleList;

        private List<ArmSpecRow> _rows = new List<ArmSpecRow>();
        private List<ArmSpecComparisonRow> _comparisonPairs;
        private SteelConsumptionCalculator.CalcResult _vrsPlain;
        private SteelConsumptionCalculator.CalcResult _vrsSplit;
        private SteelConsumptionCalculator.CalcResult _vrs;

        /// <summary>Строки последнего расчёта взяты из оформленных спецификаций Revit.</summary>
        private bool _usedPublishedSource;

        private bool _initializing;
        private bool _loading;
        private bool _reading;
        private bool _cancelRequested;
        private bool _closed;

        /// <summary>Конструктор для Revit: данные не читаются до нажатия «Загрузить данные».</summary>
        public ArmSpecificationWindow()
            : this(null)
        {
        }

        /// <summary>Конструктор на готовых данных (тесты, отладка).</summary>
        public ArmSpecificationWindow(ArmSpecificationData data)
        {
            _initializing = true;
            InitializeComponent();

            HideZeroMassCheckBox.Checked += (sender, args) => UpdateSpecificationMassFilter();
            HideZeroMassCheckBox.Unchecked += (sender, args) => UpdateSpecificationMassFilter();
            CompareMassOnlyCheckBox.Checked += (sender, args) => UpdateComparisonResults();
            CompareMassOnlyCheckBox.Unchecked += (sender, args) => UpdateComparisonResults();
            OnlyIncludedCheckBox.IsChecked = true;
            SuffixTextBox.Text = ArmSpecParameters.DefaultDesignationSuffix;
            _initializing = false;

            Closing += Window_Closing;
            Closed += (sender, args) => _closed = true;

            if (data != null)
            {
                ApplyData(data);
                ReportTabs.SelectedIndex = 0;
            }
            else
            {
                UpdateSummary();
            }
            UpdateLoadIndicator();
        }

        #region Загрузка данных

        internal void Connect(ArmSpecificationWindowState state, Func<Action, bool> queueRead,
            Func<Action<int, int>, Func<bool>, ArmSpecificationData> readDocument,
            Action<ArmSpecificationData, IEnumerable<string>> readPublished)
        {
            _state = state;
            _queueRead = queueRead;
            _readDocument = readDocument;
            _readPublished = readPublished;
            _excludedSchedules.UnionWith(state.ExcludedSchedules);
            if (state.Data != null) ApplyData(state.Data);
            else UpdateLoadIndicator();
        }

        private void LoadButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loading || _readDocument == null) return;
            StoreSelection();
            QueueRead(ReadModel, "Ожидание Revit…", true);
        }

        private bool QueueRead(Action read, string status, bool canCancel)
        {
            _loading = true;
            _cancelRequested = false;
            SetBusy(true);
            CancelLoadButton.IsEnabled = canCancel;
            LoadStatusTextBlock.Text = status;
            try
            {
                if (_queueRead != null && _queueRead(() =>
                {
                    _reading = true;
                    try { read(); }
                    finally { _reading = false; }
                })) return true;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }

            FinishRead();
            LoadStatusTextBlock.Text = "Revit занят. Повторите загрузку.";
            return false;
        }

        private void ReadModel()
        {
            ArmSpecificationData data = null;
            string failure = null;
            try
            {
                if (!_cancelRequested) data = _readDocument(OnLoadProgress, () => _cancelRequested);

                if (_cancelRequested) failure = "Загрузка отменена.";
                else if (!data.IsComplete) failure = string.Join("\n", data.Warnings);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                failure = ex.Message;
            }

            if (failure == null)
            {
                _state.Data = data;
                _state.IsStale = false;
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed) return;
                FinishRead();
                if (failure != null)
                {
                    if (!_cancelRequested) MessageBox.Show(this, failure, "Загрузка данных",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    LoadStatusTextBlock.Text = _cancelRequested ? failure : "Ошибка загрузки.";
                    return;
                }

                ApplyData(data);
                if (data.HasData) ReportTabs.SelectedIndex = 0;
            }));
        }

        private void ReadSchedules(ArmSpecificationData data, List<string> marks, Action onCompleted = null)
        {
            try
            {
                if (!_state.IsStale) _readPublished(data, marks);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                foreach (string mark in marks)
                    if (!data.PublishedRows.ContainsKey(mark))
                        data.PublishedRows.Add(mark, new List<ArmSpecRow>());
                data.Warnings.Add("Ошибка чтения спецификаций Revit. " + ex.Message);
            }
            finally
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closed) return;
                    FinishRead();
                    if (onCompleted == null) RebuildAll();
                    else onCompleted();
                }));
            }
        }

        private void CancelLoadButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_loading) return;
            _cancelRequested = true;
            LoadStatusTextBlock.Text = "Отмена загрузки…";
        }

        /// <summary>
        /// Прогресс чтения. Вызов из главного потока: перерисовываем окно и даём
        /// обработать нажатие «Отмена загрузки».
        /// </summary>
        private void OnLoadProgress(int done, int total)
        {
            LoadProgressBar.Maximum = Math.Max(1, total);
            LoadProgressBar.Value = Math.Min(done, total);
            LoadStatusTextBlock.Text = total > 0
                ? string.Format("Загрузка: {0} из {1}", done, total)
                : string.Format("Загрузка: {0}", done);

            Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
        }

        private void SetBusy(bool busy)
        {
            LoadButton.IsEnabled = !busy;
            CancelLoadButton.IsEnabled = busy;
            ReportTabs.IsEnabled = !busy;
            UpdateCompareButton();

            LoadProgressBar.Visibility = busy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;

            if (busy)
            {
                ExportSpecButton.IsEnabled = false;
                ExportVrsButton.IsEnabled = false;
            }
        }

        private void FinishRead()
        {
            _loading = false;
            SetBusy(false);
            UpdateLoadIndicator();
            UpdateSummary();
        }

        internal void UpdateLoadIndicator()
        {
            if (_loading) return;

            bool hasSnapshot = _data != null;
            bool needsLoad = !hasSnapshot || _state?.IsStale == true;
            LoadButton.Content = hasSnapshot ? "Обновить данные" : "Загрузить данные";
            if (needsLoad)
            {
                LoadButton.Background = LoadNeededBrush;
                LoadButton.Foreground = Brushes.White;
            }
            else
            {
                LoadButton.ClearValue(BackgroundProperty);
                LoadButton.ClearValue(ForegroundProperty);
            }

            UpdateCompareButton();
            if (_state?.IsStale == true)
                ClearComparison("Модель изменилась. Обновите данные и повторите сравнение.");

            LoadStatusTextBlock.Text = !hasSnapshot ? "Данные не загружены"
                : _state?.IsStale == true ? "Модель изменилась. Обновите данные."
                : $"Деталей: {_data.Elements.Count:N0} · чтение: {_data.DetailReadSeconds:0.0} с · поиск спец.: {_data.ScheduleIndexSeconds:0.0} с";
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_reading)
            {
                e.Cancel = true;
                _cancelRequested = true;
                return;
            }
            StoreSelection();
        }

        private void StoreSelection()
        {
            if (_state == null || _data == null) return;
            _state.Marks = SelectedMarks();
            _state.Section = SelectedSection();
            _state.ExcludedSchedules = new HashSet<string>(_excludedSchedules, StringComparer.OrdinalIgnoreCase);
        }

        private void ApplyData(ArmSpecificationData data)
        {
            _data = data ?? new ArmSpecificationData();
            FillMarks();
            FillSections();
            RebuildAll();
            UpdateLoadIndicator();
        }

        private void FillMarks()
        {
            _initializing = true;

            _markItems.Clear();

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ArmSpecElement element in _data.Elements)
            {
                string mark = (element.ConstructionMark ?? string.Empty).Trim();
                if (mark.Length == 0) continue;

                int count;
                counts.TryGetValue(mark, out count);
                counts[mark] = count + 1;
            }

            foreach (string mark in _data.ConstructionMarks)
            {
                int count;
                counts.TryGetValue(mark, out count);
                _markItems.Add(new ArmMarkItem { Name = mark, Count = count });
            }

            if (_state?.Marks != null)
            {
                var selected = new HashSet<string>(_state.Marks, StringComparer.OrdinalIgnoreCase);
                foreach (ArmMarkItem item in _markItems) item.IsChecked = selected.Contains(item.Name);
            }
            else if (_markItems.Count > 0)
            {
                _markItems[0].IsChecked = true;
            }

            FillMarkList(MarkFilterTextBox.Text);

            _initializing = false;
        }

        private void FillMarkList(string filter)
        {
            IEnumerable<ArmMarkItem> items = _markItems;
            string text = (filter ?? string.Empty).Trim();

            if (text.Length > 0)
            {
                items = items.Where(x => x.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            MarkListBox.ItemsSource = items.ToList();
        }

        private void FillSections()
        {
            List<string> sections = _data.Sections;

            // если данные пришли не из ридера (тесты, внешний код) — собираем сами
            if (sections == null || sections.Count == 0)
            {
                sections = _data.Elements
                    .Select(x => (x.Section ?? string.Empty).Trim())
                    .Where(x => x.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var items = new List<string> { AllSectionsLabel };
            items.AddRange(sections);

            _initializing = true;
            SectionComboBox.ItemsSource = items;
            SectionComboBox.SelectedIndex = Math.Max(0, items.FindIndex(
                item => string.Equals(item, _state?.Section, StringComparison.OrdinalIgnoreCase)));
            _initializing = false;
        }

        #endregion

        #region Выбор и настройки

        private List<string> SelectedMarks()
        {
            return _markItems
                .Where(x => x.IsChecked)
                .Select(x => x.Name)
                .ToList();
        }

        private string SelectedSection()
        {
            if (SectionComboBox.SelectedIndex <= 0) return string.Empty;
            return SectionComboBox.SelectedItem as string ?? string.Empty;
        }

        /// <summary>Выбранные марки (для тестов и внешнего кода).</summary>
        public IList<string> SelectedConstructionMarks
        {
            get { return SelectedMarks(); }
        }

        /// <summary>Отметить/снять все марки (кнопки «Выделить все» / «Снять все»).</summary>
        public void SetAllMarksChecked(bool value)
        {
            _initializing = true;
            foreach (ArmMarkItem item in _markItems) item.IsChecked = value;
            _initializing = false;

            RebuildAll();
        }

        private ArmSpecSettings ReadSettings()
        {
            return new ArmSpecSettings
            {
                UsePublishedSpecs = UsePublishedCheckBox.IsChecked == true,
                OnlyIncluded = OnlyIncludedCheckBox.IsChecked == true,
                UseConstructionCount = ConstructionCountCheckBox.IsChecked == true,
                DesignationSuffix = string.IsNullOrWhiteSpace(SuffixTextBox.Text)
                    ? ArmSpecParameters.DefaultDesignationSuffix
                    : SuffixTextBox.Text.Trim(),
                SplitKarkasOnVrs = SplitKarkasSettingsCheckBox.IsChecked == true,
            };
        }

        /// <summary>
        /// Почему оформленные спецификации не используются, хотя галочка включена.
        /// null — ограничений нет (значит, дело не в настройках).
        /// </summary>
        private static string PublishedFallbackReason(ArmSpecSettings settings, string section)
        {
            if (!string.IsNullOrEmpty(section)) return "выбран раздел «" + section + "»";
            if (!settings.OnlyIncluded) return "снят фильтр «" + ArmSpecParameters.IncludeInSpec + "»";
            if (settings.UseConstructionCount) return "включён множитель «" + ArmSpecParameters.ConstructionCount + "»";
            if (settings.DesignationSuffix != ArmSpecParameters.DefaultDesignationSuffix)
                return "изменён суффикс обозначения";
            return null;
        }

        private void MarkFilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FillMarkList(MarkFilterTextBox.Text);
        }

        private void MarkItem_Checked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            RebuildAll();
        }

        private void MarkItem_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            RebuildAll();
        }

        private void SectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            RebuildAll();
        }

        private void SelectAllMarksButton_Click(object sender, RoutedEventArgs e)
        {
            _initializing = true;
            foreach (ArmMarkItem item in MarkListBox.Items.OfType<ArmMarkItem>()) item.IsChecked = true;
            _initializing = false;

            RebuildAll();
        }

        private void ClearAllMarksButton_Click(object sender, RoutedEventArgs e)
        {
            SetAllMarksChecked(false);
        }

        private void Settings_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            RebuildAll();
        }

        private void SuffixTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_initializing) return;
            RebuildAll();
        }

        private void SplitKarkasSettings_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            RefreshVrsView(ReadSettings());
            UpdateSummary();
        }

        private void PublishedSchedule_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing || _updatingScheduleList) return;
            var checkBox = (CheckBox)sender;
            if (!(checkBox.DataContext is ArmMarkItem item)) return;
            bool changed = checkBox.IsChecked == true
                ? _excludedSchedules.Remove(item.Name)
                : _excludedSchedules.Add(item.Name);
            if (changed) RebuildAll();
        }

        private void FillPublishedSchedules(List<string> marks)
        {
            var names = new List<string>();
            foreach (string mark in marks)
                if (_data.PublishedViews.TryGetValue(mark, out var views))
                    names.AddRange(views.Select(view => view.Name));
            PublishedSchedulePanel.Visibility = names.Count > 0
                ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

            var current = PublishedScheduleListBox.ItemsSource as List<ArmMarkItem>;
            if (current != null && names.SequenceEqual(current.Select(item => item.Name))) return;
            _updatingScheduleList = true;
            try
            {
                PublishedScheduleListBox.ItemsSource = names.Select(name => new ArmMarkItem
                {
                    Name = name,
                    IsChecked = !_excludedSchedules.Contains(name),
                }).ToList();
            }
            finally
            {
                _updatingScheduleList = false;
            }
        }

        #endregion

        #region Пересчёт

        private void RebuildAll()
        {
            if (_loading) return;

            try
            {
                _warnings.Clear();
                ClearComparison();
                UpdateCompareButton();

                if (_data == null || !_data.HasData)
                {
                    if (_data != null && _data.Warnings != null) _warnings.AddRange(_data.Warnings);
                    ClearResults();
                    UpdateSummary();
                    ShowWarnings();
                    return;
                }

                ArmSpecSettings settings = ReadSettings();

                List<string> marks = SelectedMarks();
                if (marks.Count == 0)
                {
                    FillPublishedSchedules(marks);
                    _warnings.AddRange(_data.Warnings);
                    _warnings.Add("Марки конструкций не выбраны — отметьте хотя бы одну на вкладке «Настройки».");
                    ClearResults();
                    UpdateSummary();
                    ShowWarnings();
                    return;
                }

                string section = SelectedSection();
                bool usePublished = settings.UsePublishedSpecs && section.Length == 0
                    && settings.OnlyIncluded && !settings.UseConstructionCount
                    && settings.DesignationSuffix == ArmSpecParameters.DefaultDesignationSuffix;
                FillPublishedSchedules(marks);

                // Галочка «Если есть спецификации, собирать со спецификации» включена,
                // но режим не применим (раздел, снятый фильтр учёта, множитель, суффикс) —
                // говорим об этом прямо, иначе непонятно, почему строки «свои».
                bool hasPublishedForMarks = marks.Any(mark => _data.PublishedViews.ContainsKey(mark));
                if (settings.UsePublishedSpecs && !usePublished && hasPublishedForMarks)
                {
                    string reason = PublishedFallbackReason(settings, section);
                    if (reason != null)
                        _warnings.Add("Спецификация собрана по параметрам деталей: " + reason + ".");
                }
                if (usePublished && _readPublished != null && _state.IsStale == false)
                {
                    var missing = marks.Where(mark => _data.PublishedViews.ContainsKey(mark)
                        && !_data.PublishedRows.ContainsKey(mark)).ToList();
                    if (missing.Count > 0 && QueueRead(() => ReadSchedules(_data, missing), "Чтение спецификаций…", false))
                    {
                        ClearResults();
                        UpdateSummary();
                        return;
                    }
                }
                if (_state?.IsStale == true)
                    _warnings.Add("Показаны данные из памяти. Чтобы учесть изменения в модели, обновите данные.");
                _warnings.AddRange(_data.Warnings);
                _rows = ArmSpecificationBuilder.BuildSelection(_data, marks, section, settings, usePublished, _warnings,
                    _excludedSchedules);

                // фактический источник строк: если в итоге ни одной строки из спецификации —
                // значит, сработал расчёт по параметрам деталей
                _usedPublishedSource = usePublished
                    && _rows.Any(row => !string.IsNullOrEmpty(row.ScheduleName));

                string fallbackMark = marks.Count == 1 ? marks[0] : "Конструкции";

                var splitWarnings = new List<string>();
                _vrsPlain = ArmSpecificationVrs.Build(_rows, fallbackMark, false, groupFrames: true);
                _vrsSplit = ArmSpecificationVrs.Build(_rows, fallbackMark, true, splitWarnings, groupFrames: true);

                RefreshVrsView(settings);
                UpdateSummary();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                SummaryTextBlock.Text = "Ошибка расчёта: " + ex.Message;
            }
        }

        private void ClearResults()
        {
            _rows = new List<ArmSpecRow>();
            _vrs = null;
            _vrsPlain = null;
            _vrsSplit = null;
            _usedPublishedSource = false;

            FillGrid(SpecGrid, null);
            FillGrid(VrsGrid, null);
            ElementsGrid.ItemsSource = null;
        }

        private void RefreshVrsView(ArmSpecSettings settings)
        {
            _vrs = settings.SplitKarkasOnVrs ? _vrsSplit : _vrsPlain;

            if (_vrs == null)
            {
                VrsGrid.ItemsSource = null;
                ElementsGrid.ItemsSource = null;
                return;
            }

            FillGrid(SpecGrid, ArmSpecificationExport.BuildTable(_rows, _vrs.Columns, settings.SplitKarkasOnVrs));
            UpdateSpecificationMassFilter();
            FillGrid(VrsGrid, ArmSpecificationVrs.BuildDisplayTable(_vrs));
            ElementsGrid.ItemsSource = _vrs.Elements;
            ShowWarnings();
        }

        private void UpdateSpecificationMassFilter()
        {
            if (SpecGrid.ItemsSource is DataView view)
            {
                view.RowFilter = HideZeroMassCheckBox.IsChecked == true
                    ? "[Масса, кг] <> 0 OR ([Конструкция] = 'Итого' AND [Группа] IS NULL)"
                    : string.Empty;
            }
        }

        private void UpdateSummary()
        {
            var builder = new StringBuilder();

            if (_data != null && !string.IsNullOrEmpty(_data.DocumentTitle))
            {
                builder.Append(_data.DocumentTitle);
                builder.Append("   ·   ");
            }

            if (_data == null || !_data.HasData)
            {
                builder.Append(_data == null ? "Данные не загружены — нажмите «Загрузить данные»."
                    : "В модели нет данных для спецификации.");
                SummaryTextBlock.Text = builder.ToString();

                ExportSpecButton.IsEnabled = false;
                ExportVrsButton.IsEnabled = false;
                return;
            }

            List<string> marks = SelectedMarks();
            builder.AppendFormat("Марки: {0}",
                marks.Count == 0 ? "(не выбраны)" : string.Join(", ", marks));

            string section = SelectedSection();
            builder.AppendFormat("   ·   Раздел: {0}",
                string.IsNullOrEmpty(section) ? "все" : section);

            builder.AppendFormat("   ·   {0}", _usedPublishedSource
                ? "источник: спецификации Revit"
                : "источник: параметры деталей");

            builder.AppendFormat(CultureInfo.CurrentCulture,
                "   ·   позиций {0}   ·   масса {1:N2} кг",
                _rows.Count, ArmSpecificationBuilder.TotalMassKg(_rows));

            if (_vrsPlain != null && _vrsPlain.HasData)
            {
                builder.AppendFormat(CultureInfo.CurrentCulture,
                    "   ·   ВРС: {0:N2} кг", _vrsPlain.MassTotalKg);
            }
            if (_vrsSplit != null && _vrsSplit.HasData)
            {
                builder.AppendFormat(CultureInfo.CurrentCulture,
                    "   ·   с разбором каркасов: {0:N2} кг", _vrsSplit.MassTotalKg);
            }

            SummaryTextBlock.Text = builder.ToString();

            ExportSpecButton.IsEnabled = _rows.Count > 0 && !_loading;
            ExportVrsButton.IsEnabled = _vrs != null && _vrs.HasData && !_loading;
        }

        private void ShowWarnings()
        {
            var warnings = _warnings.Concat(_vrs == _vrsSplit && _vrsSplit != null
                ? _vrsSplit.Warnings : Enumerable.Empty<string>()).Distinct().ToList();
            if (warnings.Count == 0)
            {
                WarningsTextBlock.Text = string.Empty;
                WarningsTextBlock.ToolTip = null;
                return;
            }

            string text = "Предупреждения:\n" + string.Join("\n", warnings.Take(6));
            if (warnings.Count > 6)
            {
                text += string.Format("\n… и ещё {0}", warnings.Count - 6);
            }
            WarningsTextBlock.Text = text;
            WarningsTextBlock.ToolTip = string.Join("\n", warnings);
        }

        #endregion

        #region Таблица ВРС

        /// <summary>
        /// Заливает DataTable в DataGrid. Привязка — по индексу столбца
        /// («Row[i]»), потому что имена вида «⌀12 A500C -И» ломают путь привязки.
        /// </summary>
        private static void FillGrid(DataGrid grid, DataTable table)
        {
            grid.Columns.Clear();

            if (table == null || table.Columns.Count == 0)
            {
                grid.ItemsSource = null;
                return;
            }

            foreach (DataColumn column in table.Columns)
            {
                bool isNumber = column.DataType == typeof(double) || column.DataType == typeof(int);

                var binding = new System.Windows.Data.Binding("Row[" + column.Ordinal.ToString(CultureInfo.InvariantCulture) + "]");
                if (isNumber)
                {
                    // Масса — как в Excel-экспортёре (NumberFormat = "0.##"): 2 знака.
                    binding.StringFormat = column.ColumnName.StartsWith("Масса", StringComparison.Ordinal)
                        ? "0.##"
                        : column.ColumnName == "Кол-во" ? "0.###" : "0.##";
                }

                var textColumn = new DataGridTextColumn
                {
                    Header = column.ColumnName,
                    Binding = binding,
                    Width = new DataGridLength(ColumnWidth(column.ColumnName)),
                    IsReadOnly = true,
                };

                if (isNumber) textColumn.ElementStyle = RightAlignedCellStyle;

                grid.Columns.Add(textColumn);
            }

            grid.ItemsSource = table.DefaultView;
        }

        private static int ColumnWidth(string name)
        {
            switch (name)
            {
                case "Марка элемента": return 270;
                case "Конструкция": return 95;
                case "Группа": return 185;
                case "Позиция": return 85;
                case "Обозначение": return 195;
                case "Наименование": return 300;
                case "Кол-во": return 75;
                case "Ед.": return 45;
                case "Масса ед., кг":
                case "Масса, кг": return 95;
                default: return 110;
            }
        }

        private static readonly Style RightAlignedCellStyle = CreateRightAlignedCellStyle();

        private static Style CreateRightAlignedCellStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(2, 0, 6, 0)));
            return style;
        }

        private void Grid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            var view = e.Row.DataContext as DataRowView;
            if (view == null || view.Row.Table.Columns.Count == 0) return;

            string first = Convert.ToString(view.Row[0], CultureInfo.CurrentCulture) ?? string.Empty;
            e.Row.FontWeight = first.Equals("ИТОГО", StringComparison.OrdinalIgnoreCase)
                ? FontWeights.Bold : FontWeights.Normal;
        }

        #endregion

        #region Команды

        private void UpdateCompareButton()
        {
            CompareButton.IsEnabled = !_loading && _state?.IsStale != true && _data?.HasData == true &&
                _markItems.Any(item => item.IsChecked);
        }

        private void ClearComparison(string message = "Выберите марки конструкций и нажмите «Сравнить со спецификацией».")
        {
            _comparisonPairs = null;
            ComparisonGrid.ItemsSource = null;
            ComparisonSummary.Text = message;
            ComparisonSummary.ToolTip = null;
            ComparisonWarnings.Text = string.Empty;
            ComparisonWarnings.ToolTip = null;
        }

        private void CompareButton_Click(object sender, RoutedEventArgs e)
        {
            if (!CompareButton.IsEnabled) return;

            var marks = SelectedMarks();
            string section = SelectedSection();
            ArmSpecSettings settings = ReadSettings();
            var data = _data;
            ReportTabs.SelectedItem = ComparisonTab;
            var missing = marks.Where(mark => data.PublishedViews.ContainsKey(mark) &&
                !data.PublishedRows.ContainsKey(mark)).ToList();
            if (missing.Count > 0 && _readPublished != null)
            {
                ClearComparison("Читаю спецификации Revit…");
                if (!QueueRead(() => ReadSchedules(data, missing, () => ShowComparison(data, marks, section, settings)),
                    "Чтение спецификаций для сравнения…", false))
                {
                    ClearComparison("Revit занят. Повторите сравнение.");
                }
                return;
            }

            ShowComparison(data, marks, section, settings);
        }

        private void ShowComparison(ArmSpecificationData data, List<string> marks, string section, ArmSpecSettings settings)
        {
            if (_state?.IsStale == true || data != _data)
            {
                ClearComparison("Модель изменилась. Обновите данные и повторите сравнение.");
                return;
            }

            try
            {
                var warnings = new List<string>();
                _comparisonPairs = ArmSpecificationComparison.BuildPairs(data, marks, section, settings,
                    _excludedSchedules, warnings);
                UpdateComparisonResults();

                string scopeWarning = PublishedFallbackReason(settings, section);
                if (scopeWarning != null)
                    warnings.Insert(0, "Расчёт с текущими настройками и исходная спецификация могут охватывать разный состав. " +
                        "Настройка расчёта — " + scopeWarning + ".");
                warnings.AddRange(data.Warnings);

                var messages = warnings.Distinct().ToList();
                ComparisonWarnings.Text = string.Join("\n", messages.Take(3));
                if (messages.Count > 3)
                    ComparisonWarnings.Text += $"\nЕщё предупреждений — {messages.Count - 3}.";
                ComparisonWarnings.ToolTip = string.Join("\n", messages);
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                ClearComparison("Ошибка сравнения. " + error.Message);
            }
        }

        private void UpdateComparisonResults()
        {
            if (_comparisonPairs == null) return;

            var rows = ArmSpecificationComparison.Compare(_comparisonPairs, CompareMassOnlyCheckBox.IsChecked == true);
            ComparisonGrid.ItemsSource = rows;

            int differences = rows.Count(row => row.IsDifference);
            int matches = rows.Count(row => !row.IsDifference && !row.IsUnavailable);
            var unavailable = _comparisonPairs.Where(row => row.IsUnavailable).ToList();
            ComparisonSummary.Text = $"Совпадают {matches} · " +
                $"расхождений {differences} · групп без сравнения {unavailable.Count}";
            ComparisonSummary.ToolTip = unavailable.Count == 0 ? null :
                string.Join("\n", unavailable.Select(row => $"{row.Construction} · {row.GroupName} · {row.Status}"));
        }

        private string SheetNameHint()
        {
            List<string> marks = SelectedMarks();
            return marks.Count == 1 ? marks[0] : string.Empty;
        }

        private void ExportSpecButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_rows.Count == 0)
                {
                    MessageBox.Show("Нет данных для экспорта.", "Спецификация",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                ArmSpecificationExport.Exporter(_rows, SheetNameHint(), massColumns: _vrs.Columns,
                    splitKarkas: SplitKarkasSettingsCheckBox.IsChecked == true);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show("Не удалось экспортировать спецификацию: " + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportVrsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_vrs == null || !_vrs.HasData)
                {
                    MessageBox.Show("Нет данных для экспорта ВРС.", "ВРС",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                bool split = SplitKarkasSettingsCheckBox.IsChecked == true;
                string hint = SheetNameHint();
                string fileName = (string.IsNullOrEmpty(hint) ? string.Empty : hint + "_")
                    + (split ? "ВРС_каркасы" : "ВРС");

                SteelVrsExport.Exporter(_vrs, fileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show("Не удалось экспортировать ВРС: " + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builder = new StringBuilder();

                builder.AppendLine(string.Join("\t", new[]
                {
                    "Конструкция", "Группа", "Позиция", "Обозначение", "Наименование",
                    "Кол-во", "Ед.", "Масса ед., кг", "Масса, кг"
                }));

                foreach (ArmSpecRow row in _rows)
                {
                    builder.AppendLine(string.Join("\t", new[]
                    {
                        row.ConstructionMark,
                        row.GroupName,
                        row.Position,
                        row.Designation,
                        row.Name,
                        row.Count.ToString("0.###", CultureInfo.CurrentCulture),
                        row.Unit,
                        row.MassEdKg.ToString("0.###", CultureInfo.CurrentCulture),
                        row.MassKg.ToString("0.##", CultureInfo.CurrentCulture),
                    }));
                }

                Clipboard.SetText(builder.ToString());
                MessageBox.Show(
                    "Спецификация скопирована в буфер (TSV — вставляется в Excel).",
                    "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось скопировать: " + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        #endregion
    }
}
