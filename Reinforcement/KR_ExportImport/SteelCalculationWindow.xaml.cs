using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public partial class SteelCalculationWindow : Window
    {
        private readonly List<ScheduleItem> _allItems = new List<ScheduleItem>();

        public SteelCalculationWindow()
        {
            InitializeComponent();
            LoadSchedules();
        }

        private void LoadSchedules()
        {
            try
            {
                _allItems.Clear();
                var doc = RevitAPI.Document;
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

        private void FillScheduleList(string filter)
        {
            string f = (filter ?? "").Trim();
            IEnumerable<ScheduleItem> src = _allItems;
            if (!string.IsNullOrEmpty(f))
                src = src.Where(x => x.Name.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0);

            ScheduleListBox.ItemsSource = src.ToList();
            UpdateButtonsState();
        }

        private void FilterTextBox_TextChanged(object sender,
            System.Windows.Controls.TextChangedEventArgs e)
            => FillScheduleList(FilterTextBox.Text);

        private void ScheduleItem_Checked(object sender, RoutedEventArgs e) => UpdateButtonsState();
        private void ScheduleItem_Unchecked(object sender, RoutedEventArgs e) => UpdateButtonsState();

        private void UpdateButtonsState()
        {
            int checkedCount = _allItems.Count(x => x.IsChecked);
            CalculateButton.IsEnabled = checkedCount > 0;

            if (_allItems.Count == 0)
                StatusTextBlock.Text = "В проекте нет спецификаций.";
            else if (checkedCount == 0)
                StatusTextBlock.Text =
                    $"Показано {ScheduleListBox.Items?.Count ?? 0} из {_allItems.Count}. " +
                    "Отметьте хотя бы одну спецификацию.";
            else
                StatusTextBlock.Text =
                    $"Показано {ScheduleListBox.Items?.Count ?? 0} из {_allItems.Count}. " +
                    $"Отмечено: {checkedCount}.";
        }

        private void CalculateButton_Click(object sender, RoutedEventArgs e)
        {
            var checkedItems = _allItems.Where(x => x.IsChecked).ToList();
            if (checkedItems.Count == 0)
            {
                MessageBox.Show("Отметьте хотя бы одну спецификацию.", "Внимание",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var result = SteelConsumptionCalculator.Calculate(
                    checkedItems.Select(x => x.Schedule));

                if (result.Elements.Count == 0)
                {
                    MessageBox.Show(
                        "Не удалось прочитать ни одной строки арматуры. " +
                        "Проверьте колонки Наименование / Кол-во / Масса ед.\n\n" +
                        string.Join("\n", result.Warnings.Take(10)),
                        "Нет данных", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var reportWindow = new SteelReportWindow(result) { Owner = this };
                reportWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show($"Ошибка расчёта: {ex.Message}", "Ошибка",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        /// <summary>Отметить всё, что сейчас видно в списке (с учётом фильтра).</summary>
        private void SelectAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in ScheduleListBox.Items.OfType<ScheduleItem>().ToList())
            {
                item.IsChecked = true;
            }
            UpdateButtonsState();
        }

        /// <summary>Снять все отметки.</summary>
        private void ClearAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _allItems)
            {
                item.IsChecked = false;
            }
            UpdateButtonsState();
        }
    }
}