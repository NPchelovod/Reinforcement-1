using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using static Reinforcement.ElementViewNavigation;

namespace Reinforcement
{
    /// <summary>
    /// Нумерация марок элементов арматуры: немодальное окно, фильтр по
    /// «◦ Раздел» и «◦ Марка конструкции», таблица марок элементов и их
    /// параметров, переименование и применение в проекте.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ArmMarksRename : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null || uidoc.Document == null)
                return Result.Cancelled;

            ArmMarksSession session =
                ArmMarksSession.Get(uidoc.Document);

            session.OpenWindow(commandData.Application.MainWindowHandle);
            return Result.Succeeded;
        }
    }

    /// <summary>Строка таблицы: марка элемента + набор параметров + количество.</summary>
    public sealed class ArmMarkRow : INotifyPropertyChanged
    {
        private string _newMark;
        public string ElementMark { get; set; }
        public string ElementMarkText => string.IsNullOrEmpty(ElementMark) ? "Без марки" : ElementMark;
        public ArmMarkSortKey MarkSortKey => new ArmMarkSortKey(ElementMark);
        public ArmMarkSortKey NewMarkSortKey => new ArmMarkSortKey(NewMark);
        internal ElementId UnmarkedTypeId { get; set; }
        public string NewMark
        {
            get => _newMark;
            set
            {
                if (string.Equals(_newMark, value, StringComparison.Ordinal)) return;

                _newMark = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewMark)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewMarkSortKey)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public int Count { get; set; }
        public string ViewName { get; set; }
        public string SheetText => string.Join(", ", SheetNumbers.OrderBy(number => new ArmMarkSortKey(number)));
        internal HashSet<string> SheetNumbers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal bool HasZeroQuantity { get; set; }
        internal bool IncludedInSpecification { get; set; }
        internal ElementId ViewId { get; set; }
        internal ElementId ViewElementId { get; set; }
        internal bool HasOwnerView { get; set; }

        public string ElementType { get; set; }
        public ArmMarkMeasure Length { get; set; }
        public ArmMarkMeasure RodLength { get; set; }
        public ArmMarkMeasure H1 { get; set; }
        public ArmMarkMeasure H2 { get; set; }
        public ArmMarkMeasure W { get; set; }
        public ArmMarkMeasure TotalLength { get; set; }
        public ArmMarkMeasure MaxDimension { get; set; }
        public ArmMarkMeasure ConstructionCount { get; set; }
        public ArmMarkMeasure Diameter { get; set; }

        internal Dictionary<ElementId, List<ElementId>> TypeMarkIds { get; } = new Dictionary<ElementId, List<ElementId>>();
        internal List<ElementId> InstanceMarkIds { get; } = new List<ElementId>();
        internal List<ElementId> ElementIds { get; } = new List<ElementId>();

    }

    public readonly struct ArmMarkSortKey : IComparable
    {
        private readonly string _mark;

        public ArmMarkSortKey(string mark)
        {
            _mark = mark;
        }

        public int CompareTo(object obj)
        {
            if (obj == null) return 1;
            if (!(obj is ArmMarkSortKey other)) throw new ArgumentException(nameof(obj));

            string first = _mark ?? string.Empty;
            string second = other._mark ?? string.Empty;
            int i = 0;
            int j = 0;
            while (i < first.Length && j < second.Length)
            {
                if (IsDigit(first[i]) && IsDigit(second[j]))
                {
                    int firstEnd = EndOfNumber(first, i);
                    int secondEnd = EndOfNumber(second, j);
                    while (i < firstEnd && first[i] == '0') i++;
                    while (j < secondEnd && second[j] == '0') j++;

                    int count = firstEnd - i;
                    int comparison = count.CompareTo(secondEnd - j);
                    if (comparison != 0) return comparison;
                    comparison = string.CompareOrdinal(first, i, second, j, count);
                    if (comparison != 0) return comparison;

                    i = firstEnd;
                    j = secondEnd;
                }
                else
                {
                    int comparison = char.ToUpperInvariant(first[i++]).CompareTo(char.ToUpperInvariant(second[j++]));
                    if (comparison != 0) return comparison;
                }
            }

            return (first.Length - i).CompareTo(second.Length - j);
        }

        private static bool IsDigit(char value) => value >= '0' && value <= '9';

        private static int EndOfNumber(string value, int start)
        {
            while (start < value.Length && IsDigit(value[start])) start++;
            return start;
        }
    }

    public readonly struct ArmMarkMeasure
    {
        public ArmMarkMeasure(double? value) : this(value, value) { }

        internal ArmMarkMeasure(double? min, double? max)
        {
            Min = min;
            Max = max;
        }

        public double? Min { get; }
        public double? Max { get; }
        public string Text => Min != Max ? Format(Min) + "–" + Format(Max) : Format(Min);

        private static string Format(double? value) =>
            value?.ToString("0.###", CultureInfo.CurrentCulture) ?? string.Empty;
    }

    internal sealed class ArmMarkGroup
    {
        private readonly List<ArmMarkRow> _members;
        private string _savedMark;

        public ArmMarkRow DisplayRow { get; }

        private ArmMarkGroup(List<ArmMarkRow> members, bool collapseByMark)
        {
            _members = members;
            ArmMarkRow first = members[0];
            if (members.Count == 1)
            {
                DisplayRow = first;
                return;
            }

            bool useMostFrequent = collapseByMark && !string.IsNullOrEmpty(first.ElementMark);
            ArmMarkRow viewRow = members.Where(row => row.ViewId != null)
                .OrderByDescending(row => row.HasOwnerView)
                .ThenBy(row => row.ViewId.Value)
                .ThenBy(row => row.ViewElementId.Value)
                .FirstOrDefault();

            DisplayRow = new ArmMarkRow
            {
                ElementMark = first.ElementMark,
                Count = members.Sum(row => row.Count),
                ElementType = string.Join(" / ", members.Select(row => row.ElementType)
                    .Where(type => !string.IsNullOrEmpty(type)).Distinct(StringComparer.OrdinalIgnoreCase)),
                Length = Range(row => row.Length),
                RodLength = Range(row => row.RodLength),
                H1 = Range(row => row.H1),
                H2 = Range(row => row.H2),
                W = Range(row => row.W),
                TotalLength = useMostFrequent ? MostFrequent(row => row.TotalLength) : Range(row => row.TotalLength),
                MaxDimension = useMostFrequent ? MostFrequent(row => row.MaxDimension) : Range(row => row.MaxDimension),
                ConstructionCount = Range(row => row.ConstructionCount),
                Diameter = Range(row => row.Diameter),
                ViewName = viewRow?.ViewName,
                ViewId = viewRow?.ViewId,
                ViewElementId = viewRow?.ViewElementId,
                HasOwnerView = viewRow?.HasOwnerView ?? false
            };
            foreach (ArmMarkRow member in members)
            {
                DisplayRow.ElementIds.AddRange(member.ElementIds);
                DisplayRow.SheetNumbers.UnionWith(member.SheetNumbers);
            }

            RefreshDraftFromMembers();
        }

        private ArmMarkMeasure Range(Func<ArmMarkRow, ArmMarkMeasure> select) =>
            new ArmMarkMeasure(_members.Min(row => select(row).Min), _members.Max(row => select(row).Max));

        private ArmMarkMeasure MostFrequent(Func<ArmMarkRow, ArmMarkMeasure> select)
        {
            double? value = _members.Where(row => select(row).Min.HasValue)
                .GroupBy(row => select(row).Min)
                .OrderByDescending(group => group.Select(row => (row.ElementMark, row.ElementType, row.Length.Min,
                    row.RodLength.Min, row.H1.Min, row.H2.Min, row.W.Min, row.ConstructionCount.Min, row.Diameter.Min))
                    .Distinct().Count())
                .ThenByDescending(group => group.Sum(row => row.Count))
                .ThenBy(group => group.Key)
                .Select(group => group.Key)
                .FirstOrDefault();

            return new ArmMarkMeasure(value);
        }

        public static List<ArmMarkGroup> Create(
            IEnumerable<ArmMarkRow> rows, bool collapseMinor, bool mergeMissing, bool collapseByMark)
        {
            return rows.GroupBy(row => row.ElementMark, StringComparer.OrdinalIgnoreCase)
                .SelectMany(mark => string.IsNullOrEmpty(mark.Key)
                    ? mark.GroupBy(row => row.UnmarkedTypeId)
                        .SelectMany(type => GroupSizes(type, collapseMinor, mergeMissing))
                    : collapseByMark ? new[] { mark.ToList() } : GroupSizes(mark, collapseMinor, mergeMissing))
                .Select(members => new ArmMarkGroup(members, collapseByMark))
                .OrderBy(group => group.DisplayRow.MarkSortKey)
                .ThenBy(group => group.DisplayRow.Length.Min ?? double.MaxValue)
                .ToList();
        }

        private static IEnumerable<List<ArmMarkRow>> GroupSizes(
            IEnumerable<ArmMarkRow> rows, bool collapseMinor, bool mergeMissing)
        {
            return rows.GroupBy(row => row.ElementType, StringComparer.OrdinalIgnoreCase)
                .SelectMany(type => GroupType(type, collapseMinor, mergeMissing));
        }

        private static IEnumerable<List<ArmMarkRow>> GroupType(
            IEnumerable<ArmMarkRow> rows, bool collapseMinor, bool mergeMissing)
        {
            var exact = rows.GroupBy(row => (
                Length: collapseMinor ? null : row.Length.Min,
                ConstructionCount: collapseMinor ? null : row.ConstructionCount.Min,
                Rod: row.RodLength.Min, H1: row.H1.Min, H2: row.H2.Min, W: row.W.Min,
                Total: row.TotalLength.Min, Diameter: row.Diameter.Min));
            if (!mergeMissing) return exact.Select(group => group.ToList());

            var profiles = exact.Select(group => (
                Members: group.ToList(),
                Sizes: new[] { group.Key.Length, group.Key.ConstructionCount,
                    group.Key.Rod == group.Key.Total ? null : group.Key.Rod,
                    group.Key.H1, group.Key.H2, group.Key.W, group.Key.Total, group.Key.Diameter }))
                .Select(profile => (profile.Members, profile.Sizes, Known: profile.Sizes.Count(size => size.HasValue)))
                .OrderByDescending(profile => profile.Known);
            var groups = new List<(List<ArmMarkRow> Members, double?[] Sizes, int Known)>();
            foreach (var profile in profiles)
            {
                // Заполненный размер должен совпасть. Пустая строка не связывает разные размеры.
                var matches = groups.TakeWhile(group => group.Known >= profile.Known)
                    .Where(group => ContainsSizes(group.Sizes, profile.Sizes)).Take(2).ToList();
                if (matches.Count == 1)
                    matches[0].Members.AddRange(profile.Members);
                else
                    groups.Add(profile);
            }

            return groups.Select(group => group.Members);
        }

        private static bool ContainsSizes(double?[] candidate, double?[] sizes)
        {
            for (int i = 0; i < sizes.Length; i++)
            {
                if (sizes[i].HasValue && sizes[i] != candidate[i]) return false;
            }

            return true;
        }

        internal void SetNumberedDraft(string newMark, HashSet<ArmMarkRow> numberedRows)
        {
            DisplayRow.NewMark = newMark;
            CopyDraftToMembers();
            numberedRows.UnionWith(_members);
        }

        internal void RefreshDraftFromMembers()
        {
            if (_members.Count == 1) return;

            // Разные черновики сохраняются в исходных строках до ввода общей марки.
            string first = _members[0].NewMark;
            _savedMark = _members.All(row => string.Equals(row.NewMark, first, StringComparison.OrdinalIgnoreCase))
                ? first
                : string.Empty;
            DisplayRow.NewMark = _savedMark;
        }

        public void CopyDraftToMembers()
        {
            if (_members.Count == 1 || string.Equals(_savedMark, DisplayRow.NewMark, StringComparison.Ordinal))
                return;

            _savedMark = DisplayRow.NewMark;
            foreach (ArmMarkRow row in _members)
                row.NewMark = _savedMark;
        }
    }

    /// <summary>Результат загрузки/применения для окна.</summary>
    public sealed class ArmMarksResult
    {
        public List<ArmMarkRow> Rows { get; set; }
        public List<string> Sections { get; set; }
        public List<string> Constructions { get; set; }
        internal string Scope { get; set; }
        internal List<ArmSpecRow> SpecificationRows { get; set; }
        internal DataTable SpecificationTable { get; set; }
        internal SteelConsumptionCalculator.CalcResult Vrs { get; set; }
        public string Message { get; set; } = string.Empty;
        public bool Success { get; set; } = true;
    }

    /// <summary>Чтение марок и применение переименований.</summary>
    internal static class ArmMarkService
    {
        public const string AllFilter = "(все)";

        private static readonly Guid ConstructionGuid =
            ArmSpecParameters.GuidOf(ArmSpecParameters.ConstructionMark);

        private static readonly string[] SectionKeys = Keys(ArmSpecParameters.Section);
        private static readonly Guid ElementMarkGuid = ArmSpecParameters.GuidOf(ArmSpecParameters.ElementMark);
        private static readonly string ElementMarkKey = Normalize(ArmSpecParameters.ElementMark);
        private static readonly string[] LengthKeys = Keys(ArmSpecParameters.Length);
        private static readonly string[] ElementTypeKeys = Keys(ArmSpecParameters.ElementType);
        private static readonly string[] ConstructionCountKeys = Keys(ArmSpecParameters.ConstructionCount);
        private static readonly string[] QuantityKeys = Keys(ArmSpecParameters.Quantity);
        private static readonly Guid QuantityGuid = ArmSpecParameters.GuidOf(ArmSpecParameters.Quantity);
        private static readonly Guid ElementTypeGuid = ArmSpecParameters.GuidOf(ArmSpecParameters.ElementType);
        private static readonly Guid ConstructionCountGuid = ArmSpecParameters.GuidOf(ArmSpecParameters.ConstructionCount);
        private static readonly string[] DiameterKeys = Keys(ArmSpecParameters.Diameter);
        private static readonly string[] RodLengthKeys = Keys("ДлинаСтержня");
        private static readonly string[] LengthPshkKeys = Keys("ДлинаПшки", "ПэшкаДлина");
        private static readonly string[] LengthPshkHeightKeys = Keys("ДлинаПшкиВысота", "ДлинаПшикиВысота");
        private static readonly string[] UpperBendKeys = Keys("ДлинаПшкиВерхнийОтгиб");
        private static readonly string[] LowerBendKeys = Keys("ДлинаПшкиНижнийОтгиб");
        private static readonly string[] ReleaseKeys = Keys("Длина выпуска");
        private static readonly string[] AngleLengthKeys = { "·длина", "•длина", "*длина" };
        private static readonly string[] HeightKeys = Keys("Высота");
        private static readonly string[] WorkingLengthKeys = Keys("ДлинаРабочая");

        private static readonly HashSet<string> RelevantKeys = new HashSet<string>(
            SectionKeys.Concat(LengthKeys).Concat(ElementTypeKeys).Concat(ConstructionCountKeys).Concat(QuantityKeys)
                .Concat(DiameterKeys).Concat(RodLengthKeys).Concat(LengthPshkKeys).Concat(LengthPshkHeightKeys)
                .Concat(UpperBendKeys).Concat(LowerBendKeys).Concat(ReleaseKeys).Concat(HeightKeys).Concat(WorkingLengthKeys),
            StringComparer.Ordinal);

        public static bool HasConstructionFilter(string construction)
        {
            string value = ParameterCache.SafeTrim(construction);
            return value.Length > 0 && !string.Equals(value, AllFilter, StringComparison.OrdinalIgnoreCase);
        }

        public static ArmMarksResult Load(
            Document doc, string sectionFilter, string constructionFilter, bool only2D, bool findModelViews)
        {
            var result = new ArmMarksResult();
            if (doc == null || !doc.IsValidObject)
            {
                result.Success = false;
                result.Message = "Нет активного документа Revit.";
                return result;
            }

            if (!HasConstructionFilter(constructionFilter))
            {
                result.Success = false;
                result.Message = "Укажите марку конструкции.";
                return result;
            }

            constructionFilter = ParameterCache.SafeTrim(constructionFilter);
            var parameterCache = new ParameterCache(doc);
            var rows = new Dictionary<(string, ElementId, string, double?, double?, double?, double?, double?, double?, double?, bool, bool), ArmMarkRow>();
            var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var constructions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normalizedNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var instanceParameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
            var typeParametersById = new Dictionary<ElementId, Dictionary<string, Parameter>>();
            var ownerViews = new Dictionary<ElementId, View>();
            Dictionary<ElementId, string[]> sheetsByView = null;
            var modelRowsById = findModelViews ? new Dictionary<ElementId, ArmMarkRow>() : null;
            bool filterBySection = HasSectionFilter(sectionFilter);
            int matchedConstruction = 0;
            int withoutElementMark = 0;
            int outsideSection = 0;

            using (var collector = new FilteredElementCollector(doc))
            {
                collector.WhereElementIsNotElementType();
                if (only2D) collector.OfCategory(BuiltInCategory.OST_DetailComponents);

                foreach (Element element in collector)
                {
                    string construction = ReadConstructionMark(element, parameterCache);
                    if (construction.Length == 0) continue;
                    constructions.Add(construction);
                    if (!string.Equals(construction, constructionFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    matchedConstruction++;
                    instanceParameters.Clear();
                    FillParameters(element, instanceParameters, normalizedNames);

                    ElementId typeId = element.GetTypeId();
                    var typeParameters = GetTypeParameters(doc, typeId, typeParametersById, normalizedNames);

                    instanceParameters.TryGetValue(ElementMarkKey, out Parameter instanceMark);
                    Parameter typeMark = null;
                    typeParameters?.TryGetValue(ElementMarkKey, out typeMark);
                    if (instanceMark == null && typeMark == null)
                    {
                        withoutElementMark++;
                        continue;
                    }

                    string instanceValue = ReadStringValue(instanceMark);
                    string typeValue = ReadStringValue(typeMark);
                    bool markOnInstance = instanceMark != null && (instanceValue.Length > 0 || typeValue.Length == 0);
                    string mark = markOnInstance ? instanceValue : typeValue;
                    // Пустые марки группируем в пределах типоразмера.
                    ElementId unmarkedType = mark.Length == 0
                        ? (typeId != null && typeId != ElementId.InvalidElementId ? typeId : element.Id)
                        : null;

                    string section = ReadStringValue(FindParameter(instanceParameters, typeParameters, SectionKeys));
                    if (section.Length > 0) sections.Add(section);
                    if (filterBySection && !string.Equals(section, sectionFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        outsideSection++;
                        continue;
                    }

                    bool included = IsIncluded(doc, element);
                    string elementType = ReadStringValue(FindParameter(instanceParameters, typeParameters, ElementTypeKeys));
                    double? length = ReadLength(instanceParameters, typeParameters, LengthKeys);
                    double? rod = ReadLength(instanceParameters, typeParameters, RodLengthKeys);
                    var (h1, h2, w, total, max) = ReadShapeDimensions(mark, elementType, rod,
                        keys => ReadLength(instanceParameters, typeParameters, keys));
                    double? diameter = ReadLength(instanceParameters, typeParameters, DiameterKeys);
                    Parameter countParam = FindParameter(instanceParameters, typeParameters, ConstructionCountKeys);
                    double countValue = ArmParamReader.ReadParameterNumber(countParam, double.NaN);
                    double? constructionCount = double.IsNaN(countValue) || double.IsInfinity(countValue)
                        ? (double?)null : countValue;
                    Parameter quantity = FindParameter(instanceParameters, typeParameters, QuantityKeys);
                    bool hasZeroQuantity = ArmParamReader.ReadParameterNumber(quantity, double.NaN) == 0;
                    var key = (mark, unmarkedType, elementType, length, rod, h1, h2, w, constructionCount, diameter,
                        hasZeroQuantity, included);

                    ArmMarkRow row;
                    if (!rows.TryGetValue(key, out row))
                    {
                        row = new ArmMarkRow
                        {
                            ElementMark = mark,
                            UnmarkedTypeId = unmarkedType,
                            NewMark = mark,
                            ElementType = elementType,
                            HasZeroQuantity = hasZeroQuantity,
                            IncludedInSpecification = included,
                            Length = new ArmMarkMeasure(length),
                            RodLength = new ArmMarkMeasure(rod),
                            H1 = new ArmMarkMeasure(h1),
                            H2 = new ArmMarkMeasure(h2),
                            W = new ArmMarkMeasure(w),
                            TotalLength = new ArmMarkMeasure(total),
                            MaxDimension = new ArmMarkMeasure(max),
                            ConstructionCount = new ArmMarkMeasure(constructionCount),
                            Diameter = new ArmMarkMeasure(diameter)
                        };
                        rows.Add(key, row);
                    }

                    row.Count++;
                    ElementId elementId = element.Id;
                    row.ElementIds.Add(elementId);
                    if (markOnInstance)
                        row.InstanceMarkIds.Add(elementId);
                    else
                    {
                        if (!row.TypeMarkIds.TryGetValue(typeId, out List<ElementId> typeMarkIds))
                        {
                            typeMarkIds = new List<ElementId>();
                            row.TypeMarkIds.Add(typeId, typeMarkIds);
                        }
                        typeMarkIds.Add(elementId);
                    }

                    ElementId viewId = element.OwnerViewId;
                    if (viewId == ElementId.InvalidElementId)
                    {
                        modelRowsById?.Add(elementId, row);
                    }
                    else
                    {
                        if (sheetsByView == null) sheetsByView = GetSheetsByView(doc);
                        SetFirstOwnerView(doc, element, elementId, viewId, row, ownerViews, sheetsByView);
                    }
                }
            }

            if (modelRowsById?.Count > 0)
                FindModelViews(doc, modelRowsById, sheetsByView ?? GetSheetsByView(doc));

            result.Rows = rows.Values
                .OrderBy(r => r.MarkSortKey)
                .ThenBy(r => r.Length.Min ?? double.MaxValue)
                .ThenBy(r => r.H1.Min ?? double.MaxValue)
                .ThenBy(r => r.H2.Min ?? double.MaxValue)
                .ThenBy(r => r.W.Min ?? double.MaxValue)
                .ThenBy(r => r.Diameter.Min ?? double.MaxValue)
                .ToList();

            result.Sections = sections.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            result.Constructions = constructions.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            result.Scope = $"Конструкция «{constructionFilter}»" +
                (filterBySection ? $" · раздел «{sectionFilter}»" : string.Empty);
            if (result.Rows.Count == 0)
            {
                result.Message = DescribeEmptySearch(constructionFilter, only2D, matchedConstruction,
                    withoutElementMark, outsideSection);
            }
            return result;
        }

        private static string DescribeEmptySearch(string mark, bool only2D, int matches,
            int withoutElementMark, int outsideSection)
        {
            if (matches == 0)
            {
                string scope = only2D ? " среди элементов категории «Детали»" : string.Empty;
                return $"Марка «{mark}» в параметре «{ArmSpecParameters.ConstructionMark}»{scope} не найдена.";
            }

            var reasons = new List<string>();
            if (withoutElementMark > 0) reasons.Add($"без параметра «Марка элемента» {withoutElementMark}");
            if (outsideSection > 0) reasons.Add($"вне выбранного раздела {outsideSection}");
            return $"По марке «{mark}» найдено {matches} · " + string.Join(" · ", reasons) + ".";
        }

        private static bool HasSectionFilter(string section) =>
            !string.IsNullOrEmpty(section) && !string.Equals(section, AllFilter, StringComparison.OrdinalIgnoreCase);

        private static bool IsIncluded(Document doc, Element element) =>
            SearchUtils.GetYesNoParameter(doc, element, ArmSpecParameters.IncludeInSpec) == true;

        internal static ArmMarksResult CalculateReports(
            Document doc, IEnumerable<ElementId> ids, string construction, string section,
            bool onlyIncluded, bool splitFrames)
        {
            var elements = new List<ArmSpecElement>();
            var warnings = new List<string>();
            var types = new Dictionary<long, Element>();
            var parameterCache = new ParameterCache(doc);
            int skipped = 0;
            bool filterBySection = HasSectionFilter(section);
            foreach (ElementId id in ids)
            {
                try
                {
                    Element element = doc.GetElement(id);
                    if (element == null || (onlyIncluded && !IsIncluded(doc, element)))
                    {
                        skipped++;
                        continue;
                    }

                    string mark = ReadConstructionMark(element, parameterCache);
                    if (!string.Equals(mark, construction, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }

                    ArmSpecElement model = ArmModelReader.ReadElement(doc, element, types, mark);
                    if (filterBySection && !string.Equals(model.Section, section, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(model.ElementMark))
                    {
                        model.ElementMark = ParameterCache.ReadValueOrNull(
                            parameterCache.Find(element, ArmSpecParameters.ElementMark)) ?? string.Empty;
                    }
                    elements.Add(model);
                }
                catch (Exception error)
                {
                    warnings.Add($"Элемент {id.Value} не прочитан — {error.Message}");
                }
            }

            if (skipped > 0)
                warnings.Add($"Пропущено элементов после повторной проверки — {skipped}.");

            // Фильтр «Да» уже применён к исходным экземплярам. Количество берётся по правилам спецификации.
            var positions = ArmSpecificationBuilder.Build(elements, new ArmSpecSettings { OnlyIncluded = false }, warnings);
            int withoutMass = positions.Count(row => row.Count > 0 && row.MassKg <= 0);
            if (withoutMass > 0)
                warnings.Add($"Позиций с нулевой массой в исходной спецификации — {withoutMass}.");

            var vrs = ArmSpecificationVrs.Build(positions, construction, splitFrames, warnings);
            return new ArmMarksResult
            {
                SpecificationRows = positions,
                SpecificationTable = ArmSpecificationExport.BuildTable(positions, vrs.Columns, splitFrames),
                Vrs = vrs,
                Message = "Спецификация и ВРС рассчитаны."
            };
        }

        public static ArmMarksResult Apply(
            Document doc, List<ArmMarkRow> rows,
            string sectionFilter, string constructionFilter, bool only2D, bool findModelViews)
        {
            var result = new ArmMarksResult();
            if (doc == null || !doc.IsValidObject)
            {
                result.Success = false;
                result.Message = "Нет активного документа Revit.";
                return result;
            }

            var desiredByType = new Dictionary<ElementId, HashSet<string>>();
            var changedTypes = new Dictionary<ElementId, (string Mark, List<ElementId> InstanceIds)>();
            var changedInstances = new Dictionary<ElementId, string>();
            var desiredByElement = new Dictionary<ElementId, string>();

            foreach (ArmMarkRow row in rows)
            {
                string desired = (row.NewMark ?? string.Empty).Trim();
                if (desired.Length == 0) desired = row.ElementMark;
                bool changed = !string.Equals(desired, row.ElementMark, StringComparison.OrdinalIgnoreCase);

                foreach (var entry in row.TypeMarkIds)
                {
                    HashSet<string> desiredMarks;
                    if (!desiredByType.TryGetValue(entry.Key, out desiredMarks))
                    {
                        desiredMarks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        desiredByType.Add(entry.Key, desiredMarks);
                    }
                    desiredMarks.Add(desired);

                    if (changed)
                    {
                        if (!changedTypes.TryGetValue(entry.Key, out var edit))
                        {
                            edit = (desired, new List<ElementId>());
                            changedTypes.Add(entry.Key, edit);
                        }
                        edit.InstanceIds.AddRange(entry.Value);
                        foreach (ElementId id in entry.Value)
                            desiredByElement.Add(id, desired);
                    }
                }

                if (changed)
                {
                    foreach (ElementId id in row.InstanceMarkIds)
                    {
                        changedInstances.Add(id, desired);
                        desiredByElement.Add(id, desired);
                    }
                }
            }

            if (changedTypes.Count == 0 && changedInstances.Count == 0)
            {
                result.Message = "Изменений нет.";
                return result;
            }

            var conflicts = changedTypes.Keys.Where(id => desiredByType[id].Count > 1)
                .Select(id => $"Тип {id.Value}: " +
                    string.Join(", ", desiredByType[id].Select(mark => "«" + mark + "»")) + ".")
                .ToList();

            if (conflicts.Count > 0)
            {
                result.Success = false;
                result.Message = "Конфликт: один тип элемента попадает в строки с разными новыми марками.\n" +
                                 string.Join("\n", conflicts);
                return result;
            }

            var errors = new List<string>();
            var failed = new List<(ElementId Id, string Error)>();
            var appliedViaParent = new HashSet<ElementId>();
            int typesChanged = 0;
            int elementsChanged = 0;
            int parentsChanged;

            using (var transaction = new Transaction(doc, "Переименование марок элементов"))
            {
                transaction.Start();

                foreach (var entry in changedTypes)
                {
                    if (!TrySetMark(doc, entry.Key, entry.Value.Mark, "Тип", out bool written, out string error))
                    {
                        foreach (ElementId id in entry.Value.InstanceIds)
                            failed.Add((id, error));
                    }
                    else if (written)
                    {
                        typesChanged++;
                        elementsChanged += entry.Value.InstanceIds.Count;
                    }
                }

                foreach (var entry in changedInstances)
                {
                    if (!TrySetMark(doc, entry.Key, entry.Value, "Элемент", out bool written, out string error))
                        failed.Add((entry.Key, error));
                    else if (written)
                        elementsChanged++;
                }

                parentsChanged = TrySetParentMarks(doc, failed, desiredByElement, appliedViaParent, errors);

                if (transaction.Commit() != TransactionStatus.Committed)
                {
                    result.Success = false;
                    result.Message = "Revit не сохранил изменения марок.";
                    return result;
                }
            }

            ArmMarksResult reloaded = Load(doc, sectionFilter, constructionFilter, only2D, findModelViews);
            reloaded.Message = $"Изменено типов: {typesChanged}, экземпляров: {elementsChanged}, " +
                               $"родительских экземпляров: {parentsChanged}.";
            if (appliedViaParent.Count > 0 && reloaded.Rows != null)
            {
                foreach (ArmMarkRow row in reloaded.Rows)
                {
                    foreach (ElementId id in row.ElementIds)
                    {
                        if (appliedViaParent.Contains(id) &&
                            !string.Equals(row.ElementMark, desiredByElement[id], StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add($"Элемент {id.Value}: марка «{row.ElementMark}» не изменилась после записи в родительский экземпляр.");
                        }
                    }
                }
            }
            reloaded.Success = reloaded.Success && errors.Count == 0;

            if (errors.Count > 0)
                reloaded.Message += "\nОшибки:\n" + string.Join("\n", errors);

            return reloaded;
        }

        private static int TrySetParentMarks(Document doc, List<(ElementId Id, string Error)> failed,
            Dictionary<ElementId, string> desiredByElement, HashSet<ElementId> appliedViaParent, List<string> errors)
        {
            int changed = 0;
            var byParent = failed.GroupBy(entry => (doc.GetElement(entry.Id) as FamilyInstance)?.SuperComponent?.Id);
            foreach (var group in byParent)
            {
                ElementId parentId = group.Key;
                if (parentId == null)
                {
                    errors.AddRange(group.Select(entry => entry.Error).Distinct());
                    continue;
                }

                string mark = desiredByElement[group.First().Id];
                bool conflict = group.Any(entry =>
                    !string.Equals(desiredByElement[entry.Id], mark, StringComparison.OrdinalIgnoreCase));
                if (desiredByElement.TryGetValue(parentId, out string parentMark) &&
                    !string.Equals(parentMark, mark, StringComparison.OrdinalIgnoreCase))
                {
                    conflict = true;
                }

                if (conflict)
                {
                    errors.Add($"Родительский экземпляр {parentId.Value}: задано несколько разных марок.");
                    continue;
                }

                if (!TrySetMark(doc, parentId, mark, "Родительский экземпляр", out bool written, out string error))
                {
                    errors.AddRange(group.Select(entry => entry.Error).Distinct());
                    errors.Add(error);
                    continue;
                }

                if (written) changed++;
                foreach (var entry in group)
                    appliedViaParent.Add(entry.Id);
            }
            return changed;
        }

        private static bool TrySetMark(Document doc, ElementId id, string mark, string target, out bool written, out string error)
        {
            written = false;
            error = null;
            try
            {
                Element element = doc.GetElement(id);
                if (element == null)
                {
                    error = $"{target} {id.Value} не найден.";
                    return false;
                }

                Parameter parameter = FindElementMarkParameter(element);
                if (parameter == null)
                {
                    error = $"{target} {id.Value}: параметр марки не найден.";
                    return false;
                }

                if (string.Equals(ReadStringValue(parameter), mark, StringComparison.OrdinalIgnoreCase))
                    return true;

                if (parameter.IsReadOnly || !parameter.Set(mark))
                {
                    error = $"{target} {id.Value}: не удалось записать марку «{mark}».";
                    return false;
                }

                written = true;
                return true;
            }
            catch (Exception ex)
            {
                error = $"{target} {id.Value}: {ex.Message}";
                return false;
            }
        }

        private static string[] Keys(params string[] names)
        {
            return names.Select(Normalize).Distinct(StringComparer.Ordinal).ToArray();
        }

        private static string ReadConstructionMark(Element element, ParameterCache parameters)
        {
            for (Element current = element; current != null; current = (current as FamilyInstance)?.SuperComponent)
            {
                string mark = ParameterCache.ReadValueOrNull(current.get_Parameter(ConstructionGuid))
                    ?? ParameterCache.ReadValueOrNull(current.LookupParameter(ArmSpecParameters.ConstructionMark))
                    ?? ParameterCache.ReadValueOrNull(parameters.Find(current, ArmSpecParameters.ConstructionMark));
                if (!string.IsNullOrEmpty(mark)) return mark;
            }

            return string.Empty;
        }

        private static Dictionary<string, Parameter> GetTypeParameters(
            Document doc, ElementId typeId, Dictionary<ElementId, Dictionary<string, Parameter>> cache,
            Dictionary<string, string> normalizedNames)
        {
            if (typeId == null || typeId == ElementId.InvalidElementId) return null;

            Dictionary<string, Parameter> parameters;
            if (!cache.TryGetValue(typeId, out parameters))
            {
                parameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
                FillParameters(doc.GetElement(typeId), parameters, normalizedNames);
                cache.Add(typeId, parameters);
            }

            return parameters;
        }

        private static void FillParameters(
            Element element, Dictionary<string, Parameter> parameters, Dictionary<string, string> normalizedNames)
        {
            if (element == null) return;

            Parameter mark = FindElementMarkParameter(element);
            if (mark != null) parameters.Add(ElementMarkKey, mark);

            Parameter elementType = element.get_Parameter(ElementTypeGuid);
            if (ParameterCache.HasUsableValue(elementType)) parameters.Add(ElementTypeKeys[0], elementType);

            Parameter constructionCount = element.get_Parameter(ConstructionCountGuid);
            if (ParameterCache.HasUsableValue(constructionCount)) parameters.Add(ConstructionCountKeys[0], constructionCount);

            Parameter quantity = element.get_Parameter(QuantityGuid);
            if (ParameterCache.HasUsableValue(quantity)) parameters.Add(QuantityKeys[0], quantity);

            foreach (Parameter parameter in element.Parameters)
            {
                string name = parameter?.Definition?.Name;
                if (string.IsNullOrEmpty(name)) continue;

                string key;
                if (!normalizedNames.TryGetValue(name, out key))
                {
                    key = Normalize(name);
                    normalizedNames.Add(name, key);
                }

                if (!RelevantKeys.Contains(key)) continue;
                if (key == QuantityKeys[0] && "•*".IndexOf(name.TrimStart()[0]) < 0) continue;
                if (!parameters.ContainsKey(key) && ParameterCache.HasUsableValue(parameter))
                    parameters.Add(key, parameter);

                // «· Длина» — полка гнутого стержня. Обычная «Длина» её не заменяет.
                if (key == LengthKeys[0])
                {
                    char prefix = name.TrimStart()[0];
                    if ("·•*".IndexOf(prefix) >= 0 && ParameterCache.HasUsableValue(parameter))
                    {
                        string angleKey = prefix + key;
                        if (!parameters.ContainsKey(angleKey)) parameters.Add(angleKey, parameter);
                    }
                }
            }
        }

        private static Parameter FindParameter(
            Dictionary<string, Parameter> instanceParameters,
            Dictionary<string, Parameter> typeParameters, string[] keys)
        {
            foreach (string key in keys)
            {
                Parameter parameter;
                if (instanceParameters != null && instanceParameters.TryGetValue(key, out parameter))
                    return parameter;
                if (typeParameters != null && typeParameters.TryGetValue(key, out parameter))
                    return parameter;
            }

            return null;
        }

        private static string ReadStringValue(Parameter p)
        {
            if (p == null) return string.Empty;

            try
            {
                if (p.StorageType == StorageType.String)
                    return ParameterCache.SafeTrim(p.AsString());
                return ParameterCache.SafeTrim(p.AsValueString());
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool HasMarkPrefix(string mark, string prefix)
        {
            if (!mark.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            int index = prefix.Length;
            while (index < mark.Length && char.IsWhiteSpace(mark[index])) index++;
            return index < mark.Length && char.IsDigit(mark[index]);
        }

        internal static (double? H1, double? H2, double? W, double? Total, double? Max) ReadShapeDimensions(
            string mark, string type, double? rodLength, Func<string[], double?> read)
        {
            bool staple = HasMarkPrefix(mark, "Ск");
            var (h1, h2, w) = ReadShapeLegs(mark, type, staple, read);
            if (!h1.HasValue || !h2.HasValue || !w.HasValue)
                return (h1, h2, w, rodLength, null);

            return (h1, h2, w, Math.Round(h1.Value + h2.Value + w.Value, 3),
                Math.Max(h1.Value, Math.Max(h2.Value, w.Value)));
        }

        private static (double? H1, double? H2, double? W) ReadShapeLegs(
            string mark, string type, bool staple, Func<string[], double?> read)
        {
            if (staple && (string.IsNullOrEmpty(type) || ArmSpecGroupNames.FromElementType(type) == EArmSpecGroup.BentDetail))
            {
                double? top = read(UpperBendKeys);
                double? bottom = read(LowerBendKeys);
                double? width = read(LengthPshkHeightKeys);
                if (top.HasValue || bottom.HasValue) return (top, bottom, width);

                double? side = read(LengthPshkKeys);
                return (side, side, width);
            }

            if (HasMarkPrefix(mark, "М"))
            {
                double? release = read(ReleaseKeys);
                if (release.HasValue) return (release, read(AngleLengthKeys), 0);

                double? height = read(HeightKeys);
                double? working = read(WorkingLengthKeys);
                if (height.HasValue || working.HasValue) return (height, working, 0);
            }

            return (null, null, null);
        }

        private static double? ReadLength(
            Dictionary<string, Parameter> instanceParameters,
            Dictionary<string, Parameter> typeParameters, string[] keys)
        {
            Parameter p = FindParameter(instanceParameters, typeParameters, keys);
            if (p == null) return null;

            double value = ArmParamReader.ReadInUnits(p, UnitTypeId.Millimeters, double.NaN);
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;

            return Math.Round(value, 3);
        }

        private static Parameter FindElementMarkParameter(Element element)
        {
            Parameter parameter = element.get_Parameter(ElementMarkGuid);
            if (parameter?.StorageType == StorageType.String) return parameter;

            parameter = element.LookupParameter(ArmSpecParameters.ElementMark);
            if (parameter?.StorageType == StorageType.String) return parameter;

            foreach (Parameter candidate in element.Parameters)
            {
                if (candidate?.StorageType == StorageType.String && Normalize(candidate.Definition?.Name) == ElementMarkKey)
                    return candidate;
            }

            return null;
        }

        private static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            var chars = new List<char>(value.Length);
            foreach (char c in value)
            {
                if (char.IsLetterOrDigit(c)) chars.Add(char.ToLowerInvariant(c));
            }

            return new string(chars.ToArray());
        }

        private static Dictionary<ElementId, string[]> GetSheetsByView(Document doc)
        {
            using (var sheetCollector = new FilteredElementCollector(doc))
            using (var viewportCollector = new FilteredElementCollector(doc))
            {
                var sheets = sheetCollector.OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                    .ToDictionary(sheet => sheet.Id, sheet => sheet.SheetNumber);
                var placements = sheets.Select(sheet => (ViewId: sheet.Key, Number: sheet.Value)).ToList();
                foreach (Viewport viewport in viewportCollector.OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    if (sheets.TryGetValue(viewport.SheetId, out string number))
                        placements.Add((viewport.ViewId, number));
                }

                return placements.GroupBy(placement => placement.ViewId)
                    .ToDictionary(group => group.Key,
                        group => group.Select(placement => placement.Number)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            }
        }

        private static void SetFirstOwnerView(
            Document doc, Element element, ElementId elementId, ElementId viewId, ArmMarkRow row,
            Dictionary<ElementId, View> ownerViews, Dictionary<ElementId, string[]> sheetsByView = null)
        {
            bool preferView = row.ViewId == null || row.ViewId.Value > viewId.Value
                || (row.ViewId == viewId && row.ViewElementId.Value > elementId.Value);
            string[] sheets = null;
            sheetsByView?.TryGetValue(viewId, out sheets);
            if (!preferView && (sheets == null || sheets.All(row.SheetNumbers.Contains))) return;

            View view;
            if (!ownerViews.TryGetValue(viewId, out view))
            {
                view = doc.GetElement(viewId) as View;
                if (!CanOpen(view)) view = null;
                ownerViews.Add(viewId, view);
            }

            if (view == null || !IsVisibleOnView(element, view)) return;

            if (sheets != null) row.SheetNumbers.UnionWith(sheets);
            if (preferView)
            {
                SetView(row, view, elementId);
                row.HasOwnerView = true;
            }
        }

        private static void FindModelViews(Document doc, Dictionary<ElementId, ArmMarkRow> rowsById,
            Dictionary<ElementId, string[]> sheetsByView = null)
        {
            // Для групп с 2D-деталью уже известен вид. Остальные группы ищем вместе.
            foreach (ElementId id in rowsById.Where(p => p.Value.ViewId != null).Select(p => p.Key).ToList())
                rowsById.Remove(id);

            if (rowsById.Count == 0) return;

            using (var views = new FilteredElementCollector(doc))
            {
                var orderedViews = views.OfClass(typeof(View)).Cast<View>()
                    .Where(view => CanOpen(view) && !(view is ViewSchedule) && !(view is ViewSheet))
                    .OrderByDescending(view => sheetsByView?.ContainsKey(view.Id) == true)
                    .ThenBy(view => view.Id.Value);

                foreach (View view in orderedViews)
                {
                    foreach (ElementId id in FindVisibleModelIds(doc, view, rowsById.Keys.ToList()).OrderBy(id => id.Value))
                    {
                        ArmMarkRow row;
                        if (!rowsById.TryGetValue(id, out row)) continue;

                        Element element = doc.GetElement(id);
                        if (element == null || !IsVisibleOnView(element, view)) continue;

                        SetView(row, view, id);
                        if (sheetsByView != null && sheetsByView.TryGetValue(view.Id, out string[] sheets))
                            row.SheetNumbers.UnionWith(sheets);
                        foreach (ElementId rowId in row.ElementIds)
                            rowsById.Remove(rowId);
                    }

                    if (rowsById.Count == 0) return;
                }
            }
        }

        private static void SetView(ArmMarkRow row, View view, ElementId elementId)
        {
            row.ViewId = view.Id;
            row.ViewName = view.Name;
            row.ViewElementId = elementId;
        }

        public static ArmMarksResult GoTo(UIDocument uiDoc, ArmMarkRow row, bool selectParents)
        {
            Document doc = uiDoc.Document;
            var targets = new Dictionary<ElementId, Element>();
            var parentIds = new HashSet<ElementId>();
            foreach (ElementId id in row.ElementIds)
            {
                Element element = doc.GetElement(id);
                if (element == null) continue;

                Element target = selectParents ? GetOutermostFamily(element) : element;
                targets[target.Id] = target;
                if (target.Id != id) parentIds.Add(target.Id);
            }

            View view = row.ViewId == null ? uiDoc.ActiveView : doc.GetElement(row.ViewId) as View;
            var selection = GetVisibleSelection(doc, view, targets.Values);
            if (selection.Count == 0)
            {
                view = FindNavigationView(doc, targets.Values);
                selection = GetVisibleSelection(doc, view, targets.Values);
            }

            if (selection.Count == 0)
            {
                return new ArmMarksResult
                {
                    Success = false,
                    Message = $"Для строки «{row.ElementMarkText}» не найден вид с доступными для выделения элементами. " +
                              "Обновите список кнопкой «Найти»."
                };
            }

            if (uiDoc.ActiveView.Id != view.Id)
                uiDoc.ActiveView = view;

            uiDoc.Selection.SetElementIds(selection);
            int parentCount = selection.Count(parentIds.Contains);
            string parentSummary = parentCount > 0 ? $" · родительских семейств {parentCount}" : string.Empty;
            return new ArmMarksResult
            {
                Message = $"«{row.ElementMarkText}» · вид «{view.Name}» · выделено {selection.Count}{parentSummary}."
            };
        }

        private static List<ElementId> GetVisibleSelection(Document doc, View view, IEnumerable<Element> targets)
        {
            var selection = new List<ElementId>();
            if (!CanOpen(view)) return selection;

            var modelIds = new List<ElementId>();
            foreach (Element target in targets)
            {
                ElementId owner = target.OwnerViewId;
                if ((owner != view.Id && owner != ElementId.InvalidElementId) || !IsVisibleOnView(target, view))
                    continue;

                if (owner == view.Id)
                    selection.Add(target.Id);
                else
                    modelIds.Add(target.Id);
            }

            if (modelIds.Count == 0 || !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                return selection;

            using (var filter = new ElementIdSetFilter(modelIds))
            using (var collector = new FilteredElementCollector(doc, view.Id))
                selection.AddRange(collector.WherePasses(filter).ToElementIds());

            return selection;
        }

        private static View FindNavigationView(Document doc, IEnumerable<Element> targets)
        {
            var navigation = new ArmMarkRow();
            var ownerViews = new Dictionary<ElementId, View>();
            var modelRows = new Dictionary<ElementId, ArmMarkRow>();
            foreach (Element target in targets)
            {
                ElementId owner = target.OwnerViewId;
                if (owner == ElementId.InvalidElementId)
                {
                    navigation.ElementIds.Add(target.Id);
                    modelRows.Add(target.Id, navigation);
                }
                else
                {
                    SetFirstOwnerView(doc, target, target.Id, owner, navigation, ownerViews);
                }
            }

            if (navigation.ViewId == null)
                FindModelViews(doc, modelRows);

            return navigation.ViewId == null ? null : doc.GetElement(navigation.ViewId) as View;
        }
    }

    /// <summary>Сессия немодального окна на документ: модель + ExternalEvent.</summary>
    internal sealed class ArmMarksSession
    {
        private static readonly List<ArmMarksSession> Sessions = new List<ArmMarksSession>();

        private readonly Document _document;
        private readonly ExternalEvent _externalEvent;

        private ArmMarksWindow _window;
        private bool _busy;
        private Func<UIApplication, ArmMarksResult> _pendingRequest;
        private string _sectionFilter = string.Empty;
        private string _constructionFilter = string.Empty;
        private bool _only2D = true;
        private bool _findModelViews;

        private ArmMarksSession(Document document)
        {
            _document = document;
            _externalEvent = ExternalEvent.Create(new ArmMarksHandler(this));
        }

        public static ArmMarksSession Get(Document document)
        {
            foreach (ArmMarksSession session in Sessions)
            {
                if (session._document.IsValidObject && session._document.Equals(document))
                    return session;
            }

            var created = new ArmMarksSession(document);
            Sessions.Add(created);
            return created;
        }

        public void OpenWindow(IntPtr owner)
        {
            if (_window != null)
            {
                if (_window.WindowState == WindowState.Minimized)
                    _window.WindowState = WindowState.Normal;
                _window.Activate();
                return;
            }

            _window = new ArmMarksWindow(this);
            try
            {
                new WindowInteropHelper(_window).Owner = owner;
            }
            catch
            {
            }

            _window.Closed += (s, e) => CloseWindow();
            _window.Show();

        }

        public void RequestLoad(string section, string construction, bool only2D, bool findModelViews)
        {
            construction = ParameterCache.SafeTrim(construction);
            QueueRequest("Поиск марок...", app =>
            {
                ArmMarksResult result = ArmMarkService.Load(_document, section, construction, only2D, findModelViews);
                if (result.Success)
                {
                    _sectionFilter = section;
                    _constructionFilter = construction;
                    _only2D = only2D;
                    _findModelViews = findModelViews;
                }

                return result;
            });
        }

        public void RequestApply(List<ArmMarkRow> rows)
        {
            QueueRequest("Применение марок...", app =>
                ArmMarkService.Apply(_document, rows, _sectionFilter, _constructionFilter, _only2D, _findModelViews));
        }

        public void RequestReports(IEnumerable<ElementId> ids, bool onlyIncluded, bool splitFrames)
        {
            List<ElementId> elements = ids.Distinct().ToList();
            QueueRequest("Расчёт спецификации и ВРС…", app =>
                ArmMarkService.CalculateReports(_document, elements, _constructionFilter, _sectionFilter,
                    onlyIncluded, splitFrames));
        }

        public void RequestNavigation(ArmMarkRow row, bool selectParents)
        {
            if (row == null || row.ElementIds.Count == 0) return;

            QueueRequest("Открытие вида…", app => ArmMarkService.GoTo(app.ActiveUIDocument, row, selectParents));
        }

        private void QueueRequest(string status, Func<UIApplication, ArmMarksResult> request)
        {
            if (_busy || _window == null) return;

            _busy = true;
            _pendingRequest = request;
            _window.SetBusy(true, status);

            string error = "Revit не принял запрос. Повторите действие.";
            try
            {
                if (_externalEvent.Raise() == ExternalEventRequest.Accepted) return;
            }
            catch (Exception ex)
            {
                error = "Ошибка: " + ex.Message;
            }

            _pendingRequest = null;
            _busy = false;
            _window.OnResult(new ArmMarksResult { Success = false, Message = error });
        }

        public void Execute(UIApplication uiApp)
        {
            ArmMarksWindow window = _window;
            Func<UIApplication, ArmMarksResult> request = _pendingRequest;
            _pendingRequest = null;
            if (window == null || request == null) return;

            ArmMarksResult result;
            try
            {
                if (_document.IsValidObject && _document.Equals(uiApp.ActiveUIDocument?.Document))
                    result = request(uiApp);
                else
                    result = new ArmMarksResult
                    {
                        Success = false,
                        Message = "Активируйте документ, для которого открыто окно «Марки элементов»."
                    };
            }
            catch (Exception ex)
            {
                result = new ArmMarksResult { Success = false, Message = "Ошибка: " + ex.Message };
            }

            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_window != window) return;

                _busy = false;
                window.OnResult(result);
            }));
        }

        private void CloseWindow()
        {
            _window = null;
            _pendingRequest = null;
            Sessions.Remove(this);
            _externalEvent.Dispose();
        }
    }

    internal sealed class ArmMarksHandler : IExternalEventHandler
    {
        private readonly ArmMarksSession _session;

        public ArmMarksHandler(ArmMarksSession session)
        {
            _session = session;
        }

        public void Execute(UIApplication app)
        {
            _session.Execute(app);
        }

        public string GetName()
        {
            return "Переименование марок элементов";
        }
    }
}
