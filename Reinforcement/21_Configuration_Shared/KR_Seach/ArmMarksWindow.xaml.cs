using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace Reinforcement
{
    internal sealed partial class ArmMarksWindow : Window
    {
        private static readonly char[] CsvSpecialCharacters = { ';', '"', '\r', '\n' };
        private readonly ArmMarksSession _session;
        private readonly HashSet<ArmMarkRow> _numberedRows = new HashSet<ArmMarkRow>();
        private List<ArmMarkRow> _rows;
        private List<ArmMarkGroup> _groups;
        private bool _busy;
        private string _scope;
        private bool OnlyIncluded => chkIncluded.IsChecked == true;

        internal ArmMarksWindow(ArmMarksSession session)
        {
            _session = session;
            InitializeComponent();
            Language = XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);

            cmbSection.ItemsSource = new[] { ArmMarkService.AllFilter };
            btnFind.Click += (sender, args) => FindRows();
            btnNumber.Click += (sender, args) => NumberRows();
            btnResetNumbering.Click += (sender, args) => ResetNumbering();
            btnApply.Click += (sender, args) => ApplyRows();
            btnGoTo.Click += (sender, args) =>
            {
                CommitEdits();
                _session.RequestNavigation(grid.SelectedItem as ArmMarkRow, chkSelectParents.IsChecked == true);
            };
            btnExportCsv.Click += (sender, args) => ExportCsv();
            btnClose.Click += (sender, args) => Close();
            btnCalculate.Click += (sender, args) => CalculateReports();
            btnBuildSpecification.Click += (sender, args) => CalculateReports();

            chkCollapseMinor.Checked += (sender, args) => UpdateGrouping();
            chkCollapseMinor.Unchecked += (sender, args) => UpdateGrouping();
            chkCollapseByMark.Checked += (sender, args) => UpdateGrouping();
            chkCollapseByMark.Unchecked += (sender, args) => UpdateGrouping();
            chkMergeMissing.Checked += (sender, args) => UpdateGrouping();
            chkMergeMissing.Unchecked += (sender, args) => UpdateGrouping();
            chkNonzeroQuantity.Checked += (sender, args) => UpdateGrouping();
            chkNonzeroQuantity.Unchecked += (sender, args) => UpdateGrouping();
            chkIncluded.Checked += (sender, args) => UpdateSpecificationFilter();
            chkIncluded.Unchecked += (sender, args) => UpdateSpecificationFilter();
            txtMarkPrefix.TextChanged += (sender, args) => UpdateGrouping();
            txtSheetNumber.TextChanged += (sender, args) => UpdateGrouping();
            chkSplitFrames.Checked += (sender, args) => ClearReports();
            chkSplitFrames.Unchecked += (sender, args) => ClearReports();
            grid.SelectionChanged += (sender, args) => UpdateActions();
            UpdateActions();
        }

        private void NumberRows()
        {
            CommitEdits();

            var selected = grid.SelectedItem as ArmMarkRow;
            if (selected == null || string.IsNullOrEmpty(selected.ElementMark))
            {
                MessageBox.Show(this,
                    "Выдели строку, по префиксу которой нужно нумеровать " +
                    "(например, строку с маркой «Ск1»).",
                    "Нумерация марок",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string prefix = ExtractPrefix(selected.ElementMark);

            // Порядок строк — текущий порядок таблицы после сортировки.
            var ordered = grid.Items.OfType<ArmMarkRow>().ToList();
            var groupsByRow = _groups.ToDictionary(group => group.DisplayRow);

            int number = 0;
            foreach (ArmMarkRow row in ordered)
            {
                if (string.IsNullOrEmpty(row.ElementMark) ||
                    !string.Equals(ExtractPrefix(row.ElementMark), prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                number++;
                groupsByRow[row].SetNumberedDraft(prefix + number.ToString(CultureInfo.InvariantCulture), _numberedRows);
            }

            if (number > 0)
            {
                RefreshNewMarkSort();
                UpdateActions();
                status.Text = $"Пронумеровано строк: {number} " +
                               (prefix.Length == 0
                                   ? "(без префикса)"
                                   : $"(префикс «{prefix}»)") +
                               ". Нажми «Применить в проекте».";
            }
            else
            {
                status.Text = "Подходящих строк не найдено.";
            }
        }

        private void ResetNumbering()
        {
            if (_numberedRows.Count == 0) return;

            CommitEdits();
            CopyGroupedDrafts();
            foreach (ArmMarkRow row in _numberedRows)
                row.NewMark = row.ElementMark;

            _numberedRows.Clear();
            foreach (ArmMarkGroup group in _groups)
                group.RefreshDraftFromMembers();

            RefreshNewMarkSort();
            UpdateActions();
            status.Text = "Исходные марки восстановлены в пронумерованных строках.";
        }

        private void RefreshNewMarkSort()
        {
            if (!grid.Items.SortDescriptions.Any(sort => sort.PropertyName == nameof(ArmMarkRow.NewMarkSortKey))) return;

            object selected = grid.SelectedItem;
            grid.Items.Refresh();
            grid.SelectedItem = selected;
        }

        /// <summary>Префикс марки: всё до последнего числового окончания.</summary>
        private static string ExtractPrefix(string mark)
        {
            string value = (mark ?? string.Empty).Trim();
            int i = value.Length;
            while (i > 0 && char.IsDigit(value[i - 1])) i--;
            return value.Substring(0, i).Trim();
        }

        private void FindRows()
        {
            CommitEdits();

            string section = (cmbSection.Text ?? string.Empty).Trim();
            string construction = (cmbConstruction.Text ?? string.Empty).Trim();

            if (!ArmMarkService.HasConstructionFilter(construction))
            {
                MessageBox.Show(this,
                    "Укажите точную марку конструкции, например Пм1.",
                    "Поиск марок",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _session.RequestLoad(section, construction, chkOnly2D.IsChecked == true, chkFindModelViews.IsChecked == true);
        }

        private void CalculateReports()
        {
            if (_rows?.Count > 0)
                _session.RequestReports(ReportRows().SelectMany(row => row.ElementIds), OnlyIncluded,
                    chkSplitFrames.IsChecked == true);
        }

        private void ApplyRows()
        {
            CommitEdits();
            CopyGroupedDrafts();
            _session.RequestApply(_rows);
        }

        private void UpdateGrouping()
        {
            if (_rows == null) return;

            CommitEdits();
            CopyGroupedDrafts();
            ShowRows();
            status.Text = TableSummary();
        }

        private void UpdateSpecificationFilter()
        {
            if (_rows == null) return;

            UpdateGrouping();
            UpdateReportSource();
            ClearReports();
        }

        private IEnumerable<ArmMarkRow> ReportRows() =>
            OnlyIncluded ? _rows.Where(row => row.IncludedInSpecification) : _rows;

        private void UpdateReportSource()
        {
            string included = OnlyIncluded ? " · учёт в спецификации «Да»" : string.Empty;
            vrsSource.Text = $"{_scope}{included} · найдено экземпляров {ReportRows().Sum(row => row.Count)}";
            specificationSource.Text = vrsSource.Text;
        }

        private void CopyGroupedDrafts()
        {
            if (_groups == null) return;

            foreach (ArmMarkGroup group in _groups)
                group.CopyDraftToMembers();
        }

        private void ShowRows()
        {
            bool collapseMinor = chkCollapseMinor.IsChecked == true;
            bool collapseByMark = chkCollapseByMark.IsChecked == true;
            bool mergeMissing = chkMergeMissing.IsChecked == true;
            var sort = grid.Items.SortDescriptions.ToArray();
            var visibleRows = FilterRows(_rows, txtMarkPrefix.Text.Trim(), txtSheetNumber.Text.Trim(),
                chkNonzeroQuantity.IsChecked == true, OnlyIncluded);
            _groups = ArmMarkGroup.Create(visibleRows, collapseMinor, mergeMissing, collapseByMark);
            grid.ItemsSource = _groups.Select(group => group.DisplayRow).ToList();

            if (sort.Length > 0)
            {
                using (grid.Items.DeferRefresh())
                {
                    grid.Items.SortDescriptions.Clear();
                    foreach (var description in sort)
                        grid.Items.SortDescriptions.Add(description);
                }

                foreach (DataGridColumn column in grid.Columns)
                {
                    var description = sort.FirstOrDefault(item => item.PropertyName == column.SortMemberPath);
                    if (description.PropertyName != null) column.SortDirection = description.Direction;
                }
            }

            UpdateActions();
        }

        internal static IEnumerable<ArmMarkRow> FilterRows(
            IEnumerable<ArmMarkRow> rows, string prefix, string sheet, bool onlyNonzero, bool onlyIncluded)
        {
            return rows.Where(row =>
                (!onlyNonzero || !row.HasZeroQuantity) &&
                (!onlyIncluded || row.IncludedInSpecification) &&
                (prefix.Length == 0 || (row.ElementMark ?? string.Empty).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) &&
                (sheet.Length == 0 || row.SheetNumbers.Contains(sheet)));
        }

        private string TableSummary()
        {
            return $"Строк: {_groups.Count}, элементов: {_groups.Sum(group => group.DisplayRow.Count)}.";
        }

        private void ExportCsv()
        {
            CommitEdits();

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Выгрузить марки элементов в CSV",
                FileName = "Марки элементов.csv",
                Filter = "CSV (*.csv)|*.csv",
                DefaultExt = ".csv",
                AddExtension = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true)))
                    WriteCsv(writer, grid.Items.OfType<ArmMarkRow>());

                status.Text = "CSV сохранён: " + Path.GetFileName(dialog.FileName);
            }
            catch (IOException ex)
            {
                ShowCsvError(ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowCsvError(ex);
            }
        }

        private void ShowCsvError(Exception error)
        {
            status.Text = "Ошибка записи CSV.";
            MessageBox.Show(this, error.Message, "Выгрузка CSV", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        internal static void WriteCsv(TextWriter writer, IEnumerable<ArmMarkRow> rows)
        {
            writer.WriteLine("Марка элемента;Новая марка;Тип;Длина;ДлинаСтержня;ДлинаH1;ДлинаH2;ДлинаW;" +
                             "СуммаДлин;МаксГабарит;◦ Количество конструкций;Количество;Диаметр;Вид;Лист");
            foreach (ArmMarkRow row in rows)
            {
                var fields = new[]
                {
                    row.ElementMark, row.NewMark, row.ElementType, row.Length.Text, row.RodLength.Text,
                    row.H1.Text, row.H2.Text, row.W.Text, row.TotalLength.Text, row.MaxDimension.Text,
                    row.ConstructionCount.Text, row.Count.ToString(CultureInfo.CurrentCulture),
                    row.Diameter.Text, row.ViewName, row.SheetText
                };
                writer.WriteLine(string.Join(";", fields.Select(EscapeCsvField)));
            }
        }

        private static string EscapeCsvField(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.IndexOfAny(CsvSpecialCharacters) >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
        }

        private void CommitEdits()
        {
            try
            {
                grid.CommitEdit(DataGridEditingUnit.Cell, true);
                grid.CommitEdit(DataGridEditingUnit.Row, true);
            }
            catch
            {
            }
        }

        public void SetBusy(bool busy, string message)
        {
            _busy = busy;
            btnFind.IsEnabled = !busy;
            cmbSection.IsEnabled = !busy;
            cmbConstruction.IsEnabled = !busy;
            chkOnly2D.IsEnabled = !busy;
            chkFindModelViews.IsEnabled = !busy;
            chkCollapseMinor.IsEnabled = !busy;
            chkCollapseByMark.IsEnabled = !busy;
            chkNonzeroQuantity.IsEnabled = !busy;
            txtMarkPrefix.IsEnabled = !busy;
            txtSheetNumber.IsEnabled = !busy;
            chkIncluded.IsEnabled = !busy;
            chkMergeMissing.IsEnabled = !busy;
            chkSelectParents.IsEnabled = !busy;
            chkSplitFrames.IsEnabled = !busy;
            grid.IsEnabled = !busy;
            UpdateActions();

            if (!string.IsNullOrEmpty(message))
                status.Text = message;
        }

        private void UpdateActions()
        {
            var selected = grid.SelectedItem as ArmMarkRow;
            btnGoTo.IsEnabled = !_busy && selected?.ElementIds.Count > 0;
            btnNumber.IsEnabled = !_busy && !string.IsNullOrEmpty(selected?.ElementMark);
            btnResetNumbering.IsEnabled = !_busy && _numberedRows.Count > 0;
            btnApply.IsEnabled = !_busy && _rows?.Count > 0;
            btnExportCsv.IsEnabled = !_busy && grid.HasItems;
            bool canCalculate = !_busy && _rows != null && ReportRows().Any();
            btnCalculate.IsEnabled = canCalculate;
            btnBuildSpecification.IsEnabled = canCalculate;
        }

        public void OnResult(ArmMarksResult result)
        {
            string message = result.Message;
            if (result.Rows != null)
            {
                _numberedRows.Clear();
                _rows = result.Rows;
                ShowRows();
                message = string.IsNullOrEmpty(message) ? TableSummary() : TableSummary() + " " + message;
                _scope = result.Scope;
                UpdateReportSource();
                ClearReports();
            }

            if (result.Constructions != null)
                FillFilters(result);

            if (result.Vrs != null)
                ShowReports(result);

            SetBusy(false, message);

            if (!result.Success && !string.IsNullOrEmpty(result.Message))
            {
                MessageBox.Show(this, result.Message, "Марки элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ClearReports()
        {
            vrsGrid.ItemsSource = null;
            vrsGrid.Columns.Clear();
            SteelReportWindow.FillGrid(specificationGrid, null);
            specificationSummary.Text = string.Empty;
            vrsSummary.Text = string.Empty;
            warningList.ItemsSource = null;
            vrsWarnings.Visibility = Visibility.Collapsed;
        }

        private void ShowReports(ArmMarksResult result)
        {
            var table = result.Vrs.MarkTable;
            // Штучные и погонные позиции выводятся с отдельными единицами в спецификации.
            if (table.Columns.Contains("Кол-во, шт")) table.Columns.Remove("Кол-во, шт");
            if (table.Columns.Contains("Итого, пог.м")) table.Columns.Remove("Итого, пог.м");
            SteelReportWindow.FillGrid(vrsGrid, table);
            SteelReportWindow.FillGrid(specificationGrid, result.SpecificationTable);

            double pieces = result.SpecificationRows.Where(row => row.Unit == ArmSpecParameters.UnitPiece).Sum(row => row.Count);
            double meters = result.SpecificationRows.Where(row => row.Unit == ArmSpecParameters.UnitMeter).Sum(row => row.Count);
            string quantities = $"Позиций {result.SpecificationRows.Count} · {pieces:0.##} шт. · {meters:0.##} пог. м";
            specificationSummary.Text = $"{quantities} · масса {ArmSpecificationBuilder.TotalMassKg(result.SpecificationRows):0.00} кг";
            vrsSummary.Text = $"{quantities} · масса по ВРС {result.Vrs.MassTotalKg:0.00} кг";
            if (!result.Vrs.HasData)
                vrsSummary.Text += " · нет данных для ведомости";

            var warnings = result.Vrs.Warnings.Distinct().ToList();
            warningList.ItemsSource = warnings;
            vrsWarnings.Header = $"Предупреждения ({warnings.Count})";
            vrsWarnings.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FillFilters(ArmMarksResult result)
        {
            string sectionText = cmbSection.Text;
            string constructionText = cmbConstruction.Text;

            cmbSection.ItemsSource = new[] { ArmMarkService.AllFilter }.Concat(result.Sections).ToList();
            cmbSection.Text = sectionText;
            cmbConstruction.ItemsSource = result.Constructions;
            cmbConstruction.Text = constructionText;
        }
    }
}
