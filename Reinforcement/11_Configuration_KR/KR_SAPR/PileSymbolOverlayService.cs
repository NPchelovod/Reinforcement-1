using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Point = System.Windows.Point;

namespace Reinforcement
{
    internal static class PileSymbolOverlayService
    {
        private const string InkTypeName = "ЕС BIM — УГО свай — чёрная заливка";
        private static readonly Regex NumberRange = new Regex(@"^[0-9]+(?:\s*[-–—]\s*[0-9]+)?$",
            RegexOptions.CultureInvariant);
        private static readonly StringComparer GroupComparer = StringComparer.OrdinalIgnoreCase;

        internal sealed class NumberRule
        {
            internal int First { get; }
            internal int Last { get; }
            internal PileSymbolPattern Pattern { get; }

            internal NumberRule(int first, int last, PileSymbolPattern pattern)
            {
                First = first;
                Last = last;
                Pattern = pattern;
            }
        }

        internal sealed class PlanData
        {
            internal ElementId ViewId { get; set; }
            internal string Name { get; set; }
            internal List<(string Name, int Count)> Groups { get; set; }
            internal int PileCount { get; set; }
        }

        internal static ViewPlan GetPlan(UIDocument uiDocument)
        {
            var view = uiDocument?.ActiveView as ViewPlan;
            if (view == null || view.IsTemplate || view.ViewType == ViewType.AreaPlan)
                throw new InvalidOperationException("Откройте план свай в проекте Revit.");
            return view;
        }

        internal static PlanData ReadPlan(UIDocument uiDocument, string groupParameter)
        {
            ViewPlan view = GetPlan(uiDocument);
            List<FamilyInstance> piles = CollectPiles(view);
            return new PlanData
            {
                ViewId = view.Id,
                Name = view.Name,
                PileCount = piles.Count,
                Groups = piles.Select(pile => ReadGroup(pile, groupParameter)).Where(value => value.Length > 0)
                    .GroupBy(value => value, GroupComparer)
                    .Select(group => (Name: group.Key, Count: group.Count()))
                    .OrderBy(group => SortNumber(group.Name)).ThenBy(group => group.Name, GroupComparer).ToList()
            };
        }

