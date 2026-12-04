using System;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Reinforcement
{
    public partial class SteelReportWindow : Window
    {
        private readonly SteelConsumptionCalculator.CalcResult _result;

        public SteelReportWindow(SteelConsumptionCalculator.CalcResult result)
        {
            InitializeComponent();
            _result = result;

            if (result.Table != null)
            {
                ReportGrid.ItemsSource = result.Table.DefaultView;
                BuildColumns(result.Table);
            }

            if (result.Warnings.Count > 0)
            {
                WarningsTextBlock.Text =
                    "Предупреждения:\n" + string.Join("\n", result.Warnings.Take(10));
                if (result.Warnings.Count > 10)
                    WarningsTextBlock.Text += $"\n... и ещё {result.Warnings.Count - 10}";
            }
        }

        private void BuildColumns(DataTable dt)
        {
            ReportGrid.Columns.Clear();
            foreach (DataColumn col in dt.Columns)
            {
                if (col.ColumnName == "Марка элемента")
                {
                    ReportGrid.Columns.Add(new DataGridTextColumn
                    {
                        Header = col.ColumnName,
                        Binding = new Binding(col.ColumnName),
                        Width = new DataGridLength(120)
                    });
                }
                else
                {
                    ReportGrid.Columns.Add(new DataGridTextColumn
                    {
                        Header = col.ColumnName,
                        Binding = new Binding(col.ColumnName) { StringFormat = "0.00" },
                        Width = new DataGridLength(90)
                    });
                }
            }
        }

        /// <summary>
        /// Экспорт ведомости расхода стали в Excel: лист «ВРС» (строки по маркам
        /// элементов, столбцы d12A500C… и итог) и лист «ВРС_детали».
        /// </summary>
        private void ExportVrsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_result == null || _result.Elements == null || _result.Elements.Count == 0)
                {
                    MessageBox.Show("Нет данных для экспорта.", "Экспорт ВРС",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string sheetName = "ВРС";
                string fileName = "ВРС_расход_стали";

                if (_result.Marks != null && _result.Marks.Count == 1
                    && !string.IsNullOrWhiteSpace(_result.Marks[0].Mark))
                {
                    sheetName = _result.Marks[0].Mark.Trim() + "_ВРС";
                    fileName = sheetName;
                }

                SteelVrsExport.Exporter(_result.Elements, fileName, sheetName);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось экспортировать ВРС: {ex.Message}",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var sb = new StringBuilder();
                var dt = _result.Table;

                sb.AppendLine(string.Join("\t",
                    dt.Columns.Cast<DataColumn>().Select(c => c.ColumnName)));

                foreach (DataRow row in dt.Rows)
                {
                    sb.AppendLine(string.Join("\t",
                        row.ItemArray.Select(v => v?.ToString() ?? "")));
                }

                Clipboard.SetText(sb.ToString());
                MessageBox.Show(
                    "Данные скопированы в буфер (TSV — можно вставить в Excel).",
                    "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось скопировать: {ex.Message}",
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}