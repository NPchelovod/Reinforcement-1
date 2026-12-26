using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed class SlabTriangle2
    {
        public SlabPoint A;
        public SlabPoint B;
        public SlabPoint C;
    }

    internal sealed class PlateOpenings
    {
        // Обычные внутренние контуры грани и проекции отдельных объёмов пересечения.
        public readonly List<List<SlabPoint>> Loops = new List<List<SlabPoint>>();
        public readonly List<List<SlabTriangle2>> Cuts = new List<List<SlabTriangle2>>();
        public readonly HashSet<long> Ids = new HashSet<long>();
        public Func<double, double, bool> Filled;
        public readonly HashSet<long> BoxIds = new HashSet<long>();

        public bool Contains(double x, double y)
        {
            return Cuts.Any(cut => PlateGrid.IsInsideFace(cut, x, y)) ||
                Loops.Any(loop => InLoop(loop, x, y));
        }

        private static bool InLoop(List<SlabPoint> loop, double x, double y)
        {
            bool inside = false;
            SlabPoint a = loop[loop.Count - 1];
            foreach (var b in loop)
            {
                if ((a.Y > y) != (b.Y > y) && x < a.X + (b.X-a.X)*(y-a.Y)/(b.Y-a.Y))
                    inside = !inside;
                a = b;
            }
            return inside;
        }

        public bool[,] Rasterize(SlabFeMesh mesh, int nx, int ny, OpeningFit fit)
        {
            var excluded = new bool[nx, ny];
            foreach (var loop in Loops)
                Mark(loop, (x,y) => InLoop(loop, x, y));
            foreach (var cut in Cuts)
                Mark(cut.SelectMany(t => new[] { t.A, t.B, t.C }).ToList(),
                    (x,y) => PlateGrid.IsInsideFace(cut, x, y));

            string ids = string.Join(", ", Ids.OrderBy(id => id).Take(12));
            mesh.OpeningInfo = "Контуры проёмов " + Loops.Count + "  ·  Кубики " + Ids.Count +
                (Ids.Count == 0 ? "" : " (ID " + ids + (Ids.Count > 12 ? "…" : "") + ")") +
                string.Format("  ·  Базовый шаг КЭ {0:0.#} × {1:0.#} мм", mesh.DxMm, mesh.DyMm);
            if (BoxIds.Count > 0)
                mesh.OpeningInfo += "\nПроверьте кубики без тел. Использован габарит для ID " + string.Join(", ", BoxIds);
            if (mesh.SmallOpenings > 0)
                mesh.OpeningInfo += "\nМелких проёмов без центра КЭ " + mesh.SmallOpenings +
                    ". Каждый занимает одну исходную ячейку. Уточните сетку перед оценкой пиков.";
            return excluded;

            // Пересекающиеся задания исключают ячейку один раз. При слишком крупном
            // шаге выбираем одну ячейку, пересекающую контур, и предупреждаем инженера.
            void Mark(List<SlabPoint> points, Func<double,double,bool> contains)
            {
                double left = points.Min(p => p.X), right = points.Max(p => p.X);
                double bottom = points.Min(p => p.Y), top = points.Max(p => p.Y);
                int X(double coord) => Math.Max(0, Math.Min(nx-1, (int)Math.Floor((coord-mesh.MinX)/mesh.DxMm)));
                int Y(double coord) => Math.Max(0, Math.Min(ny-1, (int)Math.Floor((coord-mesh.MinY)/mesh.DyMm)));
                var cells = new HashSet<int>();
                bool covered = false;
                for (int j = Y(bottom); j <= Y(top); j++)
                    for (int i = X(left); i <= X(right); i++)
                    {
                        double cx = mesh.MinX + (i+0.5)*mesh.DxMm, cy = mesh.MinY + (j+0.5)*mesh.DyMm;
                        if (!contains(cx,cy)) continue;
                        if (Filled != null && Filled(cx,cy)) { covered = true; continue; }
                        excluded[i,j] = true;
                        cells.Add(i + nx*j);
                    }
                if (cells.Count > 0)
                {
                    if (!covered) fit.Add(cells, left, right, bottom, top, contains);
                    return;
                }
                double x = (left + right)/2, y = (bottom + top)/2;
                if (!contains(x,y))
                {
                    // Для вогнутого контура центр габарита может лежать вне выреза.
                    var p = points.OrderBy(v => (v.X-x)*(v.X-x) + (v.Y-y)*(v.Y-y)).First();
                    x = p.X;
                    y = p.Y;
                }
                if (covered || (Filled != null && Filled(x,y))) return;
                excluded[X(x),Y(y)] = true;
                cells.Add(X(x) + nx*Y(y));
                fit.Add(cells, left, right, bottom, top, contains);
                mesh.SmallOpenings++;
            }
        }
    }

    internal static class PlateGrid
    {
        /// <summary>
        /// Общий построитель сетки Q4 по плоскому контуру. Используется плитой и стеной.
        /// </summary>
        public static SlabFeMesh BuildMeshFromTriangles(IList<SlabTriangle2> triangles,
            double minX, double maxX, double minY, double maxY, double areaMm2,
            double requestedMeshSizeMm, int maxElements, double topZmm, string name, PlateOpenings openings)
        {
            if (triangles == null || triangles.Count == 0)
                throw new InvalidOperationException("Не задан плоский контур для сетки.");
            if (maxElements < 20) maxElements = 20;
            double width = maxX - minX;
            double height = maxY - minY;
            if (width <= 1.0 || height <= 1.0)
                throw new InvalidOperationException("Габариты " + name + " некорректны.");

            double h = requestedMeshSizeMm > 0.0
                ? requestedMeshSizeMm
                : Math.Sqrt(Math.Max(1.0, areaMm2) / maxElements);
            h = Math.Max(50.0, h);

            SlabFeMesh mesh = null;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                mesh = BuildMeshOnce(triangles, minX, maxX, minY, maxY, topZmm, h, openings);
                if (mesh.Elements.Count <= maxElements) break;
                h *= Math.Max(1.12, Math.Sqrt((double)mesh.Elements.Count / maxElements));
            }
            if (mesh == null || mesh.Elements.Count == 0)
                throw new InvalidOperationException("Сетка не попала внутрь " + name + ". Увеличьте шаг сетки или проверьте геометрию.");
            if (mesh.Elements.Count > maxElements)
                throw new InvalidOperationException("Превышен лимит сетки. Увеличьте шаг или выберите автоматический.");
            return mesh;
        }

        private static SlabFeMesh BuildMeshOnce(IList<SlabTriangle2> triangles,
            double minX, double maxX, double minY, double maxY, double topZmm, double h, PlateOpenings openings)
        {
            double width = maxX - minX;
            double height = maxY - minY;
            int nx = Math.Max(1, (int)Math.Ceiling(width / h));
            int ny = Math.Max(1, (int)Math.Ceiling(height / h));
            nx = Math.Min(nx, 400);
            ny = Math.Min(ny, 400);
            double dx = width / nx;
            double dy = height / ny;

            var mesh = new SlabFeMesh
            {
                TopZmm = topZmm,
                MinX = minX, MaxX = maxX,
                MinY = minY, MaxY = maxY,
                DxMm = dx, DyMm = dy
            };
            var fit = new OpeningFit(mesh,nx,ny);
            bool[,] excluded = openings.Rasterize(mesh, nx, ny, fit);
            var nodeMap = new Dictionary<long, int>();
            Func<int, int, int> getNode = delegate (int i, int j)
            {
                long key = ((long)i << 32) | (uint)j;
                int index;
                if (nodeMap.TryGetValue(key, out index)) return index;
                index = mesh.Nodes.Count;
                nodeMap[key] = index;
                mesh.Nodes.Add(new SlabFeNode
                {
                    Index = index, I = i, J = j,
                    X = minX + i * dx,
                    Y = minY + j * dy
                });
                return index;
            };

            for (int j = 0; j < ny; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    double cx = minX + (i + 0.5) * dx;
                    double cy = minY + (j + 0.5) * dy;
                    if (excluded[i, j] || !IsInsideFace(triangles, cx, cy)) continue;
                    int n0 = getNode(i, j);
                    int n1 = getNode(i + 1, j);
                    int n2 = getNode(i + 1, j + 1);
                    int n3 = getNode(i, j + 1);
                    mesh.Elements.Add(new SlabFeQuad
                    {
                        Index = mesh.Elements.Count,
                        Nodes = new[] { n0, n1, n2, n3 }
                    });
                }
            }
            fit.Apply();
            return mesh;
        }

        internal static bool IsInsideFace(IList<SlabTriangle2> triangles, double x, double y)
        {
            for (int i = 0; i < triangles.Count; i++)
            {
                SlabTriangle2 t = triangles[i];
                if (Math.Abs(Cross(t.A, t.B, t.C.X, t.C.Y)) < 1e-8) continue;
                double d1 = Cross(t.A, t.B, x, y);
                double d2 = Cross(t.B, t.C, x, y);
                double d3 = Cross(t.C, t.A, x, y);
                bool hasNeg = d1 < -1e-7 || d2 < -1e-7 || d3 < -1e-7;
                bool hasPos = d1 > 1e-7 || d2 > 1e-7 || d3 > 1e-7;
                if (!(hasNeg && hasPos)) return true;
            }
            return false;
        }

        private static double Cross(SlabPoint a, SlabPoint b, double x, double y)
        {
            return (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
        }

    }
}
