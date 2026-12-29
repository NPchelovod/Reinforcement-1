using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Group = Reinforcement.GeometryDuplicateReport.Group;
using Row = Reinforcement.GeometryDuplicateReport.Row;

namespace Reinforcement
{
    internal partial class DuplicateGeometryWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private GeometryDuplicateReport _report;
        private Group Current => Groups.SelectedItem as Group;
        private List<Row> Selected => Rows.SelectedItems.Cast<Row>().ToList();

        internal DuplicateGeometryWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            UpdateActions();
        }

        private void SetBusy(bool busy)
        {
            SearchControls.IsEnabled = Results.IsEnabled = !busy;
            Cursor = busy ? Cursors.Wait : null;
        }

        private void Message(string text) => Status.Text = text;

        internal void Search()
        {
            if (!double.TryParse(StepBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double step) || !(step > 0) || double.IsInfinity(step))
            {
                Message("Введите положительный шаг сетки в миллиметрах.");
                return;
            }
            Message("Проверяю элементы на активном виде…");
            _session.Run(ui => GeometryDuplicateReport.Scan(ui, step), report =>
            {
                Display(report);
                Message(report.Groups.Count == 0 ? "Совпадений на этом виде нет." :
                    "Двойной щелчок по строке приближает элемент. Для выбора нескольких строк удерживайте Ctrl или Shift.");
            }, SetBusy, Message);
        }

        private void Display(GeometryDuplicateReport report)
        {
            _report = report;
            int count = report.Groups.Sum(g => g.Rows.Count - 1);
            ViewTitle.Text = $"Вид «{report.ViewName}»   ·   Проверено {report.Checked}   ·   Дублей {count}   ·   Сетка {report.Step:G} мм";
            ViewTitle.ToolTip = ViewTitle.Text;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (_report == null) return;
            var previous = Current;
            string text = Filter.Text.Trim();
            var groups = _report.Groups.Where(group => group.Matches(text));
            if (Sort.SelectedIndex == 1) groups = groups.OrderBy(g => g.Family).ThenBy(g => g.Ost);
            if (Sort.SelectedIndex == 2) groups = groups.OrderBy(g => g.Ost).ThenBy(g => g.Family);
            var list = groups.ToList();
            GroupCount.Text = $"Группы   {list.Count} из {_report.Groups.Count}";
            Groups.ItemsSource = list;
            Groups.SelectedItem = list.Contains(previous) ? previous : list.FirstOrDefault();
            if (Current != null) Groups.ScrollIntoView(Current);
            else Heading.Text = _report.Groups.Count == 0 ? "Совпадений нет" : "Нет групп по фильтру";
            AllButton.IsEnabled = list.Count > 0;
        }

        private void Group_Changed(object sender, SelectionChangedEventArgs e)
        {
            var group = Current;
            Heading.Text = group == null ? "Элементы группы" : $"{group.Caption}   ·   {group.Rows.Count} шт.";
            Rows.ItemsSource = group?.Rows;
            Rows.UnselectAll();
            UpdateActions();
        }

        private void UpdateActions()
        {
            int count = Rows.SelectedItems.Count;
            ShowButton.IsEnabled = SelectButton.IsEnabled = count > 0;
            GroupButton.IsEnabled = Current != null;
            KeepButton.IsEnabled = count == 1 && Current != null;
            DeleteButton.IsEnabled = count > 0 && count < Rows.Items.Count;
            if (count == 1 && Rows.SelectedItem is Row row)
                Coordinates.Text = $"{row.Center}    ·    Размеры — {row.Dimension}    ·    Зависимых — {row.Dependents}";
            else Coordinates.Text = count > 1 ? $"Выделено строк — {count} из {Rows.Items.Count}" :
                "Выберите строку, чтобы посмотреть координаты центра.";
        }

        private void Navigate(List<Row> rows, bool zoom)
        {
            if (rows.Count == 0) return;
            _session.Run(ui => _report.Select(ui, rows, zoom), Message, SetBusy, Message);
        }

        private void Remove(bool keepSelected)
        {
            var group = Current;
            if (group == null) return;
            var selected = Selected;
            if (keepSelected && selected.Count != 1) return;
            var remove = keepSelected ? group.Rows.Except(selected).ToList() : selected;
            var remain = group.Rows.Except(remove).ToList();
            if (remove.Count == 0 || remain.Count == 0) return;
            string Ids(List<Row> items) => string.Join(", ", items.Take(12).Select(row => row.Id)) +
                (items.Count > 12 ? $" и ещё {items.Count - 12}" : "");
            string question = $"{group.Caption} · Вид «{_report.ViewName}»\n\n" +
                $"Останутся ({remain.Count}) — ID {Ids(remain)}\n" +
                $"Удалить из проекта ({remove.Count}) — ID {Ids(remove)}?\n\n" +
                "Совпадение центров не гарантирует совпадение формы.";
            if (MessageBox.Show(this, question, "Удаление дублей", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            Message("Проверяю состав группы перед удалением…");
            _session.Run(ui => _report.Delete(ui, group, remove), report =>
            {
                Display(report);
                var next = Groups.Items.Cast<Group>().FirstOrDefault(g => g.Rows.Any(r => r.UniqueId == remain[0].UniqueId));
                if (next != null)
                {
                    Groups.SelectedItem = next;
                    Groups.ScrollIntoView(next);
                }
                Message($"Удалено элементов — {remove.Count}. Сохранены ID {Ids(remain)}. Отчёт обновлён.");
            }, SetBusy, Message);
        }

        private void Rows_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Rows, source) is DataGridRow row && row.Item is Row item)
                Navigate(new List<Row> { item }, true);
        }

        private void Rows_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Navigate(Selected, true);
        }

        private void Step_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Search();
        }

        private void Search_Click(object sender, RoutedEventArgs e) => Search();
        private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void Sort_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilter();
        private void Row_Changed(object sender, SelectionChangedEventArgs e) => UpdateActions();
        private void Show_Click(object sender, RoutedEventArgs e) => Navigate(Selected, true);
        private void Select_Click(object sender, RoutedEventArgs e) => Navigate(Selected, false);
        private void Group_Click(object sender, RoutedEventArgs e) => Navigate(Current.Rows, false);
        private void All_Click(object sender, RoutedEventArgs e) =>
            Navigate(Groups.Items.Cast<Group>().SelectMany(g => g.Rows.Skip(1)).ToList(), false);
        private void Keep_Click(object sender, RoutedEventArgs e) => Remove(true);
        private void Delete_Click(object sender, RoutedEventArgs e) => Remove(false);
    }
}
