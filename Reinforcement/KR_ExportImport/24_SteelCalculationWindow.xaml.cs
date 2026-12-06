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
        private readonly RevitModelessWindow _session;
        private bool _busy;

        public SteelCalculationWindow()
        {
            InitializeComponent();
        }

        internal SteelCalculationWindow(RevitModelessWindow session) : this()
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

        private void UpdateButtonsState(bool updateStatus = true)
        {
            int checkedCount = _allItems.Count(x => x.IsChecked);
            CalculateButton.IsEnabled = !_busy && checkedCount > 0;
            if (!updateStatus || _busy) return;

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
            var selected = _allItems.Where(x => x.IsChecked).ToList();
            if (_session == null || selected.Count == 0) return;

            _session.Run(doc => SteelConsumptionCalculator.Calculate(
                selected.Select(item => item.Resolve(doc.Document)).ToList()), ShowReport, SetBusy, ShowError);
        }

        private void ShowReport(SteelConsumptionCalculator.CalcResult result)
        {
            if (!result.HasData)
            {
                ShowError("В выбранных спецификациях нет строк арматуры. " +
                    string.Join(" ", result.Warnings.Take(2)));
                return;
            }
            var report = new SteelReportWindow(result) { Owner = this };
            report.Show();
            StatusTextBlock.Text = $"Рассчитано позиций: {result.PositionCount}.";
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = _allItems.Where(x => x.IsChecked).Select(x => x.Id).ToList();
            _session?.Run(doc => ScheduleItem.Load(doc.Document, selected), schedules =>
            {
                SetSchedules(schedules);
                StatusTextBlock.Text = $"Спецификаций в списке: {schedules.Count}.";
            }, SetBusy, ShowError);
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            ScheduleListBox.IsEnabled = !busy;
            RefreshButton.IsEnabled = !busy;
            SelectAllButton.IsEnabled = !busy;
            ClearAllButton.IsEnabled = !busy;
            UpdateButtonsState(false);
            if (busy) StatusTextBlock.Text = "Ожидание Revit…";
        }

        private void ShowError(string message) => StatusTextBlock.Text = message;

        private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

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
