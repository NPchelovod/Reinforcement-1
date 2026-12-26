using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Геометрия в мм без ссылок на Revit. Одно перекрытие до объединения сеток.
    internal class SlabRegion
    {
        public double TopZmm;
        public double ThicknessMm = 200;
        public double? SupportZmm;
        public double BottomZmm => SupportZmm ?? (TopZmm - ThicknessMm);
        public double MinX, MaxX, MinY, MaxY, AreaMm2;
        public readonly PlateOpenings Openings = new PlateOpenings();
        public readonly List<SlabTriangle2> FaceTriangles = new List<SlabTriangle2>();
        public readonly HashSet<int> NodeIndices = new HashSet<int>();

        public bool Contains(double x, double y) =>
            x >= MinX && x <= MaxX && y >= MinY && y <= MaxY &&
            PlateGrid.IsInsideFace(FaceTriangles, x, y) && !Openings.Contains(x, y);
    }

    internal sealed class SlabColumn
    {
        public long Id;
        public SlabRegion Region;
        public List<SlabTriangle2> Section;
    }

    internal static class SlabAssembly
    {
        // Только погрешность координат. Шаг сетки не является допуском для стыка.
        private const double Eps = 0.001;

        public static List<T> Connected<T>(T seed, Func<T, IEnumerable<T>> candidates) where T : SlabRegion
        {
            var result = new List<T> { seed };
            var seen = new HashSet<T> { seed };
            for (int i = 0; i < result.Count; i++)
            {
                T part = result[i];
                foreach (T other in candidates(part))
                {
                    if (seen.Contains(other) || !Touches(part, other)) continue;
                    seen.Add(other);
                    result.Add(other);
                }
            }
            return result;
        }

        internal static bool Touches(SlabRegion a, SlabRegion b)
        {
            if (Math.Min(a.TopZmm, b.TopZmm) - Math.Max(a.BottomZmm, b.BottomZmm) <= Eps ||
                a.MaxX < b.MinX - Eps || b.MaxX < a.MinX - Eps ||
                a.MaxY < b.MinY - Eps || b.MaxY < a.MinY - Eps) return false;
            return Intersects(a.FaceTriangles, b.FaceTriangles);
        }

        // Разделяющие оси треугольников. При касании проверяем длину общей
        // части ребра, чтобы не передавать усилия через единственную точку.
        internal static bool Intersects(List<SlabTriangle2> first, List<SlabTriangle2> second)
        {
            foreach (var a in first)
            foreach (var b in second)
            {
                if (AxesOverlap(a, b) && AxesOverlap(b, a)) return true;
            }
            return false;
        }

        private static bool AxesOverlap(SlabTriangle2 a, SlabTriangle2 b)
        {
            return Edge(a.A, a.B, a.C) && Edge(a.B, a.C, a.A) && Edge(a.C, a.A, a.B);

            bool Edge(SlabPoint p, SlabPoint q, SlabPoint inside)
            {
                double dx = q.X - p.X, dy = q.Y - p.Y;
                double length = Math.Sqrt(dx*dx + dy*dy);
                if (length <= Eps) return false;
                dx /= length;
                dy /= length;
                double Distance(SlabPoint v) => dx*(v.Y-p.Y) - dy*(v.X-p.X);
                double height = Distance(inside);
                if (Math.Abs(height) <= Eps) return false;
                double sign = Math.Sign(height);
                double da = sign*Distance(b.A), db = sign*Distance(b.B), dc = sign*Distance(b.C);
                double max = Math.Max(da, Math.Max(db, dc));
                if (max > Eps) return true;
                if (max < -Eps) return false;
                double left = length, right = 0;
                void Project(SlabPoint v, double distance)
                {
                    if (distance < -Eps) return;
                    double t = dx*(v.X-p.X) + dy*(v.Y-p.Y);
                    left = Math.Min(left, t);
                    right = Math.Max(right, t);
                }
                Project(b.A, da);
                Project(b.B, db);
                Project(b.C, dc);
                return right - left > Eps;
            }
        }

        public static SlabFeMesh BuildMesh(IReadOnlyList<SlabRegion> parts, double step, int limit)
        {
            var faces = new List<SlabTriangle2>();
            var openings = new PlateOpenings();
            foreach (var part in parts)
            {
                part.NodeIndices.Clear();
                faces.AddRange(part.FaceTriangles);
                openings.Loops.AddRange(part.Openings.Loops);
                openings.Cuts.AddRange(part.Openings.Cuts);
                openings.Ids.UnionWith(part.Openings.Ids);
                openings.BoxIds.UnionWith(part.Openings.BoxIds);
            }
            // Если в вырезе одного Floor лежит другой, его материал остаётся в пластине.
            if (parts.Count > 1) openings.Filled = (x, y) => parts.Any(p => p.Contains(x, y));
            var mesh = PlateGrid.BuildMeshFromTriangles(faces, parts.Min(p => p.MinX), parts.Max(p => p.MaxX),
                parts.Min(p => p.MinY), parts.Max(p => p.MaxY), parts.Sum(p => p.AreaMm2),
                step, limit, parts[0].TopZmm, "плиты", openings);

            // Для локального подбора опор сохраняем оба набора узлов на общем шве.
            foreach (var element in mesh.Elements)
            {
                var corner = mesh.Nodes[element.Nodes[0]];
                double x = mesh.MinX + (corner.I + 0.5) * mesh.DxMm;
                double y = mesh.MinY + (corner.J + 0.5) * mesh.DyMm;
                foreach (var part in parts)
                    if (part.Contains(x, y)) part.NodeIndices.UnionWith(element.Nodes);
            }
            for (int i = 0; i < parts.Count; i++)
                if (parts[i].NodeIndices.Count == 0)
                    throw new InvalidOperationException("Плита № " + (i+1) +
                        " не попала в общую сетку. Уменьшите шаг или проверьте проёмы.");
            return mesh;
        }

        // Вертикальная опора по сечению колонны. Для малых сечений берём узел
        // только из ячейки, которую действительно пересекает опора.
        public static void AddColumns(SlabFeMesh mesh, SlabSupportSet supports, IList<SlabColumn> columns)
        {
            if (columns == null) return;
            foreach (var column in columns)
            {
                var region = column.Region;
                var section = column.Section;
                if (section.Count == 0 || !Intersects(region.FaceTriangles, section)) continue;
                bool found = false;
                foreach (int n in region.NodeIndices)
                {
                    var node = mesh.Nodes[n];
                    if (!PlateGrid.IsInsideFace(section, node.X, node.Y) ||
                        region.Openings.Cuts.Any(c => PlateGrid.IsInsideFace(c, node.X, node.Y))) continue;
                    supports.Hinged[n] = true;
                    found = true;
                }
                if (!found)
                {
                    int closest = ClosestContactNode(mesh, region, section);
                    if (closest < 0) continue;
                    supports.Hinged[closest] = true;
                    supports.SnappedColumns.Add(column.Id);
                }
                supports.ColumnIds.Add(column.Id);
            }
        }

        private static int ClosestContactNode(SlabFeMesh mesh, SlabRegion region, List<SlabTriangle2> section)
        {
            var points = section.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            double left = points.Min(p => p.X), right = points.Max(p => p.X);
            double bottom = points.Min(p => p.Y), top = points.Max(p => p.Y);
            double cx = (left + right) / 2, cy = (bottom + top) / 2;
            double best = double.MaxValue;
            int nearest = -1;
            foreach (var element in mesh.Elements)
            {
                var nodes = element.Nodes;
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                foreach (int n in nodes)
                {
                    var v = mesh.Nodes[n];
                    minX = Math.Min(minX, v.X);
                    maxX = Math.Max(maxX, v.X);
                    minY = Math.Min(minY, v.Y);
                    maxY = Math.Max(maxY, v.Y);
                }
                if (minX > right || maxX < left || minY > top || maxY < bottom ||
                    !nodes.All(region.NodeIndices.Contains)) continue;
                SlabPoint Point(int k) => new SlabPoint(mesh.Nodes[nodes[k]].X, mesh.Nodes[nodes[k]].Y);
                var cell = new List<SlabTriangle2>
                {
                    new SlabTriangle2 { A = Point(0), B = Point(1), C = Point(2) },
                    new SlabTriangle2 { A = Point(0), B = Point(2), C = Point(3) }
                };
                if (!Intersects(cell, section)) continue;
                foreach (int n in nodes)
                {
                    double dx = mesh.Nodes[n].X - cx, dy = mesh.Nodes[n].Y - cy;
                    double distance = dx*dx + dy*dy;
                    if (distance >= best) continue;
                    best = distance;
                    nearest = n;
                }
            }
            return nearest;
        }
    }
}
