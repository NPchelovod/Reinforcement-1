using System;
using System.Collections.Generic;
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
    public sealed class ArmMarkRow
    {
        public string ElementMark { get; set; }
        public string ElementMarkText => string.IsNullOrEmpty(ElementMark) ? "Без марки" : ElementMark;
        internal ElementId UnmarkedTypeId { get; set; }
        public string NewMark { get; set; }
        public int Count { get; set; }
        public string ViewName { get; set; }
        internal ElementId ViewId { get; set; }
        internal ElementId ViewElementId { get; set; }
        internal bool HasOwnerView { get; set; }

        public double? Length { get; set; }
        internal double? MaxLength { get; set; }

        public string LengthText => MaxLength.HasValue && MaxLength != Length
            ? FormatMeasurement(Length) + "–" + FormatMeasurement(MaxLength)
            : FormatMeasurement(Length);
        public double? LengthPshk { get; set; }
        public double? LengthPshkHeight { get; set; }
        public double? PshkTotalLength => 2 * LengthPshk + LengthPshkHeight;
        public double? LengthGshkA { get; set; }
        public double? LengthGshkB { get; set; }
        public double? GshkTotalLength => LengthGshkA + LengthGshkB;
        public double? Diameter { get; set; }

        internal Dictionary<ElementId, int> TypeCounts { get; } = new Dictionary<ElementId, int>();
        internal List<ElementId> InstanceMarkIds { get; } = new List<ElementId>();
        internal List<ElementId> ElementIds { get; } = new List<ElementId>();

        internal static string FormatMeasurement(double? value)
        {
            return value?.ToString("0.###", CultureInfo.CurrentCulture) ?? string.Empty;
        }
    }

    internal sealed class ArmMarkLengthGroup
    {
        private readonly List<ArmMarkRow> _members;
        private string _savedMark;

        public ArmMarkRow DisplayRow { get; }

        private ArmMarkLengthGroup(List<ArmMarkRow> members)
        {
            _members = members;
            ArmMarkRow first = members[0];
            if (members.Count == 1)
            {
                DisplayRow = first;
                return;
            }

            ArmMarkRow viewRow = members.Where(row => row.ViewId != null)
                .OrderByDescending(row => row.HasOwnerView)
                .ThenBy(row => row.ViewId.Value)
                .ThenBy(row => row.ViewElementId.Value)
                .FirstOrDefault();

            // Разные черновики сохраняются в исходных строках до ввода общей новой марки.
            _savedMark = members.All(row => string.Equals(row.NewMark, first.NewMark, StringComparison.OrdinalIgnoreCase))
                ? first.NewMark
                : string.Empty;
            DisplayRow = new ArmMarkRow
            {
                ElementMark = first.ElementMark,
                NewMark = _savedMark,
                Count = members.Sum(row => row.Count),
                Length = members.Min(row => row.Length),
                MaxLength = members.Max(row => row.Length),
                LengthPshk = first.LengthPshk,
                LengthPshkHeight = first.LengthPshkHeight,
                LengthGshkA = first.LengthGshkA,
                LengthGshkB = first.LengthGshkB,
                Diameter = first.Diameter,
                ViewName = viewRow?.ViewName,
                ViewId = viewRow?.ViewId,
                ViewElementId = viewRow?.ViewElementId,
                HasOwnerView = viewRow?.HasOwnerView ?? false
            };
            foreach (ArmMarkRow member in members)
                DisplayRow.ElementIds.AddRange(member.ElementIds);
        }

        public static List<ArmMarkLengthGroup> Create(
            IEnumerable<ArmMarkRow> rows, bool collapseLength, bool mergeMissing)
        {
            return rows.GroupBy(row => row.ElementMark, StringComparer.OrdinalIgnoreCase)
                .SelectMany(mark => string.IsNullOrEmpty(mark.Key)
                    ? mark.GroupBy(row => row.UnmarkedTypeId)
                        .SelectMany(type => GroupMark(type, collapseLength, mergeMissing))
                    : GroupMark(mark, collapseLength, mergeMissing))
                .Select(members => new ArmMarkLengthGroup(members))
                .OrderBy(group => group.DisplayRow.ElementMark, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.DisplayRow.Length ?? double.MaxValue)
                .ThenBy(group => group.DisplayRow.LengthPshk ?? double.MaxValue)
                .ThenBy(group => group.DisplayRow.LengthPshkHeight ?? double.MaxValue)
                .ThenBy(group => group.DisplayRow.LengthGshkA ?? double.MaxValue)
                .ThenBy(group => group.DisplayRow.LengthGshkB ?? double.MaxValue)
                .ThenBy(group => group.DisplayRow.Diameter ?? double.MaxValue)
                .ToList();
        }

        private static IEnumerable<List<ArmMarkRow>> GroupMark(
            IEnumerable<ArmMarkRow> rows, bool collapseLength, bool mergeMissing)
        {
            var exact = rows.GroupBy(row => (
                Length: collapseLength ? null : row.Length, row.LengthPshk, row.LengthPshkHeight,
                row.LengthGshkA, row.LengthGshkB, row.Diameter));
            if (!mergeMissing) return exact.Select(group => group.ToList());

            var profiles = exact.Select(group => (
                Members: group.ToList(),
                Sizes: new[] { group.Key.Length, group.Key.LengthPshk, group.Key.LengthPshkHeight,
                    group.Key.LengthGshkA, group.Key.LengthGshkB, group.Key.Diameter }))
                .Select(profile => (profile.Members, profile.Sizes, Known: profile.Sizes.Count(size => size.HasValue)))
                .OrderByDescending(profile => profile.Known);
            var groups = new List<(List<ArmMarkRow> Members, double?[] Sizes, int Known)>();
            foreach (var profile in profiles)
            {
                // Заполненный размер должен совпасть. Пустая строка не связывает разные размеры.
                var matches = groups.TakeWhile(group => group.Known > profile.Known)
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
        private static readonly string[] DiameterKeys = Keys(ArmSpecParameters.Diameter);
        private static readonly string[] LengthPshkKeys = Keys("ДлинаПшки", "ПэшкаДлина");
        private static readonly string[] LengthPshkHeightKeys = Keys("ДлинаПшкиВысота", "ДлинаПшикиВысота");
        private static readonly string[] LengthGshkAKeys = Keys("ДлинаГшкиА", "ДлинаГшки A");
        private static readonly string[] LengthGshkBKeys = Keys("ДлинаГшкиВ", "ДлинаГшки B");

        private static readonly HashSet<string> RelevantKeys = new HashSet<string>(
            SectionKeys.Concat(LengthKeys).Concat(DiameterKeys).Concat(LengthPshkKeys)
                .Concat(LengthPshkHeightKeys).Concat(LengthGshkAKeys).Concat(LengthGshkBKeys),
            StringComparer.Ordinal);

        public static bool HasConstructionFilter(string construction)
        {
            string value = ParameterCache.SafeTrim(construction);
            return value.Length > 0 && !string.Equals(value, AllFilter, StringComparison.OrdinalIgnoreCase);
        }

        public static ArmMarksResult Load(
            Document doc, string sectionFilter, string constructionFilter, bool only2D, bool onlyIncluded)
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
            var rows = new Dictionary<(string, ElementId, double?, double?, double?, double?, double?, double?), ArmMarkRow>();
            var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var constructions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normalizedNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var instanceParameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
            var typeParametersById = new Dictionary<ElementId, Dictionary<string, Parameter>>();
            var ownerViews = new Dictionary<ElementId, View>();
            var modelRowsById = new Dictionary<ElementId, ArmMarkRow>();
            bool filterBySection = HasSectionFilter(sectionFilter);
            int matchedConstruction = 0;
            int withoutElementMark = 0;
            int outsideSection = 0;
            int excludedBySpecification = 0;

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

                    if (onlyIncluded && !IsIncluded(doc, element))
                    {
                        excludedBySpecification++;
                        continue;
                    }

                    double? length = ReadLength(instanceParameters, typeParameters, LengthKeys);
                    double? pshk = ReadLength(instanceParameters, typeParameters, LengthPshkKeys);
                    double? pshkHeight = ReadLength(instanceParameters, typeParameters, LengthPshkHeightKeys);
                    double? gshkA = ReadLength(instanceParameters, typeParameters, LengthGshkAKeys);
                    double? gshkB = ReadLength(instanceParameters, typeParameters, LengthGshkBKeys);
                    double? diameter = ReadLength(instanceParameters, typeParameters, DiameterKeys);
                    var key = (mark, unmarkedType, length, pshk, pshkHeight, gshkA, gshkB, diameter);

                    ArmMarkRow row;
                    if (!rows.TryGetValue(key, out row))
                    {
                        row = new ArmMarkRow
                        {
                            ElementMark = mark,
                            UnmarkedTypeId = unmarkedType,
                            NewMark = mark,
                            Length = length,
                            LengthPshk = pshk,
                            LengthPshkHeight = pshkHeight,
                            LengthGshkA = gshkA,
                            LengthGshkB = gshkB,
                            Diameter = diameter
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
                        int count;
                        row.TypeCounts.TryGetValue(typeId, out count);
                        row.TypeCounts[typeId] = count + 1;
                    }

                    ElementId viewId = element.OwnerViewId;
                    if (viewId == ElementId.InvalidElementId)
                        modelRowsById.Add(elementId, row);
                    else
                        SetFirstOwnerView(doc, element, elementId, viewId, row, ownerViews);
                }
            }

            FindModelViews(doc, modelRowsById);

            result.Rows = rows.Values
                .OrderBy(r => r.ElementMark, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Length ?? double.MaxValue)
                .ThenBy(r => r.LengthPshk ?? double.MaxValue)
                .ThenBy(r => r.LengthPshkHeight ?? double.MaxValue)
                .ThenBy(r => r.LengthGshkA ?? double.MaxValue)
                .ThenBy(r => r.LengthGshkB ?? double.MaxValue)
                .ThenBy(r => r.Diameter ?? double.MaxValue)
                .ToList();

            result.Sections = sections.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            result.Constructions = constructions.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            result.Scope = $"Конструкция «{constructionFilter}»" +
                (filterBySection ? $" · раздел «{sectionFilter}»" : string.Empty) +
                (onlyIncluded ? " · учёт в спецификации «Да»" : string.Empty);
            if (result.Rows.Count == 0)
            {
                result.Message = DescribeEmptySearch(constructionFilter, only2D, matchedConstruction,
                    withoutElementMark, outsideSection, excludedBySpecification);
            }
            return result;
        }

        private static string DescribeEmptySearch(string mark, bool only2D, int matches,
            int withoutElementMark, int outsideSection, int excludedBySpecification)
        {
            if (matches == 0)
            {
                string scope = only2D ? " среди элементов категории «Детали»" : string.Empty;
                return $"Марка «{mark}» в параметре «{ArmSpecParameters.ConstructionMark}»{scope} не найдена.";
            }

            var reasons = new List<string>();
            if (withoutElementMark > 0) reasons.Add($"без параметра «Марка элемента» {withoutElementMark}");
            if (outsideSection > 0) reasons.Add($"вне выбранного раздела {outsideSection}");
            if (excludedBySpecification > 0) reasons.Add($"без учёта в спецификации {excludedBySpecification}");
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
            string sectionFilter, string constructionFilter, bool only2D, bool onlyIncluded)
        {
            var result = new ArmMarksResult();
            if (doc == null || !doc.IsValidObject)
            {
                result.Success = false;
                result.Message = "Нет активного документа Revit.";
                return result;
            }

            var desiredByType = new Dictionary<ElementId, HashSet<string>>();
            var changedTypes = new Dictionary<ElementId, (string Mark, int Count)>();
            var changedInstances = new Dictionary<ElementId, string>();

            foreach (ArmMarkRow row in rows)
            {
                string desired = (row.NewMark ?? string.Empty).Trim();
                if (desired.Length == 0) desired = row.ElementMark;
                bool changed = !string.Equals(desired, row.ElementMark, StringComparison.OrdinalIgnoreCase);

                foreach (KeyValuePair<ElementId, int> entry in row.TypeCounts)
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
                        (string Mark, int Count) previous;
                        changedTypes.TryGetValue(entry.Key, out previous);
                        changedTypes[entry.Key] = (desired, previous.Count + entry.Value);
                    }
                }

                if (changed)
                {
                    foreach (ElementId id in row.InstanceMarkIds)
                        changedInstances.Add(id, desired);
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
            int typesChanged = 0;
            int elementsChanged = 0;

            using (var transaction = new Transaction(doc, "Переименование марок элементов"))
            {
                transaction.Start();

                foreach (var entry in changedTypes)
                {
                    if (TrySetMark(doc, entry.Key, entry.Value.Mark, "Тип", errors))
                    {
                        typesChanged++;
                        elementsChanged += entry.Value.Count;
                    }
                }

                foreach (var entry in changedInstances)
                {
                    if (TrySetMark(doc, entry.Key, entry.Value, "Элемент", errors))
                        elementsChanged++;
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                {
                    result.Success = false;
                    result.Message = "Revit не сохранил изменения марок.";
                    return result;
                }
            }

            ArmMarksResult reloaded = Load(doc, sectionFilter, constructionFilter, only2D, onlyIncluded);
            reloaded.Message = $"Изменено типов: {typesChanged}, экземпляров: {elementsChanged}.";
            reloaded.Success = errors.Count == 0;

            if (errors.Count > 0)
                reloaded.Message += "\nОшибки:\n" + string.Join("\n", errors);

            return reloaded;
        }

        private static bool TrySetMark(Document doc, ElementId id, string mark, string target, List<string> errors)
        {
            try
            {
                Element element = doc.GetElement(id);
                if (element == null)
                {
                    errors.Add($"{target} {id.Value} не найден.");
                    return false;
                }

                Parameter parameter = FindElementMarkParameter(element);
                if (parameter == null)
                {
                    errors.Add($"{target} {id.Value}: параметр марки не найден.");
                    return false;
                }

                if (string.Equals(ReadStringValue(parameter), mark, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (parameter.IsReadOnly || !parameter.Set(mark))
                {
                    errors.Add($"{target} {id.Value}: не удалось записать марку «{mark}».");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errors.Add($"{target} {id.Value}: {ex.Message}");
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

                if (RelevantKeys.Contains(key) && !parameters.ContainsKey(key) && ParameterCache.HasUsableValue(parameter))
                    parameters.Add(key, parameter);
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

        private static void SetFirstOwnerView(
            Document doc, Element element, ElementId elementId, ElementId viewId, ArmMarkRow row,
            Dictionary<ElementId, View> ownerViews)
        {
            if (row.ViewId != null && (row.ViewId.Value < viewId.Value ||
                (row.ViewId == viewId && row.ViewElementId.Value <= elementId.Value)))
                return;

            View view;
            if (!ownerViews.TryGetValue(viewId, out view))
            {
                view = doc.GetElement(viewId) as View;
                if (!CanOpen(view)) view = null;
                ownerViews.Add(viewId, view);
            }

            if (view != null && IsVisibleOnView(element, view))
            {
                SetView(row, view, elementId);
                row.HasOwnerView = true;
            }
        }

        private static void FindModelViews(Document doc, Dictionary<ElementId, ArmMarkRow> rowsById)
        {
            // Для групп с 2D-деталью уже известен вид. Остальные группы ищем вместе.
            foreach (ElementId id in rowsById.Where(p => p.Value.ViewId != null).Select(p => p.Key).ToList())
                rowsById.Remove(id);

            if (rowsById.Count == 0) return;

            using (var views = new FilteredElementCollector(doc))
            {
                var orderedViews = views.OfClass(typeof(View)).Cast<View>()
                    .Where(view => CanOpen(view) && !(view is ViewSchedule) && !(view is ViewSheet))
                    .OrderBy(view => view.Id.Value);

                foreach (View view in orderedViews)
                {
                    foreach (ElementId id in FindVisibleModelIds(doc, view, rowsById.Keys.ToList()).OrderBy(id => id.Value))
                    {
                        ArmMarkRow row;
                        if (!rowsById.TryGetValue(id, out row)) continue;

                        Element element = doc.GetElement(id);
                        if (element == null || !IsVisibleOnView(element, view)) continue;

                        SetView(row, view, id);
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
        private bool _onlyIncluded;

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

        public void RequestLoad(string section, string construction, bool only2D, bool onlyIncluded)
        {
            construction = ParameterCache.SafeTrim(construction);
            QueueRequest("Поиск марок...", app =>
            {
                ArmMarksResult result = ArmMarkService.Load(_document, section, construction, only2D, onlyIncluded);
                if (result.Success)
                {
                    _sectionFilter = section;
                    _constructionFilter = construction;
                    _only2D = only2D;
                    _onlyIncluded = onlyIncluded;
                }

                return result;
            });
        }

        public void RequestApply(List<ArmMarkRow> rows)
        {
            QueueRequest("Применение марок...", app =>
                ArmMarkService.Apply(_document, rows, _sectionFilter, _constructionFilter, _only2D, _onlyIncluded));
        }

        public void RequestReports(IEnumerable<ElementId> ids, bool splitFrames)
        {
            List<ElementId> elements = ids.Distinct().ToList();
            QueueRequest("Расчёт спецификации и ВРС…", app =>
                ArmMarkService.CalculateReports(_document, elements, _constructionFilter, _sectionFilter,
                    _onlyIncluded, splitFrames));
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
