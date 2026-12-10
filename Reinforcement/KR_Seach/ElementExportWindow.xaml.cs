using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Reinforcement
{
    /// <summary>
    /// Отдельное окно настроек подробной выгрузки найденных элементов в Excel.
    /// <para>
    /// Окно только собирает настройки: ни к Revit API, ни к файлам здесь не обращаемся.
    /// Данные готовит <see cref="ElementExcelExport"/> в ExternalEvent, запись книги —
    /// в окне поиска после того, как данные собраны.
    /// </para>
    /// </summary>
    public partial class ElementExportWindow : Window
    {
        private readonly int _elementCount;
        private readonly List<ColumnCheckItem> _columns = new List<ColumnCheckItem>();

        /// <summary>Выбранные настройки (заполняется по кнопке «Выгрузить»).</summary>
        public ElementExportOptions Options { get; private set; }

        public ElementExportWindow(int elementCount, int sheetCount, int viewWithoutSheetCount)
        {
            _elementCount = elementCount;

            InitializeComponent();

            SummaryTextBlock.Text =
                $"Найдено элементов: {elementCount}   ·   листов: {sheetCount}   ·   " +
                $"видов без листа: {viewWithoutSheetCount}";

            FillColumns();
        }

        private void FillColumns()
        {
            foreach (string name in ElementExcelExport.AllElementColumns)
                _columns.Add(new ColumnCheckItem { Name = name, IsChecked = true });

            ColumnsListBox.ItemsSource = _columns;
        }

        private void SelectAllColumns_Click(object sender, RoutedEventArgs e)
        {
            foreach (ColumnCheckItem item in _columns) item.IsChecked = true;
        }

        private void ClearAllColumns_Click(object sender, RoutedEventArgs e)
        {
            foreach (ColumnCheckItem item in _columns) item.IsChecked = false;
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            var options = new ElementExportOptions
            {
                ElementsSheet = ElementsSheetCheck.IsChecked == true,
                AllParametersSheet = AllParametersSheetCheck.IsChecked == true,
                ParametersSheet = ParametersSheetCheck.IsChecked == true,
                SummarySheet = SummarySheetCheck.IsChecked == true,
                ElementColumns = _columns.Where(c => c.IsChecked).Select(c => c.Name).ToList(),
                ParameterNameFilter = (ParameterFilterBox.Text ?? string.Empty).Trim(),
                SkipEmptyParameters = OnlyFilledCheck.IsChecked == true,
            };

            if (!options.ElementsSheet && !options.AllParametersSheet
                && !options.ParametersSheet && !options.SummarySheet)
            {
                MessageBox.Show(this, "Отметьте хотя бы один лист книги.",
                    "Выгрузка в Excel", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (options.ElementsSheet && options.ElementColumns.Count == 0)
            {
                MessageBox.Show(this, "Для листа «Элементы» выберите хотя бы одну колонку.",
                    "Выгрузка в Excel", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (options.ParametersSheet && _elementCount > 500)
            {
                MessageBoxResult answer = MessageBox.Show(this,
                    $"Элементов {_elementCount} — лист «Параметры» может получиться очень большим " +
                    "и собираться несколько секунд.\r\n\r\nПродолжить?",
                    "Выгрузка в Excel", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;
            }

            Options = options;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
       
    }

    /// <summary>Колонка листа «Элементы» с галочкой (для ListBox в настройках выгрузки).</summary>
    public sealed class ColumnCheckItem : INotifyPropertyChanged
    {
        private bool _isChecked = true;

        public string Name { get; set; } = "";

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
