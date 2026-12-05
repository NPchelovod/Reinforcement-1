using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Autodesk.Revit.DB;

namespace Reinforcement
{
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

        private ArmSpecificationData _data;
        private readonly List<string> _warnings = new List<string>();
        private readonly List<ArmMarkItem> _markItems = new List<ArmMarkItem>();

        private List<ArmSpecRow> _rows = new List<ArmSpecRow>();
        private SteelConsumptionCalculator.CalcResult _vrsPlain;
        private SteelConsumptionCalculator.CalcResult _vrsSplit;
        private SteelConsumptionCalculator.CalcResult _vrs;

        private bool _initializing;
        private bool _syncing;
        private bool _loading;
        private bool _cancelRequested;

        /// <summary>Конструктор для Revit: данные не читаются до нажатия «Загрузить данные».</summary>
        public ArmSpecificationWindow()
            : this(null)
        {
        }

        /// <summary>Конструктор на готовых данных (тесты, отладка).</summary>
        public ArmSpecificationWindow(ArmSpecificationData data)
        {
            InitializeComponent();

            _initializing = true;
            OnlyIncludedCheckBox.IsChecked = true;
            SuffixTextBox.Text = ArmSpecParameters.DefaultDesignationSuffix;
            _initializing = false;

            VrsGrid.LoadingRow += Grid_LoadingRow;
            Closing += Window_Closing;

            if (data != null)
            {
                ApplyData(data);
                ReportTabs.SelectedIndex = 0;
            }
            else
            {
                UpdateSummary();
            }
        }

        #region Загрузка данных

