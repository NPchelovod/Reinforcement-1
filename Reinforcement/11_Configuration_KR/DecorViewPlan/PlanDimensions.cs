using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Reinforcement.Stage1.DecorViewPlan;

namespace Reinforcement
{
    internal sealed partial class PlanDimensions
    {
        private readonly ViewPlan _view;
        private readonly Document _doc;
        private readonly DrawingReport _report;
        private readonly List<Axis> _axes = new List<Axis>();
        private readonly HashSet<string> _existing = new HashSet<string>();
        private readonly HashSet<long> _gridIds = new HashSet<long>();
        private readonly InvalidDimensionReferencesPreprocessor _failures = new InvalidDimensionReferencesPreprocessor();
        private readonly List<(Dimension Dim, long Id, string Label)> _made = new List<(Dimension, long, string)>();
        private int _repeated;
        private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
        private static bool Near(double a, double b) => Math.Abs(a - b) < Feet(0.1);

        private sealed class Axis
        {
            internal Grid Grid;
            internal bool X;
            internal double Position, Min, Max;
            internal Node Node => new Node(Position, new Reference(Grid));
        }

        private sealed class Node
        {
            internal readonly double Position;
            internal readonly List<Reference> Refs = new List<Reference>();
            internal Node(double p, Reference r) { Position = p; if (r != null) Refs.Add(r); }
        }

        // X — размер вдоль X, то есть ссылки на грани с нормалью вдоль X.
        private sealed class Shape
        {
            internal long Id;
            internal readonly List<Node> X = new List<Node>(), Y = new List<Node>();
            internal void Add(bool x, double p, Reference r)
            {
                var list = x ? X : Y;
                var existing = list.FirstOrDefault(n => Near(n.Position, p));
                if (existing == null) list.Add(new Node(p, r));
                else if (r != null) existing.Refs.Add(r);
            }

            internal bool Ready()
            {
                X.Sort((a,b) => a.Position.CompareTo(b.Position));
                Y.Sort((a,b) => a.Position.CompareTo(b.Position));
                return X.Count > 1 && Y.Count > 1;
            }
        }

        internal PlanDimensions(ViewPlan view, DrawingReport report)
        {
            _view = view;
            _doc = view.Document;
            _report = report;
        }

