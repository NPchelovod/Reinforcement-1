using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed partial class PlanDimensions
    {
        private void Openings(DrawingOptions options)
        {
            var holes = new List<Shape>();
            foreach (Floor floor in new FilteredElementCollector(_doc, _view.Id).OfClass(typeof(Floor)))
            {
                // В гранях, полученных через GetGeometryObjectFromReference, Revit
                // не заполняет ссылки на рёбра и смежные грани. Читаем исходный Solid.
                var geometry = floor.get_Geometry(new Options { ComputeReferences = true });
                if (geometry == null) continue;
                foreach (var solid in geometry.OfType<Solid>())
                foreach (var face in solid.Faces.OfType<PlanarFace>())
                {
                    if (face.FaceNormal.Z < 0.5 || face.EdgeLoops.Size < 2) continue;
                    var loops = face.EdgeLoops.Cast<EdgeArray>().Select(edges =>
                        new { Edges = edges, Area = SignedArea(edges, face) })
                        .OrderByDescending(loop => Math.Abs(loop.Area)).ToList();
                    // Внутренние контуры обходятся в обратную сторону относительно наружного.
                    foreach (var loop in loops.Skip(1).Where(l => l.Area * loops[0].Area < 0))
                    {
                        var hole = Hole(floor.Id.Value, loop.Edges);
                        if (!hole.Ready())
                        {
                            if (options.Openings) _report.Fail(floor.Id.Value, "проём без пары прямых граней по X и Y");
                            continue;
                        }
                        if (InCrop(hole) && !holes.Any(h => SameBounds(h, hole))) holes.Add(hole);
                    }
                }
            }
            if (options.Openings)
            {
                foreach (var hole in holes) Measure(hole, "Проём плиты");
                _report.Lines.Add($"Проёмов в плитах — {holes.Count}.");
            }
            if (!options.Symbols) return;
            int count = 0, overlaps = 0;
            foreach (FamilyInstance item in new FilteredElementCollector(_doc, _view.Id)
                .OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_DetailComponents))
            {
                if (FamilyKey(item.Symbol.FamilyName) != FamilyKey(options.Family)) continue;
                var symbol = Symbol(item);
                if (!symbol.Ready())
                {
                    _report.Fail(item.Id.Value, "не определён прямоугольный контур семейства проёма");
                    continue;
                }
                if (holes.Any(h => Overlaps(h, symbol)))
                {
                    overlaps++;
                    continue;
                }
                Measure(symbol, "Семейство проёма");
                count++;
            }
            _report.Lines.Add($"Обозначений проёма — {count}. Совпадают с проёмами плиты — {overlaps}.");
            if (overlaps > 0 && !options.Openings)
                _report.Lines.Add("Для совпавших обозначений включите «Образмерить проём в плите».");
        }

        internal static string FamilyKey(string name) =>
            (name ?? "").Trim().ToUpperInvariant().Replace('Ё','Е').Replace('E','Е').Replace('C','С');

        private bool InCrop(Shape shape)
        {
            if (!_view.CropBoxActive) return true;
            var crop = _view.CropBox;
            var pt = crop.Transform.Inverse.OfPoint(new XYZ(
                (shape.X.First().Position + shape.X.Last().Position) / 2,
                (shape.Y.First().Position + shape.Y.Last().Position) / 2, _view.GenLevel.ProjectElevation));
            return pt.X >= crop.Min.X && pt.X <= crop.Max.X && pt.Y >= crop.Min.Y && pt.Y <= crop.Max.Y;
        }

        private static bool SameBounds(Shape a, Shape b) =>
            Near(a.X.First().Position, b.X.First().Position) && Near(a.X.Last().Position, b.X.Last().Position)
            && Near(a.Y.First().Position, b.Y.First().Position) && Near(a.Y.Last().Position, b.Y.Last().Position);

        private static bool Overlaps(Shape hole, Shape symbol) =>
            SameSpan(hole.X.First().Position, hole.X.Last().Position, symbol.X.First().Position, symbol.X.Last().Position)
            && SameSpan(hole.Y.First().Position, hole.Y.Last().Position, symbol.Y.First().Position, symbol.Y.Last().Position);

        internal static bool SameSpan(double a, double b, double c, double d)
        {
            double intersection = Math.Min(b, d) - Math.Max(a, c);
            return intersection > 0 && intersection >= 0.8 * Math.Min(b - a, d - c);
        }

        private static double SignedArea(EdgeArray edges, Face face)
        {
            double sum = 0;
            foreach (Edge edge in edges)
            {
                var points = edge.AsCurveFollowingFace(face).Tessellate();
                for (int i = 1; i < points.Count; i++)
                    sum += points[i - 1].X * points[i].Y - points[i].X * points[i - 1].Y;
            }
            return sum / 2;
        }

        private static Shape Hole(long id, EdgeArray edges)
        {
            var shape = new Shape { Id = id };
            foreach (Edge edge in edges)
            {
                if (!(edge.AsCurve() is Line line)) continue;
                bool x = Math.Abs(line.Direction.X) < 1e-7;
                if (!x && Math.Abs(line.Direction.Y) >= 1e-7) continue;
                double p = x ? line.GetEndPoint(0).X : line.GetEndPoint(0).Y;
                foreach (var face in new[] { edge.GetFace(0), edge.GetFace(1) }.OfType<PlanarFace>())
                {
                    if (face.FaceNormal.CrossProduct(x ? XYZ.BasisX : XYZ.BasisY).GetLength() < 1e-7)
                        shape.Add(x, p, face.Reference);
                }
                shape.Add(x, p, edge.Reference);
            }
            return shape;
        }

        private Shape Symbol(FamilyInstance item)
        {
            var shape = new Shape { Id = item.Id.Value };
            var options = new Options { View = _view, ComputeReferences = true };
            CollectLines(item.get_Geometry(options), Transform.Identity, shape);
            var transform = item.GetTransform();
            double Read(string name)
            {
                var p = item.LookupParameter(name) ?? item.Symbol.LookupParameter(name);
                return p?.StorageType == StorageType.Double && p.HasValue ? p.AsDouble() : 0;
            }
            double length = Read("Обозначение_длина"), width = Read("Обозначение_ширина");
            foreach (bool x in new[] { true, false })
            {
                var list = x ? shape.X : shape.Y;
                var normal = x ? XYZ.BasisX : XYZ.BasisY;
                bool localX = Math.Abs(transform.BasisX.DotProduct(normal)) > 1 - 1e-8;
                if (!localX && Math.Abs(transform.BasisY.DotProduct(normal)) < 1 - 1e-8) continue;
                double expected = localX ? length : width;
                // На планах встречаются дополнительные линии обозначения за пределами контура.
                // Предпочитаем пару с расстоянием из параметра семейства.
                var pair = (from a in list from b in list
                            where expected > 0 && b.Position > a.Position && Near(b.Position - a.Position, expected)
                            orderby a.Position select new[] { a, b }).FirstOrDefault();
                if (pair != null) { list.Clear(); list.AddRange(pair); }
                if (list.Count < 2 && expected > 0)
                {
                    var box = item.get_BoundingBox(_view);
                    if (box == null) continue;
                    double mid = ((box.Min + box.Max) * 0.5).DotProduct(normal);
                    list.Clear();
                    shape.Add(x, mid - expected / 2, null);
                    shape.Add(x, mid + expected / 2, null);
                }
                if (list.Count < 2) continue;
                list.Sort((a,b) => a.Position.CompareTo(b.Position));
                var low = list.First();
                var high = list.Last();
                if ((localX ? transform.BasisX : transform.BasisY).DotProduct(normal) < 0)
                {
                    var temp = low; low = high; high = temp;
                }
                void AddPlanes(Node node, FamilyInstanceReferenceType kind)
                {
                    var refs = item.GetReferences(kind);
                    if (refs != null) node.Refs.InsertRange(0, refs);
                }
                AddPlanes(low, localX ? FamilyInstanceReferenceType.Left : FamilyInstanceReferenceType.Front);
                AddPlanes(high, localX ? FamilyInstanceReferenceType.Right : FamilyInstanceReferenceType.Back);
                if (low.Refs.Count == 0 || high.Refs.Count == 0)
                {
                    AddPlanes(low, FamilyInstanceReferenceType.StrongReference);
                    AddPlanes(high, FamilyInstanceReferenceType.StrongReference);
                }
            }
            return shape;
        }

        private static void CollectLines(GeometryElement geometry, Transform transform, Shape shape)
        {
            if (geometry == null) return;
            foreach (GeometryObject obj in geometry)
            {
                if (obj is GeometryInstance instance)
                    CollectLines(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform), shape);
                else if (obj is Line line && line.IsBound)
                {
                    var start = transform.OfPoint(line.GetEndPoint(0));
                    var end = transform.OfPoint(line.GetEndPoint(1));
                    if (Near(start.X, end.X) && !Near(start.Y, end.Y)) shape.Add(true, start.X, line.Reference);
                    if (Near(start.Y, end.Y) && !Near(start.X, end.X)) shape.Add(false, start.Y, line.Reference);
                }
            }
        }
    }
}
