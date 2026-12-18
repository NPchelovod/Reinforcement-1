using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Reinforcement
{
    public partial class RenameProjectViewsWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private readonly List<ViewRenameRow> _rows = new List<ViewRenameRow>();
        private readonly ListCollectionView _view;
        private string _prefix = string.Empty;
        private bool _loaded;
        private bool _replacementPending;
        private bool _editingBatch;

        internal RenameProjectViewsWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            _view = new ListCollectionView(_rows)
            {
                Filter = value => ((ViewRenameRow)value).OldName.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase)
            };
            _view.SortDescriptions.Add(new SortDescription(nameof(ViewRenameRow.OldName), ListSortDirection.Ascending));
            ViewsGrid.ItemsSource = _view;
            UpdateCounts();
        }

        internal void EnsureLoaded()
        {
            if (!_loaded) Reload();
        }

        private void Reload()
        {
            if (!CommitEdits()) return;

            _session.Run(ui => ProjectViewRenamer.Load(ui.Document), rows =>
            {
                var drafts = _rows.Where(row => row.HasEdit).ToDictionary(row => row.Id);
                foreach (ViewRenameRow row in _rows)
                    row.PropertyChanged -= Row_Changed;
                _rows.Clear();

                foreach (ViewRenameRow row in rows)
                {
                    if (drafts.TryGetValue(row.Id, out ViewRenameRow previous) && previous.OldName == row.OldName)
                    {
                        row.NewName = previous.NewName;
                        drafts.Remove(row.Id);
                    }
                    row.PropertyChanged += Row_Changed;
                    _rows.Add(row);
                }

                _view.Refresh();
                _loaded = true;
                UpdateCounts();
                StatusText.Text = drafts.Count == 0
                    ? "Список обновлён."
                    : $"Список обновлён. Сброшено устаревших правок: {drafts.Count}.";
            }, SetBusy, ShowError);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            if (_view == null || !CommitEdits()) return;
            _prefix = SearchBox.Text.Trim();
            _view.Refresh();
            UpdateCounts();
        }

        private void Replacement_Changed(object sender, TextChangedEventArgs e)
        {
            _replacementPending = true;
        }

        private void Preview_Click(object sender, RoutedEventArgs e)
        {
            if (CommitEdits()) FillReplacement();
        }

        private bool FillReplacement()
        {
            string find = FindBox.Text;
            if (string.IsNullOrWhiteSpace(find))
            {
                ShowError("Введите текст в поле «Заменить».");
                return false;
            }

            var chosen = ViewsGrid.SelectedItems.Cast<ViewRenameRow>()
                .Select(row => (Row: row, Name: ProjectViewRenamer.ReplaceText(row.OldName, find, ReplaceBox.Text)))
                .Where(entry => !string.Equals(entry.Name, entry.Row.OldName, StringComparison.Ordinal))
                .ToList();
            if (chosen.Count == 0)
            {
                ShowError(ViewsGrid.SelectedItems.Count == 0
                    ? "Выделите строки, в которых нужно заменить текст."
                    : "В выделенных строках нет имён, которые изменит эта замена.");
                return false;
            }

            var empty = chosen.FirstOrDefault(entry => string.IsNullOrWhiteSpace(entry.Name));
            if (empty.Row != null)
            {
                ShowError($"После замены у вида «{empty.Row.OldName}» получится пустое имя.");
                return false;
            }

            _editingBatch = true;
            try
            {
                foreach (var entry in chosen)
                    entry.Row.NewName = entry.Name;
            }
            finally
            {
                _editingBatch = false;
            }

            _replacementPending = false;
            UpdateCounts();
            StatusText.Text = $"Подставлено новых имён: {chosen.Count}. Для записи в модель нажмите «Применить».";
            return true;
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!CommitEdits()) return;
            if (!string.IsNullOrWhiteSpace(FindBox.Text) &&
                (_replacementPending || !_rows.Any(row => row.HasEdit)) && !FillReplacement())
                return;

            var edits = _rows.Where(row => row.HasEdit)
                .Select(row => new ViewRenameEdit(row.Id, row.OldName, row.NewName.Trim())).ToList();
            if (edits.Count == 0)
            {
                StatusText.Text = "Нет новых имён для применения.";
                return;
            }

            _session.Run(ui => ProjectViewRenamer.Apply(ui.Document, edits), () =>
            {
                var names = edits.ToDictionary(edit => edit.Id, edit => edit.NewName);
                _editingBatch = true;
                try
                {
                    foreach (ViewRenameRow row in _rows)
                    {
                        if (names.TryGetValue(row.Id, out string name))
                            row.Accept(name);
                    }
                }
                finally
                {
                    _editingBatch = false;
                }

                _view.Refresh();
                UpdateCounts();
                StatusText.Text = $"Переименовано видов: {edits.Count}.";
            }, SetBusy, ShowError);
        }

        private bool CommitEdits() => ViewsGrid.CommitEdit(DataGridEditingUnit.Cell, true) &&
            ViewsGrid.CommitEdit(DataGridEditingUnit.Row, true);

        private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateCounts();

        private void Row_Changed(object sender, PropertyChangedEventArgs e)
        {
            if (!_editingBatch) UpdateCounts();
        }

        private void UpdateCounts()
        {
            if (_view == null || CountsText == null) return;
            CountsText.Text = $"Видов: {_view.Count} из {_rows.Count} · Выделено: {ViewsGrid.SelectedItems.Count} · Правок: {_rows.Count(row => row.HasEdit)}";
        }

        private void SetBusy(bool busy)
        {
            WindowContent.IsEnabled = !busy;
            if (busy) StatusText.Text = "Запрос к Revit…";
        }

        private void ShowError(string message) => StatusText.Text = message;
    }
}
