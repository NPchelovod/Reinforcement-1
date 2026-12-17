using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Microsoft.Win32;
using Spire.Xls;

namespace Reinforcement
{
    public class ScheduleItem : INotifyPropertyChanged
    {
        public string Name { get; set; }
        internal ElementId Id { get; set; }

        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        internal static List<ScheduleItem> Load(Document document, IEnumerable<ElementId> checkedIds = null)
        {
            var selected = new HashSet<ElementId>(checkedIds ?? Enumerable.Empty<ElementId>());
            return new FilteredElementCollector(document).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                .Where(schedule => !schedule.IsTemplate)
                .OrderBy(schedule => schedule.Name)
                .Select(schedule => new ScheduleItem
                {
                    Name = schedule.Name,
                    Id = schedule.Id,
                    IsChecked = selected.Contains(schedule.Id),
                }).ToList();
        }

        internal ViewSchedule Resolve(Document document)
        {
            var schedule = document.GetElement(Id) as ViewSchedule;
            if (schedule == null || schedule.IsTemplate)
                throw new InvalidOperationException($"Спецификация «{Name}» недоступна. Обновите список.");
            return schedule;
        }
    }

    public partial class ExcelImportWindow : Window
    {
        private readonly List<ScheduleItem> _allItems = new List<ScheduleItem>();
        private readonly RevitModelessWindow _session;
        private bool _busy;

        public string SelectedFilePath { get; private set; }
        public string SelectedSheetName { get; private set; }

        public ExcelImportWindow()
        {
            InitializeComponent();
        }

        internal ExcelImportWindow(RevitModelessWindow session) : this()
        {
            _session = session;
            SetSchedules(ScheduleItem.Load(session.Document));
        }

        private void SetSchedules(List<ScheduleItem> schedules)
        {
            _allItems.Clear();
            _allItems.AddRange(schedules);
            FillScheduleList(FilterTextBox.Text);
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _allItems.Where(item => item.IsChecked).Select(item => item.Id).ToList();
            _session?.Run(doc => ScheduleItem.Load(doc.Document, selected), schedules =>
            {
                SetSchedules(schedules);
                ShowStatus($"Спецификаций в списке: {schedules.Count}.");
            }, SetBusy, ShowStatus);
        }

        private void FillScheduleList(string filter)
        {
            string text = (filter ?? string.Empty).Trim();
            ScheduleListBox.ItemsSource = _allItems.Where(item =>
                item.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            UpdateButtonsState();
        }

        private void FilterTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
            => FillScheduleList(FilterTextBox.Text);

        private void ScheduleItem_Checked(object sender, RoutedEventArgs e) => UpdateButtonsState();
        private void ScheduleItem_Unchecked(object sender, RoutedEventArgs e) => UpdateButtonsState();

        private void UpdateButtonsState(bool updateStatus = true)
        {
            int checkedCount = _allItems.Count(item => item.IsChecked);
            ExportDataButton.IsEnabled = !_busy && checkedCount > 0;
            ExportJsonButton.IsEnabled = !_busy && checkedCount > 0;
            ImportDataButton.IsEnabled = !_busy && checkedCount == 1;
            if (updateStatus && !_busy)
                ShowStatus(_allItems.Count == 0 ? "В проекте нет спецификаций."
                    : $"В списке {ScheduleListBox.Items.Count} из {_allItems.Count}. Отмечено: {checkedCount}.");
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ScheduleListBox.IsEnabled = !busy;
            FilterTextBox.IsEnabled = !busy;
            BrowseButton.IsEnabled = !busy;
            SheetComboBox.IsEnabled = !busy && SheetComboBox.Items.Count > 0;
            RefreshButton.IsEnabled = !busy;
            UpdateButtonsState(false);
            if (busy) ShowStatus("Ожидание Revit…");
        }

        private void ShowStatus(string message)
        {
            StatusTextBlock.Text = message;
            StatusTextBlock.ToolTip = message;
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Excel файлы|*.xlsx;*.xls|Все файлы|*.*",
                Title = "Выберите Excel файл",
            };
            if (dialog.ShowDialog(this) != true) return;

            FilePathTextBox.Text = dialog.FileName;
            SheetComboBox.Items.Clear();
            SheetComboBox.IsEnabled = false;
            try
            {
                using (var book = new Workbook())
                {
                    book.LoadFromFile(dialog.FileName);
                    foreach (Worksheet sheet in book.Worksheets) SheetComboBox.Items.Add(sheet.Name);
                }
                if (SheetComboBox.Items.Count > 0)
                {
                    SheetComboBox.SelectedIndex = 0;
                    SheetComboBox.IsEnabled = true;
                }
                ShowStatus($"Листов в файле: {SheetComboBox.Items.Count}.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                ShowStatus("Ошибка чтения Excel. " + ex.Message);
            }
        }

        private void ImportDataButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _allItems.Where(schedule => schedule.IsChecked).Take(2).ToList();
            if (_session == null || selected.Count != 1) return;
            ScheduleItem item = selected[0];
            if (string.IsNullOrEmpty(FilePathTextBox.Text) || SheetComboBox.SelectedItem == null)
            {
                ShowStatus("Выберите файл Excel и лист для импорта.");
                return;
            }

            SelectedFilePath = FilePathTextBox.Text;
            SelectedSheetName = SheetComboBox.SelectedItem.ToString();
            try
            {
                var data = new ExcellLoadData(SelectedFilePath, SelectedSheetName);
                if (data.ValuesCorrect.Count == 0)
                {
                    ShowStatus("На выбранном листе нет данных для импорта.");
                    return;
                }
                _session.Run(doc => new ImportExcel().AddManualHeaderRow(item.Resolve(doc.Document), data),
                    () => ShowStatus($"Импорт завершён в спецификацию «{item.Name}»."),
                    SetBusy, ShowStatus);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                ShowStatus("Ошибка импорта. " + ex.Message);
            }
        }

