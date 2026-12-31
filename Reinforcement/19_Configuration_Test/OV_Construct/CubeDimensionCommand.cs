using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using static Reinforcement.CubeDimensionLayout;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class CubeDimensionCommand : IExternalCommand
    {
        private const string Caption = "Размеры кубиков перекрытия";
        private const string StandardFamily = "Кубик_Перекрытие_Прямоугольный";
        private const double Parallel = 1e-8;

        private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        private static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

        private sealed class Axis
        {
            internal Grid Grid;
            internal XYZ Origin, Normal, Tangent;
            internal double Min, Max;
            internal readonly List<Mark> Marks = new List<Mark>();
        }

        private sealed class Cube
        {
            internal FamilyInstance Instance;
            internal XYZ Center;
            internal Transform Frame;
            internal bool Selected;
            internal string SystemType;
            internal readonly List<(XYZ Direction, XYZ Origin, double Length)> Measured =
                new List<(XYZ, XYZ, double)>();
        }

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(data);
                var ui = data.Application.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument) return Explain("Откройте план перекрытия в проекте.");
                var doc = ui.Document;
                var selection = new HashSet<ElementId>(ui.Selection.GetElementIds());
                var view = Plan(doc, ui.ActiveView, selection);
                if (view == null)
                    return Explain("Откройте план перекрытия или выделите на листе один видовой экран с планом.");
                var report = new DrawingReport();
                var result = Run(doc, view, selection, report);
                var dialog = new TaskDialog(Caption) { MainContent = report.Summary, CommonButtons = TaskDialogCommonButtons.Close };
                if (report.Failures.Count > 0)
                {
                    dialog.ExpandedContent = report.Details;
                    dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Выделить проблемные кубики");
                }
                if (dialog.Show() == TaskDialogResult.CommandLink1) report.Select(ui);
                return result;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        internal static Result Run(Document doc, ViewPlan view, HashSet<ElementId> selection, DrawingReport report,
            bool fixSmallRotations = false, bool shortAtGrid = true)
        {
            if (view.AreAnnotationCategoriesHidden || view.GetCategoryHidden(new ElementId(BuiltInCategory.OST_Dimensions)))
                return report.Stop("Включите видимость размеров и аннотаций на плане.");
            var cubes = Cubes(doc, view, selection, report);
            if (!cubes.Values.Any(c => c.Selected))
                return report.Stop(selection.Count == 0 ? "На уровне плана нет видимых прямоугольных кубиков перекрытия."
                    : "Среди выделенных элементов нет видимых кубиков уровня плана. Для обработки плана снимите выделение.");

            var axes = Axes(doc, view);

            ReadDimensions(doc, view, cubes);
            if (fixSmallRotations) AlignSmallRotations(doc,view,cubes.Values,axes,report);
            int missing = 0, existing = 0, onGrid = 0, ready = 0, split = 0;
            foreach (var cube in cubes.Values)
            {
                foreach (var direction in new[] { cube.Frame.BasisX, cube.Frame.BasisY })
                {
                    var dimensions = cube.Measured.Where(d => IsParallel(d.Direction, direction)).ToList();
                    bool measured = dimensions.Count != 0;
                    if (cube.Selected && measured) existing++;
                    var axis = Nearest(axes, cube.Center, direction);
                    if (axis == null)
                    {
                        if (cube.Selected && !measured)
                        {
                            missing++;
                            string axisName = IsParallel(direction, cube.Frame.BasisX) ? "X" : "Y";
                            double angle = Math.Atan2(direction.Y, direction.X) * 180 / Math.PI;
                            double deviation = Math.Abs(angle - 90 * Math.Round(angle / 90));
                            string turn = deviation > 0.00001 ? $" (поворот от X/Y на {deviation:0.#####}°)" : "";
                            report.Fail(cube.Instance.Id.Value, NumberPrefix(cube.Instance) + axisName + " — нет подходящей прямой оси" + turn +
                                (deviation > 0.00001 && deviation <= 2 ? ". Проверьте поворот кубика перед оформлением" : ""));
                        }
                        continue;
                    }
                    var delta = cube.Center - axis.Origin;
                    double along = Mm(delta.DotProduct(axis.Normal));
                    if (cube.Selected && !measured)
                    {
                        if (Math.Abs(along) <= SamePosition) onGrid++;
                        else ready++;
                    }
                    if (!cube.Selected && !measured) continue;
                    double across = Mm(delta.DotProduct(axis.Tangent));
                    var coverage = new List<(double Min, double Max)>();
                    foreach (var dim in dimensions)
                    {
                        if (dim.Length <= 0) continue;
                        double start = Mm((dim.Origin - axis.Origin).DotProduct(axis.Tangent));
                        double end = start + Math.Sign(across - start) * dim.Length;
                        if (Math.Abs(across - start) <= dim.Length + SamePosition)
                            coverage.Add((Math.Min(start,end),Math.Max(start,end)));
                    }
                    axis.Marks.Add(new Mark
                    {
                        Id = cube.Instance.Id.Value, Along = along,
                        Across = across, SystemType = cube.SystemType, Coverage = coverage,
                        HalfAcross = HalfSize(cube, axis.Tangent),
                        Selected = cube.Selected, Measured = measured
                    });
                }
            }

            var jobs = new List<(Axis Axis, Chain Chain)>();
            foreach (var axis in axes.Where(a => a.Marks.Count != 0))
            {
                var chains = Build(axis.Marks, axis.Grid.Id.Value, view.Scale, shortAtGrid);
                Separate(chains, view.Scale);
                foreach (var chain in chains) jobs.Add((axis, chain));
            }

            var created = new List<Dimension>();
            var styles = new Styles(doc);
            var checks = new List<(Dimension Dim, Axis Axis, Chain Chain)>();
            void Failed(Axis axis, Chain chain, string reason)
            {
                foreach (var point in chain.Points.Where(p => p.Id != axis.Grid.Id.Value))
                    foreach (long id in point.SharedIds ?? new[] { point.Id })
                        report.Fail(id, NumberPrefix(cubes[id].Instance) + $"ось «{axis.Grid.Name}» — {reason}");
            }
            if (jobs.Count > 0)
            {
                using (var tx = new Transaction(doc, RevitAPI.GetTranzactionName(Caption)))
                {
                    tx.Start();
                    var failures = new InvalidDimensionReferencesPreprocessor();
                    failures.AttachTo(tx);
                    var fallbackOffsets = new Dictionary<Axis,double>();
                    void TryChain(Axis axis, Chain chain)
                    {
                        var dimension = Place(doc, view, axis, chain, cubes, styles.ForChain(chain.WitnessMm, shortAtGrid));
                        if (dimension != null)
                        {
                            failures.Track(dimension);
                            created.Add(dimension);
                            checks.Add((dimension, axis, chain));
                            return;
                        }
                        if (chain.Points.Count == 2)
                        {
                            Failed(axis, chain, "не удалось привязаться к центру семейства");
                            return;
                        }
                        // Одна плохая ссылка не должна лишать размеров остальных соседей.
                        split++;
                        var parts = chain.Points.Where(p => p.Id != axis.Grid.Id.Value)
                            .Select(p => MakeChain(new List<Mark> { p },axis.Grid.Id.Value,view.Scale)).ToList();
                        if (!fallbackOffsets.TryGetValue(axis, out double offset))
                            offset = jobs.Where(j => j.Axis == axis).Min(j => j.Chain.Offset);
                        foreach (var part in parts)
                        {
                            part.Offset = Math.Min(part.Offset, offset - 6 * view.Scale);
                            offset = part.Offset;
                        }
                        Separate(parts, view.Scale);
                        fallbackOffsets[axis] = parts.Min(p => p.Offset);
                        foreach (var part in parts) TryChain(axis, part);
                    }
                    foreach (var job in jobs) TryChain(job.Axis,job.Chain);
                    if (created.Count == 0) tx.RollBack();
                    else if (tx.Commit() != TransactionStatus.Committed)
                    {
                        foreach (var check in checks) Failed(check.Axis, check.Chain, "Revit отменил транзакцию");
                        return report.Stop("Revit отменил создание размеров.");
                    }
                }
            }

            foreach (var check in checks)
                if (!check.Dim.IsValidObject || !Valid(check.Dim, check.Chain))
                    Failed(check.Axis, check.Chain, "Revit отклонил или изменил привязку");
            int saved = created.Count(d => d.IsValidObject);
            int shared = ready - jobs.Sum(j => j.Chain.Points.Count - 1);
            var lines = new List<string> { "План «" + view.Name + "»",
                $"Кубиков в обработке — {cubes.Values.Count(c => c.Selected)}. Создано размерных линий — {saved}." };
            if (existing > 0) lines.Add("Уже образмерено направлений — " + existing + ".");
            if (split > 0) lines.Add("Цепочек заменено отдельными привязками — " + split + ".");
            if (shared > 0) lines.Add("Совпадающих привязок объединено — " + shared + ".");
            if (onGrid > 0) lines.Add("Центр на оси, нулевой размер пропущен — " + onGrid + ".");
            if (missing > 0) lines.Add("Нет подходящей прямой оси — " + missing + ".");
            if (styles.Fallback) lines.Add("Не удалось задать выносные линии. Для части размеров использован стандартный тип.");
            if (saved < created.Count) lines.Add("Revit отклонил размерных линий — " + (created.Count - saved) + ".");
            report.Lines.AddRange(lines);
            return Result.Succeeded;
        }

        // Подготовка для размеров не округляет координаты, не меняет стороны
        // местами и не снимает зеркальность. Только малый доворот на месте.
        private static void AlignSmallRotations(Document doc, ViewPlan view, IEnumerable<Cube> cubes,
            List<Axis> axes, DrawingReport report)
        {
            if (doc.ActiveView.Id != view.Id || view.GenLevel == null)
                throw new InvalidOperationException("Исправление поворотов доступно только на активном плане.");
            var changes = new List<(Cube Cube, double Angle)>();
            foreach (var cube in cubes)
            {
                if (!cube.Selected || cube.Measured.Count != 0) continue;
                XYZ x = cube.Frame.BasisX;
                double angle = Math.Atan2(x.Y,x.X);
                double turn = Math.Round(angle / (Math.PI/2)) * (Math.PI/2) - angle;
                if (Math.Abs(turn) <= Parallel || Math.Abs(turn) > Math.PI/1800) continue;
                if (Nearest(axes,cube.Center,x) != null || Nearest(axes,cube.Center,cube.Frame.BasisY) != null) continue;
                if (Nearest(axes,cube.Center,XYZ.BasisX) == null && Nearest(axes,cube.Center,XYZ.BasisY) == null) continue;
                var item = cube.Instance;
                if (!DrawingOptions.OnPlan(item,view) || item.IsHidden(view)) continue;
                if (item.Pinned || item.GroupId != ElementId.InvalidElementId)
                {
                    report.Fail(item.Id.Value, NumberPrefix(item) + "доворот пропущен — закреплён или входит в группу");
                    continue;
                }
                changes.Add((cube,turn));
            }
            if (changes.Count == 0) return;
            int count = 0;
            using (var tx = new Transaction(doc,RevitAPI.GetTranzactionName("Исправить малые повороты кубиков")))
            {
                tx.Start();
                foreach (var change in changes)
                using (var trial = new SubTransaction(doc))
                {
                    var cube = change.Cube;
                    var item = cube.Instance;
                    trial.Start();
                    try
                    {
                        ElementTransformUtils.RotateElement(doc,item.Id,
                            Line.CreateUnbound(cube.Center,XYZ.BasisZ),change.Angle);
                        doc.Regenerate();
                        var frame = item.GetTransform();
                        if (item.Location is LocationPoint location && location.Point.DistanceTo(cube.Center) < Ft(0.01)
                            && (IsParallel(frame.BasisX,XYZ.BasisX) || IsParallel(frame.BasisX,XYZ.BasisY))
                            && trial.Commit() == TransactionStatus.Committed)
                        {
                            cube.Frame = frame;
                            count++;
                            continue;
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                    if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack();
                    report.Fail(item.Id.Value,NumberPrefix(item) + "не удалось выровнять без смещения");
                }
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил выравнивание кубиков.");
            }
            report.Lines.Add($"Исправлено малых поворотов на уровне «{view.GenLevel.Name}» — {count}.");
        }

        private static string NumberPrefix(FamilyInstance item)
        {
            var p = item.LookupParameter("№ кубика");
            if (p == null || !p.HasValue) return "";
            string number = p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
            return string.IsNullOrWhiteSpace(number) || number == "0" ? "" : $"№ {number} · ";
        }

        internal static string ReadSystem(FamilyInstance item)
        {
            // Пустой параметр экземпляра не заменяем значением его типа.
            var parameter = item.LookupParameter("Тип системы") ?? item.Symbol?.LookupParameter("Тип системы");
            if (parameter == null || !parameter.HasValue) return "";
            return SystemKey(parameter.StorageType == StorageType.String ? parameter.AsString() : parameter.AsValueString());
        }

        internal static bool IsCube(FamilyInstance item)
        {
            string name = CubeSettings.CubeFamilyName?.Trim();
            bool Match(string value) => string.Equals(value, StandardFamily, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(name) && string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
            return Match(item.Symbol.FamilyName) || Match(item.Name);
        }

        private static Result Explain(string text)
        {
            TaskDialog.Show(Caption, text);
            return Result.Cancelled;
        }

        private static ViewPlan Plan(Document doc, View active, HashSet<ElementId> selection)
        {
            if (active is ViewPlan plan) return plan;
            if (!(active is ViewSheet sheet)) return null;
            var ports = sheet.GetAllViewports().Select(id => doc.GetElement(id)).OfType<Viewport>().ToList();
            var selected = ports.Where(p => selection.Contains(p.Id)).ToList();
            if (selected.Count > 0)
            {
                if (selected.Count != 1) return null;
                selection.Remove(selected[0].Id);
                return doc.GetElement(selected[0].ViewId) as ViewPlan;
            }
            var plans = ports.Select(p => doc.GetElement(p.ViewId)).OfType<ViewPlan>().ToList();
            return plans.Count == 1 ? plans[0] : null;
        }

        private static Dictionary<long, Cube> Cubes(Document doc, ViewPlan view, HashSet<ElementId> selection, DrawingReport report)
        {
            var result = new Dictionary<long, Cube>();
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (FamilyInstance item in collector.OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_GenericModel))
            {
                if (!IsCube(item) || !DrawingOptions.OnPlan(item, view)) continue;
                var frame = item.GetTransform();
                if (!(item.Location is LocationPoint location) || !IsParallel(frame.BasisZ, view.ViewDirection))
                {
                    if (selection.Count == 0 || selection.Contains(item.Id))
                        report.Fail(item.Id.Value, "нет точки вставки или кубик наклонён");
                    continue;
                }
                result.Add(item.Id.Value, new Cube { Instance = item, Center = location.Point, Frame = frame, SystemType = ReadSystem(item),
                    Selected = selection.Count == 0 || selection.Contains(item.Id) });
            }
            return result;
        }

        private static bool IsParallel(XYZ a, XYZ b) => a.CrossProduct(b).GetLength() < Parallel;

        private static List<Axis> Axes(Document doc, ViewPlan view)
        {
            var result = new List<Axis>();
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (Grid grid in collector.OfClass(typeof(Grid)))
            {
                if (!(grid.Curve is Line) || !grid.CanBeVisibleInView(view)) continue;
                foreach (var line in grid.GetCurvesInView(DatumExtentType.ViewSpecific, view).OfType<Line>())
                {
                    if (!line.IsBound) continue;
                    var tangent = line.Direction;
                    var positive = Math.Abs(tangent.DotProduct(view.RightDirection)) > 0.70710678
                        ? view.RightDirection : view.UpDirection;
                    if (tangent.DotProduct(positive) < 0) tangent = -tangent;
                    var normal = tangent.CrossProduct(view.ViewDirection).Normalize();
                    var start = line.GetEndPoint(0);
                    var end = line.GetEndPoint(1);
                    double length = (end - start).DotProduct(tangent);
                    result.Add(new Axis { Grid = grid, Origin = new XYZ(start.X, start.Y, view.GenLevel.ProjectElevation),
                        Tangent = tangent, Normal = normal, Min = Math.Min(0, length), Max = Math.Max(0, length) });
                }
            }
            return result.OrderBy(a => a.Grid.Id.Value).ToList();
        }

        private static Axis Nearest(List<Axis> axes, XYZ center, XYZ direction)
        {
            Axis best = null;
            double distance = double.MaxValue;
            foreach (var axis in axes)
            {
                if (!IsParallel(axis.Normal, direction)) continue;
                var delta = center - axis.Origin;
                double position = delta.DotProduct(axis.Tangent);
                if (position < axis.Min - Ft(1) || position > axis.Max + Ft(1)) continue;
                double d = Math.Abs(delta.DotProduct(axis.Normal));
                if (d < distance) { best = axis; distance = d; }
            }
            return best;
        }

        private static double HalfSize(Cube cube, XYZ tangent)
        {
            var param = cube.Instance.LookupParameter(IsParallel(tangent, cube.Frame.BasisX) ? "Ширина" : "Длина");
            if (param != null && param.StorageType == StorageType.Double && param.AsDouble() > 0)
                return Mm(param.AsDouble()) / 2;
            var box = cube.Instance.get_BoundingBox(null);
            if (box == null) return 100;
            var size = box.Max - box.Min;
            return Mm(Math.Abs(size.X * tangent.X) + Math.Abs(size.Y * tangent.Y)) / 2;
        }

        private static void ReadDimensions(Document doc, ViewPlan view, Dictionary<long, Cube> cubes)
        {
            // Учитываем ручные цепочки и сдвинутые размерные линии. Размер
            // между двумя гранями одного кубика не задаёт его положение.
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (Dimension dim in collector.OfClass(typeof(Dimension)))
            {
                if (dim.DimensionShape != DimensionShape.Linear || !(dim.Curve is Line line) ||
                    dim.References == null) continue;
                var ids = dim.References.Cast<Reference>().Select(r => r.ElementId.Value).Distinct().ToList();
                if (ids.Count < 2) continue;
                var style = dim.DimensionType;
                bool toElement = Styles.IsShort(style);
                double length = style?.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == 1
                    ? Mm(style.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_EXTENSION_BELOW)?.AsDouble() ?? 0) * view.Scale
                    : 0;
                foreach (long id in ids)
                    if (cubes.TryGetValue(id, out var cube))
                    {
                        // При нулевом зазоре линия тянется к последнему кубику.
                        // Промежуточным соосным кубикам второй размер не нужен.
                        double reach = toElement
                            ? Mm(Math.Abs((cube.Center - line.Origin).DotProduct(view.ViewDirection.CrossProduct(line.Direction))))
                            : length;
                        cube.Measured.Add((line.Direction, line.Origin, reach));
                    }
            }
        }

        private static List<Reference> References(Cube cube, XYZ direction)
        {
            var type = IsParallel(cube.Frame.BasisX, direction)
                ? FamilyInstanceReferenceType.CenterLeftRight : FamilyInstanceReferenceType.CenterFrontBack;
            var refs = new List<Reference>();
            void Read(FamilyInstanceReferenceType kind)
            {
                var found = cube.Instance.GetReferences(kind);
                if (found != null) refs.AddRange(found);
            }
            Read(type);
            if (refs.Count == 0)
            {
                Read(FamilyInstanceReferenceType.StrongReference);
                Read(FamilyInstanceReferenceType.WeakReference);
            }
            return refs;
        }

        // В Revit длина выносных линий общая для всего типа. Собственные
        // типы переиспользуем, исходные типы и размеры пользователя не меняем.
        private sealed class Styles
        {
            private readonly Document _doc;
            private readonly DimensionType _source;
            private readonly List<DimensionType> _types;
            private readonly Dictionary<int, DimensionType> _cache = new Dictionary<int, DimensionType>();
            internal bool Fallback;

            internal Styles(Document doc)
            {
                _doc = doc;
                _source = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.LinearDimensionType)) as DimensionType;
                _types = new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().ToList();
            }

            private const string ShortPrefix = "ЕС · Кубики до контура · ";

            internal static bool IsShort(DimensionType type) =>
                type != null && type.Name.StartsWith(ShortPrefix, StringComparison.Ordinal) && Matches(type, 0);

            internal DimensionType ForChain(int length, bool shortAtGrid)
            {
                // Ключ 0 — зазор до элемента 0 мм. Штатная привязка к сетке
                // даёт короткий штрих у оси, к семейству — до ближнего контура.
                if (shortAtGrid) length = 0;
                if (_source == null) { Fallback = true; return null; }
                if (_cache.TryGetValue(length, out var cached)) return cached;
                string name = length == 0 ? ShortPrefix + _source.Id.Value : $"ЕС · Кубики {length} мм · {_source.Id.Value}";
                var type = _types.FirstOrDefault(t => t.Name == name);
                if (type == null)
                {
                    using (var trial = new SubTransaction(_doc))
                    {
                        trial.Start();
                        try
                        {
                            type = _source.Duplicate(name) as DimensionType;
                            var control = type?.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL);
                            int mode = length == 0 ? 0 : 1;
                            if (control != null && control.AsInteger() != mode)
                            {
                                control.Set(mode);
                                if (mode == 0) _doc.Regenerate();
                            }
                            var size = type?.get_Parameter(length == 0 ? BuiltInParameter.WITNS_LINE_GAP_TO_ELT
                                : BuiltInParameter.DIM_WITNS_LINE_EXTENSION_BELOW);
                            if (size != null && !size.IsReadOnly) size.Set(Ft(length));
                            if (Matches(type, length) && trial.Commit() == TransactionStatus.Committed)
                                return _cache[length] = type;
                        }
                        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                        if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack();
                        type = null;
                    }
                }
                if (!Matches(type, length)) { Fallback = true; type = null; }
                return _cache[length] = type;
            }

            private static bool Matches(DimensionType type, int length)
            {
                var size = type?.get_Parameter(length == 0 ? BuiltInParameter.WITNS_LINE_GAP_TO_ELT
                    : BuiltInParameter.DIM_WITNS_LINE_EXTENSION_BELOW);
                return size != null && type.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == (length == 0 ? 0 : 1) &&
                    Math.Abs(Mm(size.AsDouble()) - length) < 0.001;
            }
        }

        private static Dimension Place(Document doc, ViewPlan view, Axis axis, Chain chain, Dictionary<long, Cube> cubes, DimensionType style)
        {
            var choices = chain.Points.Select(m => m.Id == axis.Grid.Id.Value
                ? new List<Reference> { new Reference(axis.Grid) } : References(cubes[m.Id], axis.Normal)).ToList();
            if (choices.Any(list => list.Count == 0)) return null;
            var basePoint = axis.Origin + axis.Tangent * Ft(chain.Offset);
            var line = Line.CreateBound(basePoint + axis.Normal * Ft(chain.Points.First().Along - 100),
                basePoint + axis.Normal * Ft(chain.Points.Last().Along + 100));
            int trials = choices.Max(list => list.Count);
            for (int k = 0; k < trials; k++)
            {
                using (var trial = new SubTransaction(doc))
                {
                    trial.Start();
                    try
                    {
                        var refs = new ReferenceArray();
                        foreach (var list in choices) refs.Append(list[k % list.Count]);
                        var dim = style == null ? doc.Create.NewDimension(view, line, refs)
                            : doc.Create.NewDimension(view, line, refs, style);
                        doc.Regenerate();
                        if (dim != null && Valid(dim, chain))
                        {
                            if (chain.OffsetPair) PositionSmallLabel(dim, view.Scale);
                            if (trial.Commit() == TransactionStatus.Committed) return dim;
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                    if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack();
                }
            }
            return null;
        }

        private static void PositionSmallLabel(Dimension dim, int scale)
        {
            var first = dim.Segments.get_Item(0);
            var last = dim.Segments.get_Item(1);
            var small = first.Value < last.Value ? first : last;
            var main = small == first ? last : first;
            if (!small.IsTextPositionAdjustable()) return;
            // Ориентацию определяем по геометрии: Revit может развернуть порядок ссылок.
            var towardGrid = (main.Origin - small.Origin).Normalize();
            double height = Mm(dim.DimensionType.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? Ft(2.5));
            double offset = Math.Max(3.0, 1.2 * height) * scale + 0.5 * Mm(small.Value.Value);
            if (Mm(main.Value.Value) < 6 * height * scale) towardGrid = -towardGrid;
            try { small.TextPosition = small.Origin + towardGrid * Ft(offset); }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { /* Оставляем штатный текст. */ }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { /* Размер остаётся действительным. */ }
        }

        private static bool Valid(Dimension dim, Chain chain)
        {
            var points = chain.Points;
            int count = points.Count - 1;
            // На неактивном плане AreReferencesAvailable бывает false даже для верной цепочки.
            if (dim.NumberOfSegments != (count == 1 ? 0 : count)) return false;
            var ids = dim.References.Cast<Reference>().Select(r => r.ElementId.Value).ToList();
            bool reverse = ids.Count > 0 && ids.First() == points.Last().Id;
            if (reverse) ids.Reverse();
            if (!ids.SequenceEqual(points.Select(p => p.Id))) return false;
            for (int i = 0; i < count; i++)
            {
                double? value = count == 1 ? dim.Value : dim.Segments.get_Item(reverse ? count - 1 - i : i).Value;
                if (!value.HasValue || Math.Abs(Mm(value.Value) - (points[i + 1].Along - points[i].Along)) > 0.05)
                    return false;
            }
            return true;
        }
    }
}
