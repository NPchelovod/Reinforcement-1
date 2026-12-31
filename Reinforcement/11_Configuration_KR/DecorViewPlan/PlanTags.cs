using Autodesk.Revit.DB;
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Point = Reinforcement.PlanTagLayout.Point;
using Box = Reinforcement.PlanTagLayout.Box;
using Stroke = Reinforcement.PlanTagLayout.Stroke;
using Position = Reinforcement.PlanTagLayout.Position;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed class PlanTags
    {
        internal sealed class Choice
        {
            internal long Id;
            internal string Label;
            public override string ToString() => Label;
        }

        private static BuiltInCategory Category(bool wall) =>
            wall ? BuiltInCategory.OST_WallTags : BuiltInCategory.OST_GenericModelTags;

        private static List<FamilySymbol> Types(Document doc, bool wall) =>
            new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(Category(wall))
                .Cast<FamilySymbol>().OrderBy(t => t.FamilyName).ThenBy(t => t.Name).ToList();

        internal static List<Choice> Choices(Document doc, bool wall)
        {
            var list = new List<Choice> { new Choice { Label = "Авто · по образцам в проекте" } };
            list.AddRange(Types(doc, wall).Select(t => new Choice { Id = t.Id.Value, Label = Label(t) }));
            return list;
        }

        private static string Label(FamilySymbol type) => type.FamilyName + " · " + type.Name;

        private readonly ViewPlan _view;
        private readonly Document _doc;
        private readonly DrawingReport _report;
        private readonly HashSet<long> _tagged = new HashSet<long>();
        private readonly List<IndependentTag> _visible;
        private readonly PlanTagLayout _layout = new PlanTagLayout();
        private readonly double _paper;
        private readonly XYZ _right, _up;
        private Point Paper(XYZ p) => new Point(p.DotProduct(_right)/_paper, p.DotProduct(_up)/_paper);
        private XYZ World(Point p, XYZ origin)
        {
            var start = Paper(origin);
            return origin + _right*((p.X-start.X)*_paper) + _up*((p.Y-start.Y)*_paper);
        }

        private static double Width(FamilySymbol type, bool wall)
        {
            var match = Regex.Match(type?.Name ?? "", @"Полка[_ ]*(\d+(?:[.,]\d+)?)\s*мм", RegexOptions.IgnoreCase);
            if (match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) && mm >= 2 && mm <= 60)
                return mm;
            return wall ? 10 : 7;
        }

        internal PlanTags(ViewPlan view, DrawingReport report)
        {
            _view = view;
            _doc = view.Document;
            _report = report;
            _paper = view.Scale / 304.8;
            _right = view.RightDirection;
            _up = view.UpDirection;
            _visible = new FilteredElementCollector(_doc, view.Id).OfClass(typeof(IndependentTag)).Cast<IndependentTag>().ToList();
            var owned = new FilteredElementCollector(_doc).OwnedByView(view.Id)
                .OfClass(typeof(IndependentTag)).Cast<IndependentTag>();
            var seen = new HashSet<long>();
            foreach (var tag in _visible.Concat(owned))
            {
                if (!seen.Add(tag.Id.Value) || tag.IsOrphaned || tag.IsMaterialTag) continue;
                foreach (var id in tag.GetTaggedLocalElementIds()) _tagged.Add(id.Value);
            }
        }

        private IEnumerable<Position> Locations(IEnumerable<IndependentTag> tags)
        {
            foreach (var tag in tags)
            {
                var head = Paper(tag.TagHeadPosition);
                var width = Width(_doc.GetElement(tag.GetTypeId()) as FamilySymbol,
                    tag.Category?.Id.Value == (long)BuiltInCategory.OST_WallTags);
                if (!tag.HasLeader || tag.LeaderEndCondition != LeaderEndCondition.Free || tag.IsOrphaned)
                {
                    yield return new Position(head, head, width, 0, head);
                    continue;
                }
                foreach (var reference in tag.GetTaggedReferences())
                {
                    if (!tag.IsLeaderVisible(reference)) continue;
                    var end = Paper(tag.GetLeaderEnd(reference));
                    Point? elbow = tag.HasLeaderElbow(reference) ? Paper(tag.GetLeaderElbow(reference)) : (Point?)null;
                    yield return new Position(end, head, width, 0, elbow);
                }
            }
        }

        internal string Audit(IEnumerable<IndependentTag> tags)
        {
            var map = new PlanTagLayout();
            ReadDimensions(map);
            return map.Audit(Locations(tags));
        }

        private void ReadDimensions(PlanTagLayout map)
        {
            foreach (Dimension dim in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Dimension)))
            {
                if (dim.DimensionShape != DimensionShape.Linear) continue;
                try
                {
                    if (!(dim.Curve is Line line)) continue;
                    var unit = line.Direction;
                    var normal = _view.ViewDirection.CrossProduct(unit);
                    var style = dim.DimensionType;
                    double height = (style?.get_Parameter(BuiltInParameter.TEXT_SIZE)?.AsDouble() ?? 0) * 304.8;
                    if (height < 1 || height > 10) height = 2.5;
                    double fixedLength = style?.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_CNTRL)?.AsInteger() == 1
                        ? style.get_Parameter(BuiltInParameter.DIM_WITNS_LINE_EXTENSION_BELOW)?.AsDouble() ?? 0 : 0;
                    double side = 0;
                    foreach (Reference r in dim.References)
                    {
                        var element = _doc.GetElement(r.ElementId);
                        if (element is Grid) continue;
                        var location = element?.Location;
                        var p = (location as LocationPoint)?.Point;
                        if (p == null && location is LocationCurve curve && curve.Curve.IsBound)
                            p = curve.Curve.Evaluate(0.5, true);
                        if (p == null) continue;
                        double delta = (p-line.Origin).DotProduct(normal);
                        if (Math.Abs(delta) > Math.Abs(side)) side = delta;
                    }
                    double length = fixedLength > 0 ? fixedLength : Math.Min(Math.Abs(side), 35*_paper);
                    void Witness(XYZ at)
                    {
                        if (length <= 0 || side == 0) return;
                        XYZ dir = normal*Math.Sign(side);
                        map.Witness.Add(new Stroke(Paper(at - dir*(_paper*1.6)), Paper(at + dir*length)));
                    }

                    int count = dim.NumberOfSegments;
                    for (int i=0; i<Math.Max(1,count); ++i)
                    {
                        var part = count == 0 ? null : dim.Segments.get_Item(i);
                        XYZ mid = part == null ? dim.Origin : part.Origin;
                        double? value = part == null ? dim.Value : part.Value;
                        if (mid == null || !value.HasValue) continue;
                        XYZ half = unit*(value.Value/2);
                        var a = mid-half;
                        var b = mid+half;
                        map.Dimensions.Add(new Stroke(Paper(a-unit*_paper), Paper(b+unit*_paper)));
                        Witness(a);
                        Witness(b);
                        XYZ text = mid;
                        try { text = (part == null ? dim.TextPosition : part.TextPosition) ?? mid; }
                        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                        string label = (part == null ? dim.ValueString : part.ValueString) ?? "";
                        double w = Math.Max(2.4, height*0.31*Math.Max(2,label.Length) + 0.7);
                        double h = height*0.65 + 0.6;
                        double x = Math.Abs(unit.DotProduct(_right)), y = Math.Abs(unit.DotProduct(_up));
                        var center = Paper(text);
                        double dx = w*x+h*y, dy = w*y+h*x;
                        map.Text.Add(new Box(center.Shift(-dx,-dy), center.Shift(dx,dy)));
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            }
        }

        private void ReadObstacles()
        {
            if (_view.CropBoxActive)
            {
                var crop = _view.CropBox;
                _layout.Crop = new Box(Paper(crop.Transform.OfPoint(crop.Min)), Paper(crop.Transform.OfPoint(crop.Max)));
            }
            ReadDimensions(_layout);
            _layout.Fixed.AddRange(Locations(_visible));
            foreach (Grid grid in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Grid)))
                if (grid.Curve is Line line && line.IsBound)
                    _layout.Axes.Add(new Stroke(Paper(line.GetEndPoint(0)), Paper(line.GetEndPoint(1))));
            foreach (Wall wall in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Wall)))
            {
                if (!((wall.Location as LocationCurve)?.Curve is Line line) || !line.IsBound) continue;
                var a = Paper(line.GetEndPoint(0));
                var b = Paper(line.GetEndPoint(1));
                if (Math.Abs(a.X-b.X)<0.1 || Math.Abs(a.Y-b.Y)<0.1)
                    _layout.Objects.Add(new Box(a,b,wall.Width/2/_paper+0.5));
                else _layout.Axes.Add(new Stroke(a,b));
            }
        }

        private bool UsesArrow(FamilySymbol type)
        {
            var arrow = type.get_Parameter(BuiltInParameter.LEADER_ARROWHEAD);
            var id = arrow?.StorageType == StorageType.ElementId ? arrow.AsElementId() : null;
            string name = id != null && id.Value > 0 ? _doc.GetElement(id)?.Name ?? "" : "";
            if (Regex.IsMatch(name, "точк|круж|dot|circle|tick|засеч", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(name, "стрел|arrow|треуг|triangle", RegexOptions.IgnoreCase)) return true;
            return Regex.IsMatch(type.Name, "стрелк|arrow", RegexOptions.IgnoreCase);
        }

        // Получаем обе грани в середине стены. Линия привязки Revit может
        // проходить по отделке или по грани ядра, поэтому одной толщины мало.
        private Func<double,double,Point> Contour(Element item, XYZ origin)
        {
            if (item is Wall wall && (wall.Location as LocationCurve)?.Curve is Curve path)
            {
                var tangent = path.ComputeDerivatives(0.5, true).BasisX.Normalize();
                var normal = new XYZ(-tangent.Y,tangent.X,0).Normalize();
                double nx = normal.DotProduct(_right), ny = normal.DotProduct(_up);
                double? lo = null, hi = null;
                var geometry = wall.get_Geometry(new Options());
                if (geometry != null)
                foreach (var solid in geometry.OfType<Solid>())
                foreach (var face in solid.Faces.OfType<PlanarFace>())
                {
                    double direction = face.FaceNormal.DotProduct(normal);
                    if (Math.Abs(direction) < 0.99999) continue;
                    double offset = (face.Origin-origin).DotProduct(normal);
                    // Исключаем параллельные откосы в примыканиях.
                    if (Math.Abs(offset) > wall.Width + 1e-5) continue;
                    var bounds = face.GetBoundingBox();
                    var mid = face.Evaluate((bounds.Min+bounds.Max)*0.5);
                    var at = new XYZ(origin.X,origin.Y,mid.Z)+normal*offset;
                    var projection = face.Project(at);
                    if (projection == null || projection.Distance > 1e-5) continue;
                    if (direction < 0) lo = Math.Min(lo ?? offset,offset);
                    else hi = Math.Max(hi ?? offset,offset);
                }
                double lower = lo ?? (hi.HasValue ? hi.Value-wall.Width : -wall.Width/2);
                double upper = hi ?? (lo.HasValue ? lo.Value+wall.Width : wall.Width/2);
                var left = Paper(origin+normal*lower);
                var right = Paper(origin+normal*upper);
                return (dx,dy) => dx*nx+dy*ny > 0 ? right : left;
            }

            if (item is FamilyInstance cube)
            {
                var frame = cube.GetTransform();
                double halfX = (cube.LookupParameter("Ширина")?.AsDouble() ?? 0)/(2*_paper);
                double halfY = (cube.LookupParameter("Длина")?.AsDouble() ?? 0)/(2*_paper);
                if (halfX <= 0 || halfY <= 0) return null;
                double xx = frame.BasisX.DotProduct(_right), xy = frame.BasisX.DotProduct(_up);
                double yx = frame.BasisY.DotProduct(_right), yy = frame.BasisY.DotProduct(_up);
                var center = Paper(origin);
                return (dx,dy) =>
                {
                    double ratio = Math.Max(Math.Abs(dx*xx+dy*xy)/halfX, Math.Abs(dx*yx+dy*yy)/halfY);
                    return center.Shift(dx/ratio, dy/ratio);
                };
            }
            return null;
        }

        private FamilySymbol Resolve(bool wall, long selected, HashSet<long> ids)
        {
            var types = Types(_doc, wall);
            if (selected != 0) return types.FirstOrDefault(t => t.Id.Value == selected);
            if (types.Count < 2) return types.FirstOrDefault();

            // Образец должен ссылаться именно на наши элементы. На плане могут быть
            // десятки других семейств обобщённых моделей со своими марками.
            var byId = types.ToDictionary(t => t.Id.Value);
            FamilySymbol Sample(IEnumerable<IndependentTag> tags) => tags
                .Where(t => byId.ContainsKey(t.GetTypeId().Value) && !t.IsOrphaned
                    && t.GetTaggedLocalElementIds().Any(id => ids.Contains(id.Value)))
                .GroupBy(t => t.GetTypeId().Value).OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key).Select(g => byId[g.Key]).FirstOrDefault();

            var local = Sample(_visible);
            if (local != null) return local;
            if (!wall)
            {
                string Key(string value) => PlanDimensions.FamilyKey(value).Replace(" ", "").Replace("_", "");
                var standard = types.FirstOrDefault(t => Key(t.FamilyName) == Key("ADSK_Марка_Обобщенная модель")
                    && Key(t.Name) == Key("Позиция_Полка_5мм"));
                if (standard != null) return standard;
            }
            return Sample(new FilteredElementCollector(_doc).OfClass(typeof(IndependentTag))
                .OfCategory(Category(wall)).Cast<IndependentTag>());
        }

        internal void Run(DrawingOptions options)
        {
            var targets = new List<(Element Element, XYZ Point, bool Wall)>();
            void Add(Element element, XYZ point, bool wall)
            {
                if (point == null)
                {
                    if (!_tagged.Contains(element.Id.Value)) _report.Fail(element.Id.Value, "марка — нет точки привязки");
                    return;
                }
                var anchor = new XYZ(point.X, point.Y, _view.GenLevel.ProjectElevation);
                targets.Add((element, anchor, wall));
                if (!wall) _layout.Objects.Add(new Box(Paper(anchor), Paper(anchor), 2));
            }
            if (options.TagWalls)
                foreach (Wall wall in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Wall)))
                    if (DrawingOptions.IsWall(wall, _view, options.Prefix))
                    {
                        var path = (wall.Location as LocationCurve)?.Curve;
                        Add(wall, path != null && path.IsBound ? path.Evaluate(0.5, true) : null, true);
                    }
            if (options.TagCubes)
                foreach (FamilyInstance cube in new FilteredElementCollector(_doc, _view.Id)
                    .OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_GenericModel))
                    if (CubeDimensionCommand.IsCube(cube) && DrawingOptions.OnPlan(cube, _view)) Add(cube, (cube.Location as LocationPoint)?.Point, false);

            var batches = new List<(string Label, FamilySymbol Type, int Skipped, List<(Element Element, XYZ Point)> Items)>();
            foreach (bool wall in new[] { true, false })
            {
                if (!(wall ? options.TagWalls : options.TagCubes)) continue;
                string label = wall ? "Марки стен" : "Марки отверстий";
                var all = targets.Where(t => t.Wall == wall).OrderBy(t => t.Element.Id.Value).ToList();
                var todo = all.Where(t => !_tagged.Contains(t.Element.Id.Value)).ToList();
                int skipped = all.Count - todo.Count;
                if (todo.Count == 0)
                {
                    _report.Lines.Add(label + (skipped == 0 ? " — нет подходящих элементов." : $" — уже стоят на всех ({skipped})."));
                    continue;
                }
                if (_view.GetCategoryHidden(new ElementId(Category(wall))))
                {
                    _report.Lines.Add(label + " — включите видимость категории марок на плане.");
                    continue;
                }
                var type = Resolve(wall, wall ? options.WallType : options.CubeType,
                    new HashSet<long>(all.Select(t => t.Element.Id.Value)));
                if (type == null)
                {
                    _report.Lines.Add(label + " — выберите тип в списке. Если список пуст, загрузите семейство марок и откройте окно заново.");
                    foreach (var target in todo) _report.Fail(target.Element.Id.Value, "тип марки не определён");
                    continue;
                }
                var width = Width(type,wall);
                bool arrow = UsesArrow(type);
                foreach (var item in todo)
                    _layout.Add(item.Element.Id.Value, Paper(item.Point), width, wall ? 1.5 : 0.9,
                        arrow ? Contour(item.Element,item.Point) : null);
                batches.Add((label, type, skipped, todo.Select(t=>(t.Element,t.Point)).ToList()));
            }
            if (batches.Count == 0) return;
            ReadObstacles();
            var places = _layout.Solve();
            foreach (var batch in batches)
            {
                var type = batch.Type;
                var label = batch.Label;
                var todo = batch.Items;
                int created = 0;
                using (var tx = new Transaction(_doc, RevitAPI.GetTranzactionName(label)))
                {
                    tx.Start();
                    if (!type.IsActive) { type.Activate(); _doc.Regenerate(); }
                    foreach (var item in todo)
                    {
                        using (var step = new SubTransaction(_doc))
                        {
                            step.Start();
                            try
                            {
                                var position = places[item.Element.Id.Value];
                                var head = World(position.Head,item.Point);
                                var reference = new Reference(item.Element);
                                var tag = IndependentTag.Create(_doc, type.Id, _view.Id, reference, true,
                                    TagOrientation.Horizontal, item.Point);
                                if (!tag.CanLeaderEndConditionBeAssigned(LeaderEndCondition.Free))
                                    throw new InvalidOperationException("тип не поддерживает свободный конец");
                                tag.LeaderEndCondition = LeaderEndCondition.Free;
                                tag.TagHeadPosition = head;
                                tag.SetLeaderEnd(reference, World(position.Leader.A,item.Point));
                                tag.SetLeaderElbow(reference, World(position.Bend,item.Point));
                                if (step.Commit() != TransactionStatus.Committed)
                                    throw new InvalidOperationException("Revit отклонил марку");
                                created++;
                            }
                            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ArgumentException ||
                                ex is Autodesk.Revit.Exceptions.InvalidOperationException || ex is InvalidOperationException)
                            {
                                if (step.GetStatus() == TransactionStatus.Started) step.RollBack();
                                _report.Fail(item.Element.Id.Value, "марка — " + ex.Message);
                            }
                        }
                    }
                    if (tx.Commit() != TransactionStatus.Committed)
                    {
                        foreach (var item in todo) _report.Fail(item.Element.Id.Value, "Revit отменил маркировку");
                        continue;
                    }
                }
                _report.Lines.Add($"{label} — создано {created}, уже было {batch.Skipped}. {Label(type)}.");
            }
        }

    }
}