        private void ExportDataButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _allItems.Where(item => item.IsChecked).ToList();
            if (_session == null || selected.Count == 0) return;

            bool single = selected.Count == 1;
            var dialog = new SaveFileDialog
            {
                Filter = "Excel файлы|*.xlsx",
                Title = single ? "Сохранить спецификацию в Excel" : "Сохранить спецификации в один файл Excel",
                FileName = single ? $"{selected[0].Name}_export.xlsx" : $"Экспорт_спецификаций_{DateTime.Now:yyyyMMdd_HHmm}.xlsx",
                OverwritePrompt = single,
            };

            string path;
            string sheetOverride = null;
            if (dialog.ShowDialog(this) == true)
            {
                path = dialog.FileName;
                if (!single && File.Exists(path) && MessageBox.Show(this,
                    "Листы с совпадающими именами будут обновлены. Продолжить?",
                    "Запись в существующий файл", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }
            else
            {
                if (!single || string.IsNullOrEmpty(FilePathTextBox.Text) || SheetComboBox.SelectedItem == null) return;
                path = FilePathTextBox.Text;
                sheetOverride = SheetComboBox.SelectedItem.ToString();
                if (MessageBox.Show(this, $"Записать данные на лист «{sheetOverride}» в файле «{path}»?",
                    "Запись в существующий файл", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }

            _session.Run(doc => ReadSchedules(doc.Document, selected),
                result => SaveSchedules(result.Tables, result.Errors, path, sheetOverride, selected.Count), SetBusy, ShowStatus);
        }

        private void ExportJsonButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _allItems.Where(item => item.IsChecked).ToList();
            if (_session == null || _busy || selected.Count == 0) return;

            string folder;
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Выберите папку для JSON-файлов спецификаций.",
                ShowNewFolderButton = true
            })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                folder = dialog.SelectedPath;
            }

            _session.Run(doc => ExportSchedulesJson(doc.Document, selected, folder), result =>
            {
                string message = $"Экспортировано в JSON: {result.Saved} из {selected.Count}. {folder}";
                if (result.Errors.Count == 0)
                {
                    ShowStatus(message);
                    return;
                }

                ShowStatus($"{message}\nОшибок: {result.Errors.Count}. {result.Errors[0]}");
                StatusTextBlock.ToolTip = message + "\n" + string.Join("\n", result.Errors);
            }, SetBusy, ShowStatus);
        }

