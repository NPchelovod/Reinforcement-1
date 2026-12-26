using System;
using System.Collections.Generic;

namespace Reinforcement
{
    /// <summary>Координаты оси в мм, погонная нагрузка в кН/м, узловые силы в кН.</summary>
    internal static class SlabLineLoad
    {
        // Отсекаем отрезок оси четырьмя полуплоскостями выпуклого Q4 (узлы против часовой).
        private static bool Clip(SlabFeMesh mesh, int[] nodes, SlabPoint a, double dx, double dy,
            out double start, out double end)
        {
            start = 0;
            end = 1;
            for (int i = 0; i < 4; i++)
            {
                var p = mesh.Nodes[nodes[i]];
                var q = mesh.Nodes[nodes[(i + 1) % 4]];
                double ex = q.X - p.X, ey = q.Y - p.Y;
                double cross = ex * (a.Y - p.Y) - ey * (a.X - p.X);
                double delta = ex * dy - ey * dx;
                double eps = 1e-7 * (Math.Abs(ex) + Math.Abs(ey));
                if (Math.Abs(delta) <= eps)
                {
                    if (cross < -eps) return false;
                    continue;
                }
                if (delta > 0) start = Math.Max(start, -cross / delta);
                else end = Math.Min(end, -cross / delta);
                if (end <= start) return false;
            }
            return true;
        }

        public static double Apply(SlabFeMesh mesh, IList<SlabPoint> axis, double knPerM,
            double[] nodalKn, Func<int[], bool> onLevel = null, SlabWallTrace trace = null)
        {
            if (!PlateSection.Finite(knPerM) || knPerM <= 0 || nodalKn.Length != mesh.Nodes.Count)
                throw new ArgumentException("Проверьте погонную нагрузку и размер сетки.");
            var hits = new List<(double start, double end, int[] nodes)>();
            double totalM = 0;
            for (int k = 1; k < axis.Count; k++)
            {
                SlabPoint a = axis[k - 1];
                double dx = axis[k].X - a.X, dy = axis[k].Y - a.Y;
                double lengthM = Math.Sqrt(dx * dx + dy * dy) / 1000;
                if (lengthM <= 1e-9) continue;
                hits.Clear();
                foreach (var cell in mesh.Elements)
                {
                    double start, end;
                    if (Clip(mesh, cell.Nodes, a, dx, dy, out start, out end) &&
                        (onLevel == null || onLevel(cell.Nodes)))
                        hits.Add((start, end, cell.Nodes));
                }

                // На общем ребре обе ячейки дают один интервал. Учитываем его ровно один раз.
                hits.Sort((u, v) => u.start.CompareTo(v.start));
                double taken = 0;
                foreach (var hit in hits)
                {
                    double start = Math.Max(taken, hit.start);
                    if (hit.end <= start + 1e-12) continue;
                    // Визуализация повторяет именно те участки, по которым интегрируем силы.
                    trace?.Append(new SlabPoint(a.X + dx * start, a.Y + dy * start),
                        new SlabPoint(a.X + dx * hit.end, a.Y + dy * hit.end), taken > 0);
                    taken = hit.end;
                    double span = hit.end - start;
                    double weight = lengthM * span * knPerM / 2;
                    totalM += lengthM * span;
                    // Две точки Гаусса по длине пересечения. Сохраняются сила и оба первых момента.
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        double t = start + span * (0.5 + sign * 0.28867513459481287);
                        double u, v;
                        int[] n = hit.nodes;
                        if (!SlabPlateSolver.TryNaturalCoordinates(mesh, n, a.X + dx * t, a.Y + dy * t, out u, out v))
                            throw new InvalidOperationException("Не удалось распределить нагрузку от стены. Проверьте сетку КЭ.");
                        nodalKn[n[0]] += weight * (1 - u) * (1 - v);
                        nodalKn[n[1]] += weight * u * (1 - v);
                        nodalKn[n[2]] += weight * u * v;
                        nodalKn[n[3]] += weight * (1 - u) * v;
                    }
                }
            }
            return totalM;
        }
    }
}
