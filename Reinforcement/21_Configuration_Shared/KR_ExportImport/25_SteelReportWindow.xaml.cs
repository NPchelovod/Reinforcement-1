using System;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Reinforcement
{
    /// <summary>
    /// Окно «Итоговое армирование» / ВРС.
    /// <para>
    /// Показывает:
    /// <list type="bullet">
    /// <item>итоги по маркам — масса в разрезе «⌀12 A500C -И», «-К», «-С» и всего;</item>
    /// <item>сводку по классам, диаметрам и видам с долей от общей массы;</item>
    /// <item>построчно каждый арматурный элемент (<see cref="ECArmElement"/>).</item>
    /// </list>
    /// Отсюда же — выгрузка ВРС в Excel (23_SteelVrsExport).
    /// </para>
    /// </summary>
    public partial class SteelReportWindow : Window
    {
        private readonly SteelConsumptionCalculator.CalcResult _result;
        private bool _initializing;

        public SteelReportWindow(SteelConsumptionCalculator.CalcResult result)
        {
            _initializing = true;
            InitializeComponent();

            _result = result ?? new SteelConsumptionCalculator.CalcResult();

            SplitByKindCheckBox.IsChecked = EArmElementConstants.SplitByKind;
            _initializing = false;

            MarkGrid.LoadingRow += Grid_LoadingRow;
            SummaryGrid.LoadingRow += Grid_LoadingRow;

            RefreshAll();
        }

        #region Обновление экрана

        private void RefreshAll()
        {
            try
            {
                if (_result.HasData)
                {
                    foreach (ECArmElement element in _result.Elements)
                        element.SplitByKind = SplitByKindCheckBox.IsChecked == true;
                    SteelConsumptionCalculator.Refresh(_result);
                }

                FillGrid(MarkGrid, _result.MarkTable);
                FillGrid(SummaryGrid, _result.SummaryTable);

                ElementsGrid.ItemsSource = _result.Elements;

                SummaryTextBlock.Text = BuildSummaryText();
                ShowWarnings();

                ExportVrsButton.IsEnabled = _result.HasData;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                SummaryTextBlock.Text = "Ошибка отображения: " + ex.Message;
            }
        }

        private string BuildSummaryText()
        {
            if (!_result.HasData) return "Нет данных для отображения.";

            return string.Format(CultureInfo.CurrentCulture,
                "Всего: {0:N2} кг   ·   позиций: {1}   ·   количество: {2:N0} шт   ·   " +
                "пог.м: {3:N2}   ·   марок: {4}",
                _result.MassTotalKg,
                _result.PositionCount,
                _result.CountTotal,
                _result.LengthTotalM,
                _result.Marks != null ? _result.Marks.Count : 0);
        }

        private void ShowWarnings()
        {
            if (_result.Warnings == null || _result.Warnings.Count == 0)
            {
                WarningsTextBlock.Text = string.Empty;
                return;
            }

            string text = "Предупреждения:\n" + string.Join("\n", _result.Warnings.Take(6));
            if (_result.Warnings.Count > 6)
            {
                text += string.Format("\n… и ещё {0}", _result.Warnings.Count - 6);
            }
            WarningsTextBlock.Text = text;
        }

        /// <summary>
        /// Заливает таблицу в DataGrid: колонки создаются по столбцам DataTable.
        /// <para>
        /// Привязка идёт через <c>Row[индекс]</c>, а не через имя столбца:
        /// имена вида «⌀12 A500C -И» или «Всего, кг» ломают разбор пути привязки
        /// (запятая в квадратных скобках читается как второй параметр индексатора).
        /// </para>
        /// </summary>
        internal static void FillGrid(DataGrid grid, DataTable table)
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

                var binding = new Binding("Row[" + column.Ordinal.ToString(CultureInfo.InvariantCulture) + "]");
                if (isNumber) binding.StringFormat = column.DataType == typeof(int) ? "0" : "0.##";

                var textColumn = new DataGridTextColumn
                {
                    Header = column.ColumnName,
                    Binding = binding,
                    Width = isFirst ? new DataGridLength(170) : new DataGridLength(105),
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

        /// <summary>Итоговые строки — полужирным.</summary>
        private void Grid_LoadingRow(object sender, DataGridRowEventArgs e)
        {
            var view = e.Row.DataContext as DataRowView;
            if (view == null || view.Row.Table.Columns.Count == 0) return;

            string first = Convert.ToString(view.Row[0], CultureInfo.CurrentCulture) ?? string.Empty;
            if (first.StartsWith("ИТОГО", StringComparison.OrdinalIgnoreCase)
                || first.StartsWith("Итого", StringComparison.OrdinalIgnoreCase))
            {
                e.Row.FontWeight = FontWeights.Bold;
            }
        }

        #endregion

        #region Команды окна

        private void SplitByKindCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;

            EArmElementConstants.SplitByKind = SplitByKindCheckBox.IsChecked == true;
            RefreshAll();
        }

        /// <summary>
        /// Выгрузка ВРС в Excel: лист «ВРС» (по маркам) и лист «ВРС_элементы»
        /// (построчно, с итоговой строкой) — через 31_ExportToExcellBetter.
        /// </summary>
        private void ExportVrsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!_result.HasData)
                {
                    MessageBox.Show("Нет данных для экспорта.", "Экспорт ВРС",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                SteelConsumptionCalculator.Refresh(_result);
                SteelVrsExport.Exporter(_result);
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

                AppendTable(builder, _result.MarkTable);
                builder.AppendLine();
                AppendElements(builder);

                Clipboard.SetText(builder.ToString());
                MessageBox.Show(
                    "Данные скопированы в буфер (TSV — можно вставить в Excel).",
                    "Готово", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось скопировать: " + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void AppendTable(StringBuilder builder, DataTable table)
        {
            if (table == null || table.Columns.Count == 0) return;

            builder.AppendLine(string.Join("\t",
                table.Columns.Cast<DataColumn>().Select(c => c.ColumnName)));

            foreach (DataRow row in table.Rows)
            {
                builder.AppendLine(string.Join("\t",
                    row.ItemArray.Select(v => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "")));
            }
        }

        private void AppendElements(StringBuilder builder)
        {
            builder.AppendLine(string.Join("\t", new[]
            {
                "Марка", "Позиция", "Наименование", "Вид", "Класс", "⌀, мм",
                "Длина, мм", "Кол-во, шт", "Масса ед., кг", "Масса, кг", "Столбец"
            }));

            foreach (var element in _result.Elements)
            {
                builder.AppendLine(string.Join("\t", new[]
                {
                    element.Mark,
                    element.Position,
                    element.Naimenovanie,
                    element.KindName,
                    element.SteelClass,
                    element.DiameterMm.ToString("0.##", CultureInfo.CurrentCulture),
                    element.LengthMm.ToString("0", CultureInfo.CurrentCulture),
                    element.Count.ToString("0.##", CultureInfo.CurrentCulture),
                    element.MassEdKg.ToString("0.###", CultureInfo.CurrentCulture),
                    element.MassAllKg.ToString("0.##", CultureInfo.CurrentCulture),
                    element.ColumnName,
                }));
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        #endregion
    }
}
