using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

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
        }

        public static List<ArmMarkLengthGroup> Create(IEnumerable<ArmMarkRow> rows)
        {
            return rows.GroupBy(row => row.ElementMark, StringComparer.OrdinalIgnoreCase)
                .SelectMany(mark => mark.GroupBy(row =>
                    (row.LengthPshk, row.LengthPshkHeight, row.LengthGshkA, row.LengthGshkB, row.Diameter)))
                .Select(members => new ArmMarkLengthGroup(members.ToList()))
                .ToList();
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
        private static readonly string[] ConstructionKeys = Keys(ArmSpecParameters.ConstructionMark);
        private static readonly string[] ElementMarkKeys = Keys(ArmSpecParameters.ElementMark);
        private static readonly string[] LengthKeys = Keys(ArmSpecParameters.Length);
        private static readonly string[] DiameterKeys = Keys(ArmSpecParameters.Diameter);
        private static readonly string[] LengthPshkKeys = Keys("ДлинаПшки");
        private static readonly string[] LengthPshkHeightKeys = Keys("ДлинаПшкиВысота", "ДлинаПшикиВысота");
        private static readonly string[] LengthGshkAKeys = Keys("ДлинаГшкиА", "ДлинаГшки A");
        private static readonly string[] LengthGshkBKeys = Keys("ДлинаГшкиВ", "ДлинаГшки B");

        private static readonly HashSet<string> RelevantKeys = new HashSet<string>(
            SectionKeys.Concat(ConstructionKeys).Concat(ElementMarkKeys)
                .Concat(LengthKeys).Concat(DiameterKeys).Concat(LengthPshkKeys)
                .Concat(LengthPshkHeightKeys).Concat(LengthGshkAKeys).Concat(LengthGshkBKeys),
            StringComparer.Ordinal);

        public static bool HasConstructionFilter(string construction)
        {
            return !string.IsNullOrWhiteSpace(construction)
                && !string.Equals(construction.Trim(), AllFilter, StringComparison.OrdinalIgnoreCase);
        }

        public static ArmMarksResult Load(
            Document doc, string sectionFilter, string constructionFilter, bool only2D)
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

            var rows = new Dictionary<(string, double?, double?, double?, double?, double?, double?), ArmMarkRow>();
            var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var constructions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var normalizedNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var instanceParameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
            var typeParametersById = new Dictionary<ElementId, Dictionary<string, Parameter>>();
            var ownerViews = new Dictionary<ElementId, View>();
            var modelRowsById = new Dictionary<ElementId, ArmMarkRow>();
            bool filterBySection = !string.IsNullOrEmpty(sectionFilter)
                && !string.Equals(sectionFilter, AllFilter, StringComparison.OrdinalIgnoreCase);

            using (var collector = new FilteredElementCollector(doc))
            {
                collector.WhereElementIsNotElementType();
                if (only2D) collector.OfCategory(BuiltInCategory.OST_DetailComponents);

                foreach (Element element in collector)
                {
                    instanceParameters.Clear();
                    ElementId typeId = null;
                    Dictionary<string, Parameter> typeParameters = null;
                    Parameter constructionParameter = FindConstructionParameter(element);
                    bool readInstanceParameters = constructionParameter == null;

                    if (readInstanceParameters)
                    {
                        FillParameters(element, instanceParameters, normalizedNames);
                        constructionParameter = FindParameter(instanceParameters, null, ConstructionKeys);

                        if (constructionParameter == null)
                        {
                            typeId = element.GetTypeId();
                            typeParameters = GetTypeParameters(doc, typeId, typeParametersById, normalizedNames);
                            constructionParameter = FindParameter(null, typeParameters, ConstructionKeys);
                        }
                    }

                    string construction = ReadStringValue(constructionParameter);
                    if (construction.Length == 0) continue;
                    constructions.Add(construction);
                    if (!string.Equals(construction, constructionFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!readInstanceParameters)
                        FillParameters(element, instanceParameters, normalizedNames);

                    typeId = typeId ?? element.GetTypeId();
                    typeParameters = typeParameters
                        ?? GetTypeParameters(doc, typeId, typeParametersById, normalizedNames);

                    Parameter instanceMark = FindParameter(instanceParameters, null, ElementMarkKeys);
                    string mark = ReadStringValue(instanceMark ?? FindParameter(null, typeParameters, ElementMarkKeys));
                    if (mark.Length == 0) continue;

                    string section = ReadStringValue(FindParameter(instanceParameters, typeParameters, SectionKeys));
                    if (section.Length > 0) sections.Add(section);
                    if (filterBySection && !string.Equals(section, sectionFilter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    double? length = ReadLength(instanceParameters, typeParameters, LengthKeys);
                    double? pshk = ReadLength(instanceParameters, typeParameters, LengthPshkKeys);
                    double? pshkHeight = ReadLength(instanceParameters, typeParameters, LengthPshkHeightKeys);
                    double? gshkA = ReadLength(instanceParameters, typeParameters, LengthGshkAKeys);
                    double? gshkB = ReadLength(instanceParameters, typeParameters, LengthGshkBKeys);
                    double? diameter = ReadLength(instanceParameters, typeParameters, DiameterKeys);
                    var key = (mark, length, pshk, pshkHeight, gshkA, gshkB, diameter);

                    ArmMarkRow row;
                    if (!rows.TryGetValue(key, out row))
                    {
                        row = new ArmMarkRow
                        {
                            ElementMark = mark,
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
                    if (instanceMark != null)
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
            return result;
        }

        public static ArmMarksResult Apply(
            Document doc, List<ArmMarkRow> rows,
            string sectionFilter, string constructionFilter, bool only2D)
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

            ArmMarksResult reloaded = Load(doc, sectionFilter, constructionFilter, only2D);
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

                Parameter parameter = FindNormalized(element, ElementMarkKeys[0]);
                if (parameter == null)
                {
                    errors.Add($"{target} {id.Value}: параметр марки не найден.");
                    return false;
                }

                if (string.Equals(ReadStringValue(parameter), mark, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (parameter.IsReadOnly || parameter.StorageType != StorageType.String || !parameter.Set(mark))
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

        private static Parameter FindConstructionParameter(Element element)
        {
            Parameter parameter = element.get_Parameter(ConstructionGuid);
            if (parameter != null && parameter.HasValue) return parameter;

            parameter = element.LookupParameter(ArmSpecParameters.ConstructionMark);
            if (parameter != null && parameter.HasValue) return parameter;

            parameter = element.LookupParameter("Марка конструкции");
            return parameter != null && parameter.HasValue ? parameter : null;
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

                if (RelevantKeys.Contains(key) && !parameters.ContainsKey(key) && parameter.HasValue)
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
                    return (p.AsString() ?? string.Empty).Trim();
                return (p.AsValueString() ?? string.Empty).Trim();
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

            double value = ArmParamReader.ReadInUnits(p, UnitTypeId.Millimeters);
            if (double.IsNaN(value) || double.IsInfinity(value)) return null;

            return Math.Round(value, 3);
        }

        private static Parameter FindNormalized(Element element, string key)
        {
            foreach (Parameter parameter in element.Parameters)
            {
                if (Normalize(parameter?.Definition?.Name) == key && parameter.HasValue)
                    return parameter;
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

        private static bool CanOpen(View view)
        {
            return view != null && !view.IsTemplate && view.ViewType != ViewType.Internal;
        }

        private static bool IsVisibleOnView(Element element, View view)
        {
            Category category = element.Category;
            return !element.IsHidden(view)
                && (category == null || !view.GetCategoryHidden(category.Id))
                && (!view.IsTemporaryHideIsolateActive()
                    || view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, element.Id));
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
                    ElementId viewId = view.Id;
                    if (!FilteredElementCollector.IsViewValidForElementIteration(doc, viewId)) continue;

                    // Сначала быстрый отсев, чтобы не перестраивать геометрию каждого вида.
                    ICollection<ElementId> candidates;
                    using (var candidateCollector = new FilteredElementCollector(doc, rowsById.Keys.ToList()))
                    using (var visibleFilter = new VisibleInViewFilter(doc, viewId))
                    {
                        candidates = candidateCollector.WherePasses(visibleFilter).ToElementIds();
                    }

                    if (candidates.Count == 0) continue;

                    using (var viewCollector = new FilteredElementCollector(doc, viewId))
                    using (var idFilter = new ElementIdSetFilter(candidates))
                    {
                        foreach (ElementId id in viewCollector.WherePasses(idFilter).ToElementIds().OrderBy(id => id.Value))
                        {
                            ArmMarkRow row;
                            if (!rowsById.TryGetValue(id, out row)) continue;

                            Element element = doc.GetElement(id);
                            if (element == null || !IsVisibleOnView(element, view)) continue;

                            SetView(row, view, id);
                            foreach (ElementId rowId in row.ElementIds)
                                rowsById.Remove(rowId);
                        }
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

        public static ArmMarksResult GoTo(UIDocument uiDoc, ArmMarkRow row)
        {
            Document doc = uiDoc.Document;
            View view = doc.GetElement(row.ViewId) as View;
            Element element = doc.GetElement(row.ViewElementId);
            if (!CanOpen(view) || element == null || !IsVisibleOnView(element, view))
            {
                return new ArmMarksResult
                {
                    Success = false,
                    Message = "Элемент или его вид недоступен. Обновите список кнопкой «Найти»."
                };
            }

            if (uiDoc.ActiveView.Id != view.Id)
                uiDoc.ActiveView = view;

            uiDoc.Selection.SetElementIds(new[] { row.ViewElementId });
            return new ArmMarksResult { Message = $"Выделен элемент «{row.ElementMark}» на виде «{view.Name}»." };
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

        public void RequestLoad(string section, string construction, bool only2D)
        {
            QueueRequest("Поиск марок...", app =>
            {
                ArmMarksResult result = ArmMarkService.Load(_document, section, construction, only2D);
                if (result.Success)
                {
                    _sectionFilter = section;
                    _constructionFilter = construction;
                    _only2D = only2D;
                }

                return result;
            });
        }

        public void RequestApply(List<ArmMarkRow> rows)
        {
            QueueRequest("Применение марок...", app =>
                ArmMarkService.Apply(_document, rows, _sectionFilter, _constructionFilter, _only2D));
        }

        public void RequestNavigation(ArmMarkRow row)
        {
            if (row?.ViewId == null) return;

            QueueRequest("Открытие вида...", app => ArmMarkService.GoTo(app.ActiveUIDocument, row));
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

    /// <summary>Немодальное окно просмотра и переименования марок.</summary>
    internal sealed class ArmMarksWindow : Window
    {
        private readonly ArmMarksSession _session;

        private readonly System.Windows.Controls.ComboBox _cmbSection;
        private readonly System.Windows.Controls.ComboBox _cmbConstruction;
        private readonly System.Windows.Controls.CheckBox _chkOnly2D;
        private readonly System.Windows.Controls.CheckBox _chkCollapseLength;
        private readonly System.Windows.Controls.Button _btnFind;
        private readonly System.Windows.Controls.Button _btnNumber;
        private readonly System.Windows.Controls.Button _btnApply;
        private readonly System.Windows.Controls.Button _btnGoTo;
        private readonly System.Windows.Controls.Button _btnExportCsv;
        private readonly System.Windows.Controls.Button _btnClose;
        private readonly System.Windows.Controls.TextBlock _status;
        private readonly System.Windows.Controls.DataGrid _grid;

        private static readonly char[] CsvSpecialCharacters = { ';', '"', '\r', '\n' };

        private List<ArmMarkRow> _rows;
        private List<ArmMarkLengthGroup> _lengthGroups;
        private bool _busy;

        public ArmMarksWindow(ArmMarksSession session)
        {
            _session = session;

            Title = "Марки элементов арматуры";
            Width = 1240;
            Height = 650;
            MinWidth = 900;
            MinHeight = 450;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;

            var root = new System.Windows.Controls.DockPanel
            {
                LastChildFill = true,
                Margin = new Thickness(12)
            };

            // ---- фильтры ----
            var top = new System.Windows.Controls.WrapPanel
            {
                Margin = new Thickness(0, 0, 0, 8)
            };

            top.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "Раздел (необязательно)",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            _cmbSection = new System.Windows.Controls.ComboBox
            {
                Width = 200,
                IsEditable = true,
                Margin = new Thickness(0, 0, 12, 6),
                MaxDropDownHeight = 320
            };
            top.Children.Add(_cmbSection);

            top.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = "Марка конструкции",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            _cmbConstruction = new System.Windows.Controls.ComboBox
            {
                Width = 200,
                IsEditable = true,
                Margin = new Thickness(0, 0, 12, 6),
                MaxDropDownHeight = 320
            };
            _cmbSection.ItemsSource = new[] { ArmMarkService.AllFilter };
            top.Children.Add(_cmbConstruction);

            _chkOnly2D = new System.Windows.Controls.CheckBox
            {
                Content = "Только 2D (OST_DetailComponents)",
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 6),
                ToolTip = "Искать только среди деталей (2D), как арматурные кубики/детали. " +
                          "Снятая галочка ищет по всем элементам модели — дольше."
            };
            top.Children.Add(_chkOnly2D);

            _chkCollapseLength = new System.Windows.Controls.CheckBox
            {
                Content = "Схлопнуть длину",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 6),
                ToolTip = "Объединить строки одной марки, которые отличаются только длиной."
            };
            top.Children.Add(_chkCollapseLength);

            _btnFind = new System.Windows.Controls.Button
            {
                Content = "Найти",
                Width = 100,
                Height = 26,
                Margin = new Thickness(0, 0, 8, 6)
            };
            _btnFind.Click += (s, e) => FindRows();
            top.Children.Add(_btnFind);

            var hint = new System.Windows.Controls.TextBlock
            {
                Text = "Сортировка — щелчком по заголовку столбца.  " +
                       "В столбце «Новая марка» можно задать новое имя, затем «Применить в проекте».",
                Foreground = System.Windows.Media.Brushes.DimGray,
                FontStyle = FontStyles.Italic,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 6)
            };
            top.Children.Add(hint);

            System.Windows.Controls.DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            // ---- таблица ----
            _grid = new System.Windows.Controls.DataGrid
            {
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserSortColumns = true,
                IsReadOnly = false,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
                EnableRowVirtualization = true,
                EnableColumnVirtualization = true
            };

            _grid.Columns.Add(TextColumn("Марка элемента", "ElementMark", true, 120));
            _grid.Columns.Add(EditColumn("Новая марка", "NewMark", 130));
            var lengthColumn = TextColumn("Длина", nameof(ArmMarkRow.LengthText), true, 105);
            lengthColumn.SortMemberPath = nameof(ArmMarkRow.Length);
            _grid.Columns.Add(lengthColumn);
            _grid.Columns.Add(NumberColumn("ДлинаПшки", "LengthPshk"));
            _grid.Columns.Add(NumberColumn("ДлинаПшкиВысота", "LengthPshkHeight"));
            _grid.Columns.Add(NumberColumn("СуммаПшки", nameof(ArmMarkRow.PshkTotalLength)));
            _grid.Columns.Add(NumberColumn("ДлинаГшкиА", "LengthGshkA"));
            _grid.Columns.Add(NumberColumn("ДлинаГшкиВ", "LengthGshkB"));
            _grid.Columns.Add(NumberColumn("СуммаГшки", nameof(ArmMarkRow.GshkTotalLength)));
            _grid.Columns.Add(NumberColumn("Диаметр", "Diameter"));
            _grid.Columns.Add(NumberColumn("Количество", "Count", 90));
            _grid.Columns.Add(TextColumn("Вид", nameof(ArmMarkRow.ViewName), true, 210));

            // ---- низ ----
            var bottom = new System.Windows.Controls.DockPanel
            {
                Margin = new Thickness(0, 8, 0, 0)
            };

            _status = new System.Windows.Controls.TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = System.Windows.Media.Brushes.DimGray,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };

            var buttons = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _btnGoTo = new System.Windows.Controls.Button
            {
                Content = "Перейти",
                Width = 100,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Открыть вид из выбранной строки и выделить элемент."
            };
            _btnGoTo.Click += (s, e) =>
            {
                CommitEdits();
                _session.RequestNavigation(_grid.SelectedItem as ArmMarkRow);
            };
            buttons.Children.Add(_btnGoTo);

            _btnNumber = new System.Windows.Controls.Button
            {
                Content = "Пронумеровать",
                Width = 150,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = "Выдели строку с нужным префиксом (например, Ск1) — " +
                          "все строки с тем же префиксом будут перенумерованы " +
                          "в текущем порядке таблицы, начиная с 1."
            };
            _btnNumber.Click += (s, e) => NumberRows();
            buttons.Children.Add(_btnNumber);

            _btnApply = new System.Windows.Controls.Button
            {
                Content = "Применить в проекте",
                Width = 190,
                Height = 30,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _btnApply.Click += (s, e) => ApplyRows();
            buttons.Children.Add(_btnApply);

            _btnExportCsv = new System.Windows.Controls.Button
            {
                Content = "Выгрузить в CSV",
                Width = 135,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _btnExportCsv.Click += (s, e) => ExportCsv();
            buttons.Children.Add(_btnExportCsv);

            _btnClose = new System.Windows.Controls.Button
            {
                Content = "Закрыть",
                Width = 100,
                Height = 30,
                IsCancel = true
            };
            _btnClose.Click += (s, e) => Close();
            buttons.Children.Add(_btnClose);

            System.Windows.Controls.DockPanel.SetDock(buttons, Dock.Right);
            bottom.Children.Add(buttons);
            bottom.Children.Add(_status);

            System.Windows.Controls.DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(_grid);

            Content = root;

            _chkCollapseLength.Checked += (s, e) => UpdateLengthGrouping();
            _chkCollapseLength.Unchecked += (s, e) => UpdateLengthGrouping();
            _grid.SelectionChanged += (s, e) => UpdateActions();
            UpdateActions();
            _status.Text = "Введите марку конструкции и нажмите «Найти».";
        }

        private static System.Windows.Controls.DataGridTextColumn TextColumn(
            string header, string path, bool readOnly, double width)
        {
            var column = new System.Windows.Controls.DataGridTextColumn
            {
                Header = header,
                IsReadOnly = readOnly,
                Width = width,
                Binding = new System.Windows.Data.Binding(path) { Mode = BindingMode.OneWay }
            };
            return column;
        }

        private static System.Windows.Controls.DataGridTextColumn EditColumn(
            string header, string path, double width)
        {
            var column = new System.Windows.Controls.DataGridTextColumn
            {
                Header = header,
                IsReadOnly = false,
                Width = width,
                Binding = new System.Windows.Data.Binding(path)
                {
                    Mode = BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                }
            };
            return column;
        }

        private static System.Windows.Controls.DataGridTextColumn NumberColumn(
            string header, string path, double width = 105)
        {
            var column = new System.Windows.Controls.DataGridTextColumn
            {
                Header = header,
                IsReadOnly = true,
                Width = width,
                SortMemberPath = path,
                Binding = new System.Windows.Data.Binding(path)
                {
                    Mode = BindingMode.OneWay,
                    StringFormat = "0.###",
                    ConverterCulture = CultureInfo.CurrentCulture
                }
            };
            return column;
        }

        private void NumberRows()
        {
            CommitEdits();

            var selected = _grid.SelectedItem as ArmMarkRow;
            if (selected == null)
            {
                MessageBox.Show(this,
                    "Выдели строку, по префиксу которой нужно нумеровать " +
                    "(например, строку с маркой «Ск1»).",
                    "Нумерация марок",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string prefix = ExtractPrefix(selected.ElementMark);

            // Порядок строк — текущий порядок таблицы после сортировки.
            var ordered = new List<ArmMarkRow>();
            foreach (object item in _grid.Items)
            {
                var row = item as ArmMarkRow;
                if (row != null) ordered.Add(row);
            }

            int number = 0;
            foreach (ArmMarkRow row in ordered)
            {
                if (!string.Equals(ExtractPrefix(row.ElementMark), prefix,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                number++;
                row.NewMark = prefix + number.ToString(CultureInfo.InvariantCulture);
            }

            if (number > 0)
            {
                _grid.Items.Refresh();
                _grid.SelectedItem = selected;
                _status.Text = $"Пронумеровано строк: {number} " +
                               (prefix.Length == 0
                                   ? "(без префикса)"
                                   : $"(префикс «{prefix}»)") +
                               ". Нажми «Применить в проекте».";
            }
            else
            {
                _status.Text = "Подходящих строк не найдено.";
            }
        }

        /// <summary>Префикс марки: всё до последнего числового окончания.</summary>
        private static string ExtractPrefix(string mark)
        {
            string value = (mark ?? string.Empty).Trim();
            int i = value.Length;
            while (i > 0 && char.IsDigit(value[i - 1])) i--;
            return value.Substring(0, i).Trim();
        }

        private void FindRows()
        {
            CommitEdits();

            string section = (_cmbSection.Text ?? string.Empty).Trim();
            string construction = (_cmbConstruction.Text ?? string.Empty).Trim();

            if (!ArmMarkService.HasConstructionFilter(construction))
            {
                MessageBox.Show(this,
                    "Укажите точную марку конструкции, например Пм1.",
                    "Поиск марок",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _session.RequestLoad(section, construction, _chkOnly2D.IsChecked == true);
        }

        private void ApplyRows()
        {
            CommitEdits();
            CopyGroupedDrafts();
            _session.RequestApply(_rows);
        }

        private void UpdateLengthGrouping()
        {
            if (_rows == null) return;

            CommitEdits();
            CopyGroupedDrafts();
            ShowRows();
            _status.Text = TableSummary();
        }

        private void CopyGroupedDrafts()
        {
            if (_lengthGroups == null) return;

            foreach (ArmMarkLengthGroup group in _lengthGroups)
                group.CopyDraftToMembers();
        }

        private void ShowRows()
        {
            _lengthGroups = _chkCollapseLength.IsChecked == true ? ArmMarkLengthGroup.Create(_rows) : null;
            _grid.ItemsSource = _lengthGroups == null
                ? _rows
                : _lengthGroups.Select(group => group.DisplayRow).ToList();
        }

        private string TableSummary()
        {
            int rowCount = _lengthGroups?.Count ?? _rows.Count;
            return $"Строк: {rowCount}, элементов: {_rows.Sum(row => row.Count)}.";
        }

        private void ExportCsv()
        {
            CommitEdits();

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Выгрузить марки элементов в CSV",
                FileName = "Марки элементов.csv",
                Filter = "CSV (*.csv)|*.csv",
                DefaultExt = ".csv",
                AddExtension = true,
                RestoreDirectory = true
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true)))
                    WriteCsv(writer, _grid.Items.OfType<ArmMarkRow>());

                _status.Text = "CSV сохранён: " + Path.GetFileName(dialog.FileName);
            }
            catch (IOException ex)
            {
                ShowCsvError(ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowCsvError(ex);
            }
        }

        private void ShowCsvError(Exception error)
        {
            _status.Text = "Ошибка записи CSV.";
            MessageBox.Show(this, error.Message, "Выгрузка CSV", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        internal static void WriteCsv(TextWriter writer, IEnumerable<ArmMarkRow> rows)
        {
            writer.WriteLine("Марка элемента;Новая марка;Длина;ДлинаПшки;ДлинаПшкиВысота;СуммаПшки;" +
                             "ДлинаГшкиА;ДлинаГшкиВ;СуммаГшки;Диаметр;Количество;Вид");
            foreach (ArmMarkRow row in rows)
            {
                var fields = new[]
                {
                    row.ElementMark, row.NewMark, row.LengthText,
                    ArmMarkRow.FormatMeasurement(row.LengthPshk),
                    ArmMarkRow.FormatMeasurement(row.LengthPshkHeight),
                    ArmMarkRow.FormatMeasurement(row.PshkTotalLength),
                    ArmMarkRow.FormatMeasurement(row.LengthGshkA),
                    ArmMarkRow.FormatMeasurement(row.LengthGshkB),
                    ArmMarkRow.FormatMeasurement(row.GshkTotalLength),
                    ArmMarkRow.FormatMeasurement(row.Diameter),
                    row.Count.ToString(CultureInfo.CurrentCulture), row.ViewName
                };
                writer.WriteLine(string.Join(";", fields.Select(EscapeCsvField)));
            }
        }

        private static string EscapeCsvField(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.IndexOfAny(CsvSpecialCharacters) >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
        }

        private void CommitEdits()
        {
            try
            {
                _grid.CommitEdit(DataGridEditingUnit.Cell, true);
                _grid.CommitEdit(DataGridEditingUnit.Row, true);
            }
            catch
            {
            }
        }

        public void SetBusy(bool busy, string status)
        {
            _busy = busy;
            _btnFind.IsEnabled = !busy;
            _cmbSection.IsEnabled = !busy;
            _cmbConstruction.IsEnabled = !busy;
            _chkOnly2D.IsEnabled = !busy;
            _chkCollapseLength.IsEnabled = !busy;
            _grid.IsEnabled = !busy;
            UpdateActions();

            if (!string.IsNullOrEmpty(status))
                _status.Text = status;
        }

        private void UpdateActions()
        {
            var selected = _grid.SelectedItem as ArmMarkRow;
            _btnGoTo.IsEnabled = !_busy && selected?.ViewId != null;
            _btnNumber.IsEnabled = !_busy && selected != null;
            _btnApply.IsEnabled = !_busy && _rows?.Count > 0;
            _btnExportCsv.IsEnabled = _btnApply.IsEnabled;
        }

        public void OnResult(ArmMarksResult result)
        {
            string status = result.Message;
            if (result.Rows != null)
            {
                _rows = result.Rows;
                ShowRows();
                status = string.IsNullOrEmpty(status) ? TableSummary() : TableSummary() + " " + status;
            }

            if (result.Constructions != null)
                FillFilters(result);

            SetBusy(false, status);

            if (!result.Success && !string.IsNullOrEmpty(result.Message))
            {
                MessageBox.Show(this, result.Message, "Марки элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void FillFilters(ArmMarksResult result)
        {
            string sectionText = _cmbSection.Text;
            string constructionText = _cmbConstruction.Text;

            _cmbSection.ItemsSource = new[] { ArmMarkService.AllFilter }.Concat(result.Sections).ToList();
            _cmbSection.Text = sectionText;
            _cmbConstruction.ItemsSource = result.Constructions;
            _cmbConstruction.Text = constructionText;
        }
    }
}
