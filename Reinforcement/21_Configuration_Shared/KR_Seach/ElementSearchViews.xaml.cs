using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed partial class ElementSearchViews : UserControl
    {
        private readonly Action<SearchViewsRequest> _navigate;
        private Dictionary<long, SearchViewRow> _rows = new Dictionary<long, SearchViewRow>();
        private bool _busy;

        internal ElementSearchViews(Action<SearchViewsRequest> navigate)
        {
            _navigate = navigate;
            InitializeComponent();

            ResultsGrid.SelectionChanged += (sender, args) => UpdateActions();
            SelectParents.Checked += (sender, args) => ClearFoundViews();
            SelectParents.Unchecked += (sender, args) => ClearFoundViews();
            UpdateActions();
        }

        internal int ResultCount => _rows.Count;

        internal void SetRows(IReadOnlyList<ElementId> ids, SearchBuckets buckets)
        {
            var descriptions = new Dictionary<long, SearchViewRow>();
            if (buckets != null)
            {
                AddRows(descriptions, buckets.OrphanViews, string.Empty);
                foreach (SheetBucket sheet in buckets.Sheets.Values)
                    AddRows(descriptions, sheet.Views, sheet.Number);
            }

            var rows = new List<SearchViewRow>(ids.Count);
            _rows = new Dictionary<long, SearchViewRow>(ids.Count);
            foreach (ElementId id in ids)
            {
                long value = id.Value;
                if (_rows.ContainsKey(value)) continue;

                SearchViewRow row = descriptions.TryGetValue(value, out SearchViewRow description)
                    ? description
                    : new SearchViewRow { Id = value };
                _rows.Add(value, row);
                rows.Add(row);
            }

            ResultsGrid.ItemsSource = rows;
            ShowRowCount();
            UpdateActions();
        }

        private static void AddRows(Dictionary<long, SearchViewRow> rows,
            Dictionary<string, ViewBucket> views, string sheetNumber)
        {
            foreach (var view in views)
            foreach (var family in view.Value.FamilyTypeIds)
            foreach (var type in family.Value)
            foreach (long id in type.Value)
            {
                rows[id] = new SearchViewRow
                {
                    Id = id,
                    Family = family.Key,
                    Type = type.Key,
                    PlacementView = view.Key == "<вид не определён>" ? string.Empty : view.Key,
                    Sheet = sheetNumber
                };
            }
        }

        internal void SetBusy(bool busy)
        {
            _busy = busy;
            ResultsGrid.IsEnabled = !busy;
            SelectParents.IsEnabled = !busy;
            UpdateActions();
        }

        internal void ShowNavigation(string message, Dictionary<long, string> rowViews = null)
        {
            if (rowViews != null)
            {
                foreach (var item in rowViews)
                {
                    if (_rows.TryGetValue(item.Key, out SearchViewRow row))
                        row.FoundView = item.Value;
                }
            }

            NavigationStatus.Text = message;
        }

        private void ShowRowCount()
        {
            NavigationStatus.Text = _rows.Count == 0
                ? "В результатах поиска нет элементов."
                : $"Экземпляров {_rows.Count} · выберите строки для выделения или поиска видов.";
        }

        private void ClearFoundViews()
        {
            foreach (var row in _rows.Values)
                row.FoundView = string.Empty;
            ShowRowCount();
        }

        private void UpdateActions()
        {
            bool canNavigate = !_busy && ResultsGrid.SelectedItems.Count > 0;
            SelectButton.IsEnabled = canNavigate;
            FindViewsButton.IsEnabled = canNavigate;
            FindAllViewsButton.IsEnabled = !_busy && _rows.Count > 0;
        }

        private void Select_Click(object sender, RoutedEventArgs e) => RequestNavigation(SearchViewsAction.Select);

        private void FindViews_Click(object sender, RoutedEventArgs e) => RequestNavigation(SearchViewsAction.FindAndOpen);

        private void FindAllViews_Click(object sender, RoutedEventArgs e) => RequestNavigation(SearchViewsAction.FindAll);

        private void RequestNavigation(SearchViewsAction action)
        {
            if (_busy) return;

            var rows = action == SearchViewsAction.FindAll
                ? _rows.Values.ToList()
                : ResultsGrid.SelectedItems.OfType<SearchViewRow>().ToList();
            if (rows.Count == 0) return;

            if (action == SearchViewsAction.FindAndOpen &&
                ResultsGrid.CurrentItem is SearchViewRow current && rows.Remove(current))
                rows.Insert(0, current);

            _navigate(new SearchViewsRequest
            {
                Ids = rows.Select(row => row.Id).ToList(),
                SelectParents = SelectParents.IsChecked == true,
                Action = action
            });
        }
    }

    internal sealed class SearchViewRow : INotifyPropertyChanged
    {
        private string _foundView = string.Empty;

        public long Id { get; set; }
        public string Family { get; set; }
        public string Type { get; set; }
        public string PlacementView { get; set; }
        public string Sheet { get; set; }
        public string FoundView
        {
            get => _foundView;
            set
            {
                if (_foundView == value) return;

                _foundView = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FoundView)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
