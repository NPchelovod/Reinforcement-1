using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public partial class PileSettingsWindow2 : Window
    {
        private readonly RevitModelessWindow session;
        private PileAuditReport snapshot;
        internal string RaftId { get; private set; }
        internal bool UseRaft => useRaft.IsChecked == true;
        internal double EdgeDistance { get; private set; }
        internal bool NeedReport { get; private set; }
        internal PileChecks Checks => new PileChecks
        {
            Numbers = checkMarks.IsChecked == true, Symbols = checkUgo.IsChecked == true,
            Spacing = checkSpacing.IsChecked == true, Alignment = checkAxes.IsChecked == true,
            Edge = UseRaft && checkEdge.IsChecked == true, Groups = checkGroups.IsChecked == true
        };
        private static readonly Dictionary<string, string> PreviousNumbers = new Dictionary<string, string>();

        internal bool SelectionOnly => scope.SelectedIndex == 1;
        internal bool Staggered => staggered.IsChecked == true;
        internal int SymbolGrouping => symbolGrouping.SelectedIndex;
        internal double MaxDisplacement { get; private set; }
        internal bool ApplyChanges { get; private set; }
        internal bool UstanNumPile => ustanNumPileCheckBox.IsChecked == true;
        internal bool BoolNumPileIandex => boolNumPileIandex.IsChecked == true;
        internal bool AlternateRows => alternateRowsCheckBox.IsChecked == true;
        internal bool GroupPiles => GroupPilesCheckBox.IsChecked == true;
        internal bool SetNumComment => setNumCommentCheckBox.IsChecked == true;
        internal bool UstanUGO => ustanUGOCheckBox.IsChecked == true;
        internal bool KeepManualSymbols => keepManualSymbolsCheckBox.IsChecked == true;
        internal bool ReloadUGO => reloadUGOCheckBox.IsChecked == true;
        internal bool RotorPiles => rotatePilesCheckBox.IsChecked == true;
        internal bool AdjustPilePositions => adjustPositionsCheckBox.IsChecked == true;
        internal bool AdjustPositionsRound => adjustPositionsRoundCheckBox.IsChecked == true;
        internal bool AdjustPositionsRoundZ => adjustPositionsRoundZCheckBox.IsChecked == true;
        internal bool RecreateAllPiles => recreateAllPilesCheckBox.IsChecked == true;
        internal bool HasChanges => UstanNumPile || SetNumComment || UstanUGO || ReloadUGO
            || RotorPiles || AdjustPilePositions || AdjustPositionsRound || RecreateAllPiles;

        internal string CutoffParameter => UstanUGO || NeedReport && Checks.Symbols ? cutoffParameterTextBox.Text.Trim() : "";
        internal string MarkPrefix => markPrefixTextBox.Text.Trim();
        internal string MarkPostfix => markPostfixTextBox.Text.Trim();
        internal string SortCode => sortCodeTextBox.Text.Trim();
        internal string SortCodeUGO => sortCodeUGOTextBox.Text.Trim();
        internal double SectorStep { get; private set; }
        internal double SectorStepPile { get; private set; }
        internal double SectorStepZ { get; private set; }
        internal double MinDistanceBetweenPiles { get; private set; }
        internal double CoordinateRoundingStep { get; private set; }
        internal int PredelGroup { get; private set; }
        internal int MarkStart { get; private set; }

        internal PileSettingsWindow2(RevitModelessWindow session, UIDocument uiDocument)
        {
            this.session = session;
            InitializeComponent();
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16);
            nameFamilies.Text = "ADSK_Свая_, ЕС_Буронабивная, ЕС_Свая, Свая";
            scope.SelectedIndex = uiDocument.Selection.GetElementIds().Count > 0 ? 1 : 0;
            Fill(diameterTextBox, "300");
            Fill(edgeDistance, "300");
            Fill(maxShiftTextBox, "900");
            Fill(coordinateRoundingTextBox, "25");
            Fill(markStartTextBox, "1");
            Fill(sectorStepTextBox, "1051");
            Fill(sectorStepPileTextBox, "510");
            Fill(sectorStepZTextBox, "10");
            Fill(predelGroupTextBox, "150");
            Fill(sortCodeTextBox, "1403859");
            Fill(sortCodeUGOTextBox, "123");
            Fill(cutoffParameterTextBox, "");
            foreach (var operation in new[] { ustanNumPileCheckBox, ustanUGOCheckBox, adjustPositionsCheckBox,
                adjustPositionsRoundCheckBox, setNumCommentCheckBox, reloadUGOCheckBox, rotatePilesCheckBox,
                recreateAllPilesCheckBox, makeReport, exportOnRun })
            {
                operation.Checked += UpdatePlan;
                operation.Unchecked += UpdatePlan;
            }
            UpdatePlan(null, null);
            RefreshElements(uiDocument);
        }

        private static void Fill(System.Windows.Controls.TextBox field, string initial) =>
            field.Text = PreviousNumbers.TryGetValue(field.Name, out string value) ? value : initial;

        private void UpdatePlan(object sender, RoutedEventArgs e)
        {
            var actions = new List<string>();
            if (RotorPiles) actions.Add("Поворот");
            if (AdjustPositionsRound) actions.Add("Округление");
            if (AdjustPilePositions) actions.Add("Оптимум");
            if (RecreateAllPiles) actions.Add("Пересоздание");
            if (SetNumComment) actions.Add("Комментарии");
            if (UstanUGO) actions.Add("УГО");
            if (UstanNumPile) actions.Add("Нумерация");
            if (ReloadUGO) actions.Add("Обновление УГО");
            if (makeReport.IsChecked == true) actions.Add("Отчёт");
            if (exportOnRun.IsChecked == true) actions.Add("Экспорт");
            planText.Text = actions.Count > 0 ? string.Join(" → ", actions) : "Отметьте операции на одной или нескольких вкладках.";
            okButton.IsEnabled = actions.Count > 0;
        }

        private void ScopeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (nameFamilies == null) return;
            nameFamilies.Visibility = scope.SelectedIndex == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            pilesCountText.Text = "Обновите выбор";
        }

        private void NamesChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (pilesCountText != null) pilesCountText.Text = "Обновите выбор";
        }

        private void DiameterChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (minimumText == null) return;
            minimumText.Text = TryNumber(diameterTextBox.Text, out double d) && d >= 1
                ? $"3 × D = {3 * d:0.###} мм" : "Проверьте D";
        }

        private List<Element> RefreshElements(UIDocument uiDocument)
        {
            Document document = uiDocument.Document;
            var selection = uiDocument.Selection.GetElementIds().Select(document.GetElement)
                .Where(element => element != null).ToList();
            bool expand = scope.SelectedIndex >= 2;
            if (SelectionOnly)
            {
                var selected = selection.Where(IsPointElement).OrderBy(element => element.Id.Value).ToList();
                pilesCountText.Text = $"В выделении · {selected.Count}";
                return selected;
            }

            Autodesk.Revit.DB.View view = uiDocument.ActiveView;
            if (view == null || !FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            {
                pilesCountText.Text = "Откройте вид модели";
                return new List<Element>();
            }

            var instances = new FilteredElementCollector(document, view.Id).OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType().Cast<FamilyInstance>();
            if (expand)
            {
                bool entireFamily = scope.SelectedIndex == 2;
                var keys = new HashSet<ElementId>(selection.OfType<FamilyInstance>()
                    .Select(element => entireFamily ? element.Symbol.Family.Id : element.Symbol.Id));
                instances = instances.Where(element => keys.Contains(entireFamily ? element.Symbol.Family.Id : element.Symbol.Id));
            }
            else
            {
                string[] terms = nameFamilies.Text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(term => term.Trim()).Where(term => term.Length > 0).ToArray();
                var matchByType = new Dictionary<long, bool>();
                instances = instances.Where(element =>
                {
                    long key = element.GetTypeId().Value;
                    if (!matchByType.TryGetValue(key, out bool matches))
                    {
                        string family = element.Symbol.FamilyName;
                        string type = element.Symbol.Name;
                        matches = terms.Any(term => family.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0
                            || type.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
                        matchByType.Add(key, matches);
                    }
                    return matches;
                });
            }
            var found = instances.Where(IsPointElement).OrderBy(element => element.Id.Value).Cast<Element>().ToList();
            pilesCountText.Text = $"На виде · {found.Count}";
            return found;
        }

        private static bool IsPointElement(Element element) => element.Location is LocationPoint;

        private void SetBusy(bool busy) => IsEnabled = !busy;

        private void SeachButton_Click(object sender, RoutedEventArgs e) =>
            session.Run(document => RefreshElements(document), _ => { }, SetBusy);

        private void CheckButton_Click(object sender, RoutedEventArgs e) => Complete(false);
        private void OkButton_Click(object sender, RoutedEventArgs e) => Complete(true);
        private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

        private void PickRaft_Click(object sender, RoutedEventArgs e)
        {
            session.Run(document =>
            {
                try
                {
                    var reference = document.Selection.PickObject(Autodesk.Revit.UI.Selection.ObjectType.Element,
                        new RaftSelection(), "Выберите плиту ростверка. Esc — отменить выбор.");
                    var floor = document.Document.GetElement(reference);
                    RaftSelection.Read(document.Document, floor.UniqueId, 0);
                    RaftId = floor.UniqueId;
                    raftName.Text = $"{floor.Name} · Id {floor.Id.Value}";
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
            }, () => Activate(), SetBusy);
        }

        private void Complete(bool execute)
        {
            bool export = execute && exportOnRun.IsChecked == true;
            bool display = !execute || makeReport.IsChecked == true;
            NeedReport = display || export;
            bool change = execute && HasChanges;
            if (!change && !NeedReport) return;
            try
            {
                ReadSettings(change);
            }
            catch (ArgumentException error)
            {
                MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string path = export ? ExportPath() : null;
            if (export && path == null) return;
            resultText.Text = "";
            savedPath.Text = "";
            session.Run(document =>
            {
                var elements = RefreshElements(document);
                if (elements.Count == 0) throw new InvalidOperationException("Точечные элементы не найдены. Проверьте выбор и активный вид.");
                var command = new NumPiles();
                var report = command.Run(document, this, elements);
                return (Report: report, Summary: report?.Heading ?? command.Summary(elements.Count, null));
            }, result =>
            {
                resultText.Text = result.Summary;
                LoadReport(result.Report);
                if (display) tabs.SelectedItem = reportTab;
                if (export) Export(path);
            }, SetBusy);
        }

        private void LoadReport(PileAuditReport report)
        {
            snapshot = report;
            saveSnapshot.IsEnabled = report != null;
            levelFilter.SelectedIndex = 0;
            searchReport.Clear();
            listMode.SelectedIndex = report != null && report.Issues.Count == 0 ? 1 : 0;
            summary.Text = report == null ? "Отчёт не сформирован." :
                $"{report.Created:HH:mm:ss} · Критично {report.Issues.Count(i => i.Rank == 3)}   " +
                $"Ошибок {report.Issues.Count(i => i.Rank == 2)}   Проверить {report.Issues.Count(i => i.Rank == 1)}";
            exportInfo.Text = report == null ? summary.Text :
                $"Последний отчёт · {report.Created:dd.MM.yyyy HH:mm:ss} · {report.Piles.Count} свай. {report.Scope}";
            FilterChanged(null, null);
        }

        private System.Windows.Controls.DataGrid ActiveGrid =>
            listMode.SelectedIndex == 0 ? issuesGrid : listMode.SelectedIndex == 1 ? pilesGrid : groupsGrid;

        private void FilterChanged(object sender, RoutedEventArgs e)
        {
            if (rowsCount == null) return;
            var grid = ActiveGrid;
            foreach (var table in new[] { issuesGrid, pilesGrid, groupsGrid })
            {
                table.Visibility = table == grid ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                if (snapshot == null) table.ItemsSource = null;
            }
            levelFilter.IsEnabled = grid != groupsGrid;
            if (snapshot == null) { rowsCount.Text = ""; return; }
            int level = levelFilter.SelectedIndex;
            string q = searchReport.Text.Trim();
            bool Matches(string text) => text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            bool Rank(int rank) => level <= 0 || rank == 4 - level;
            if (grid == issuesGrid)
                grid.ItemsSource = snapshot.Issues.Where(i => Rank(i.Rank) &&
                    Matches($"{i.Check} {i.Positions} {i.Ids} {i.Description}")).ToList();
            else if (grid == pilesGrid)
                grid.ItemsSource = snapshot.Piles.Where(p => Rank(p.Rank) &&
                    Matches($"{p.Mark} {p.Id} {p.Type} {p.Ugo} {p.Notes}")).ToList();
            else
                grid.ItemsSource = snapshot.Groups.Where(g => Matches($"{g.Positions} {g.Type} {g.Ugo} {g.Cutoff}")).ToList();
            rowsCount.Text = $"Строк · {grid.Items.Count}   Ctrl / Shift — несколько строк";
        }

        private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (System.Windows.Controls.ItemsControl.ContainerFromElement(ActiveGrid, e.OriginalSource as DependencyObject)
                is System.Windows.Controls.DataGridRow) SelectRows(true);
        }

        private void SelectRows_Click(object sender, RoutedEventArgs e) => SelectRows(false);
        private void ShowRows_Click(object sender, RoutedEventArgs e) => SelectRows(true);
        private void SelectRows(bool zoom)
        {
            var ids = ActiveGrid.SelectedItems.Cast<object>().SelectMany(row => row is PileIssue issue
                ? issue.ElementIds : row is PileSummaryRow group ? group.ElementIds : new[] { ((PileRecord)row).ElementId })
                .Distinct().ToList();
            if (ids.Count == 0) { rowsCount.Text = "Выберите строки в списке."; return; }
            session.Run(document =>
            {
                var found = ids.Select(id => new ElementId(id)).Where(id => document.Document.GetElement(id) != null).ToList();
                if (found.Count == 0) throw new InvalidOperationException("Элементы удалены. Обновите отчёт.");
                document.Selection.SetElementIds(found);
                if (zoom) document.ShowElements(found);
                return found.Count;
            }, count =>
            {
                rowsCount.Text = $"Выделено в Revit · {count} из {ids.Count}";
                if (scope.SelectedIndex != 0) pilesCountText.Text = "Выделение изменилось";
            }, SetBusy);
        }

        private void ToExport_Click(object sender, RoutedEventArgs e) => tabs.SelectedItem = exportTab;

        private string ExportPath()
        {
            var options = new[] { "HTML (*.html)|*.html", "CSV (*.csv)|*.csv", "Текст (*.txt)|*.txt" };
            var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "Свайное поле",
                Filter = options[exportFormat.SelectedIndex], AddExtension = true };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        private void SaveSnapshot_Click(object sender, RoutedEventArgs e)
        {
            if (snapshot == null) return;
            string path = ExportPath();
            if (path != null) Export(path);
        }

        private void Export(string path)
        {
            try
            {
                PileReportExport.Save(snapshot, path, exportFormat.SelectedIndex, colorMode.SelectedIndex, showLabels.IsChecked == true);
                savedPath.Text = "Сохранено · " + path;
                resultText.Text = snapshot.Heading + "    Файл · " + System.IO.Path.GetFileName(path);
            }
            catch (Exception error)
            {
                MessageBox.Show(this, "Отчёт доступен для повторного экспорта. " + error.Message,
                    "Не удалось сохранить файл", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ReadSettings(bool apply)
        {
            ApplyChanges = apply;
            bool numbering = apply && UstanNumPile;
            bool symbols = apply && UstanUGO;
            bool optimize = apply && AdjustPilePositions;
            bool needsRaft = UseRaft && (optimize || NeedReport);
            if (needsRaft && string.IsNullOrEmpty(RaftId))
                throw new ArgumentException("Выберите плиту на вкладке «Оптимум» или снимите галочку «Учитывать ростверк».");
            EdgeDistance = needsRaft ? ReadDouble(edgeDistance, "От края до оси сваи", 0) : 0;
            SectorStepZ = NeedReport || numbering || symbols || SetNumComment
                ? ReadDouble(sectorStepZTextBox, "Группировка Z", 1) : 10;
            SectorStep = numbering && GroupPiles ? ReadDouble(sectorStepTextBox, "Шаг группировки", 1) : 1051;
            SectorStepPile = numbering ? ReadDouble(sectorStepPileTextBox, "Шаг рядов", 1) : 510;
            PredelGroup = numbering && GroupPiles ? ReadInteger(predelGroupTextBox, "Лимит свай в кусте", 0) : 0;
            MarkStart = numbering ? ReadInteger(markStartTextBox, "Первый номер", 1) : 1;
            if (numbering)
            {
                ValidateCode(SortCode, "0123456789", "Код сортировки свай");
                if (SortCode.Contains('5') && SortCode.Contains('6'))
                    throw new ArgumentException("В коде сортировки свай выберите одно направление рядов, 5 или 6.");
            }
            if (symbols)
            {
                ValidateCode(SortCodeUGO, "1234", "Код сортировки УГО");
                if (SortCodeUGO.Contains('3') && SortCodeUGO.Contains('4'))
                    throw new ArgumentException("В коде УГО выберите одно направление сортировки по Z.");
            }
            CoordinateRoundingStep = apply && AdjustPositionsRound
                ? ReadDouble(coordinateRoundingTextBox, "Шаг округления", 1) : 0;
            bool readDiameter = optimize || NeedReport && (Checks.Spacing || Checks.Alignment);
            double diameter = readDiameter ? ReadDouble(diameterTextBox, "Диаметр / сторона D", 1)
                : TryNumber(diameterTextBox.Text, out double d) && d >= 1 ? d : 300;
            MinDistanceBetweenPiles = 3 * diameter;
            MaxDisplacement = optimize ? ReadDouble(maxShiftTextBox, "Максимальный сдвиг", 1) : 0;

            if (readDiameter) Remember(diameterTextBox);
            if (needsRaft) Remember(edgeDistance);
            if (optimize) Remember(maxShiftTextBox);
            if (apply && AdjustPositionsRound) Remember(coordinateRoundingTextBox);
            if (!apply || numbering || symbols || SetNumComment) Remember(sectorStepZTextBox);
            if (numbering) Remember(markStartTextBox, sortCodeTextBox, sectorStepPileTextBox);
            if (numbering && GroupPiles) Remember(sectorStepTextBox, predelGroupTextBox);
            if (symbols) Remember(cutoffParameterTextBox, sortCodeUGOTextBox);
        }

        private static void Remember(params System.Windows.Controls.TextBox[] fields)
        {
            foreach (var field in fields) PreviousNumbers[field.Name] = field.Text;
        }

        private static bool TryNumber(string text, out double number) =>
            double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
            && !double.IsNaN(number) && !double.IsInfinity(number) && number <= 1e7;

        private static double ReadDouble(System.Windows.Controls.TextBox field, string label, double min)
        {
            if (!TryNumber(field.Text, out double number) || number < min)
                throw new ArgumentException($"«{label}» — введите число от {min} до 10 000 000.");
            return number;
        }

        private static int ReadInteger(System.Windows.Controls.TextBox field, string label, int min)
        {
            if (!int.TryParse(field.Text, out int number) || number < min)
                throw new ArgumentException($"«{label}» — введите целое число не меньше {min}.");
            return number;
        }

        private static void ValidateCode(string code, string allowed, string label)
        {
            if (code.Any(digit => !allowed.Contains(digit)) || code.Distinct().Count() != code.Length)
                throw new ArgumentException($"«{label}» — введите цифры {allowed} без повторов.");
        }
    }
}
