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
        private readonly UIDocument uiDocument;
        private static readonly Dictionary<string, string> PreviousNumbers = new Dictionary<string, string>();

        internal List<Element> FoundElements { get; private set; }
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

        internal string CutoffParameter => cutoffParameterTextBox.Text.Trim();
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

        internal PileSettingsWindow2(UIDocument uiDocument)
        {
            this.uiDocument = uiDocument;
            InitializeComponent();
            nameFamilies.Text = "ADSK_Свая_, ЕС_Буронабивная, ЕС_Свая, Свая";
            useSelectionCheckBox.IsChecked = uiDocument.Selection.GetElementIds().Count > 0;
            getFamilyNotType.IsChecked = true;
            ustanNumPileCheckBox.IsChecked = true;
            GroupPilesCheckBox.IsChecked = true;
            boolNumPileIandex.IsChecked = true;
            alternateRowsCheckBox.IsChecked = true;
            keepManualSymbolsCheckBox.IsChecked = true;
            Fill(minDistanceTextBox, "900");
            Fill(coordinateRoundingTextBox, "25");
            Fill(markStartTextBox, "1");
            Fill(sectorStepTextBox, "1051");
            Fill(sectorStepPileTextBox, "510");
            Fill(sectorStepZTextBox, "10");
            Fill(predelGroupTextBox, "150");
            Fill(sortCodeTextBox, "1403859");
            Fill(sortCodeUGOTextBox, "123");
            Fill(cutoffParameterTextBox, "");
            RefreshElements();
        }

        private static void Fill(System.Windows.Controls.TextBox field, string initial) =>
            field.Text = PreviousNumbers.TryGetValue(field.Name, out string value) ? value : initial;

        private void RefreshElements()
        {
            Document document = uiDocument.Document;
            var selection = uiDocument.Selection.GetElementIds().Select(document.GetElement)
                .Where(element => element != null).ToList();
            bool expand = getOneFamilyName.IsChecked == true;
            bool onlySelection = !expand && useSelectionCheckBox.IsChecked == true;
            if (onlySelection)
            {
                FoundElements = selection.Where(IsPointElement).OrderBy(element => element.Id.Value).ToList();
                pilesCountText.Text = $"Выделение · {FoundElements.Count} элементов";
                return;
            }

            Autodesk.Revit.DB.View view = uiDocument.ActiveView;
            if (view == null || !FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            {
                FoundElements = new List<Element>();
                pilesCountText.Text = "На текущем виде поиск недоступен. Выберите вид модели.";
                return;
            }

            var instances = new FilteredElementCollector(document, view.Id).OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType().Cast<FamilyInstance>();
            if (expand)
            {
                bool entireFamily = getFamilyNotType.IsChecked == true;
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
            FoundElements = instances.Where(IsPointElement).OrderBy(element => element.Id.Value).Cast<Element>().ToList();
            pilesCountText.Text = expand
                ? $"Типы или семейства выделенных элементов на виде · {FoundElements.Count}"
                : $"По именам на виде · {FoundElements.Count} элементов";
        }

        private static bool IsPointElement(Element element) => element.Location is LocationPoint;

        private void SeachButton_Click(object sender, RoutedEventArgs e) => RefreshElements();
        private void CheckButton_Click(object sender, RoutedEventArgs e) => Complete(false);
        private void OkButton_Click(object sender, RoutedEventArgs e) => Complete(true);
        private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        private void Complete(bool apply)
        {
            RefreshElements();
            if (FoundElements.Count == 0)
            {
                MessageBox.Show(this, "Сваи и другие точечные элементы не найдены.", "Нумерация свай",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                MinDistanceBetweenPiles = ReadDouble(minDistanceTextBox, "Минимальная дистанция", 0);
                SectorStep = ReadDouble(sectorStepTextBox, "Шаг группировки", 1);
                SectorStepPile = ReadDouble(sectorStepPileTextBox, "Шаг рядов", 1);
                SectorStepZ = ReadDouble(sectorStepZTextBox, "Шаг по Z", 1);
                if (apply)
                {
                    CoordinateRoundingStep = AdjustPositionsRound ? ReadDouble(coordinateRoundingTextBox, "Шаг округления", 1) : 25;
                    PredelGroup = UstanNumPile && GroupPiles ? ReadInteger(predelGroupTextBox, "Лимит свай в кусте", 0) : 0;
                    MarkStart = UstanNumPile ? ReadInteger(markStartTextBox, "Начальный номер", 1) : 1;
                    if (UstanNumPile || SetNumComment || UstanUGO)
                        ValidateCode(SortCode, "0123456789", "Код сортировки свай");
                    if (UstanUGO)
                    {
                        ValidateCode(SortCodeUGO, "1234", "Код сортировки УГО");
                        if (SortCodeUGO.Contains('3') && SortCodeUGO.Contains('4'))
                            throw new ArgumentException("В коде УГО выберите одно направление сортировки по Z.");
                    }
                    if (UstanNumPile && SortCode.Contains('5') && SortCode.Contains('6'))
                        throw new ArgumentException("В коде сортировки свай выберите одно направление рядов, 5 или 6.");
                }
            }
            catch (ArgumentException error)
            {
                MessageBox.Show(this, error.Message, "Нумерация свай", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            foreach (var field in new[] { minDistanceTextBox, sectorStepTextBox, sectorStepPileTextBox, sectorStepZTextBox, cutoffParameterTextBox })
                PreviousNumbers[field.Name] = field.Text;
            if (apply)
            {
                foreach (var field in new[] { coordinateRoundingTextBox, predelGroupTextBox, markStartTextBox,
                    sortCodeTextBox, sortCodeUGOTextBox })
                    PreviousNumbers[field.Name] = field.Text;
            }
            ApplyChanges = apply;
            DialogResult = true;
        }

        private static double ReadDouble(System.Windows.Controls.TextBox field, string label, double min)
        {
            string value = field.Text.Trim();
            bool parsed = double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out double number)
                || double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
            if (!parsed || double.IsNaN(number) || double.IsInfinity(number) || number < min)
                throw new ArgumentException($"«{label}» — введите число не меньше {min}.");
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