        private void LoadButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loading) return;

            Document doc = RevitAPI.Document;
            if (doc == null)
            {
                MessageBox.Show("Нет открытого документа Revit.", "Загрузка данных",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _loading = true;
            _cancelRequested = false;
            SetBusy(true);

            try
            {
                ArmSpecificationData data = ArmModelReader.LoadFromDocument(
                    doc, OnLoadProgress, () => _cancelRequested);

                ApplyData(data);

                if (data.HasData)
                {
                    ReportTabs.SelectedIndex = 0;
                    LoadStatusTextBlock.Text = string.Format("Загружено деталей: {0}", data.Elements.Count);
                }
                else
                {
                    LoadStatusTextBlock.Text = "Данные не загружены";
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                LoadStatusTextBlock.Text = "Ошибка загрузки";
                MessageBox.Show("Не удалось прочитать модель: " + ex.Message,
                    "Загрузка данных", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _loading = false;
                SetBusy(false);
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

            try
            {
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
            }
            catch
            {
                // окно закрыто — не мешаем чтению
            }
        }

        private void SetBusy(bool busy)
        {
            LoadButton.IsEnabled = !busy;
            CancelLoadButton.IsEnabled = busy;
            MarkListBox.IsEnabled = !busy;
            SectionComboBox.IsEnabled = !busy;
            MarkFilterTextBox.IsEnabled = !busy;

            LoadProgressBar.Visibility = busy ? System.Windows.Visibility.Visible : System.Windows.Visibility.Hidden;

            if (busy)
            {
                ExportSpecButton.IsEnabled = false;
                ExportVrsButton.IsEnabled = false;
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_loading)
            {
                e.Cancel = true;
                _cancelRequested = true;
            }
        }

        private void ApplyData(ArmSpecificationData data)
        {
            _data = data ?? new ArmSpecificationData();
            FillMarks();
            FillSections();
            RebuildAll();

            LoadProgressBar.Visibility = System.Windows.Visibility.Hidden;
            LoadStatusTextBlock.Text = _data.HasData
                ? string.Format("Загружено деталей: {0}", _data.Elements.Count)
                : "Данные не загружены";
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

            if (_markItems.Count > 0) _markItems[0].IsChecked = true;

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
            SectionComboBox.SelectedIndex = 0;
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
                OnlyIncluded = OnlyIncludedCheckBox.IsChecked == true,
                UseConstructionCount = ConstructionCountCheckBox.IsChecked == true,
                DesignationSuffix = string.IsNullOrWhiteSpace(SuffixTextBox.Text)
                    ? ArmSpecParameters.DefaultDesignationSuffix
                    : SuffixTextBox.Text.Trim(),
                SplitKarkasOnVrs = SplitKarkasSettingsCheckBox.IsChecked == true,
            };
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
            if (_initializing || _syncing) return;
            RebuildAll();
        }

        #endregion

        #region Пересчёт

        private void RebuildAll()
        {
            try
            {
                _warnings.Clear();

                if (_data == null || !_data.HasData)
                {
                    if (_data != null && _data.Warnings != null) _warnings.AddRange(_data.Warnings);
                    ClearResults();
                    UpdateSummary();
                    ShowWarnings();
                    return;
                }

                if (_data.Warnings != null) _warnings.AddRange(_data.Warnings);

                ArmSpecSettings settings = ReadSettings();

                List<string> marks = SelectedMarks();
                if (marks.Count == 0)
                {
                    _warnings.Add("Марки конструкций не выбраны — отметьте хотя бы одну на вкладке «Настройки».");
                    ClearResults();
                    UpdateSummary();
                    ShowWarnings();
                    return;
                }

                string section = SelectedSection();
                List<ArmSpecElement> elements =
                    ArmSpecificationBuilder.FilterElements(_data.Elements, marks, section);

                _rows = ArmSpecificationBuilder.Build(elements, settings, _warnings);
                SpecGrid.ItemsSource = _rows;

                string fallbackMark = marks.Count == 1 ? marks[0] : "Конструкции";

                var splitWarnings = new List<string>();
                _vrsPlain = ArmSpecificationVrs.Build(_rows, fallbackMark, false, null);
                _vrsSplit = ArmSpecificationVrs.Build(_rows, fallbackMark, true, splitWarnings);
                _warnings.AddRange(splitWarnings);

                RefreshVrsView(settings);
                UpdateSummary();
                ShowWarnings();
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

            SpecGrid.ItemsSource = null;
            VrsGrid.ItemsSource = null;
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

            FillGrid(VrsGrid, _vrs.MarkTable);
            ElementsGrid.ItemsSource = _vrs.Elements;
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
                builder.Append("Данные не загружены — нажмите «Загрузить данные».");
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
            if (_warnings.Count == 0)
            {
                WarningsTextBlock.Text = string.Empty;
                return;
            }

            string text = "Предупреждения:\n" + string.Join("\n", _warnings.Take(6));
            if (_warnings.Count > 6)
            {
                text += string.Format("\n… и ещё {0}", _warnings.Count - 6);
            }
            WarningsTextBlock.Text = text;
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
                bool isFirst = column.Ordinal == 0;
                bool isNumber = column.DataType == typeof(double) || column.DataType == typeof(int);

                var binding = new System.Windows.Data.Binding("Row[" + column.Ordinal.ToString(CultureInfo.InvariantCulture) + "]");
                if (isNumber) binding.StringFormat = column.DataType == typeof(int) ? "0" : "0.##";

                var textColumn = new DataGridTextColumn
                {
                    Header = column.ColumnName,
                    Binding = binding,
                    Width = isFirst ? new DataGridLength(180) : new DataGridLength(110),
                    IsReadOnly = true,
                };

                if (isNumber) textColumn.ElementStyle = RightAlignedCellStyle;

                grid.Columns.Add(textColumn);
            }

            grid.ItemsSource = table.DefaultView;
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
            if (first.StartsWith("ИТОГО", StringComparison.OrdinalIgnoreCase))
            {
                e.Row.FontWeight = FontWeights.Bold;
            }
        }

        #endregion

        #region Команды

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

                ArmSpecificationExport.Exporter(_rows, SheetNameHint());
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
            if (_loading)
            {
                _cancelRequested = true;
                return;
            }

            Close();
        }

        #endregion
    }
}
