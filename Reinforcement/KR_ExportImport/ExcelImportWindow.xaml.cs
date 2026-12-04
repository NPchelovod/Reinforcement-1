using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Microsoft.Win32;
using Spire.Xls;

namespace Reinforcement
{
    public class ScheduleItem : INotifyPropertyChanged
    {
        public string Name { get; set; }
        public Autodesk.Revit.DB.ViewSchedule Schedule { get; set; }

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
    }
    public partial class ExcelImportWindow : Window
    {
        public string SelectedFilePath { get; private set; }
        public string SelectedSheetName { get; private set; }

        // Все спецификации документа (галочки хранятся здесь — переживают смену фильтра)
        private readonly List<ScheduleItem> _allItems = new List<ScheduleItem>();

        public ExcelImportWindow()
        {
            InitializeComponent();
            LoadSchedules();
        }

        // ===== Загрузка списка спецификаций =====
        private void LoadSchedules()
        {
            try
            {
                _allItems.Clear();

                Document doc = RevitAPI.Document;
                var schedules = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .Where(vs => vs.IsTemplate == false)
                    .OrderBy(vs => vs.Name)
                    .ToList();

                foreach (var s in schedules)
                    _allItems.Add(new ScheduleItem { Name = s.Name, Schedule = s });

                FillScheduleList(FilterTextBox?.Text);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                StatusTextBlock.Text = $"Ошибка загрузки спецификаций: {ex.Message}";
            }
        }

        // Пересобрать ItemsSource c учётом фильтра (галочки не сбрасываются)
        private void FillScheduleList(string filter)
        {
            string f = (filter ?? "").Trim();
            IEnumerable<ScheduleItem> src = _allItems;

            if (!string.IsNullOrEmpty(f))
                src = src.Where(x => x.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0);

            ScheduleListBox.ItemsSource = src.ToList();
            UpdateButtonsState();
        }

        private void FilterTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            FillScheduleList(FilterTextBox.Text);
        }

        private void ScheduleItem_Checked(object sender, RoutedEventArgs e) => UpdateButtonsState();
        private void ScheduleItem_Unchecked(object sender, RoutedEventArgs e) => UpdateButtonsState();