        private static (int Saved, List<string> Errors) ExportSchedulesJson(
            Document document, List<ScheduleItem> items, string folder)
        {
            int saved = 0;
            var errors = new List<string>();
            foreach (ScheduleItem item in items)
            {
                try
                {
                    ViewSchedule schedule = item.Resolve(document);
                    string path = ScheduleDiagnosticsExporter.AvailablePath(folder, schedule.Name);
                    ScheduleDiagnosticsExporter.Save(schedule, path, overwrite: false);
                    saved++;
                }
                catch (Exception error)
                {
                    AppErrors.LogError(error);
                    errors.Add($"{item.Name}: {error.Message}");
                }
            }

            return (saved, errors);
        }

        private static (List<(string Name, string[,] Cells)> Tables, List<string> Errors) ReadSchedules(
            Document document, List<ScheduleItem> items)
        {
            var tables = new List<(string Name, string[,] Cells)>();
            var errors = new List<string>();
            foreach (ScheduleItem item in items)
            {
                try
                {
                    ViewSchedule schedule = item.Resolve(document);
                    tables.Add((schedule.Name, ReadSchedule(schedule)));
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    errors.Add($"{item.Name}: {ex.Message}");
                }
            }
            return (tables, errors);
        }

        private static string[,] ReadSchedule(ViewSchedule schedule)
        {
            TableData table = schedule.GetTableData();
            TableSectionData header = table.GetSectionData(SectionType.Header);
            TableSectionData body = table.GetSectionData(SectionType.Body);
            if (body.NumberOfRows == 0)
                throw new InvalidOperationException("Спецификация не содержит данных.");

            var cells = new string[header.NumberOfRows + body.NumberOfRows,
                Math.Max(header.NumberOfColumns, body.NumberOfColumns)];
            ReadSection(SectionType.Header, header, 0);
            ReadSection(SectionType.Body, body, header.NumberOfRows);
            return cells;

            void ReadSection(SectionType type, TableSectionData section, int offset)
            {
                for (int row = 0; row < section.NumberOfRows; row++)
                    for (int col = 0; col < section.NumberOfColumns; col++)
                        cells[row + offset, col] = schedule.GetCellText(type,
                            section.FirstRowNumber + row, section.FirstColumnNumber + col);
            }
        }

        private void SaveSchedules(List<(string Name, string[,] Cells)> tables, List<string> errors,
            string path, string sheetOverride, int requested)
        {
            int done = 0;
            foreach (var table in tables)
            {
                try
                {
                    WriteSchedule(table.Cells, path, SteelVrsExport.SanitizeSheetName(sheetOverride ?? table.Name));
                    done++;
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    errors.Add($"{table.Name}: {ex.Message}");
                }
            }
            ShowStatus($"Экспортировано {done} из {requested} спецификаций. {path}"
                + (errors.Count == 0 ? string.Empty : "\n" + string.Join("\n", errors)));
        }

        private static void WriteSchedule(string[,] cells, string path, string sheetName)
        {
            using (var book = new Workbook())
            {
                if (File.Exists(path)) book.LoadFromFile(path);
                else book.Worksheets.Clear();

                Worksheet sheet = book.Worksheets.Cast<Worksheet>().FirstOrDefault(item =>
                    string.Equals(item.Name, sheetName, StringComparison.OrdinalIgnoreCase));
                if (sheet == null) sheet = book.Worksheets.Add(sheetName);
                else sheet.Clear();

                for (int row = 0; row < cells.GetLength(0); row++)
                {
                    for (int col = 0; col < cells.GetLength(1); col++)
                    {
                        string value = cells[row, col];
                        if (string.IsNullOrEmpty(value)) continue;

                        CellRange target = sheet.Range[row + 1, col + 1];
                        if (double.TryParse(value.Replace(',', '.'), NumberStyles.Any,
                            CultureInfo.InvariantCulture, out double number))
                        {
                            target.NumberValue = number;
                            target.NumberFormat = "0.###";
                        }
                        else target.Text = value;
                    }
                }
                sheet.AllocatedRange.AutoFitColumns();
                sheet.AllocatedRange.AutoFitRows();
                book.SaveToFile(path, ExcelVersion.Version2016);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}
