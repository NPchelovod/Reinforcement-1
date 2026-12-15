using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reinforcement
{
    /// <summary>
    /// Окно показа любой статистической таблицы (DataTable).
    ///
    /// Что умеет:
    ///  • читаемые заголовки и форматы (в т.ч. «Плагин от» с датой И временем);
    ///  • фильтр по всем текстовым столбцам и галочка «Только устаревшие»;
    ///  • подсветка строк с устаревшей версией плагина;
    ///  • выгрузка в CSV (Excel) и копирование в буфер — ровно того, что видно на экране.
    /// </summary>
    public partial class StatisticsWindow : Window
    {
        private readonly DataTable _table;
        private readonly DataView _view;
        private readonly string _title;
        private readonly string _subtitle;

        /// <summary>Столбец окна → имя столбца DataTable (заполняется при автогенерации).</summary>
        private readonly Dictionary<DataGridColumn, string> _columnNames =
            new Dictionary<DataGridColumn, string>();

        private static readonly CultureInfo Ru = CreateRu();

        private static CultureInfo CreateRu()
        {
            try { return CultureInfo.GetCultureInfo("ru-RU"); }
            catch { return CultureInfo.CurrentCulture; }
        }

        public StatisticsWindow(DataTable table, string title = "Статистика", string subtitle = null)
        {
            InitializeComponent();

            _table = table ?? new DataTable();
            _title = string.IsNullOrEmpty(title) ? "Статистика" : title;
            _subtitle = subtitle;

            _view = _table.DefaultView;
            StatsGrid.ItemsSource = _view;

            Title = _title;
            HeaderText.Text = _title;
            SubHeaderText.Text = BuildSubHeader();
            SubHeaderText.Visibility = string.IsNullOrEmpty(SubHeaderText.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;

            // Галочка «только устаревшие» имеет смысл лишь там, где есть версии плагина
            if (_table.Columns.Contains("Устарела"))
                OutdatedOnlyCheck.Visibility = Visibility.Visible;

            Loaded += StatisticsWindow_Loaded;
        }

        private void StatisticsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyFilter();
            StatsGrid.Focus();
        }

        // ====================================================================
        //  ОФОРМЛЕНИЕ СТОЛБЦОВ
        // ====================================================================

        private sealed class ColumnInfo
        {
            public string Header;
            public double Width = double.NaN;   // NaN — ширина по умолчанию
            public string DateFormat;
            public bool StatusColumn;           // подсветка «устарела» красным
            public bool Hidden;                 // служебный столбец, в таблице не показываем
        }

        private static readonly Dictionary<string, ColumnInfo> ColumnMap = BuildColumnMap();

        private static Dictionary<string, ColumnInfo> BuildColumnMap()
        {
            var map = new Dictionary<string, ColumnInfo>(StringComparer.Ordinal);

            map["Дата"] = new ColumnInfo { DateFormat = "dd.MM.yyyy", Width = 100 };
            map["Пользователь"] = new ColumnInfo { Width = 170 };
            map["ПК"] = new ColumnInfo { Width = 170 };

            map["Плагин от"] = new ColumnInfo { Width = 135, DateFormat = "dd.MM.yyyy HH:mm" };
            map["Статус"] = new ColumnInfo { Width = 165, StatusColumn = true };
            map["Отставание дн."] = new ColumnInfo { Width = 110 };
            map["Последняя активность"] = new ColumnInfo { Width = 140, DateFormat = "dd.MM.yyyy HH:mm" };
            map["Дней без активности"] = new ColumnInfo { Width = 130 };

            map["Дней"] = new ColumnInfo { Width = 65 };
            map["Файлов"] = new ColumnInfo { Width = 75 };
            map["Кликов"] = new ColumnInfo { Width = 80 };
            map["Итого"] = new ColumnInfo { Width = 80 };

            // служебный флаг: нужен только для подсветки строки и фильтра
            map["Устарела"] = new ColumnInfo { Hidden = true };

            map["Версия (как в файле)"] = new ColumnInfo { Width = 300 };

            return map;
        }

        private static Style _rightAligned;
        private static Style RightAlignedStyle()
        {
            if (_rightAligned != null) return _rightAligned;

            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 4, 0)));
            style.Seal();
            _rightAligned = style;
            return style;
        }

        private static Style _outdatedStatusStyle;
        private static Style OutdatedStatusStyle()
        {
            if (_outdatedStatusStyle != null) return _outdatedStatusStyle;

            var style = new Style(typeof(TextBlock));
            var trigger = new DataTrigger
            {
                Binding = new Binding("[Устарела]"),
                Value = true
            };
            trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, Brushes.Firebrick));
            trigger.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            style.Triggers.Add(trigger);
            style.Seal();
            _outdatedStatusStyle = style;
            return style;
        }

        private void StatsGrid_AutoGeneratingColumn(object sender, DataGridAutoGeneratingColumnEventArgs e)
        {
            string name = e.PropertyName;
            ColumnInfo info;
            ColumnMap.TryGetValue(name, out info);

            // 1) Привязка через индексер DataRowView: точки, скобки и пробелы
            //    в именах столбцов (имена файлов!) ломают обычный Binding по имени свойства.
            var binding = new Binding("[" + name + "]");

            // 2) Сортировка по клику на заголовок. DataView.Sort принимает имя столбца
            //    только без запятой и квадратных скобок (иначе — исключение),
            //    поэтому для «опасных» имён файлов сортировку просто отключаем.
            if (IsSortSafe(name))
            {
                e.Column.SortMemberPath = name;
            }
            else
            {
                e.Column.SortMemberPath = null;
                e.Column.CanUserSort = false;
            }

            // Запоминаем соответствие «столбец окна → столбец таблицы» для выгрузки
            _columnNames[e.Column] = name;

            // 3) Заголовок, ширина, скрытие служебных столбцов
            if (info != null)
            {
                if (!string.IsNullOrEmpty(info.Header)) e.Column.Header = info.Header;
                if (!double.IsNaN(info.Width)) e.Column.Width = new DataGridLength(info.Width);
                if (info.Hidden) e.Column.Visibility = Visibility.Collapsed;
            }

            // 4) Дата: для «Плагин от» / «Последняя активность» нужна ещё и минута
            if (e.PropertyType == typeof(DateTime))
            {
                binding.StringFormat = info != null && !string.IsNullOrEmpty(info.DateFormat)
                    ? info.DateFormat
                    : "dd.MM.yyyy";
                binding.ConverterCulture = Ru;
            }

            var bound = e.Column as DataGridBoundColumn;
            if (bound != null) bound.Binding = binding;

            var text = e.Column as DataGridTextColumn;
            if (text != null)
            {
                if (e.PropertyType == typeof(int) || e.PropertyType == typeof(long) ||
                    e.PropertyType == typeof(double) || e.PropertyType == typeof(decimal))
                {
                    text.ElementStyle = RightAlignedStyle();
                }
                else if (info != null && info.StatusColumn)
                {
                    text.ElementStyle = OutdatedStatusStyle();
                }
            }
        }

        /// <summary>
        /// Можно ли отдать имя столбца в DataView.Sort. Запятая и квадратные скобки
        /// в имени вызывают ArgumentException, а падать на клике по заголовку нельзя.
        /// </summary>
        private static bool IsSortSafe(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf(',') < 0 &&
                   name.IndexOf('[') < 0 &&
                   name.IndexOf(']') < 0 &&
                   name.IndexOf('"') < 0;
        }

        // ====================================================================
        //  ФИЛЬТР
        // ====================================================================

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void OutdatedOnlyCheck_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

        private void ResetFilter_Click(object sender, RoutedEventArgs e)
        {
            FilterBox.Text = string.Empty;
            OutdatedOnlyCheck.IsChecked = false;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string filter = BuildRowFilter();
            try
            {
                _view.RowFilter = filter;
            }
            catch
            {
                // «Экзотическое» имя столбца не дало построить выражение —
                // тогда просто показываем всё, окно не должно падать.
                try { _view.RowFilter = string.Empty; } catch { }
            }
            UpdateStatus();
        }

        private string BuildRowFilter()
        {
            if (_view == null) return string.Empty;

            var parts = new List<string>();

            string text = FilterBox.Text == null ? string.Empty : FilterBox.Text.Trim();
            if (text.Length > 0)
            {
                string pattern = EscapeLike(text);
                var or = new List<string>();

                foreach (DataColumn column in _table.Columns)
                {
                    if (column.DataType != typeof(string)) continue;
                    if (!IsFilterSafeName(column.ColumnName)) continue;

                    or.Add("[" + column.ColumnName + "] LIKE '%" + pattern + "%'");
                }

                if (or.Count > 0)
                    parts.Add("(" + string.Join(" OR ", or) + ")");
            }

            if (OutdatedOnlyCheck.IsChecked == true && _table.Columns.Contains("Устарела"))
                parts.Add("[Устарела] = True");

            return parts.Count == 0 ? string.Empty : string.Join(" AND ", parts);
        }

        /// <summary>Можно ли подставить имя столбца в выражение RowFilter без поломки синтаксиса.</summary>
        private static bool IsFilterSafeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf('[') < 0 &&
                   name.IndexOf(']') < 0 &&
                   name.IndexOf('\'') < 0;
        }

        /// <summary>Экранирование для выражения DataView.RowFilter (LIKE).</summary>
        private static string EscapeLike(string value)
        {
            return value
                .Replace("'", "''")
                .Replace("[", "[[]")
                .Replace("%", "[%]")
                .Replace("*", "[*]");
        }

        private int CountWhere(string columnName, Func<object, bool> predicate)
        {
            if (!_table.Columns.Contains(columnName)) return -1;

            int count = 0;
            foreach (DataRow row in _table.Rows)
            {
                if (predicate(row[columnName])) count++;
            }
            return count;
        }

        private string BuildSubHeader()
        {
            var parts = new List<string>();

            if (!string.IsNullOrEmpty(_subtitle))
                parts.Add(_subtitle);

            int outdated = CountWhere("Устарела", v => v is bool && (bool)v);
            if (outdated >= 0)
            {
                int unknown = CountWhere("Плагин от", v => v == null || v == DBNull.Value);
                int total = _table.Rows.Count;
                int actual = total - outdated - (unknown < 0 ? 0 : unknown);
                if (actual < 0) actual = 0;

                parts.Add(string.Format(
                    "всего записей: {0}; актуальных: {1}; устарели: {2}; без даты: {3}",
                    total, actual, outdated, unknown < 0 ? 0 : unknown));
            }
            else if (_table.Rows.Count > 0)
            {
                parts.Add(string.Format("строк: {0}; столбцов: {1}", _table.Rows.Count, _table.Columns.Count));
            }

            return string.Join("  •  ", parts);
        }

        private void UpdateStatus()
        {
            var sb = new StringBuilder();
            sb.Append("Показано строк: ").Append(_view.Count).Append(" из ").Append(_table.Rows.Count);

            if (_view.Count != _table.Rows.Count)
                sb.Append(" (действует фильтр)");

            StatusText.Text = sb.ToString();
        }

        // ====================================================================
        //  ВЫГРУЗКА
        // ====================================================================

        /// <summary>Столбцы в том порядке, в котором они видны в таблице (скрытые не выгружаем).</summary>
        private List<DataColumn> VisibleColumns()
        {
            var result = new List<DataColumn>();

            foreach (DataGridColumn gridColumn in StatsGrid.Columns)
            {
                if (gridColumn.Visibility != Visibility.Visible) continue;

                string name;
                if (!_columnNames.TryGetValue(gridColumn, out name)) continue;
                if (!_table.Columns.Contains(name)) continue;

                result.Add(_table.Columns[name]);
            }

            return result;
        }

        private void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            var columns = VisibleColumns();
            if (columns.Count == 0)
            {
                MessageBox.Show(this, "Нет данных для выгрузки.", "Экспорт",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "CSV для Excel (*.csv)|*.csv|Все файлы (*.*)|*.*",
                FileName = DefaultFileName()
            };

            if (dlg.ShowDialog() != true)
                return;

            try
            {
                int rows = StatCsv.Save(_view, columns, dlg.FileName);
                MessageBox.Show(this,
                    string.Format("Сохранено строк: {0}.\r\n{1}", rows, dlg.FileName),
                    "Экспорт", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Ошибка экспорта",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            var columns = VisibleColumns();
            if (columns.Count == 0) return;

            try
            {
                string text = StatCsv.ToTsv(_view, columns);
                Clipboard.SetText(text);
                UpdateStatus();
                StatusText.Text += string.Format("; скопировано в буфер строк: {0}", _view.Count);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Копирование",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string DefaultFileName()
        {
            string baseName = "stat";

            if (!string.IsNullOrEmpty(_title))
            {
                var sb = new StringBuilder(_title.Length);
                foreach (char c in _title)
                    sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ' ? c : '_');

                string cleaned = sb.ToString().Trim();
                while (cleaned.Contains("__")) cleaned = cleaned.Replace("__", "_");
                if (cleaned.Length > 40) cleaned = cleaned.Substring(0, 40);
                if (cleaned.Length > 0) baseName = cleaned;
            }

            return string.Format("{0}_{1:yyyyMMdd_HHmm}.csv", baseName, DateTime.Now);
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }

    /// <summary>
    /// Общая выгрузка таблиц статистики: CSV для Excel (разделитель «;», UTF-8 с BOM)
    /// и текст для буфера обмена. Числа/даты форматируются по-русски.
    /// </summary>
    internal static class StatCsv
    {
        public const char Separator = ';';

        private static readonly CultureInfo Ru = CreateRu();

        private static CultureInfo CreateRu()
        {
            try { return CultureInfo.GetCultureInfo("ru-RU"); }
            catch { return CultureInfo.CurrentCulture; }
        }

        /// <summary>Значение ячейки в «человеческом» виде.</summary>
        public static string FormatCell(object value)
        {
            if (value == null || value == DBNull.Value) return string.Empty;

            if (value is DateTime)
            {
                DateTime date = (DateTime)value;
                return date.TimeOfDay == TimeSpan.Zero
                    ? date.ToString("dd.MM.yyyy", Ru)
                    : date.ToString("dd.MM.yyyy HH:mm", Ru);
            }

            if (value is bool)
                return (bool)value ? "да" : "нет";

            var formattable = value as IFormattable;
            return formattable != null
                ? formattable.ToString(null, Ru)
                : value.ToString();
        }

        public static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;

            bool needQuotes =
                text.IndexOf(Separator) >= 0 ||
                text.IndexOf('"') >= 0 ||
                text.IndexOf('\n') >= 0 ||
                text.IndexOf('\r') >= 0;

            if (!needQuotes) return text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        public static int Save(DataView view, IList<DataColumn> columns, string path)
        {
            if (view == null || columns == null || columns.Count == 0) return 0;

            var sb = new StringBuilder();

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0) sb.Append(Separator);
                sb.Append(Escape(columns[i].ColumnName));
            }
            sb.AppendLine();

            int rows = 0;
            foreach (DataRowView item in view)
            {
                for (int i = 0; i < columns.Count; i++)
                {
                    if (i > 0) sb.Append(Separator);
                    sb.Append(Escape(FormatCell(item[columns[i].ColumnName])));
                }
                sb.AppendLine();
                rows++;
            }

            // BOM: без него Excel открывает кириллицу «кракозябрами»
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return rows;
        }

        /// <summary>Выгружает всю таблицу (все строки, все столбцы).</summary>
        public static int Save(DataTable table, string path)
        {
            if (table == null) return 0;

            var columns = new List<DataColumn>();
            foreach (DataColumn column in table.Columns) columns.Add(column);

            return Save(table.DefaultView, columns, path);
        }

        public static string ToTsv(DataView view, IList<DataColumn> columns)
        {
            if (view == null || columns == null || columns.Count == 0) return string.Empty;

            var sb = new StringBuilder();

            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0) sb.Append('\t');
                sb.Append(Clean(columns[i].ColumnName));
            }
            sb.AppendLine();

            foreach (DataRowView item in view)
            {
                for (int i = 0; i < columns.Count; i++)
                {
                    if (i > 0) sb.Append('\t');
                    sb.Append(Clean(FormatCell(item[columns[i].ColumnName])));
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
