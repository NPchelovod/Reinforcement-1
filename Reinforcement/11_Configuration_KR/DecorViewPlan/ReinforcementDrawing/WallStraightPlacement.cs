using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using WallSpan = Reinforcement.ReinforcementDrawingCommand.WallSpan;

namespace Reinforcement
{
    // На боковой проекции два ряда по толщине дают одну линию.
    internal static class WallStraightPlacement
    {
        internal static bool IsSideView(View view) =>
            (view.ViewType == ViewType.Section || view.ViewType == ViewType.Elevation || view.ViewType == ViewType.Detail)
            && Math.Abs(view.UpDirection.DotProduct(XYZ.BasisZ)) > 1 - 1e-10;

        internal static Line Axis(FamilyInstance instance) => (instance.Location as LocationCurve)?.Curve as Line;

        internal static bool IsBar(Element element, View view) =>
            element is FamilyInstance instance && SlabBarPlacement.IsSample(instance) &&
            !SlabBarPlacement.IsStapleSample(instance) && Axis(instance).Direction.CrossProduct(view.UpDirection).GetLength() < 1e-7;

        private sealed class BarFilter : ISelectionFilter
        {
            private readonly View _view;
            internal BarFilter(View view) { _view = view; }
            public bool AllowElement(Element element) => IsBar(element, _view);
            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        internal static (string Id, string Label) Pick(UIDocument uiDoc)
        {
            var view = uiDoc.ActiveView;
            if (!IsSideView(view)) throw new InvalidOperationException("Откройте вертикальный разрез или фасад.");
            var selection = uiDoc.Selection;
            var previous = selection.GetElementIds().ToList();
            try
            {
                var reference = selection.PickObject(ObjectType.Element, new BarFilter(view),
                    "Укажите вертикальную прямую арматуры. Выделение стен сохранится.");
                var sample = (FamilyInstance)uiDoc.Document.GetElement(reference);
                return (sample.UniqueId, $"{sample.Symbol.FamilyName} · {sample.Name} · ID {sample.Id.Value}");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return (null, null); }
            finally
            {
                if (!new HashSet<ElementId>(previous).SetEquals(selection.GetElementIds()))
                    selection.SetElementIds(previous);
            }
        }

        internal static FilteredElementCollector ModelNeighbors(Wall wall, View view)
        {
            var collector = new FilteredElementCollector(wall.Document);
            var phase = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            if (phase != null && phase != ElementId.InvalidElementId)
                collector.WherePasses(new ElementPhaseStatusFilter(phase, new[] {
                    ElementOnPhaseStatus.Existing, ElementOnPhaseStatus.New, ElementOnPhaseStatus.Temporary }));
            return collector;
        }

        // Участок должен содержать материал на всей рабочей высоте прямой.
        // У прямоугольных проёмов границы сечения меняются у рёбер проёма.
        internal static List<(double Start, double End)> CommonPiers(List<Solid> solids, double bottom, double top,
            List<(double Start, double End)> piers, Func<double, List<(double Start, double End)>> slice)
        {
            var heights = new SortedSet<double> { bottom, top };
            foreach (var solid in solids)
            foreach (Edge edge in solid.Edges)
            foreach (var p in edge.Tessellate())
                if (p.Z > bottom && p.Z < top) heights.Add(p.Z);

            double previous = bottom;
            foreach (double z in heights)
            {
                if (piers.Count == 0) break;
                if (z - previous <= 1e-7) continue;
                double mid = (previous + z) / 2;
                previous = z;
                if (Math.Abs(mid - (bottom + top) / 2) < 1e-8) continue;
                var section = slice(mid);
                var common = new List<(double Start, double End)>();
                int a = 0, b = 0;
                while (a < piers.Count && b < section.Count)
                {
                    double left = Math.Max(piers[a].Start, section[b].Start);
                    double right = Math.Min(piers[a].End, section[b].End);
                    if (right - left > WallPointLayout.Tolerance) common.Add((left, right));
                    if (piers[a].End < section[b].End) a++;
                    else b++;
                }
                piers = common;
            }
            return piers;
        }

