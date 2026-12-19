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
        private List<ViewRenameEdit> _lastApplied;
        private bool _loaded;
        private bool _replacementPending;
        private bool _editingBatch;
        private bool _showingSimilar;

        internal RenameProjectViewsWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            _view = new ListCollectionView(_rows);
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
                var drafts = _rows.Where(row => row.HasEdit).ToDictionary(row => row.Key);
                int discarded = drafts.Values.Sum(row =>
                    (row.HasNameEdit ? 1 : 0) + (row.HasNumberEdit ? 1 : 0) + (row.HasTitleEdit ? 1 : 0));
                foreach (ViewRenameRow row in _rows)
                    row.PropertyChanged -= Row_Changed;
                _rows.Clear();

                foreach (ViewRenameRow row in rows)
                {
                    if (drafts.TryGetValue(row.Key, out ViewRenameRow previous))
                    {
                        if (previous.HasNameEdit && previous.OldName == row.OldName)
                        {
                            row.NewName = previous.NewName;
                            discarded--;
                        }
                        if (previous.HasNumberEdit && row.CanEditNumber && previous.OldDetailNumber == row.OldDetailNumber)
                        {
                            row.NewDetailNumber = previous.NewDetailNumber;
                            discarded--;
                        }
                        if (previous.HasTitleEdit && row.CanEditTitle && previous.OldSheetTitle == row.OldSheetTitle)
                        {
                            row.NewSheetTitle = previous.NewSheetTitle;
                            discarded--;
                        }
                    }
                    row.PropertyChanged += Row_Changed;
                    _rows.Add(row);
                }

                RefreshFilter();
                _loaded = true;
                StatusText.Text = discarded == 0
                    ? "Список обновлён."
                    : $"Список обновлён. Сброшено устаревших правок: {discarded}.";
            }, SetBusy, ShowError);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

        private void Search_Changed(object sender, TextChangedEventArgs e)
        {
            if (_view != null && CommitEdits()) RefreshFilter();
        }

        private void RefreshFilter()
        {
            string search = SearchBox.Text.Trim();
            string section = SectionBox.Text.Trim();
            string author = AuthorBox.Text.Trim();
            var candidates = _rows.Where(row => ContainsText(row.ProjectSection, section) &&
                ContainsText(row.SheetAuthor, author)).ToList();
            var matches = new HashSet<ViewRenameRow>(candidates.Where(row => ContainsText(row.OldName, search)));
            _showingSimilar = false;
            if (matches.Count == 0 && search.Length >= 2)
            {
                string query = search.ToLowerInvariant();
                int maxDistance = Math.Min(3, Math.Max(1, query.Length / 4));
                var distances = new int[query.Length + 1];
                foreach (ViewRenameRow row in candidates)
                {
                    row.SearchDistance = StringSimilarity.SubstringLevenshteinDistance(
                        row.OldName.ToLowerInvariant(), query, distances);
                    if (row.SearchDistance <= maxDistance)
                        matches.Add(row);
                }
                _showingSimilar = matches.Count > 0;
            }

            using (_view.DeferRefresh())
            {
                if (_view.SortDescriptions.Count > 0 &&
                    _view.SortDescriptions[0].PropertyName == nameof(ViewRenameRow.SearchDistance))
                    _view.SortDescriptions.RemoveAt(0);
                if (_showingSimilar)
                    _view.SortDescriptions.Insert(0, new SortDescription(nameof(ViewRenameRow.SearchDistance), ListSortDirection.Ascending));
                _view.Filter = value => matches.Contains((ViewRenameRow)value);
            }
            UpdateCounts();
        }

        private static bool ContainsText(string value, string search) => search.Length == 0 ||
            value.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

        private void Replacement_Changed(object sender, RoutedEventArgs e)
        {
            _replacementPending = true;
        }

        private void ReplacementOccurrence_Checked(object sender, RoutedEventArgs e)
        {
            CheckBox other = sender == ReplaceFirstBox ? ReplaceLastBox : ReplaceFirstBox;
            if (other != null) other.IsChecked = false;
            _replacementPending = true;
        }

        private void Preview_Click(object sender, RoutedEventArgs e)
        {
            if (CommitEdits()) FillReplacement();
        }

        private bool FillReplacement()
        {
            string find = FindBox.Text.Trim();
            if (find.Length == 0)
            {
                ShowError("Введите фрагмент старого имени в поле «Заменить фрагмент».");
                return false;
            }

            string replacement = ReplaceBox.Text.Trim();
            bool discardStart = DiscardStartBox.IsChecked == true;
            bool discardEnd = DiscardEndBox.IsChecked == true;
            NameFragmentOccurrence occurrence = NameFragmentOccurrence.All;
            if (ReplaceFirstBox.IsChecked == true)
                occurrence = NameFragmentOccurrence.First;
            else if (ReplaceLastBox.IsChecked == true)
                occurrence = NameFragmentOccurrence.Last;

            var chosen = ViewsGrid.SelectedItems.Cast<ViewRenameRow>()
                .Select(row => (Row: row, Name: ProjectViewRenamer.ReplaceNameFragment(row.OldName, find, replacement,
                    discardStart, discardEnd, occurrence).Trim()))
                .Where(edit => !string.Equals(edit.Row.OldName.Trim(), edit.Name, StringComparison.Ordinal))
                .ToList();
            if (chosen.Count == 0)
            {
                ShowError(ViewsGrid.SelectedItems.Count == 0
                    ? "Выделите строки, в которых нужно заменить имя."
                    : "В выделенных строках нет имён, которые изменит эта замена.");
                return false;
            }

            var empty = chosen.FirstOrDefault(edit => edit.Name.Length == 0);
            if (empty.Row != null)
            {
                ShowError($"После замены имя вида «{empty.Row.OldName}» станет пустым.");
                return false;
            }

            _editingBatch = true;
            try
            {
                foreach (var edit in chosen)
                    edit.Row.NewName = edit.Name;
            }
            finally
            {
                _editingBatch = false;
            }

            _replacementPending = false;
            UpdateCounts();
            StatusText.Text = $"Подставлено в строках: {chosen.Count}. Для записи в модель нажмите «Применить».";
            return true;
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!CommitEdits()) return;
            if (_replacementPending && !string.IsNullOrWhiteSpace(FindBox.Text) && !FillReplacement())
                return;

            var edits = _rows.Where(row => row.HasEdit).Select(row => new ViewRenameEdit(row)).ToList();
            if (edits.Count == 0)
            {
                StatusText.Text = "Нет правок для применения.";
                return;
            }

            WriteEdits(edits, false);
        }

        private void Rollback_Click(object sender, RoutedEventArgs e)
        {
            if (!CommitEdits()) return;

            if (_rows.Any(row => row.HasDraft))
            {
                _editingBatch = true;
                try
                {
                    foreach (ViewRenameRow row in _rows)
                        row.ResetDraft();
                }
                finally
                {
                    _editingBatch = false;
                }

                _replacementPending = false;
                RefreshFilter();
                StatusText.Text = "Черновики сброшены. В таблице текущие значения из проекта.";
                return;
            }

            if (_lastApplied != null)
                WriteEdits(_lastApplied.Select(edit => edit.Reverse()).ToList(), true);
        }

        private void WriteEdits(List<ViewRenameEdit> edits, bool isRollback)
        {
            _session.Run(ui => ProjectViewRenamer.Apply(ui.Document, edits, isRollback), () =>
            {
                _lastApplied = isRollback ? null : edits;
                _replacementPending = false;
                var names = edits.Where(edit => edit.NewName != null)
                    .GroupBy(edit => edit.Id).ToDictionary(group => group.Key, group => group.First().NewName);
                var numbers = edits.Where(edit => edit.NewDetailNumber != null)
                    .ToDictionary(edit => edit.ViewportId.Value, edit => edit.NewDetailNumber);
                var titles = edits.Where(edit => edit.NewSheetTitle != null)
                    .GroupBy(edit => edit.Id).ToDictionary(group => group.Key, group => group.First().NewSheetTitle);
                _editingBatch = true;
                try
                {
                    foreach (ViewRenameRow row in _rows)
                    {
                        if (names.TryGetValue(row.Id, out string name))
                            row.AcceptName(name);
                        if (row.ViewportId.HasValue && numbers.TryGetValue(row.ViewportId.Value, out string number))
                            row.AcceptNumber(number);
                        if (titles.TryGetValue(row.Id, out string title))
                            row.AcceptTitle(title);
                    }
                }
                finally
                {
                    _editingBatch = false;
                }

                RefreshFilter();
                StatusText.Text = isRollback
                    ? "Последнее применение отменено. В проект возвращены прежние значения."
                    : $"Изменено имён: {names.Count}, номеров: {numbers.Count}, заголовков: {titles.Count}.";
            }, SetBusy, ShowError);
        }

        private void OpenView_Click(object sender, RoutedEventArgs e) => Open(false);

        private void OpenSheet_Click(object sender, RoutedEventArgs e) => Open(true);

        private void Open(bool openSheet)
        {
            if (!CommitEdits() || ViewsGrid.SelectedItems.Count != 1 || !(ViewsGrid.SelectedItem is ViewRenameRow row))
                return;

            long? id = openSheet ? row.SheetId : row.Id;
            if (!id.HasValue) return;
            _session.Run(ui => ProjectViewRenamer.Open(ui, id.Value, openSheet),
                () => StatusText.Text = openSheet
                    ? $"Открытие листа «{row.SheetNumber}»."
                    : $"Открытие вида «{row.OldName}».", SetBusy, ShowError);
        }

        private void ViewsGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
        {
            if (e.Row.Item is ViewRenameRow row &&
                ((e.Column == NewNumberColumn && !row.CanEditNumber) || (e.Column == NewTitleColumn && !row.CanEditTitle)))
                e.Cancel = true;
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
            int selected = ViewsGrid.SelectedItems.Count;
            string similar = _showingSimilar ? " · Похожие имена" : string.Empty;
            CountsText.Text = $"Строк: {_view.Count} из {_rows.Count} · Выделено: {selected} · Правок: {_rows.Count(row => row.HasEdit)}{similar}";
            RollbackButton.IsEnabled = _lastApplied != null || _rows.Any(row => row.HasDraft);
            OpenViewButton.IsEnabled = selected == 1;
            OpenSheetButton.IsEnabled = selected == 1 && (ViewsGrid.SelectedItem as ViewRenameRow)?.SheetId != null;
        }

        private void SetBusy(bool busy)
        {
            WindowContent.IsEnabled = !busy;
            if (busy) StatusText.Text = "Запрос к Revit…";
        }

        private void ShowError(string message) => StatusText.Text = message;
    }
}

