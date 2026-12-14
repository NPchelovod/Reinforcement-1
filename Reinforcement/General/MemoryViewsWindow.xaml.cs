using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using View = Autodesk.Revit.DB.View;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class MemoryViewsWindowCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var app = commandData.Application;
            if (app.ActiveUIDocument == null) return Result.Cancelled;
            try
            {
                RevitModelessWindow.Show(app, session => new MemoryViewsWindow(session, app));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    public partial class MemoryViewsWindow : Window
    {
        private static event Action<View> ActiveViewChanged;

        private readonly RevitModelessWindow _session;
        private MemoryCatalog _catalog;
        private ListCollectionView _history;
        private long _activeView;
        private long? _activeSheet;
        private bool _canSaveView;
        private bool _projectActive;
        private bool _busy;

        internal MemoryViewsWindow(RevitModelessWindow session, UIApplication app)
        {
            _session = session;
            InitializeComponent();
            ReadContext(app.ActiveUIDocument.ActiveView);
            if (_activeSheet.HasValue) Scope.SelectedIndex = 1;
            ActiveViewChanged += OnViewActivated;
            Closed += (sender, args) => ActiveViewChanged -= OnViewActivated;
            Loaded += (sender, args) =>
                Run(ui => MemoryViewService.LoadCatalog(ui.Document), DisplayCatalog);
        }

        internal static void NotifyViewActivated(View view) => ActiveViewChanged?.Invoke(view);

        private void OnViewActivated(View view)
        {
            ReadContext(view);
            if (_projectActive && Scope.SelectedIndex == 1) SelectActiveSheet();
            FilterHistory();
        }

        private void ReadContext(View view)
        {
            _projectActive = view != null && view.Document.Equals(_session.Document);
            _activeView = _projectActive ? view.Id.Value : 0;
            var sheet = _projectActive ? view as ViewSheet : null;
            _activeSheet = sheet?.Id.Value;
            _canSaveView = _projectActive && MemoryViewService.Supports(view);
            ContextText.Text = !_projectActive ? "Активируйте проект, из которого открыто окно."
                : sheet == null ? $"Текущий вид: {view.Name}" : $"Текущий лист: {sheet.SheetNumber} — {sheet.Name}";
            UpdateActions();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e) =>
            Run(ui => MemoryViewService.LoadCatalog(ui.Document), DisplayCatalog);

        private void DisplayCatalog(MemoryCatalog catalog)
        {
            long? selectedSheet = (SheetChoice.SelectedItem as MemorySheetRow)?.Id;
            _catalog = catalog;
            SheetChoice.ItemsSource = catalog.Sheets;
            SheetChoice.SelectedItem = catalog.Sheets.FirstOrDefault(sheet => sheet.Id == selectedSheet);
            if (SheetChoice.SelectedItem == null) SelectActiveSheet();
            var view = new ListCollectionView(catalog.Rows)
            {
                Filter = item => IsShown((MemorySnapshotRow)item)
            };
            view.SortDescriptions.Add(new SortDescription(nameof(MemorySnapshotRow.Date), ListSortDirection.Descending));
            _history = view;
            History.ItemsSource = _history;
            FilterHistory();
        }

        private void SelectActiveSheet()
        {
            if (_catalog == null) return;
            var active = _catalog.Sheets.FirstOrDefault(sheet => sheet.Id == _activeSheet)
                ?? _catalog.Sheets.FirstOrDefault(sheet => sheet.ViewIds.Contains(_activeView));
            if (active != null) SheetChoice.SelectedItem = active;
            else if (SheetChoice.SelectedItem == null) SheetChoice.SelectedIndex = _catalog.Sheets.Length == 0 ? -1 : 0;
        }

        private bool IsShown(MemorySnapshotRow row)
        {
            if (Scope.SelectedIndex == 0 && row.ViewId != _activeView) return false;
            if (Scope.SelectedIndex == 1 && (SheetChoice.SelectedItem as MemorySheetRow)?.ViewIds.Contains(row.ViewId) != true)
                return false;
            string query = Search.Text.Trim();
            return query.Length == 0 || new[] { row.ViewName, row.Sheets, row.Label, row.User }
                .Any(value => value?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        private void Scope_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (SheetChoice == null) return;
            bool isSheet = Scope.SelectedIndex == 1;
            SheetChoice.Visibility = isSheet ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (isSheet) SelectActiveSheet();
            FilterHistory();
        }

        private void Sheet_Changed(object sender, SelectionChangedEventArgs e) => FilterHistory();
        private void Search_Changed(object sender, TextChangedEventArgs e) => FilterHistory();
        private void History_Changed(object sender, SelectionChangedEventArgs e) => UpdateActions();

        private void FilterHistory()
        {
            if (_history != null)
            {
                _history.Refresh();
                SetStatus(_history.Count == 0 ? "Слепков в выбранной области нет." : $"Слепков в списке: {_history.Count}.");
            }
            UpdateActions();
        }

        private void SaveView_Click(object sender, RoutedEventArgs e) => Save(sheetId: null);

        private void SaveSheet_Click(object sender, RoutedEventArgs e)
        {
            long? sheetId = SelectedSheetToSave();
            if (sheetId.HasValue) Save(sheetId);
        }

        private long? SelectedSheetToSave() =>
            (Scope.SelectedIndex == 1 ? (SheetChoice.SelectedItem as MemorySheetRow)?.Id : null) ?? _activeSheet;

        private void Save(long? sheetId)
        {
            string label = SnapshotName.Text;
            Run(ui =>
            {
                var doc = ui.Document;
                View[] views;
                if (sheetId.HasValue)
                {
                    var sheet = doc.GetElement(new ElementId(sheetId.Value)) as ViewSheet;
                    if (sheet == null) throw new InvalidOperationException("Лист больше недоступен.");
                    views = sheet.GetAllPlacedViews().Select(id => doc.GetElement(id) as View)
                        .Where(MemoryViewService.Supports).ToArray();
                }
                else
                {
                    views = new[] { ui.ActiveView }.Where(MemoryViewService.Supports).ToArray();
                }
                if (views.Length == 0) throw new InvalidOperationException("В выбранной области нет графических видов для сохранения.");
                var result = MemoryViewService.SaveViews(doc, views, label);
                return (Result: result, Catalog: MemoryViewService.LoadCatalog(doc));
            }, outcome =>
            {
                DisplayCatalog(outcome.Catalog);
                var result = outcome.Result;
                string error = result.Errors.Length > 0 ? $" Ошибок: {result.Errors.Length}. {result.Errors[0]}" : "";
                SetStatus($"Создано слепков: {result.Saved}. Без изменений: {result.Unchanged}.{error}",
                    result.Errors.Length == 0 ? null : string.Join("\n", result.Errors));
            });
        }

        private void OpenView_Click(object sender, RoutedEventArgs e)
        {
            if (!(History.SelectedItem is MemorySnapshotRow row)) return;
            Run(ui =>
            {
                var view = ui.Document.GetElement(new ElementId(row.ViewId)) as View;
                if (view?.UniqueId != row.ViewUniqueId)
                    throw new InvalidOperationException("Вид больше недоступен. Обновите список.");
                if (ui.ActiveView.Id != view.Id) ui.RequestViewChange(view);
                return view.Name;
            }, name => SetStatus($"Вид: {name}."));
        }

        private void Restore_Click(object sender, RoutedEventArgs e)
        {
            var rows = History.SelectedItems.Cast<MemorySnapshotRow>().ToArray();
            if (rows.Length == 0) return;
            Run(ui => MemoryViewService.RestoreRows(ui.Document, rows), result =>
                SetStatus($"Изменено видов: {result.Views}. Скрыто элементов: {result.Hidden}. " +
                    $"Показано: {result.Unhidden}." + (result.Skipped > 0 ? $" Пропущено: {result.Skipped}." : "")));
        }

        private void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (History.SelectedItems.Count != 1 || !(History.SelectedItem is MemorySnapshotRow row)) return;
            string archiveFolder = _catalog.ArchiveFolder;
            var selectedLabel = SnapshotLabelDialog.Ask(row.ViewName, row.Snapshot.NameDocument, row.Count, this, row.Label);
            if (selectedLabel.IsCancelled || (selectedLabel.Label ?? "") == (row.Label ?? "")) return;

            Run(ui =>
            {
                bool renamed = MemoryViewService.RenameSnapshot(ui.Document, archiveFolder, row, selectedLabel.Label);
                return (Renamed: renamed, Catalog: MemoryViewService.LoadCatalog(ui.Document));
            }, outcome =>
            {
                DisplayCatalog(outcome.Catalog);
                SetStatus(outcome.Renamed ? "Название слепка сохранено." : "Слепок изменён или удалён. Список обновлён.");
            });
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            var rows = History.SelectedItems.Cast<MemorySnapshotRow>().ToArray();
            if (rows.Length == 0) return;
            string archiveFolder = _catalog.ArchiveFolder;
            string prompt = rows.Length == 1
                ? $"Удалить слепок вида «{rows[0].ViewName}» от {rows[0].Date:dd.MM.yyyy HH:mm:ss}?"
                : $"Удалить из архива выбранные слепки ({rows.Length})?";
            if (MessageBox.Show(this, prompt + "\n\nВернуть удалённые слепки нельзя.",
                "Удаление слепков", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;

            Run(ui =>
            {
                var result = MemoryViewService.DeleteRows(ui.Document, archiveFolder, rows);
                return (Result: result, Catalog: MemoryViewService.LoadCatalog(ui.Document));
            }, outcome =>
            {
                DisplayCatalog(outcome.Catalog);
                var result = outcome.Result;
                string missing = result.Missing > 0 ? $" Уже отсутствуют: {result.Missing}." : "";
                string error = result.Errors.Length > 0 ? $" Ошибок: {result.Errors.Length}. {result.Errors[0]}" : "";
                SetStatus($"Удалено слепков: {result.Deleted}.{missing}{error}",
                    result.Errors.Length == 0 ? null : string.Join("\n", result.Errors));
            });
        }

        private void Run<T>(Func<UIDocument, T> work, Action<T> completed) =>
            _session.Run(work, completed, busy => { _busy = busy; UpdateActions(); }, error => SetStatus(error));

        private void SetStatus(string text, string details = null)
        {
            Status.Text = text;
            Status.ToolTip = details;
        }

        private void UpdateActions()
        {
            if (History == null || DeleteButton == null) return;
            bool ready = _projectActive && !_busy;
            SaveViewButton.IsEnabled = ready && _canSaveView;
            SaveSheetButton.IsEnabled = ready && SelectedSheetToSave().HasValue;
            RefreshButton.IsEnabled = ready;
            OpenViewButton.IsEnabled = ready && History.SelectedItems.Count == 1;
            RestoreButton.IsEnabled = ready && History.SelectedItems.Count > 0;
            RenameButton.IsEnabled = ready && History.SelectedItems.Count == 1;
            DeleteButton.IsEnabled = ready && History.SelectedItems.Count > 0;
        }
    }
}