        private void UpdateButtonsState()
        {
            int checkedCount = _allItems.Count(x => x.IsChecked);

            ExportDataButton.IsEnabled = checkedCount > 0;
            ImportDataButton.IsEnabled = checkedCount == 1;

            if (_allItems.Count == 0)
                StatusTextBlock.Text = "В проекте нет спецификаций. Создайте спецификацию перед импортом.";
            else if (checkedCount == 0)
                StatusTextBlock.Text = $"Показано {ScheduleListBox.Items?.Count ?? 0} из {_allItems.Count}. Отметьте хотя бы одну.";
            else
                StatusTextBlock.Text = $"Показано {ScheduleListBox.Items?.Count ?? 0} из {_allItems.Count}. Отмечено: {checkedCount}.";
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "Excel файлы|*.xlsx;*.xls|Все файлы|*.*",
                Title = "Выберите Excel файл"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                string filePath = openFileDialog.FileName;
                FilePathTextBox.Text = filePath;
                LoadSheets(filePath);
            }
        }

        private void LoadSheets(string filePath)
        {
            try
            {
                StatusTextBlock.Text = "Загрузка списка листов...";
                SheetComboBox.Items.Clear();
                SheetComboBox.IsEnabled = false;

                using (var workbook = new Workbook())
                {
                    workbook.LoadFromFile(filePath);
                    var worksheets = workbook.Worksheets;

                    if (worksheets.Count == 0)
                    {
                        StatusTextBlock.Text = "В файле нет листов.";
                        return;
                    }

                    foreach (Worksheet sheet in worksheets)
                        SheetComboBox.Items.Add(sheet.Name);

                    if (SheetComboBox.Items.Count > 0)
                    {
                        SheetComboBox.SelectedIndex = 0;
                        SheetComboBox.IsEnabled = true;
                    }

                    StatusTextBlock.Text = $"Найдено листов: {worksheets.Count}.";
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                StatusTextBlock.Text = $"Ошибка чтения файла: {ex.Message}";
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void InoneButton_Click(object sender, RoutedEventArgs e) { }

        // ========== ИМПОРТ E=>R ==========
        private ExcellLoadData excellLoadData = null;

        private void ImportDataButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(FilePathTextBox.Text) || SheetComboBox.SelectedItem == null)
            {
                MessageBox.Show("Выберите файл Excel и лист.", "Внимание", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var checkedItems = _allItems.Where(x => x.IsChecked).ToList();
            if (checkedItems.Count == 0)
            {
                MessageBox.Show("Отметьте одну спецификацию для импорта.", "Внимание", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (checkedItems.Count > 1)
            {
                MessageBox.Show("Для импорта должна быть отмечена ровно одна спецификация.", "Внимание", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var schedule = checkedItems[0].Schedule;
            string scheduleName = checkedItems[0].Name;

            SelectedFilePath = FilePathTextBox.Text;
            SelectedSheetName = SheetComboBox.SelectedItem.ToString();

            try
            {
                excellLoadData = new ExcellLoadData(SelectedFilePath, SelectedSheetName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                StatusTextBlock.Text = $"Ошибка импорта данных: {ex.Message}";
                return;
            }

            if (excellLoadData == null || excellLoadData.ValuesCorrect.Count == 0)
            {
                MessageBox.Show("Нет импортированных данных.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                var importClass = new ImportExcel();
                importClass.AddManualHeaderRow(schedule, excellLoadData);
                MessageBox.Show($"Данные успешно импортированы в: {scheduleName}",
                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка записи данных: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ========== ЭКСПОРТ R=>E ==========
        private void ExportDataButton_Click(object sender, RoutedEventArgs e)
        {
            var checkedItems = _allItems.Where(x => x.IsChecked).ToList();
            if (checkedItems.Count == 0)
            {
                MessageBox.Show("Отметьте хотя бы одну спецификацию.", "Внимание", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (checkedItems.Count == 1)
                ExportSingleSchedule(checkedItems[0].Schedule);
            else
                ExportMultipleSchedules(checkedItems);
        }

        // Одна спецификация — старое поведение (диалог + опция «в существующий лист»)
        private void ExportSingleSchedule(ViewSchedule schedule)
        {
            string scheduleName = schedule.Name;
            bool saveExistFile = false;
            string exportPath = null;

            var saveDialog = new SaveFileDialog
            {
                Filter = "Excel файлы|*.xlsx",
                Title = "Сохранить экспорт спецификации как",
                FileName = $"{scheduleName}_export.xlsx"
            };

            if (saveDialog.ShowDialog() == true)
            {
                exportPath = saveDialog.FileName;
                saveExistFile = File.Exists(exportPath);
            }
            else
            {
                if (string.IsNullOrEmpty(FilePathTextBox.Text) || SheetComboBox.SelectedItem == null)
                    return;

                SelectedFilePath = FilePathTextBox.Text;
                SelectedSheetName = SheetComboBox.SelectedItem.ToString();

                var result = MessageBox.Show(
                    $"Сохранить данные на лист \"{SelectedSheetName}\" в файл \"{SelectedFilePath}\"?",
                    "Запись в существующий файл",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result != MessageBoxResult.Yes) return;

                exportPath = SelectedFilePath;
                saveExistFile = true;
            }

            try
            {
                StatusTextBlock.Text = "Экспорт данных из спецификации Revit...";
                ExportScheduleToExcel(schedule, exportPath, saveExistFile);
                StatusTextBlock.Text = $"Экспорт завершён: {exportPath}";
                MessageBox.Show($"Данные успешно экспортированы:\n{exportPath}",
                    "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusTextBlock.Text = $"Ошибка экспорта: {ex.Message}";
                MessageBox.Show($"Ошибка при экспорте: {ex.Message}",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Несколько — итерации: первая создаёт файл, каждая следующая добавляет лист
        private void ExportMultipleSchedules(List<ScheduleItem> items)
        {
            var saveDialog = new SaveFileDialog
            {
                Filter = "Excel файлы|*.xlsx",
                Title = $"Экспорт {items.Count} спецификаций в один файл",
                FileName = $"Экспорт_спецификаций_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
            };
            if (saveDialog.ShowDialog() != true) return;

            string path = saveDialog.FileName;

            if (File.Exists(path))
            {
                var res = MessageBox.Show(
                    "Файл уже существует. Листы с совпадающими именами будут перезаписаны, остальные — добавлены. Продолжить?",
                    "Подтверждение", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes) return;
            }

            int done = 0;
            var errors = new List<string>();
            bool fileExists = File.Exists(path);

            foreach (var item in items)
            {
                try
                {
                    StatusTextBlock.Text = $"Экспорт «{item.Name}» ({done + 1}/{items.Count})...";
                    // sheetNameOverride — имя листа = имя спецификации (санитизируется внутри)
                    ExportScheduleToExcel(item.Schedule, path, fileExists, item.Schedule.Name);
                    fileExists = File.Exists(path);
                    done++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{item.Name}: {ex.Message}");
                    AppErrors.LogError(ex);
                    fileExists = File.Exists(path);
                }
            }

            string msg = $"Экспортировано {done} из {items.Count} спецификаций:\n{path}";
            if (errors.Count > 0)
                msg += "\n\nНе удалось:\n" + string.Join("\n", errors);

            StatusTextBlock.Text = $"Экспорт завершён: {done}/{items.Count}. Файл: {path}";
            MessageBox.Show(msg,
                errors.Count > 0 ? "Готово с ошибками" : "Успех",
                MessageBoxButton.OK,
                errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        // ===== Общая запись одной спецификации на лист =====
        // sheetNameOverride == null → старое поведение (SelectedSheetName / имя спецификации)
        private void ExportScheduleToExcel(ViewSchedule schedule, string filePath,
            bool saveExistFile, string sheetNameOverride = null)
        {
            TableData tableData = schedule.GetTableData();
            TableSectionData headerSection = tableData.GetSectionData(SectionType.Header);
            TableSectionData bodySection = tableData.GetSectionData(SectionType.Body);

            int columnCountHeader = headerSection.NumberOfColumns;
            int rowCountHeader = headerSection.NumberOfRows;
            int columnCount = bodySection.NumberOfColumns;
            int rowCount = bodySection.NumberOfRows;

            if (rowCount == 0)
                throw new Exception($"Спецификация «{schedule.Name}» не содержит данных.");

            string targetSheetName = SanitizeSheetName(
                sheetNameOverride ?? SelectedSheetName ?? schedule.Name);

            using (var workbook = new Workbook())
            {
                Worksheet sheet = null;
                bool loadFromDisk = saveExistFile && File.Exists(filePath);

                if (!loadFromDisk)
                {
                    workbook.Worksheets.Clear();
                    sheet = workbook.Worksheets.Add(targetSheetName);
                }
                else
                {
                    workbook.LoadFromFile(filePath);
                    sheet = workbook.Worksheets.Cast<Worksheet>()
                        .FirstOrDefault(s => s.Name == targetSheetName);
                    if (sheet == null)
                        sheet = workbook.Worksheets.Add(targetSheetName);
                    else
                        sheet.Clear();
                }

                int row = 1;
                int relativeRow = 0;

                // Заголовки
                for (relativeRow = 0; relativeRow < rowCountHeader; relativeRow++)
                {
                    row = relativeRow + 1;
                    for (int col = 0; col < columnCountHeader; col++)
                    {
                        string cellValue = GetCellText(schedule, SectionType.Header, relativeRow, col);
                        if (string.IsNullOrEmpty(cellValue)) continue;

                        CellRange cell = sheet.Range[row, col + 1];
                        string normalized = cellValue.Replace(',', '.');
                        if (double.TryParse(normalized, NumberStyles.Any,
                            CultureInfo.InvariantCulture, out double numericValue))
                        {
                            cell.NumberValue = numericValue;
                            cell.NumberFormat = "0.###";
                        }
                        else
                        {
                            cell.Text = cellValue;
                        }
                    }
                }

                // Тело
                for (relativeRow = 0; relativeRow < rowCount; relativeRow++)
                {
                    row++;
                    for (int col = 0; col < columnCount; col++)
                    {
                        string cellValue = GetCellText(schedule, SectionType.Body, relativeRow, col);
                        if (string.IsNullOrEmpty(cellValue)) continue;

                        CellRange cell = sheet.Range[row, col + 1];
                        string normalized = cellValue.Replace(',', '.');
                        if (double.TryParse(normalized, NumberStyles.Any,
                            CultureInfo.InvariantCulture, out double numericValue))
                        {
                            cell.NumberValue = numericValue;
                            cell.NumberFormat = "0.###";
                        }
                        else
                        {
                            cell.Text = cellValue;
                        }
                    }
                }

                sheet.AllocatedRange.AutoFitColumns();
                sheet.AllocatedRange.AutoFitRows();
                workbook.SaveToFile(filePath, ExcelVersion.Version2016);
            }
        }

        // Excel: имя листа ≤ 31 символа и без \ / ? * : [ ]
        private static string SanitizeSheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Sheet";
            foreach (var c in new[] { '\\', '/', '?', '*', ':', '[', ']' })
                name = name.Replace(c, '_');
            if (name.Length > 31) name = name.Substring(0, 31);
            return name;
        }

        private string GetCellText(ViewSchedule schedule, SectionType sectionType, int row, int column)
        {
            try { return schedule.GetCellText(sectionType, row, column) ?? ""; }
            catch { return ""; }
        }
    }
}