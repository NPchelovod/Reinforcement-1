using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using Bar = Reinforcement.SlabBarLayout.Bar;
using Point2 = System.Windows.Point;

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
            bool section = WallStraightPlacement.IsSideView(uiDoc.ActiveView);
            if (!section && !(uiDoc.ActiveView is ViewPlan))
                return Explain("Откройте план, вертикальный разрез или фасад проекта.");

            var window = RevitModelessWindow.Show(uiDoc.Application, session => new ReinforcementDrawingWindow(session));
            window.SelectView(section);
            if (section)
            {
                var selected = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
                window.SelectWallStraight(!selected.OfType<Wall>().Any() &&
                    selected.Count(e => WallStraightPlacement.IsBar(e, uiDoc.ActiveView)) > 1);
            }
            else if (uiDoc.ActiveView is ViewPlan plan)
            {
                var selected = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
                var walls = selected.OfType<Wall>().ToList();
                var points = selected.OfType<FamilyInstance>().Where(IsPoint).ToList();
                if (walls.Count > 0 || points.Count > 0)
                {
                    window.SelectPoints(walls.Count == 0 && (points.Count > 1 || selected.OfType<Grid>().Any()));
                    window.ClearWallPreview();
                    var wall = walls.FirstOrDefault(w => !window.IgnoresWall(WallMark(w)));
                    if (wall != null && points.Count == 1 && window.PointSampleId == null && window.TolerancesValid)
                    {
                        var span = WallSpan.Read(wall, window.JoinTolerance + WallPointLayout.Tolerance);
                        if (span != null) LoadPoints(window, doc, plan, wall, span, points[0]);
                    }
                }
                else
                {
                    var floors = selected.OfType<Floor>().ToList();
                    var lines = selected.OfType<FamilyInstance>().Where(SlabBarPlacement.IsSample).ToList();
                    bool staples = lines.Count == 1 && SlabBarPlacement.IsStapleSample(lines[0]);
                    if (staples) window.SelectStaples();
                    else if (floors.Count > 0 || lines.Count > 0) window.SelectStraight();
                    if (floors.Count > 0 && lines.Count == 1)
                    {
                        window.ClearSlabPreview(staples);
                        try
                        {
                            var slab = new SlabBarPlacement(lines[0], plan);
                            ShowSlab(window, slab, floors[0], lines[0], slab.ReadOutline(floors[0]), staples);
                        }
                        catch (InvalidOperationException error) { window.SetSlabStatus(staples, error.Message); }
                        catch (Autodesk.Revit.Exceptions.ApplicationException error) { window.SetSlabStatus(staples, error.Message); }
                    }
                }
            }
            return Result.Succeeded;
        }

        private static void ShowSlab(ReinforcementDrawingWindow window, SlabBarPlacement slab,
            Floor floor, FamilyInstance sample, List<Point2> outline, bool staples)
        {
            string label = sample.Symbol.FamilyName + " · " + sample.Name;
            string name = $"Схема одной плиты · {floor.Name} · ID {floor.Id.Value}";
            if (staples)
                window.SetStaples(name, label, outline, slab.Existing, slab.MinLength, slab.SampleBar, slab.SampleStep);
            else
                window.SetSlab(name, label, outline, slab.Existing, slab.MinLength);
        }

        internal static string ExecuteSlabs(UIDocument uiDoc, ReinforcementDrawingWindow window, bool staples)
        {
            window.ClearSlabPreview(staples);
            if (!(uiDoc.ActiveView is ViewPlan plan)) return "Откройте план проекта.";
            var selected = uiDoc.Selection.GetElementIds().Select(uiDoc.Document.GetElement).ToList();
            var floors = selected.OfType<Floor>().ToList();
            var lines = selected.OfType<FamilyInstance>().Where(SlabBarPlacement.IsSample).ToList();
            if (floors.Count == 0 || lines.Count != 1)
                return $"Выделите плиты и ровно один линейный образец. Сейчас плит — {floors.Count}, образцов — {lines.Count}.";
            var sample = lines[0];
            if (SlabBarPlacement.IsStapleSample(sample) != staples)
                return staples ? "Выберите линейное распределение скоб." : "Выберите прямой стержень.";

            // Единое начало координат для всех плит позволяет сравнивать общие стороны.
            var slab = new SlabBarPlacement(sample, plan);
            var copies = new List<Bar>();
            int skipped = 0;
            string firstError = null;
            Floor preview = null;
            List<Point2> firstOutline = null;
            foreach (var floor in floors)
            {
                try
                {
                    var outline = slab.ReadOutline(floor);
                    string error = window.CalculateSlab(staples, outline, slab.MinLength, slab.Existing,
                        slab.SampleBar, out var layout);
                    if (error != null) throw new InvalidOperationException(error);
                    if (preview == null)
                    {
                        preview = floor;
                        firstOutline = outline;
                    }
                    for (int i = 0; i < layout.Bars.Count; i++)
                    {
                        if (layout.Existing.Contains(i)) continue;
                        copies.Add(layout.Bars[i]);
                        slab.Existing.Add(layout.Bars[i]);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException ||
                    error is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    skipped++;
                    firstError = firstError ?? $"Плита {floor.Id.Value}. {error.Message}";
                }
            }

            if (copies.Count > 1000 && TaskDialog.Show(Title,
                $"Создать {copies.Count} копий? Это может занять много времени.",
                TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No, TaskDialogResult.No) != TaskDialogResult.Yes)
                return "Размещение отменено.";
            if (copies.Count > 0 && slab.Place(copies, staples) != Result.Succeeded)
                return "Размещение отменено. Копии не сохранены.";
            if (preview != null) ShowSlab(window, slab, preview, sample, firstOutline, staples);
            string result = $"Обработано плит — {floors.Count - skipped} из {floors.Count}. Создано копий — {copies.Count}.";
            return skipped == 0 ? result : result + $" Пропущено — {skipped}. {firstError}";
        }

        internal static string WallMark(Wall wall) =>
            wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "";

        private static List<(double X, double Y)> FamilyPoints(Document doc, ViewPlan plan,
            FamilyInstance sample, out bool sampleOnPlan)
        {
            var familyId = sample.Symbol.Family.Id;
            var points = new List<(double X, double Y)>();
            sampleOnPlan = false;
            using (var collector = new FilteredElementCollector(doc, plan.Id))
            foreach (FamilyInstance element in collector.OfCategory(BuiltInCategory.OST_DetailComponents)
                .OfClass(typeof(FamilyInstance)))
            {
                if (!(element.Location is LocationPoint location) || element.Symbol.Family.Id != familyId) continue;
                if (element.Id == sample.Id) sampleOnPlan = true;
                points.Add((WallSpan.Mm(location.Point.X), WallSpan.Mm(location.Point.Y)));
            }
            return points;
        }

        private static void LoadPoints(ReinforcementDrawingWindow window, Document doc, ViewPlan plan,
            Wall wall, WallSpan span, FamilyInstance sample, List<(double X, double Y)> references = null)
        {
            var existing = span.ProjectPoints(FamilyPoints(doc, plan, sample, out _), window.DuplicateRadius).ToList();
            var piers = span.ReadPiers(wall, plan);
            var joins = span.ReadJunctions(wall, plan, piers);
            window.PreviewIds = (plan.UniqueId, wall.UniqueId, sample.UniqueId);
            window.SetWall(span.Length, span.Width, existing, wall.Name,
                sample.Symbol.FamilyName + " · " + sample.Name, piers, joins, WallMark(wall),
                references == null ? existing : span.ProjectPoints(references).ToList());
        }

        internal static void ReloadWallPreview(UIDocument uiDoc, ReinforcementDrawingWindow window)
        {
            var ids = window.PreviewIds;
            if (ids.Wall == null || !window.TolerancesValid) return;
            var doc = uiDoc.Document;
            if (!(uiDoc.ActiveView is ViewPlan plan) || plan.UniqueId != ids.Plan ||
                !(doc.GetElement(ids.Wall) is Wall wall) || !(doc.GetElement(ids.Sample) is FamilyInstance sample) ||
                !IsPoint(sample))
            {
                window.ClearWallPreview();
                return;
            }
            var span = WallSpan.Read(wall, window.JoinTolerance + WallPointLayout.Tolerance);
            if (span == null) window.ClearWallPreview();
            else LoadPoints(window, doc, plan, wall, span, sample);
        }

        private sealed class PointFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => IsPoint(element);
            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        internal static (string Id, string Label) PickSample(UIDocument uiDoc)
        {
            if (!(uiDoc.ActiveView is ViewPlan))
                throw new InvalidOperationException("Выберите образец на плане проекта.");
            var selection = uiDoc.Selection;
            var previous = selection.GetElementIds().ToList();
            try
            {
                var reference = selection.PickObject(ObjectType.Element, new PointFilter(),
                    "Укажите точку арматуры. Выделение стен сохранится.");
                var sample = (FamilyInstance)uiDoc.Document.GetElement(reference);
                return (sample.UniqueId, sample.Symbol.FamilyName + " · " + sample.Name + " · ID " + sample.Id.Value);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return (null, null); }
            finally
            {
                if (!new HashSet<ElementId>(previous).SetEquals(selection.GetElementIds()))
                    selection.SetElementIds(previous);
            }
        }

        internal static string ExecutePoints(UIDocument uiDoc, ReinforcementDrawingWindow window)
        {
            if (!window.TolerancesValid) return "Проверьте допуски примыканий и дублей.";
            window.ClearWallPreview();
            if (!(uiDoc.ActiveView is ViewPlan plan))
                return "Откройте план проекта и выделите стены и одну точку арматуры.";

            var doc = uiDoc.Document;
            var selected = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
            var walls = selected.OfType<Wall>().ToList();
            var points = selected.OfType<FamilyInstance>().Where(IsPoint).ToList();
            if (walls.Count == 0) return "Выделите хотя бы одну стену на плане.";
            if (window.PointSampleId == null && points.Count != 1)
                return $"Выберите отдельный образец или выделите одну точку вместе со стенами. Сейчас точек — {points.Count}.";

            var sample = window.PointSampleId == null ? points[0] : doc.GetElement(window.PointSampleId) as FamilyInstance;
            if (!IsPoint(sample)) return "Образец недоступен. Выберите точку арматуры заново.";
            var familyPoints = FamilyPoints(doc, plan, sample, out bool sampleOnPlan);
            if (!sampleOnPlan) return "Выберите точку арматуры на текущем плане.";
            var occupied = new WallPointIndex(window.DuplicateRadius);
            foreach (var point in familyPoints) occupied.AddExisting(point.X, point.Y);

            // Выравнивание по торцам опционально, защита от наложений действует всегда.
            var references = window.UseExistingPoints ? familyPoints : null;
            int duplicates = 0, spacingIssues = 0;
            var copies = new List<XYZ>();
            int excluded = 0, invalid = 0, processed = 0, simplified = 0, shortParts = 0;
            var notes = new List<string>();
            // Повторяющиеся соседи в цепочке стен читаются один раз за запуск.
            var spans = new Dictionary<long, WallSpan>();
            WallSpan GetSpan(Wall wall)
            {
                if (!spans.TryGetValue(wall.Id.Value, out var resultSpan))
                    spans[wall.Id.Value] = resultSpan = WallSpan.Read(wall, window.JoinTolerance + WallPointLayout.Tolerance);
                return resultSpan;
            }
            Wall previewWall = null;
            WallSpan previewSpan = null;
            foreach (var wall in walls)
            {
                if (window.IgnoresWall(WallMark(wall)))
                {
                    excluded++;
                    notes.Add($"ID {wall.Id.Value} — исключена по марке «{WallMark(wall)}».");
                    continue;
                }

                WallSpan span;
                WallPointLayout layout;
                try
                {
                    span = GetSpan(wall);
                    if (span == null)
                    {
                        invalid++;
                        notes.Add($"ID {wall.Id.Value} — нужна прямая вертикальная стена с параллельными гранями.");
                        continue;
                    }

                    var piers = span.ReadPiers(wall, plan);
                    var joins = window.IncludeJoins ? window.FilterJoins(span.ReadJunctions(wall, plan, piers, GetSpan)) : null;
                    string error = window.CalculatePoints(span.Length, span.Width, null,
                        piers, joins, out layout, references == null ? null : span.ProjectPoints(references));
                    if (error != null)
                    {
                        invalid++;
                        notes.Add($"ID {wall.Id.Value} — {error}");
                        continue;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException error)
                {
                    invalid++;
                    notes.Add($"ID {wall.Id.Value} — {error.Message}");
                    continue;
                }

                if (previewWall == null)
                {
                    previewWall = wall;
                    previewSpan = span;
                }
                processed++;
                foreach (string warning in layout.JunctionWarnings)
                    notes.Add($"ID {wall.Id.Value} — {warning}");
                if (layout.ReducedFrame)
                {
                    simplified++;
                    notes.Add($"ID {wall.Id.Value} — обрамление не поместилось. На тесных участках применён основной шаг.");
                }
                if (layout.SkippedSegments > 0)
                    notes.Add($"ID {wall.Id.Value} — участков без точек из-за отступов — {layout.SkippedSegments}.");
                shortParts += layout.SkippedSegments;
                bool completed = layout.ResolvePositions((along, across) =>
                {
                    var position = span.Position(along, across);
                    double x = WallSpan.Mm(position.X), y = WallSpan.Mm(position.Y);
                    if (!occupied.TryAdd(x, y, out var match))
                    {
                        duplicates++;
                        return (false, along + span.ProjectOffset(match.X - x, match.Y - y));
                    }
                    if (copies.Count == 1000 && TaskDialog.Show(Title,
                        "Будет создано более 1000 копий. Это может занять много времени. Продолжить?",
                        TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No, TaskDialogResult.No) != TaskDialogResult.Yes)
                        return null;
                    copies.Add(position);
                    return (true, along);
                });
                if (!completed) return "Размещение отменено. Точки не созданы.";
                if (layout.SpacingWarning != null)
                {
                    spacingIssues++;
                    notes.Add($"ID {wall.Id.Value} — {layout.SpacingWarning}");
                }
            }

            if (copies.Count > 0 && !PlacePoints(doc, sample, copies))
                return "Revit не удалось сохранить размещение точек.";

            string result = $"Обработано стен — {processed} из {walls.Count}. Создано точек — {copies.Count}.";
            if (spacingIssues > 0) result += $" Стен с превышением шага — {spacingIssues}. Проверьте замечания по ID.";
            if (duplicates > 0) result += $" Занято в радиусе {window.DuplicateRadius} мм — {duplicates}.";
            if (simplified > 0) result += $" Стен с неполным обрамлением — {simplified}.";
            if (shortParts > 0) result += $" Слишком коротких участков без точек — {shortParts}.";
            if (excluded > 0) result += $" Исключено по марке — {excluded}.";
            if (invalid > 0) result += $" Пропущено — {invalid}.";
            window.SetWallNotes(notes);
            if (previewWall != null)
            {
                try { LoadPoints(window, doc, plan, previewWall, previewSpan, sample, references); }
                catch (Autodesk.Revit.Exceptions.ApplicationException error) { AppErrors.LogError(error); }
            }
            return result;
        }

        private static bool PlacePoints(Document doc, FamilyInstance sample, List<XYZ> positions)
        {
            var origin = ((LocationPoint)sample.Location).Point;
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName("Армирование Точка")))
            {
                if (transaction.Start() != TransactionStatus.Started) return false;
                foreach (var position in positions)
                {
                    XYZ delta = position - origin;
                    ElementTransformUtils.CopyElement(doc, sample.Id, new XYZ(delta.X, delta.Y, 0));
                }
                return transaction.Commit() == TransactionStatus.Committed;
            }
        }

        internal static bool IsPoint(Element e) => e is FamilyInstance && e.ViewSpecific &&
            e.Category?.BuiltInCategory == BuiltInCategory.OST_DetailComponents && e.Location is LocationPoint;

        private static Result Explain(string text)
        {
            TaskDialog.Show(Title, text);
            return Result.Cancelled;
        }

        internal sealed class WallSpan
        {
            private XYZ _start, _along, _across;
            private double _innerStart, _innerEnd, _joinTolerance;
            private List<(double Start, double End)> _piers;
            private bool _miterStart, _miterEnd;
            internal double Length { get; private set; }
            internal double Width { get; private set; }

            internal static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
            private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

            internal XYZ Position(double along, double across) =>
                _start + _along * Feet(along) + _across * Feet(across);

            internal (double Along, double Across) Coordinates(XYZ point) =>
                (Mm((point - _start).DotProduct(_along)), Mm((point - _start).DotProduct(_across)));

            internal double ProjectOffset(double dx, double dy) => dx * _along.X + dy * _along.Y;

            internal IEnumerable<(double Along, double Across)> ProjectPoints(List<(double X, double Y)> points, double margin = 0)
            {
                double x = Mm(_start.X), y = Mm(_start.Y);
                double bx = _across.X, by = _across.Y;
                foreach (var point in points)
                {
                    double dx = point.X - x, dy = point.Y - y;
                    double across = dx * bx + dy * by;
                    if (across >= -margin - WallPointLayout.Tolerance && across <= Width + margin + WallPointLayout.Tolerance)
                        yield return (ProjectOffset(dx, dy), across);
                }
            }

            // Сечение проходит по середине толщины. Между участками материала
            // остаются проёмы, в том числе вырезанные семействами дверей и окон.
            internal List<(double Start, double End)> ReadPiers(Wall wall, View view, double? cutZ = null,
                double? bottom = null, double? top = null)
            {
                if (_piers != null) return _piers;
                var segments = new List<(double Start, double End)>();
                try
                {
                    double z;
                    if (view is ViewPlan plan)
                    {
                        using (var range = plan.GetViewRange())
                        {
                            var level = wall.Document.GetElement(range.GetLevelId(PlanViewPlane.CutPlane)) as Level
                                ?? plan.GenLevel;
                            if (level == null) return segments;
                            z = level.ProjectElevation + range.GetOffset(PlanViewPlane.CutPlane);
                        }
                    }
                    else z = cutZ.Value;
                    var geometry = wall.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
                    if (geometry == null) return segments;
                    var solids = geometry.OfType<Solid>().Where(s => s.Faces.Size > 0 && s.Volume > 0).ToList();
                    segments = Slice(solids, z);
                    if (bottom.HasValue && top.HasValue)
                        segments = WallStraightPlacement.CommonPiers(solids, bottom.Value, top.Value, segments,
                            height => Slice(solids, height));
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException error)
                {
                    // Без сечения нельзя исключить попадание точки в проём.
                    AppErrors.LogError(error);
                    return new List<(double, double)>();
                }
                _piers = segments;
                if (_piers.Count == 0) return _piers;
                // При соединении на ус ось обрывается посередине косого торца.
                // Обычные ряды ограничиваем общей частью граней. Угол добавит парная стена.
                var first = _piers[0];
                _miterStart = _innerStart > _joinTolerance &&
                    Math.Abs(first.Start - _innerStart / 2) <= _joinTolerance &&
                    first.End > _innerStart;
                if (_miterStart) _piers[0] = (_innerStart, first.End);
                int last = _piers.Count - 1;
                var final = _piers[last];
                _miterEnd = Length - _innerEnd > _joinTolerance &&
                    Math.Abs(final.End - (Length + _innerEnd) / 2) <= _joinTolerance &&
                    final.Start < _innerEnd;
                if (_miterEnd) _piers[last] = (final.Start, _innerEnd);
                return _piers;
            }

            private List<(double Start, double End)> Slice(List<Solid> solids, double z)
            {
                var segments = new List<(double Start, double End)>();
                XYZ start = Position(0, Width / 2) + XYZ.BasisZ * (z - _start.Z);
                var line = Line.CreateBound(start, start + _along * Feet(Length));
                using (var options = new SolidCurveIntersectionOptions())
                foreach (var solid in solids)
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
                return WallPointLayout.MergePiers(segments, Length);
            }

            internal List<(double Start, double End, string Mark)> ReadJunctions(Wall wall, View view,
                List<(double Start, double End)> piers, Func<Wall, WallSpan> getSpan = null, double? cutZ = null)
            {
                var joins = new List<(double Start, double End, string Mark)>();
                var box = wall.get_BoundingBox(null);
                if (box == null || piers.Count == 0) return joins;
                double tolerance = _joinTolerance;
                var outline = new Outline(box.Min, box.Max);
                // На боковом виде поперечная стена может быть за пределами глубины разреза.
                using (var collector = view is ViewPlan ? new FilteredElementCollector(wall.Document, view.Id)
                    : WallStraightPlacement.ModelNeighbors(wall, view))
                foreach (Wall neighbor in collector.OfClass(typeof(Wall))
                    .WherePasses(new BoundingBoxIntersectsFilter(outline, Feet(tolerance))))
                {
                    if (neighbor.Id == wall.Id || !((neighbor.Location as LocationCurve)?.Curve is Line axis) ||
                        Math.Abs(_along.DotProduct(axis.Direction)) > 1e-6) continue;

                    var other = getSpan == null ? Read(neighbor, _joinTolerance) : getSpan(neighbor);
                    if (other == null) continue;
                    // Переносим реальные боковые грани на продольную ось нашей стены.
                    double a = Coordinates(other.Position(0, 0)).Along;
                    double b = Coordinates(other.Position(0, other.Width)).Along;
                    double left = Math.Min(a, b), right = Math.Max(a, b);
                    if (left < -tolerance || right > Length + tolerance) continue;
                    bool miter = (_miterStart && Math.Abs(left) <= tolerance && Math.Abs(right - _innerStart) <= tolerance) ||
                        (_miterEnd && Math.Abs(right - Length) <= tolerance && Math.Abs(left - _innerEnd) <= tolerance);
                    if (!miter && !piers.Any(p => p.Start <= left + tolerance && p.End >= right - tolerance)) continue;

                    // Коробка лишь отсеивает далёкие стены. На высоте сечения
                    // торец должен доходить до грани, а не проходить насквозь.
                    foreach (var part in other.ReadPiers(neighbor, view, cutZ))
                    {
                        double y0 = Coordinates(other.Position(part.Start, other.Width / 2)).Across;
                        double y1 = Coordinates(other.Position(part.End, other.Width / 2)).Across;
                        double min = Math.Min(y0, y1), max = Math.Max(y0, y1);
                        bool fromBelow = min < -tolerance && max >= -tolerance && max <= Width + tolerance;
                        bool fromAbove = max > Width + tolerance && min <= Width + tolerance && min >= -tolerance;
                        if (!fromBelow && !fromAbove) continue;
                        if (miter)
                        {
                            // Обе стены должны подтверждать один и тот же прямоугольник стыка.
                            bool joined = (other._miterStart && Math.Abs(part.Start - other._innerStart) <= tolerance &&
                                    Math.Abs(other._innerStart - Width) <= tolerance) ||
                                (other._miterEnd && Math.Abs(part.End - other._innerEnd) <= tolerance &&
                                    Math.Abs(other.Length - other._innerEnd - Width) <= tolerance);
                            if (!joined || (fromBelow ? Math.Abs(max) : Math.Abs(min - Width)) > tolerance) continue;
                        }

                        // Расчёт объединяет совпадающие интервалы после фильтрации по марке.
                        joins.Add((Math.Max(0, left), Math.Min(Length, right), WallMark(neighbor)));
                        break;
                    }
                }
                return joins.OrderBy(j => j.Start).ToList();
            }

            internal static WallSpan Read(Wall wall, double joinTolerance)
            {
                if (!((wall.Location as LocationCurve)?.Curve is Line axis) ||
                    wall.WallType.Kind != WallKind.Basic || wall.CrossSection != WallCrossSection.Vertical)
                    return null;

                XYZ origin = axis.GetEndPoint(0);
                XYZ along = axis.Direction;
                XYZ across = XYZ.BasisZ.CrossProduct(along).Normalize();
                double start = double.PositiveInfinity, end = double.NegativeInfinity;
                double innerStart = double.NegativeInfinity, innerEnd = double.PositiveInfinity;
                var offsets = new List<double>();

                // Храним и полный габарит, и общий продольный участок обеих граней.
                foreach (var side in new[] { ShellLayerType.Exterior, ShellLayerType.Interior })
                {
                    var points = HostObjectUtils.GetSideFaces(wall, side)
                        .Select(r => wall.GetGeometryObjectFromReference(r))
                        .OfType<PlanarFace>()
                        .Where(f => f.FaceNormal.CrossProduct(across).GetLength() < 1e-8)
                        .SelectMany(f => f.Triangulate().Vertices)
                        .Select(p => p - origin).ToList();
                    if (points.Count == 0) return null;
                    double a = points.Min(p => p.DotProduct(along)), b = points.Max(p => p.DotProduct(along));
                    start = Math.Min(start, a);
                    end = Math.Max(end, b);
                    innerStart = Math.Max(innerStart, a);
                    innerEnd = Math.Min(innerEnd, b);
                    double offset = points[0].DotProduct(across);
                    if (points.Any(p => Math.Abs(p.DotProduct(across) - offset) > 1e-7)) return null;
                    offsets.Add(offset);
                }

                double width = offsets.Max() - offsets.Min();
                if (end <= start || width <= 0) return null;
                return new WallSpan
                {
                    _joinTolerance = joinTolerance,
                    _start = origin + along * start + across * offsets.Min(),
                    _along = along, _across = across,
                    _innerStart = Mm(innerStart - start), _innerEnd = Mm(innerEnd - start),
                    Length = Mm(end - start), Width = Mm(width)
                };
            }
        }
    }
}
