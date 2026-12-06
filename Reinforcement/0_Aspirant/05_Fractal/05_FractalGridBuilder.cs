using System;
using System.Collections.Generic;

namespace Reinforcement.Aspirant
{
    /// <summary>Результат построения фрактальной схемы.</summary>
    public sealed class FractalBuildResult
    {
        public FModel Model;
        public int Supports;
        public double AreaMm2;
        public int Triangles;
        public int MaxLevel;
        public readonly List<string> Warnings = new List<string>();
        public int[] BarsByLevel;
    }

    /// <summary>
    /// Перекрытие → пространственная фрактальная решётка:
    /// триангуляция контура, рекурсивное дробление треугольников (1 → 4),
    /// подъём поверхности и маркировка стержней по уровням,
    /// опоры в ближайших узлах и нагрузки по грузовым площадям.
    /// </summary>
    public static class FractalGridBuilder
    {
        private const double G = 9.80665;

        public static FractalBuildResult Build(IList<FVec3> contourMm, IList<FVec3> supportsMm,
                                               AspFractalSettings settings)
        {
            if (contourMm == null || contourMm.Count < 3)
                throw new InvalidOperationException("Контур перекрытия содержит меньше трёх точек.");

            var result = new FractalBuildResult();
            var polygon = CleanPolygon(contourMm);
            if (polygon.Count < 3)
                throw new InvalidOperationException("Не удалось построить корректный контур перекрытия.");

            EnsureCounterClockwise(polygon);

            double areaMm2 = Math.Abs(SignedArea(polygon));
            if (!(areaMm2 > 1e-6) || double.IsInfinity(areaMm2))
                throw new InvalidOperationException("Площадь контура в плане должна быть положительной.");
            result.AreaMm2 = areaMm2;

            var center = ContourCenter(polygon);
            double maxR = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                double dx = polygon[i].X - center.X;
                double dy = polygon[i].Y - center.Y;
                maxR = Math.Max(maxR, Math.Sqrt(dx * dx + dy * dy));
            }

            // 2. Начальные узлы и треугольники.
            var model = new FModel();
            for (int i = 0; i < polygon.Count; i++)
                model.AddNode(polygon[i].X, polygon[i].Y, 0);

            List<int[]> triangles;
            if (IsRegularHexagon(polygon, center, maxR))
            {
                int centerIndex = model.AddNode(center.X, center.Y, 0).Index;
                triangles = new List<int[]>(polygon.Count);
                for (int i = 0; i < polygon.Count; i++)
                    triangles.Add(new[] { centerIndex, i, (i + 1) % polygon.Count });
            }
            else
            {
                triangles = Triangulate(polygon);
                if (triangles.Count != polygon.Count - 2)
                    throw new InvalidOperationException("Не удалось полностью триангулировать контур плиты.");
            }

            // 3. Рекурсивное дробление с общими серединами рёбер.
            var midpointCache = new Dictionary<long, int>();
            var edgeLevel = new Dictionary<long, int>();
            var edgeOrder = new List<long>();
            int depth = Math.Max(0, Math.Min(settings.Depth, 5));

            for (int t = 0; t < triangles.Count; t++)
            {
                AddEdges(triangles[t], 0, edgeLevel, edgeOrder);
            }

            var current = triangles;
            for (int level = 1; level <= depth; level++)
            {
                var next = new List<int[]>(current.Count * 4);
                for (int t = 0; t < current.Count; t++)
                {
                    int a = current[t][0], b = current[t][1], c = current[t][2];
                    int ab = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, a, b);
                    int bc = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, b, c);
                    int ca = SplitEdge(model, midpointCache, edgeLevel, edgeOrder, c, a);

                    var t1 = new[] { a, ab, ca };
                    var t2 = new[] { ab, b, bc };
                    var t3 = new[] { ca, bc, c };
                    var t4 = new[] { ab, bc, ca };
                    next.Add(t1); next.Add(t2); next.Add(t3); next.Add(t4);

