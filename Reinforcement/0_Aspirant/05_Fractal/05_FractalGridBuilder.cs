using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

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
    /// подъём поверхности, назначение жёсткости по уровню (E / 2^level),
    /// опоры в узлах, ближайших к опорным точкам, и нагрузки.
    /// </summary>
    public static class FractalGridBuilder
    {
        private const double G = 9.80665;

        public static FractalBuildResult Build(List<XYZ> contourMm, List<XYZ> supportsMm,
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
            result.AreaMm2 = areaMm2;

            // 1. Триангуляция контура (с отсечением ушей).
            var triangles = Triangulate(polygon);
            if (triangles.Count == 0)
            {
                triangles = FanTriangulation(polygon);
                result.Warnings.Add("Триангуляция ушами не удалась — применена веерная триангуляция.");
            }

            // 2. Узлы: вершины контура.
            var model = new FModel();
            var nodes = new List<FVec3>();
            for (int i = 0; i < polygon.Count; i++)
            {
                var n = model.AddNode(polygon[i].X, polygon[i].Y, 0);
                nodes.Add(n.Position);
            }

            // 3. Рекурсивное дробление с общими серединами рёбер.
            var midpointCache = new Dictionary<long, int>();
            var edgeLevel = new Dictionary<long, int>();
            var edgeOrder = new List<long>();
            int depth = Math.Max(0, Math.Min(settings.Depth, 5));

            for (int t = 0; t < triangles.Count; t++)
            {
                AddEdges(triangles[t], 0, edgeLevel, edgeOrder, model);
            }

            var current = triangles;
            for (int level = 1; level <= depth; level++)
            {
                var next = new List<int[]>(current.Count * 4);
                for (int t = 0; t < current.Count; t++)
                {
                    int a = current[t][0], b = current[t][1], c = current[t][2];
                    int ab = GetMidpoint(model, midpointCache, a, b);
                    int bc = GetMidpoint(model, midpointCache, b, c);
                    int ca = GetMidpoint(model, midpointCache, c, a);

                    var t1 = new[] { a, ab, ca };
                    var t2 = new[] { ab, b, bc };
                    var t3 = new[] { ca, bc, c };
                    var t4 = new[] { ab, bc, ca };
                    next.Add(t1); next.Add(t2); next.Add(t3); next.Add(t4);

                    AddEdges(t1, level, edgeLevel, edgeOrder, model);
                    AddEdges(t2, level, edgeLevel, edgeOrder, model);
                    AddEdges(t3, level, edgeLevel, edgeOrder, model);
                    AddEdges(t4, level, edgeLevel, edgeOrder, model);
                }
                current = next;
            }

            result.Triangles = current.Count;
            result.MaxLevel = depth;

            // 4. Подъём поверхности: купол над центром контура.
            double zBase = 0;
            for (int i = 0; i < polygon.Count; i++) zBase += polygon[i].Z;
            zBase /= polygon.Count;

            double cx = 0, cy = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                cx += polygon[i].X;
                cy += polygon[i].Y;
            }
            cx /= polygon.Count;
            cy /= polygon.Count;

            double maxR = 0;
            for (int i = 0; i < polygon.Count; i++)
            {
                double dx = polygon[i].X - cx;
                double dy = polygon[i].Y - cy;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r > maxR) maxR = r;
            }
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
                double dx = node.X - cx;
                double dy = node.Y - cy;
                double r = Math.Sqrt(dx * dx + dy * dy) / maxR;
                if (r > 1) r = 1;
                node.Z = zBase + rise * (1.0 - r * r);
            }

            // 5. Стержни: жёсткость уменьшается с уровнем вложенности.
            double e0 = settings.E_MPa;
            double g0 = e0 / (2.0 * (1.0 + settings.PoissonRatio));
            double area, iy, iz, j;
            settings.GetSection(out area, out iy, out iz, out j);
            double massPerMm = settings.DensityKgM3 * area * 1e-9;

            var barsByLevel = new int[depth + 1];
            for (int i = 0; i < edgeOrder.Count; i++)
            {
                long key = edgeOrder[i];
                int level;
                edgeLevel.TryGetValue(key, out level);
                int a = (int)(key / 1000000L);
                int b = (int)(key % 1000000L);

                var bar = model.AddBar(a, b, level);
                double factor = Math.Pow(2.0, level);
                bar.E = e0 / factor;
                bar.G = g0 / factor;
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
            double totalWeight = 0;
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                double length = (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
                double weight = bar.MassPerMm * length * G;
                totalWeight += weight;
                model.Nodes[bar.NodeA].Fz -= weight * 0.5;
                model.Nodes[bar.NodeB].Fz -= weight * 0.5;
            }

            int freeNodes = 0;
            for (int i = 0; i < model.Nodes.Count; i++) if (!model.Nodes[i].Fixed) freeNodes++;
            if (settings.AreaLoadKPa > 0 && freeNodes > 0)
            {
                double qNmm2 = settings.AreaLoadKPa * 1e-3;
                double forcePerNode = qNmm2 * areaMm2 / freeNodes;
                for (int i = 0; i < model.Nodes.Count; i++)
                    if (!model.Nodes[i].Fixed) model.Nodes[i].Fz -= forcePerNode;
            }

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
                                     List<long> order, FModel model)
        {
            AddEdge(triangle[0], triangle[1], level, edgeLevelCount, order, model);
            AddEdge(triangle[1], triangle[2], level, edgeLevelCount, order, model);
            AddEdge(triangle[2], triangle[0], level, edgeLevelCount, order, model);
        }

        private static void AddEdge(int a, int b, int level,
                                    Dictionary<long, int> edgeLevel,
                                    List<long> order, FModel model)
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
            return (long)min * 1000000L + max;
        }

        private static int GetMidpoint(FModel model, Dictionary<long, int> cache, int a, int b)
        {
            long key = Key(a, b);
            int index;
            if (cache.TryGetValue(key, out index)) return index;

            FVec3 pa = model.Nodes[a].Position;
            FVec3 pb = model.Nodes[b].Position;
            FVec3 mid = (pa + pb) * 0.5;
            var node = model.AddNode(mid.X, mid.Y, mid.Z);
            cache[key] = node.Index;
            return node.Index;
        }

        private static int AssignSupports(FModel model, List<XYZ> supportsMm, List<string> warnings)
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

        private static List<FVec3> CleanPolygon(List<XYZ> contourMm)
        {
            var result = new List<FVec3>();
            for (int i = 0; i < contourMm.Count; i++)
            {
                var p = new FVec3(contourMm[i].X, contourMm[i].Y, contourMm[i].Z);
                if (result.Count > 0)
                {
                    var last = result[result.Count - 1];
                    if (Math.Abs(last.X - p.X) < 1e-6 && Math.Abs(last.Y - p.Y) < 1e-6 &&
                        Math.Abs(last.Z - p.Z) < 1e-6)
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
            for (int i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum * 0.5;
        }

        private static void EnsureCounterClockwise(List<FVec3> polygon)
        {
            if (SignedArea(polygon) < 0) polygon.Reverse();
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

        private static List<int[]> FanTriangulation(List<FVec3> polygon)
        {
            var result = new List<int[]>();
            if (polygon.Count < 3) return result;
            for (int i = 1; i < polygon.Count - 1; i++)
                result.Add(new[] { 0, i, i + 1 });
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
