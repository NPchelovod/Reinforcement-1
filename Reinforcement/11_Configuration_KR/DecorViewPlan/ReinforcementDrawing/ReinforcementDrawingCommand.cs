using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ReinforcementDrawingCommand : RevitCommandBase
    {
        internal const string Title = "Армирование оформление";

        protected override Result ExecuteCore(UIDocument uiDoc)
        {
            Document doc = uiDoc.Document;
            if (doc.IsFamilyDocument) return Explain("Откройте проект для размещения армирования.");
            if (uiDoc.ActiveView.ViewType == ViewType.Section)
            {
                var section = new ReinforcementDrawingWindow(false);
                new WindowInteropHelper(section) { Owner = uiDoc.Application.MainWindowHandle };
                section.SelectSection();
                section.ShowDialog();
                return Result.Cancelled;
            }
            if (!(uiDoc.ActiveView is ViewPlan plan))
                return Explain("Откройте план или разрез проекта.");

            var selected = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
            var floors = selected.OfType<Floor>().ToList();
            var lines = selected.OfType<FamilyInstance>().Where(SlabBarPlacement.IsSample).ToList();
            var walls = selected.OfType<Wall>().ToList();
            var points = selected.OfType<FamilyInstance>().Where(IsPoint).ToList();
            var staples = lines.Where(SlabBarPlacement.IsStapleSample).ToList();
            var straightBars = lines.Except(staples).ToList();
            bool straight = straightBars.Count > 0 || (floors.Count > 0 && points.Count == 0 && staples.Count == 0);
            var window = new ReinforcementDrawingWindow(straight);
            if (staples.Count > 0 && !straight) window.SelectStaples();
            new WindowInteropHelper(window) { Owner = uiDoc.Application.MainWindowHandle };

            Element Pick(Func<Element, bool> allow, string prompt) =>
                doc.GetElement(uiDoc.Selection.PickObject(ObjectType.Element, new PickFilter(allow), prompt));

            SlabBarPlacement slab = null, stapleSlab = null;
            FamilyInstance pointSample = null;
            WallSpan pointSpan = null;
            var selectedMarks = walls.Select(WallMark).ToList();
            window.SetSelectedMarks(selectedMarks);
            bool choose = window.IsStraight || window.IsStaple || (walls.Count > 0
                ? selectedMarks.Any(mark => !window.IgnoresWall(mark))
                : points.Count > 0);
            while (true)
            {
                if (choose)
                {
                    try
                    {
                        if (window.IsStraight || window.IsStaple)
                        {
                            var floor = floors.Count == 1 ? floors[0] :
                                (Floor)Pick(e => e is Floor, "Выберите фундаментную плиту или перекрытие");
                            bool auto = !window.PickRequested && lines.Count == 0;
                            var candidates = window.IsStaple ? staples : straightBars;
                            string prompt = auto ? "Выберите прямой стержень или линейное распределение скоб" :
                                window.IsStaple ? "Выберите образец линейного распределения скоб" :
                                "Выберите линейный элемент узла «ЕС_А-01_Прямая»";
                            var line = candidates.Count == 1 ? candidates[0] :
                                (FamilyInstance)Pick(e => SlabBarPlacement.IsSample(e) &&
                                    (auto || SlabBarPlacement.IsStapleSample((FamilyInstance)e) == window.IsStaple), prompt);
                            if (auto && SlabBarPlacement.IsStapleSample(line)) window.SelectStaples();
                            string label = line.Symbol.FamilyName + " · " + line.Name;
                            var placement = new SlabBarPlacement(floor, line, plan);
                            if (window.IsStaple)
                            {
                                stapleSlab = placement;
                                window.SetStaples(floor.Name, label, placement.Outline, placement.Existing,
                                    placement.MinLength, placement.SampleBar, placement.SampleStep);
                            }
                            else
                            {
                                slab = placement;
                                window.SetSlab(floor.Name, label, placement.Outline, placement.Existing, placement.MinLength);
                            }
                        }
                        else
                        {
                            var eligible = walls.Where(w => !window.IgnoresWall(WallMark(w))).ToList();
                            var wall = eligible.Count == 1 ? eligible[0] :
                                (Wall)Pick(e => e is Wall w && !window.IgnoresWall(WallMark(w)),
                                    "Выберите прямую стену с маркой вне списка исключений");
                            var span = WallSpan.Read(wall);
                            if (span == null)
                                return Explain("Выберите прямую вертикальную стену с двумя параллельными боковыми гранями.");
                            pointSample = points.Count == 1 ? points[0] :
                                (FamilyInstance)Pick(IsPoint, "Выберите точечный элемент узла «ЕС_А-01_Точка»");
                            pointSpan = span;
                            LoadPoints(window, doc, plan, wall, span, pointSample);
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException) { }
                    catch (InvalidOperationException error) { TaskDialog.Show(Title, error.Message); }
                }

                window.PickRequested = false;
                if (window.ShowDialog() == true) break;
                if (!window.PickRequested) return Result.Cancelled;
                choose = true;
            }
            if (window.IsStaple) return stapleSlab.Place(window.StapleLayout, true);
            if (window.IsStraight) return slab.Place(window.LineLayout);
            if (window.PointLayout == null) return Result.Cancelled;
            return PlacePoints(doc, pointSpan, pointSample, window.PointLayout);
        }

        private static string WallMark(Wall wall) =>
            wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";

        private static void LoadPoints(ReinforcementDrawingWindow window, Document doc, ViewPlan plan,
            Wall wall, WallSpan span, FamilyInstance sample)
        {
            var existing = new FilteredElementCollector(doc, plan.Id)
                .OfCategory(BuiltInCategory.OST_DetailComponents)
                .WherePasses(new FamilyInstanceFilter(doc, sample.GetTypeId()))
                .Select(e => e.Location as LocationPoint)
                .Where(p => p != null)
                .Select(p => span.Coordinates(p.Point))
                .ToList();

            var piers = span.ReadPiers(wall, plan);
            var joins = span.ReadJunctions(wall, plan, piers);
            window.SetWall(span.Length, span.Width, existing, wall.Name,
                sample.Symbol.FamilyName + " · " + sample.Name, piers, joins, WallMark(wall));
        }

        private static Result PlacePoints(Document doc, WallSpan span, FamilyInstance sample, WallPointLayout layout)
        {
            var origin = ((LocationPoint)sample.Location).Point;
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName("Армирование Точка")))
            {
                if (transaction.Start() != TransactionStatus.Started) return Result.Failed;
                for (int i = 0; i < 2 * layout.CountPerRow; i++)
                {
                    if (layout.Occupied.Contains(i)) continue;
                    var point = layout.Position(i);
                    XYZ delta = span.Position(point.Along, point.Across) - origin;
                    ElementTransformUtils.CopyElement(doc, sample.Id, new XYZ(delta.X, delta.Y, 0));
                }
                return transaction.Commit() == TransactionStatus.Committed ? Result.Succeeded : Result.Failed;
            }
        }

        private static bool IsPoint(Element e) => e is FamilyInstance && e.ViewSpecific &&
            e.Category?.BuiltInCategory == BuiltInCategory.OST_DetailComponents && e.Location is LocationPoint;

        private static Result Explain(string text)
        {
            TaskDialog.Show(Title, text);
            return Result.Cancelled;
        }

        private sealed class PickFilter : ISelectionFilter
        {
            private readonly Func<Element, bool> _allow;
            internal PickFilter(Func<Element, bool> allow) { _allow = allow; }
            public bool AllowElement(Element element) => _allow(element);
            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        private sealed class WallSpan
        {
            private XYZ _start, _along, _across;
            internal double Length { get; private set; }
            internal double Width { get; private set; }

            private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
            private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

            internal XYZ Position(double along, double across) =>
                _start + _along * Feet(along) + _across * Feet(across);

            internal (double Along, double Across) Coordinates(XYZ point) =>
                (Mm((point - _start).DotProduct(_along)), Mm((point - _start).DotProduct(_across)));

            // Сечение проходит по середине толщины. Между участками материала
            // остаются проёмы, в том числе вырезанные семействами дверей и окон.
            internal List<(double Start, double End)> ReadPiers(Wall wall, ViewPlan plan)
            {
                var segments = new List<(double Start, double End)>();
                try
                {
                    using (var range = plan.GetViewRange())
                    using (var options = new SolidCurveIntersectionOptions())
                    {
                        var level = wall.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level
                            ?? plan.GenLevel;
                        if (level == null) return segments;
                        double z = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
                        XYZ start = Position(0, Width / 2) + XYZ.BasisZ * (z - _start.Z);
                        var line = Line.CreateBound(start, start + _along * Feet(Length));
                        var geometry = wall.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
                        if (geometry == null) return segments;
                        foreach (var solid in geometry.OfType<Solid>().Where(s => s.Faces.Size > 0 && s.Volume > 0))
                        using (var intersection = solid.IntersectWithCurve(line, options))
                        {
                            for (int i = 0; i < intersection.SegmentCount; i++)
                            {
                                var curve = intersection.GetCurveSegment(i);
                                double a = Coordinates(curve.GetEndPoint(0)).Along;
                                double b = Coordinates(curve.GetEndPoint(1)).Along;
                                segments.Add((Math.Min(a, b), Math.Max(a, b)));
                            }
                        }
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException error)
                {
                    // При недоступном сечении обычная раскладка остаётся доступной.
                    AppErrors.LogError(error);
                    return new List<(double, double)>();
                }
                return WallPointLayout.MergePiers(segments, Length);
            }

            internal List<(double Start, double End, string Mark)> ReadJunctions(Wall wall, ViewPlan plan,
                List<(double Start, double End)> piers)
            {
                var joins = new List<(double Start, double End, string Mark)>();
                var box = wall.get_BoundingBox(null);
                if (box == null || piers.Count == 0) return joins;
                const double tolerance = 0.1; // мм
                var outline = new Outline(box.Min, box.Max);
                var neighbors = new FilteredElementCollector(wall.Document, plan.Id)
                    .OfClass(typeof(Wall))
                    .WherePasses(new BoundingBoxIntersectsFilter(outline, Feet(tolerance)))
                    .Cast<Wall>();

                foreach (var neighbor in neighbors)
                {
                    if (neighbor.Id == wall.Id || !((neighbor.Location as LocationCurve)?.Curve is Line axis) ||
                        Math.Abs(_along.DotProduct(axis.Direction)) > 1e-6) continue;

                    var other = Read(neighbor);
                    if (other == null) continue;
                    // Переносим реальные боковые грани на продольную ось нашей стены.
                    double a = Coordinates(other.Position(0, 0)).Along;
                    double b = Coordinates(other.Position(0, other.Width)).Along;
                    double left = Math.Min(a, b), right = Math.Max(a, b);
                    if (left < -tolerance || right > Length + tolerance ||
                        !piers.Any(p => p.Start <= left + tolerance && p.End >= right - tolerance)) continue;

                    // Коробка лишь отсеивает далёкие стены. На высоте сечения
                    // торец должен доходить до грани, а не проходить насквозь.
                    foreach (var part in other.ReadPiers(neighbor, plan))
                    {
                        double y0 = Coordinates(other.Position(part.Start, other.Width / 2)).Across;
                        double y1 = Coordinates(other.Position(part.End, other.Width / 2)).Across;
                        double min = Math.Min(y0, y1), max = Math.Max(y0, y1);
                        bool fromBelow = min < -tolerance && max >= -tolerance && max <= Width + tolerance;
                        bool fromAbove = max > Width + tolerance && min <= Width + tolerance && min >= -tolerance;
                        if (!fromBelow && !fromAbove) continue;

                        // Объединяем соосные примыкания в окне после фильтрации по марке.
                        joins.Add((Math.Max(0, left), Math.Min(Length, right), WallMark(neighbor)));
                        break;
                    }
                }
                return joins.OrderBy(j => j.Start).ToList();
            }

            internal static WallSpan Read(Wall wall)
            {
                if (!((wall.Location as LocationCurve)?.Curve is Line axis) ||
                    wall.WallType.Kind != WallKind.Basic || wall.CrossSection != WallCrossSection.Vertical)
                    return null;

                XYZ origin = axis.GetEndPoint(0);
                XYZ along = axis.Direction;
                XYZ across = XYZ.BasisZ.CrossProduct(along).Normalize();
                double start = double.NegativeInfinity, end = double.PositiveInfinity;
                var offsets = new List<double>();

                // Линия привязки не всегда проходит по центру. В узлах соединения
                // берём общий продольный участок наружной и внутренней граней.
                foreach (var side in new[] { ShellLayerType.Exterior, ShellLayerType.Interior })
                {
                    var points = HostObjectUtils.GetSideFaces(wall, side)
                        .Select(r => wall.GetGeometryObjectFromReference(r))
                        .OfType<PlanarFace>()
                        .Where(f => f.FaceNormal.CrossProduct(across).GetLength() < 1e-8)
                        .SelectMany(f => f.Triangulate().Vertices)
                        .Select(p => p - origin).ToList();
                    if (points.Count == 0) return null;
                    start = Math.Max(start, points.Min(p => p.DotProduct(along)));
                    end = Math.Min(end, points.Max(p => p.DotProduct(along)));
                    double offset = points[0].DotProduct(across);
                    if (points.Any(p => Math.Abs(p.DotProduct(across) - offset) > 1e-7)) return null;
                    offsets.Add(offset);
                }

                double width = offsets.Max() - offsets.Min();
                if (end <= start || width <= 0) return null;
                return new WallSpan
                {
                    _start = origin + along * start + across * offsets.Min(),
                    _along = along, _across = across,
                    Length = Mm(end - start), Width = Mm(width)
                };
            }
        }
    }
}