        internal void Run(DrawingOptions options)
        {
            var grids = new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Grid)).Cast<Grid>()
                .Where(g => g.Curve is Line && g.CanBeVisibleInView(_view)).ToList();
            if (options.Grids) ConvertAxes(grids);
            foreach (var grid in grids)
            {
                var line = grid.GetCurvesInView(DatumExtentType.ViewSpecific, _view).OfType<Line>().FirstOrDefault();
                if (line == null || !line.IsBound) continue;
                bool x = Math.Abs(line.Direction.X) < 1e-7;
                if (!x && Math.Abs(line.Direction.Y) >= 1e-7) continue;
                var a = line.GetEndPoint(0);
                var b = line.GetEndPoint(1);
                _gridIds.Add(grid.Id.Value);
                _axes.Add(new Axis { Grid = grid, X = x, Position = x ? a.X : a.Y,
                    Min = x ? Math.Min(a.Y,b.Y) : Math.Min(a.X,b.X), Max = x ? Math.Max(a.Y,b.Y) : Math.Max(a.X,b.X) });
            }
            foreach (Dimension dim in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Dimension)))
            {
                if (dim.DimensionShape != DimensionShape.Linear || dim.References == null) continue;
                try
                {
                    var refs = dim.References.Cast<Reference>().ToList();
                    _existing.Add(Key(refs));
                    if (!(dim.Curve is Line line)) continue;
                    bool x = Math.Abs(line.Direction.Y) < 1e-7;
                    if (!x && Math.Abs(line.Direction.X) >= 1e-7) continue;
                    var positions = new List<double>();
                    for (int i = 0; i < Math.Max(1, dim.NumberOfSegments); i++)
                    {
                        var segment = dim.NumberOfSegments == 0 ? null : dim.Segments.get_Item(i);
                        double? length = segment == null ? dim.Value : segment.Value;
                        if (!length.HasValue) break;
                        var mid = segment == null ? dim.Origin : segment.Origin;
                        double pos = x ? mid.X : mid.Y;
                        positions.Add(pos - length.Value / 2);
                        positions.Add(pos + length.Value / 2);
                    }
                    _existing.Add(GeometryKey(refs, x, x ? line.Origin.Y : line.Origin.X, positions));
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            }

            using (var t = new Transaction(_doc, RevitAPI.GetTranzactionName("Размеры на плане")))
            {
                t.Start();
                _failures.AttachTo(t);
                if (options.Grids)
                {
                    GridChain(true);
                    GridChain(false);
                }
                if (options.Walls) Walls(options.Prefix);
                if (options.Openings || options.Symbols) Openings(options);
                if (t.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отклонил размеры плана.");
            }
            foreach (var item in _made.Where(m => !m.Dim.IsValidObject))
                _report.Fail(item.Id, item.Label + " — Revit отклонил размер");
            _report.Lines.Add($"Новых размерных линий — {_made.Count(m => m.Dim.IsValidObject)}. Уже было — {_repeated}.");
        }

        private void ConvertAxes(List<Grid> grids)
        {
            using (var t = new Transaction(_doc, RevitAPI.GetTranzactionName("Оси в 2D")))
            {
                t.Start();
                foreach (var grid in grids)
                    foreach (var end in new[] { DatumEnds.End0, DatumEnds.End1 })
                        if (grid.GetDatumExtentTypeInView(end, _view) == DatumExtentType.Model)
                            grid.SetDatumExtentType(end, _view, DatumExtentType.ViewSpecific);
                if (t.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Не удалось перевести оси в 2D.");
            }
        }

        private void GridChain(bool x)
        {
            var axes = _axes.Where(a => a.X == x).OrderBy(a => a.Position).ToList();
            var nodes = new List<Node>();
            foreach (var axis in axes)
                if (nodes.Count == 0 || !Near(axis.Position, nodes.Last().Position)) nodes.Add(axis.Node);
            if (nodes.Count < 2)
            {
                _report.Lines.Add($"Для цепочки по {(x ? "X" : "Y")} нужно минимум две параллельные оси.");
                return;
            }
            double start = axes.Min(a => a.Min);
            long id = axes[0].Grid.Id.Value;
            Make(nodes, x, start + Feet(12 * _view.Scale), id, "Цепочка осей");
            if (nodes.Count > 2)
                Make(new List<Node> { nodes.First(), nodes.Last() }, x, start + Feet(5 * _view.Scale), id, "Общий размер осей");
        }

        private void Walls(string prefix)
        {
            int count = 0;
            var options = new Options { ComputeReferences = true };
            foreach (Wall wall in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Wall)))
            {
                if (!DrawingOptions.IsWall(wall, _view, prefix)) continue;
                count++;
                var shape = new Shape { Id = wall.Id.Value };
                var geometry = wall.get_Geometry(options);
                if (geometry != null)
                foreach (var solid in geometry.OfType<Solid>())
                foreach (var plane in solid.Faces.OfType<PlanarFace>())
                {
                    if (plane.Reference == null) continue;
                    if (plane.FaceNormal.CrossProduct(XYZ.BasisX).GetLength() < 1e-7)
                        shape.Add(true, plane.Origin.X, plane.Reference);
                    if (plane.FaceNormal.CrossProduct(XYZ.BasisY).GetLength() < 1e-7)
                        shape.Add(false, plane.Origin.Y, plane.Reference);
                }
                Measure(shape, "Стена");
            }
            _report.Lines.Add($"Стен с началом марки «{prefix}» — {count}.");
        }

        private void Measure(Shape shape, string label)
        {
            if (!shape.Ready())
            {
                _report.Fail(shape.Id, label + " — не найдены две пары прямых граней по X и Y");
                return;
            }
            foreach (bool x in new[] { true, false })
            {
                var along = x ? shape.X : shape.Y;
                var across = x ? shape.Y : shape.X;
                var left = along.First();
                var right = along.Last();
                double center = (left.Position + right.Position) / 2;
                double cross = (across.First().Position + across.Last().Position) / 2;
                var axes = _axes.Where(a => a.X == x && a.Min <= cross && a.Max >= cross)
                    .OrderBy(a => Math.Abs(a.Position - center)).ToList();
                var nodes = new List<Node> { left, right };
                foreach (var axis in axes)
                {
                    if (nodes.Count > 2 && (axis.Position < left.Position || axis.Position > right.Position)) break;
                    if (nodes.Any(n => Near(n.Position, axis.Position))) continue;
                    if (nodes.Count == 2 && (axis.Position < left.Position || axis.Position > right.Position)
                        && axes.Any(a => Near(a.Position, left.Position) || Near(a.Position, right.Position))) break;
                    nodes.Add(axis.Node);
                }
                nodes.Sort((a,b) => a.Position.CompareTo(b.Position));
                Make(nodes, x, across.First().Position - Feet(7 * _view.Scale), shape.Id, label);
            }
        }

        private string Key(IEnumerable<Reference> refs) => string.Join("|",
            refs.Select(r => _gridIds.Contains(r.ElementId.Value) ? "grid" + r.ElementId.Value :
                r.ConvertToStableRepresentation(_doc)).OrderBy(k => k, StringComparer.Ordinal));

        // После фиксации Revit иногда возвращает другую форму ссылки на ту же грань.
        // Дополнительно проверяем элементы, направление, положение и все участки цепочки.
        private static string GeometryKey(IEnumerable<Reference> refs, bool x, double offset, IEnumerable<double> positions)
        {
            long Tick(double feet) => (long)Math.Round(feet * 3048);
            return (x ? "X" : "Y") + Tick(offset) + "/" +
                string.Join(",", refs.Select(r => r.ElementId.Value).OrderBy(n => n)) + "/" +
                string.Join(",", positions.Select(Tick).Distinct().OrderBy(n => n));
        }

        private void Make(List<Node> nodes, bool x, double offset, long id, string label)
        {
            string direction = label + (x ? " по X" : " по Y");
            if (nodes.Any(n => n.Refs.Count == 0))
            {
                _report.Fail(id, direction + " — нет опорной ссылки");
                return;
            }
            double z = _view.GenLevel.ProjectElevation;
            XYZ Point(double p) => x ? new XYZ(p, offset, z) : new XYZ(offset, p, z);
            var line = Line.CreateBound(Point(nodes.First().Position - Feet(100)), Point(nodes.Last().Position + Feet(100)));
            var choices = nodes.Select(n => n.Refs).ToList();
            foreach (var choice in Combinations(choices, 0, new Reference[nodes.Count]).Take(36))
            {
                var key = Key(choice);
                string geometryKey = GeometryKey(choice, x, offset, nodes.Select(n => n.Position));
                if (_existing.Contains(key) || _existing.Contains(geometryKey)) { _repeated++; return; }
                using (var attempt = new SubTransaction(_doc))
                {
                    attempt.Start();
                    try
                    {
                        var refs = new ReferenceArray();
                        foreach (var reference in choice) refs.Append(reference);
                        var dim = _doc.Create.NewDimension(_view, line, refs);
                        _doc.Regenerate();
                        if (dim != null && Valid(dim, nodes))
                        {
                            if (label == "Стена")
                                MoveTextInDimension.Move(dim, _view.Scale, _view);
                            if (attempt.Commit() == TransactionStatus.Committed)
                            {
                                _existing.Add(key);
                                _existing.Add(geometryKey);
                                _failures.Track(dim);
                                _made.Add((dim,id,label));
                                return;
                            }
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                    if (attempt.GetStatus() == TransactionStatus.Started) attempt.RollBack();
                }
            }
            _report.Fail(id, direction + " — не подтверждены привязки или длины участков");
        }

        private static IEnumerable<Reference[]> Combinations(List<List<Reference>> choices, int i, Reference[] refs)
        {
            if (i == refs.Length) { yield return refs; yield break; }
            foreach (var item in choices[i])
            {
                refs[i] = item;
                foreach (var result in Combinations(choices, i + 1, refs)) yield return result;
            }
        }

        private static bool Valid(Dimension dim, List<Node> nodes)
        {
            int count = nodes.Count - 1;
            if (dim.NumberOfSegments != (count == 1 ? 0 : count)) return false;
            if (count == 1) return dim.Value.HasValue && Near(dim.Value.Value, nodes[1].Position - nodes[0].Position);
            bool forward = true, reverse = true;
            for (int i = 0; i < count; i++)
            {
                var value = dim.Segments.get_Item(i).Value;
                if (!value.HasValue) return false;
                forward &= Near(value.Value, nodes[i + 1].Position - nodes[i].Position);
                reverse &= Near(value.Value, nodes[count - i].Position - nodes[count - i - 1].Position);
            }
            return forward || reverse;
        }
    }
}