        internal static List<NumberRule> ReadRules(IEnumerable<(PileSymbolPattern Pattern, string Numbers)> rows)
        {
            var rules = new List<NumberRule>();
            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.Numbers)) continue;
                string text = Regex.Replace(row.Numbers, @"\s*([-–—])\s*", "$1");
                foreach (string part in Regex.Split(text.Trim(), @"[,;\s]+").Where(value => value.Length != 0))
                {
                    string[] ends = part.Split('-', '–', '—');
                    if (!NumberRange.IsMatch(part) || !TryNumber(ends[0], out int first)
                        || !TryNumber(ends[ends.Length - 1], out int last) || first > last)
                        throw new InvalidOperationException($"Неверный номер или диапазон «{part}» для знака «{row.Pattern.Name}».");
                    rules.Add(new NumberRule(first, last, row.Pattern));
                }
            }

            rules = rules.OrderBy(rule => rule.First).ThenBy(rule => rule.Last).ToList();
            for (int i = 1; i < rules.Count; i++)
            {
                if (rules[i].First <= rules[i - 1].Last)
                    throw new InvalidOperationException($"Позиция {rules[i].First} указана в нескольких диапазонах.");
            }
            return rules;
        }

        internal static string Apply(UIDocument uiDocument, ElementId viewId, string groupParameter,
            string positionParameter, Dictionary<string, PileSymbolPattern> groupRules,
            IReadOnlyList<NumberRule> numberRules, double sizeMm, double limitMm, bool onlySelected)
        {
            ViewPlan view = GetPlan(uiDocument);
            if (view.Id != viewId)
                throw new InvalidOperationException("Активный план сменился. Нажмите «Прочитать план».");

            Document document = view.Document;
            double size = UnitUtils.ConvertToInternalUnits(sizeMm, UnitTypeId.Millimeters);
            double limit = UnitUtils.ConvertToInternalUnits(limitMm, UnitTypeId.Millimeters);
            double z = view.GenLevel?.ProjectElevation ?? 0;
            XYZ right = view.RightDirection;
            XYZ up = view.UpDirection;
            List<FamilyInstance> piles = CollectPiles(view);
            int scopeCount = piles.Count;
            if (onlySelected)
            {
                var selection = new HashSet<ElementId>(uiDocument.Selection.GetElementIds());
                piles.RemoveAll(pile => !selection.Contains(pile.Id));
            }

            var targets = new List<(FamilyInstance Pile, XYZ Center, PileSymbolPattern Pattern)>();
            var matchedNumbers = new HashSet<int>();
            foreach (FamilyInstance pile in piles)
            {
                var location = (LocationPoint)pile.Location;
                PileSymbolPattern pattern = null;
                if (numberRules.Count > 0 && TryNumber(ReadValue(ReadParameter(pile, positionParameter, false), document),
                    out int number))
                {
                    NumberRule numberRule = numberRules.FirstOrDefault(rule => rule.First <= number && number <= rule.Last);
                    if (numberRule != null)
                    {
                        if (!matchedNumbers.Add(number))
                            throw new InvalidOperationException($"Несколько свай с номером {number}. Уточните выборку или параметр номера.");
                        pattern = numberRule.Pattern;
                    }
                }

                if (pattern == null && (groupRules.Count == 0
                    || !groupRules.TryGetValue(ReadGroup(pile, groupParameter), out pattern))) continue;
                XYZ point = location.Point;
                targets.Add((pile, new XYZ(point.X, point.Y, z), pattern));
            }

            long requestedNumbers = numberRules.Sum(rule => (long)rule.Last - rule.First + 1);
            long missingNumbers = requestedNumbers - matchedNumbers.Count;
            if (targets.Count == 0)
                return $"На плане нет свай по заданным правилам. Не найдено номеров: {missingNumbers}.";

            ElementId[] oldRegions = FindOldRegions(view, targets.Select(target => target.Center), right, up, limit);
            ElementId invisible = GetInvisibleLineStyle(document);
            double half = size / 2;
            foreach (PileSymbolPattern pattern in targets.Select(target => target.Pattern).Distinct())
            {
                foreach (Point[] polygon in pattern.Polygons)
                {
                    for (int i = 0; i < polygon.Length; i++)
                    {
                        if ((polygon[i] - polygon[(i + 1) % polygon.Length]).Length * half <= document.Application.ShortCurveTolerance)
                            throw new InvalidOperationException($"Размер квадрата слишком мал для знака «{pattern.Name}».");
                    }
                }
            }

            var masks = new List<ElementId>(targets.Count);
            var ink = new List<ElementId>();
            var outline = new[] { new Point(-1, -1), new Point(1, -1), new Point(1, 1), new Point(-1, 1) };
            using (var transaction = new Transaction(document, "Перерисовать УГО свай"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать изменение плана.");
                ElementId inkType = targets.Any(target => target.Pattern.Polygons.Length != 0)
                    ? GetInkType(document) : ElementId.InvalidElementId;
                if (oldRegions.Length > 0) document.Delete(oldRegions);

                foreach (var target in targets)
                {
                    try
                    {
                        var mask = FilledRegion.CreateMaskingRegion(document, view.Id,
                            new[] { MakeLoop(target.Center, right, up, half, outline) });
                        masks.Add(mask.Id);
                        foreach (Point[] polygon in target.Pattern.Polygons)
                        {
                            var region = FilledRegion.Create(document, inkType, view.Id,
                                new[] { MakeLoop(target.Center, right, up, half, polygon) });
                            if (invisible != ElementId.InvalidElementId) region.SetLineStyleId(invisible);
                            ink.Add(region.Id);
                        }
                    }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException(
                            $"Не удалось нарисовать «{target.Pattern.Name}» у сваи Id {target.Pile.Id.Value}. {error.Message}", error);
                    }
                }

                document.Regenerate();
                DetailElementOrderUtils.BringToFront(document, view, masks);
                if (ink.Count > 0) DetailElementOrderUtils.BringToFront(document, view, ink);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Не удалось сохранить изменения плана.");
            }

            string skipped = missingNumbers == 0 ? "" : $" Не найдено номеров: {missingNumbers}.";
            return $"Обновлено свай: {targets.Count} из {scopeCount}. Удалено старых областей: {oldRegions.Length}.{skipped}";
        }

        private static List<FamilyInstance> CollectPiles(ViewPlan view)
        {
            return new FilteredElementCollector(view.Document, view.Id).OfClass(typeof(FamilyInstance))
                .OfCategory(BuiltInCategory.OST_StructuralFoundation).Cast<FamilyInstance>()
                .Where(pile => pile.Location is LocationPoint && pile.SuperComponent == null).ToList();
        }

        private static string ReadGroup(FamilyInstance pile, string name)
        {
            string value = ReadValue(ReadParameter(pile, name, true), pile.Document);
            if (value.Length == 0 && GroupComparer.Equals(name, NumPiles.nameYGO))
                value = ReadValue(ReadParameter(pile, NumPiles.nameYGO2, true), pile.Document);
            int separator = value.LastIndexOf(':');
            if (separator >= 0 && value.Substring(separator + 1).TrimStart().StartsWith("УГО", StringComparison.OrdinalIgnoreCase))
                return value.Substring(separator + 1).Trim();
            return value;
        }

        private static Parameter ReadParameter(FamilyInstance pile, string name, bool fromType)
        {
            Parameter instance = GroupComparer.Equals(name, "Комментарии")
                ? pile.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)
                : GroupComparer.Equals(name, "Марка") ? pile.get_Parameter(BuiltInParameter.ALL_MODEL_MARK) : null;
            instance = instance ?? pile.LookupParameter(name);
            return fromType && (instance == null || !instance.HasValue)
                ? pile.Symbol?.LookupParameter(name) : instance;
        }

        private static string ReadValue(Parameter parameter, Document document)
        {
            if (parameter == null || !parameter.HasValue) return "";
            switch (parameter.StorageType)
            {
                case StorageType.String:
                    return (parameter.AsString() ?? "").Trim();
                case StorageType.Integer:
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                    return (document.GetElement(parameter.AsElementId())?.Name ?? "").Trim();
                default:
                    return (parameter.AsValueString() ?? "").Trim();
            }
        }

        private static bool TryNumber(string value, out int number) =>
            int.TryParse(value.Trim().TrimStart('№').Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number > 0;

        private static int SortNumber(string value) =>
            TryNumber(Regex.Match(value, @"[0-9]+").Value, out int number) ? number : int.MaxValue;

        private static ElementId[] FindOldRegions(ViewPlan view, IEnumerable<XYZ> centers, XYZ right, XYZ up, double limit)
        {
            const double tolerance = 1e-7;
            double reach = limit / 2 + tolerance;
            var cells = centers.Select(point => new Point(point.DotProduct(right), point.DotProduct(up)))
                .ToLookup(point => Cell(point, limit));
            return new FilteredElementCollector(view.Document).OwnedByView(view.Id).OfClass(typeof(FilledRegion))
                .Cast<FilledRegion>().Where(region =>
                {
                    var points = region.GetBoundaries().SelectMany(loop => loop.SelectMany(curve => curve.Tessellate()))
                        .Select(point => new Point(point.DotProduct(right), point.DotProduct(up))).ToList();
                    if (points.Count == 0) return false;
                    double minX = points.Min(point => point.X);
                    double maxX = points.Max(point => point.X);
                    double minY = points.Min(point => point.Y);
                    double maxY = points.Max(point => point.Y);
                    if (maxX - minX >= limit - tolerance || maxY - minY >= limit - tolerance) return false;

                    var cell = Cell(new Point((minX + maxX) / 2, (minY + maxY) / 2), limit);
                    for (long x = cell.X - 1; x <= cell.X + 1; x++)
                    for (long y = cell.Y - 1; y <= cell.Y + 1; y++)
                    {
                        if (cells[(x, y)].Any(center => minX >= center.X - reach && maxX <= center.X + reach
                            && minY >= center.Y - reach && maxY <= center.Y + reach))
                            return true;
                    }
                    return false;
                }).Select(region => region.Id).ToArray();
        }

        private static (long X, long Y) Cell(Point point, double step) =>
            ((long)Math.Floor(point.X / step), (long)Math.Floor(point.Y / step));

        private static CurveLoop MakeLoop(XYZ center, XYZ right, XYZ up, double half, Point[] polygon)
        {
            XYZ[] points = polygon.Select(point => center + right * (point.X * half) - up * (point.Y * half)).ToArray();
            var loop = new CurveLoop();
            for (int i = 0; i < points.Length; i++)
                loop.Append(Line.CreateBound(points[i], points[(i + 1) % points.Length]));
            return loop;
        }

        private static ElementId GetInvisibleLineStyle(Document document)
        {
            return FilledRegion.GetValidLineStyleIdsForFilledRegion(document).FirstOrDefault(id =>
                document.GetElement(id) is GraphicsStyle style
                && style.GraphicsStyleCategory?.Id.Value == (long)BuiltInCategory.OST_InvisibleLines)
                ?? ElementId.InvalidElementId;
        }

        private static ElementId GetInkType(Document document)
        {
            ElementId solid = new FilteredElementCollector(document).OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>().FirstOrDefault(element =>
                {
                    FillPattern pattern = element.GetFillPattern();
                    return pattern.IsSolidFill && pattern.Target == FillPatternTarget.Drafting;
                })?.Id;
            if (solid == null) throw new InvalidOperationException("В проекте нет сплошной штриховки для области заливки.");

            List<FilledRegionType> types = new FilteredElementCollector(document).OfClass(typeof(FilledRegionType))
                .Cast<FilledRegionType>().ToList();
            FilledRegionType existing = types.FirstOrDefault(type =>
                (type.Name == InkTypeName || type.Name.StartsWith(InkTypeName + " (", StringComparison.Ordinal))
                && type.ForegroundPatternId == solid && type.BackgroundPatternId == ElementId.InvalidElementId
                && type.IsMasking && type.ForegroundPatternColor.Red == 0 && type.ForegroundPatternColor.Green == 0
                && type.ForegroundPatternColor.Blue == 0);
            if (existing != null) return existing.Id;

            FilledRegionType template = types.FirstOrDefault();
            if (template == null) throw new InvalidOperationException("В проекте отсутствует тип области заливки.");
            var names = new HashSet<string>(types.Select(type => type.Name), StringComparer.OrdinalIgnoreCase);
            string name = InkTypeName;
            for (int suffix = 2; names.Contains(name); suffix++) name = $"{InkTypeName} ({suffix})";
            var ink = (FilledRegionType)template.Duplicate(name);
            ink.ForegroundPatternId = solid;
            ink.ForegroundPatternColor = new Color(0, 0, 0);
            ink.BackgroundPatternId = ElementId.InvalidElementId;
            ink.IsMasking = true;
            return ink.Id;
        }
    }
}