        internal static string Execute(UIDocument uiDoc, ReinforcementDrawingWindow window)
        {
            window.SetStraightNotes(new List<string>());
            var view = uiDoc.ActiveView;
            if (!IsSideView(view)) return "Откройте вертикальный разрез или фасад и выделите стены.";
            if (!window.TolerancesValid) return "Проверьте допуски примыканий и дублей.";
            var doc = uiDoc.Document;
            var selection = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
            var walls = selection.OfType<Wall>().ToList();
            if (walls.Count == 0) return "Выделите одну или несколько стен, показанных сбоку.";
            var samples = selection.OfType<FamilyInstance>().Where(e => IsBar(e, view)).ToList();
            if (window.StraightSampleId == null && samples.Count != 1)
                return "Выберите одну вертикальную прямую вместе со стенами или нажмите «Выбрать прямую».";
            var sample = window.StraightSampleId == null ? samples[0] : doc.GetElement(window.StraightSampleId) as FamilyInstance;
            if (!IsBar(sample, view)) return "Образец недоступен. Выберите вертикальную прямую заново.";

            var line = Axis(sample);
            var origin = line.GetEndPoint(0);
            double low = Math.Min(origin.Z, line.GetEndPoint(1).Z);
            double high = Math.Max(origin.Z, line.GetEndPoint(1).Z);
            double X(XYZ p) => WallSpan.Mm((p - origin).DotProduct(view.RightDirection));
            var existing = new List<double>();
            var occupied = new WallPointIndex(window.DuplicateRadius);
            bool found = false;
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (FamilyInstance instance in collector.OfCategory(BuiltInCategory.OST_DetailComponents)
                .OfClass(typeof(FamilyInstance)))
            {
                if (instance.Symbol.Family.Id != sample.Symbol.Family.Id || !IsBar(instance, view)) continue;
                var bar = Axis(instance);
                var p = bar.GetEndPoint(0);
                var q = bar.GetEndPoint(1);
                if (Math.Min(p.Z, q.Z) >= high - 1e-7 || Math.Max(p.Z, q.Z) <= low + 1e-7) continue;
                if (instance.Id == sample.Id) found = true;
                existing.Add(X(p));
                occupied.AddExisting(X(p), 0);
            }
            if (!found) return "Выберите прямую, видимую на текущем разрезе или фасаде.";

            var copies = new List<double>();
            var notes = new List<string>();
            int done = 0, duplicates = 0, junctions = 0;
            foreach (var wall in walls)
            {
                void Note(string text) => notes.Add($"ID {wall.Id.Value} — {text}");
                string mark = ReinforcementDrawingCommand.WallMark(wall);
                if (window.IgnoresWall(mark))
                {
                    Note($"исключена по марке «{mark}».");
                    continue;
                }
                WallPointLayout layout;
                double start, sign;
                try
                {
                    if (!((wall.Location as LocationCurve)?.Curve is Line axis) ||
                        axis.Direction.CrossProduct(view.RightDirection).GetLength() > 1e-6)
                    {
                        Note("стена должна быть прямой и параллельной плоскости вида.");
                        continue;
                    }
                    var span = WallSpan.Read(wall, window.JoinTolerance + WallPointLayout.Tolerance);
                    var box = wall.get_BoundingBox(null);
                    if (span == null || box == null)
                    {
                        Note("нужна вертикальная базовая стена с параллельными гранями.");
                        continue;
                    }
                    double bottom = Math.Max(low, box.Min.Z), top = Math.Min(high, box.Max.Z);
                    if (top - bottom <= 1e-7)
                    {
                        Note("образец не пересекает стену по высоте.");
                        continue;
                    }
                    double cutZ = (bottom + top) / 2;
                    var piers = span.ReadPiers(wall, view, cutZ, bottom, top);
                    var joins = window.IncludeJoins ?
                        window.FilterJoins(span.ReadJunctions(wall, view, piers, cutZ: cutZ)) : null;
                    start = X(span.Position(0, 0));
                    sign = Math.Sign(axis.Direction.DotProduct(view.RightDirection));
                    var anchors = existing.Select(x => ((x - start) * sign, span.Width / 2));
                    var error = window.CalculatePoints(span.Length, span.Width, null, piers, joins, out layout, anchors);
                    if (error != null) { Note(error); continue; }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException error)
                {
                    Note(error.Message);
                    continue;
                }

                bool completed = layout.ResolvePositions((along, across) =>
                {
                    double x = start + sign * along;
                    if (!occupied.TryAdd(x, 0, out var match))
                    {
                        duplicates++;
                        return (false, (match.X - start) * sign);
                    }
                    if (copies.Count == 1000 && TaskDialog.Show(ReinforcementDrawingCommand.Title,
                        "Будет создано более 1000 прямых. Продолжить?", TaskDialogCommonButtons.Yes |
                        TaskDialogCommonButtons.No, TaskDialogResult.No) != TaskDialogResult.Yes) return null;
                    copies.Add(x);
                    return (true, along);
                }, singleRow: true);
                if (!completed) return "Размещение отменено. Прямые не созданы.";
                done++;
                junctions += layout.Junctions.Count;
                foreach (var warning in layout.JunctionWarnings) Note(warning);
                if (layout.SpacingWarning != null) Note(layout.SpacingWarning);
                if (layout.ReducedFrame) Note("обрамление не поместилось, применён основной шаг.");
                if (layout.SkippedSegments > 0) Note($"коротких участков без прямых — {layout.SkippedSegments}.");
            }

            window.SetStraightNotes(notes);
            if (copies.Count > 0)
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName("Армирование стены — прямые")))
            {
                if (transaction.Start() != TransactionStatus.Started) return "Не удалось начать размещение прямых.";
                foreach (double x in copies)
                    ElementTransformUtils.CopyElement(doc, sample.Id,
                        view.RightDirection * UnitUtils.ConvertToInternalUnits(x, UnitTypeId.Millimeters));
                if (transaction.Commit() != TransactionStatus.Committed) return "Revit не сохранил прямые.";
            }
            return $"Стен — {done} из {walls.Count}. Примыканий — {junctions}. Создано прямых — {copies.Count}. Занято — {duplicates}.";
        }
    }
}