                    AddEdges(t1, level, edgeLevel, edgeOrder);
                    AddEdges(t2, level, edgeLevel, edgeOrder);
                    AddEdges(t3, level, edgeLevel, edgeOrder);
                    AddEdges(t4, level, edgeLevel, edgeOrder);
                }
                current = next;
            }

            result.Triangles = current.Count;
            result.MaxLevel = depth;

            // 4. Подъём поверхности: купол над центром контура.
            if (maxR < 1e-6) maxR = 1;

            double rise = settings.RiseMm;
            if (rise <= 0)
            {
                // по умолчанию стрела подъёма ~10 % характерного размера
                rise = 0.1 * Math.Sqrt(areaMm2);
            }

            for (int i = 0; i < model.Nodes.Count; i++)
            {
                var node = model.Nodes[i];
                double dx = node.X - center.X;
                double dy = node.Y - center.Y;
                double r = Math.Sqrt(dx * dx + dy * dy) / maxR;
                if (r > 1) r = 1;
                node.Z = center.Z + rise * (1.0 - r * r);
            }

            // 5. Физические стержни: только конечные рёбра, с наследованием уровня.
            double e0 = settings.E_MPa;
            double g0 = e0 / (2.0 * (1.0 + settings.PoissonRatio));
            double area, iy, iz, j;
            settings.GetSection(out area, out iy, out iz, out j);
            double massPerMm = settings.DensityKgM3 * area * 1e-9;

            var barsByLevel = new int[depth + 1];
            for (int i = 0; i < edgeOrder.Count; i++)
            {
                long key = edgeOrder[i];
                if (midpointCache.ContainsKey(key)) continue;
                int level = edgeLevel[key];
                int a = (int)(key >> 32);
                int b = (int)(key & uint.MaxValue);

                var bar = model.AddBar(a, b, level);
                bar.E = e0;
                bar.G = g0;
                bar.A = area;
                bar.Iy = iy;
                bar.Iz = iz;
                bar.J = j;
                bar.MassPerMm = massPerMm;
                barsByLevel[level]++;
            }
            result.BarsByLevel = barsByLevel;

            // 6. Опоры: узлы, ближайшие к опорным точкам.
            result.Supports = AssignSupports(model, supportsMm, result.Warnings);

            // 7. Нагрузки: собственный вес + равномерная по площади.
            model.ClearLoads();
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                double length = (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
                double weight = bar.MassPerMm * length * G;
                model.Nodes[bar.NodeA].Fz -= weight * 0.5;
                model.Nodes[bar.NodeB].Fz -= weight * 0.5;
            }

            double sumArea = 0;
            for (int i = 0; i < current.Count; i++)
            {
                var triangle = current[i];
                var a = model.Nodes[triangle[0]];
                var b = model.Nodes[triangle[1]];
                var c = model.Nodes[triangle[2]];
                double triangleArea = 0.5 * Sign(a.Position, b.Position, c.Position);
                if (!(triangleArea > 0))
                    throw new InvalidOperationException("В расчётной сетке найден вырожденный треугольник.");
                sumArea += triangleArea;
                double force = settings.AreaLoadKPa * 1e-3 * triangleArea / 3.0;
                a.Fz -= force;
                b.Fz -= force;
                c.Fz -= force;
            }
            if (Math.Abs(sumArea - areaMm2) > 1e-8 * areaMm2)
                throw new InvalidOperationException("Площади расчётной сетки и контура не совпадают.");

            if (settings.NodeLoadN > 0)
            {
                for (int i = 0; i < model.Nodes.Count; i++)
                    if (!model.Nodes[i].Fixed) model.Nodes[i].Fz -= settings.NodeLoadN;
            }

            result.Model = model;
            return result;
        }

        private static void AddEdges(int[] triangle, int level,
                                     Dictionary<long, int> edgeLevelCount,
                                     List<long> order)
        {
            AddEdge(triangle[0], triangle[1], level, edgeLevelCount, order);
            AddEdge(triangle[1], triangle[2], level, edgeLevelCount, order);
            AddEdge(triangle[2], triangle[0], level, edgeLevelCount, order);
        }

        private static void AddEdge(int a, int b, int level,
                                    Dictionary<long, int> edgeLevel,
                                    List<long> order)
        {
            if (a == b) return;
            long key = Key(a, b);
            int existing;
            if (edgeLevel.TryGetValue(key, out existing))
            {
                if (level < existing) edgeLevel[key] = level;
                return;
            }
            edgeLevel[key] = level;
            order.Add(key);
        }

        private static long Key(int a, int b)
        {
            int min = Math.Min(a, b);
            int max = Math.Max(a, b);
            return ((long)min << 32) | (uint)max;
        }

        private static int SplitEdge(FModel model, Dictionary<long, int> midpoints,
                                     Dictionary<long, int> levels, List<long> order, int a, int b)
        {
            long key = Key(a, b);
            int index;
            if (!midpoints.TryGetValue(key, out index))
            {
                var mid = (model.Nodes[a].Position + model.Nodes[b].Position) * 0.5;
                index = model.AddNode(mid.X, mid.Y, mid.Z).Index;
                midpoints.Add(key, index);
            }

            int level = levels[key];
            AddEdge(a, index, level, levels, order);
            AddEdge(index, b, level, levels, order);
            return index;
        }

        private static int AssignSupports(FModel model, IList<FVec3> supportsMm, List<string> warnings)
        {
            if (supportsMm == null || supportsMm.Count == 0)
            {
                warnings.Add("Опорные точки не найдены — все узлы свободны.");
                return 0;
            }

            double averageEdge = 0;
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                averageEdge += (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
            }
            averageEdge = model.Bars.Count > 0 ? averageEdge / model.Bars.Count : 1000;

            int count = 0;
            for (int s = 0; s < supportsMm.Count; s++)
            {
                var support = supportsMm[s];
                int nearest = -1;
                double best = double.MaxValue;
                for (int i = 0; i < model.Nodes.Count; i++)
                {
                    var node = model.Nodes[i];
                    // опоры ищем в плане: узлы подняты на купол, отметка не должна влиять
                    double dx = node.X - support.X;
                    double dy = node.Y - support.Y;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < best)
                    {
                        best = d;
                        nearest = i;
                    }
                }
                if (nearest >= 0)
                {
                    if (!model.Nodes[nearest].Fixed)
                    {
                        model.Nodes[nearest].Fixed = true;
                        count++;
                    }
                    if (best > 0.35 * averageEdge)
                    {
                        warnings.Add(string.Format(
                            "Опорная точка {0} удалена от ближайшего узла на {1:F0} мм — узел закреплён по ближайшему.",
                            s + 1, best));
                    }
                }
            }
            return count;
        }

        // ----------------------------- геометрия -----------------------------

        private static List<FVec3> CleanPolygon(IList<FVec3> contourMm)
        {
            var result = new List<FVec3>();
            for (int i = 0; i < contourMm.Count; i++)
            {
                var p = contourMm[i];
                if (result.Count > 0)
                {
                    var last = result[result.Count - 1];
                    if (Math.Abs(last.X - p.X) < 1e-6 && Math.Abs(last.Y - p.Y) < 1e-6)
                        continue;
                }
                result.Add(p);
            }
            if (result.Count > 1)
            {
                var first = result[0];
                var last = result[result.Count - 1];
                if (Math.Abs(first.X - last.X) < 1e-6 && Math.Abs(first.Y - last.Y) < 1e-6)
                    result.RemoveAt(result.Count - 1);
            }
            return result;
        }

        private static double SignedArea(List<FVec3> polygon)
        {
            double sum = 0;
            var origin = polygon[0];
            for (int i = 1; i < polygon.Count - 1; i++)
                sum += Sign(origin, polygon[i], polygon[i + 1]);
            return sum * 0.5;
        }

        private static void EnsureCounterClockwise(List<FVec3> polygon)
        {
            if (SignedArea(polygon) < 0) polygon.Reverse();
        }

        private static FVec3 ContourCenter(List<FVec3> polygon)
        {
            var sum = FVec3.Zero;
            foreach (var point in polygon) sum += point;
            return new FVec3(sum.X / polygon.Count, sum.Y / polygon.Count, sum.Z / polygon.Count);
        }

        private static bool IsRegularHexagon(List<FVec3> polygon, FVec3 center, double radius)
        {
            if (polygon.Count != 6) return false;

            // Допуск учитывает погрешность координат, сохраняя исходный контур плиты.
            double tolerance = Math.Min(1.0, radius * 1e-4);
            double sin60 = Math.Sqrt(3.0) * 0.5;
            for (int i = 0; i < polygon.Count; i++)
            {
                var current = polygon[i] - center;
                var next = polygon[(i + 1) % polygon.Count] - center;
                double dx = 0.5 * current.X - sin60 * current.Y - next.X;
                double dy = sin60 * current.X + 0.5 * current.Y - next.Y;
                if (dx * dx + dy * dy > tolerance * tolerance) return false;
            }
            return true;
        }

        private static List<int[]> Triangulate(List<FVec3> polygon)
        {
            int n = polygon.Count;
            var result = new List<int[]>();
            var indices = new List<int>();
            for (int i = 0; i < n; i++) indices.Add(i);

            int guard = 0;
            while (indices.Count > 3 && guard++ < 4 * n + 100)
            {
                bool earFound = false;
                for (int i = 0; i < indices.Count; i++)
                {
                    int i0 = indices[(i + indices.Count - 1) % indices.Count];
                    int i1 = indices[i];
                    int i2 = indices[(i + 1) % indices.Count];

                    FVec3 a = polygon[i0], b = polygon[i1], c = polygon[i2];
                    if (!IsConvex(a, b, c)) continue;

                    bool contains = false;
                    for (int k = 0; k < indices.Count; k++)
                    {
                        int j = indices[k];
                        if (j == i0 || j == i1 || j == i2) continue;
                        if (PointInTriangle(polygon[j], a, b, c)) { contains = true; break; }
                    }
                    if (contains) continue;

                    result.Add(new[] { i0, i1, i2 });
                    indices.RemoveAt(i);
                    earFound = true;
                    break;
                }
                if (!earFound) break;
            }

            if (indices.Count == 3)
                result.Add(new[] { indices[0], indices[1], indices[2] });

            return result;
        }

        private static bool IsConvex(FVec3 a, FVec3 b, FVec3 c)
        {
            double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            return cross > 1e-9;
        }

        private static bool PointInTriangle(FVec3 p, FVec3 a, FVec3 b, FVec3 c)
        {
            double d1 = Sign(p, a, b);
            double d2 = Sign(p, b, c);
            double d3 = Sign(p, c, a);
            bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNeg && hasPos);
        }

        private static double Sign(FVec3 p1, FVec3 p2, FVec3 p3)
        {
            return (p1.X - p3.X) * (p2.Y - p3.Y) - (p2.X - p3.X) * (p1.Y - p3.Y);
        }
    }
}
