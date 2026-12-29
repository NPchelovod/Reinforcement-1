using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Координаты в миллиметрах вдоль горизонтали и вертикали текущего вида.
    internal sealed class PointDimensionLayout
    {
        internal enum Direction { Auto, Horizontal, Vertical }
        private const double RowTolerance = 0.5;
        private const double Coincidence = 0.01;
        private const double EqualPitch = 0.001;

        internal bool Horizontal { get; private set; }
        internal double Across { get; private set; }
        internal int Count => _row.Count;
        private List<(long Id, double Along)> _row;
        internal List<(long Id, double Along)> Nodes { get; } = new List<(long, double)>();
        internal List<string> Prefixes { get; } = new List<string>();

        internal static PointDimensionLayout ChooseRow(List<(long Id, double X, double Y)> points,
            Direction direction, bool reverse)
        {
            PointDimensionLayout best = null;
            double bestLength = 0;
            foreach (bool horizontal in new[] { true, false })
            {
                if (direction != Direction.Auto && horizontal != (direction == Direction.Horizontal)) continue;
                var sorted = points.Select(p => (p.Id, Along: horizontal ? p.X : p.Y, Across: horizontal ? p.Y : p.X))
                    .OrderBy(p => p.Across).ToList();
                for (int i = 0; i < sorted.Count;)
                {
                    int start = i++;
                    while (i < sorted.Count && sorted[i].Across - sorted[start].Across <= RowTolerance) i++;
                    var row = new List<(long Id, double Along)>();
                    foreach (var p in sorted.GetRange(start, i - start).OrderBy(p => p.Along).ThenBy(p => p.Id))
                        if (row.Count == 0 || p.Along - row.Last().Along > Coincidence)
                            row.Add((p.Id, p.Along));

                    double length = row.Last().Along - row[0].Along;
                    double across = sorted[reverse ? i - 1 : start].Across;
                    if (best != null)
                    {
                        if (row.Count < best.Count) continue;
                        if (row.Count == best.Count)
                        {
                            if (length < bestLength - Coincidence) continue;
                            if (Math.Abs(length - bestLength) <= Coincidence &&
                                (horizontal != best.Horizontal || !reverse)) continue;
                        }
                    }
                    bestLength = length;
                    best = new PointDimensionLayout { Horizontal = horizontal, Across = across, _row = row };
                }
            }
            return best;
        }

        internal string BuildChain(List<(long Id, double Along)> axes, bool explicitAxes, bool combine, bool useAxes = true)
        {
            Nodes.Clear();
            Prefixes.Clear();
            if (useAxes && axes.Count == 0) return "Нужна прямая ось, перпендикулярная размерной линии.";
            axes = axes.OrderBy(a => a.Along).ThenBy(a => a.Id).ToList();
            if (useAxes && !explicitAxes)
            {
                var left = axes.Where(a => a.Along <= _row[0].Along + Coincidence).Reverse().Take(1);
                var right = axes.Where(a => a.Along >= _row.Last().Along - Coincidence).Take(1);
                axes = left.Concat(right).Distinct().ToList();
                if (axes.Count == 0)
                    return "За концами ряда нет осей. Выделите нужную ось вместе с точками.";
            }

            // При совпадении оси и точки сохраняем ссылку на ось, без нулевого размера.
            var marks = _row.Select(p => (p.Id, p.Along, Point: true))
                .Concat(axes.Select(a => (a.Id, a.Along, Point: false))).OrderBy(p => p.Along);
            var chain = new List<(long Id, double Along, bool Point)>();
            foreach (var mark in marks)
            {
                if (chain.Count == 0 || mark.Along - chain.Last().Along > Coincidence)
                    chain.Add(mark);
                else if (!mark.Point)
                    chain[chain.Count - 1] = (mark.Id, mark.Along, chain.Last().Point);
                else if (!chain.Last().Point)
                    chain[chain.Count - 1] = (chain.Last().Id, chain.Last().Along, true);
            }
            if (!useAxes && chain.Count < 2) return "Для размера без осей нужны прямые на двух разных позициях.";
            if (chain.Count < 2) return "Точка совпадает с осью. Выберите ещё одну точку или ось.";

            var gridIds = new HashSet<long>(axes.Select(a => a.Id));
            Nodes.Add((chain[0].Id, chain[0].Along));
            for (int i = 0; i < chain.Count - 1;)
            {
                int end = i + 1;
                double pitch = chain[end].Along - chain[i].Along;
                if (combine && chain[i].Point && chain[end].Point)
                    while (end + 1 < chain.Count && !gridIds.Contains(chain[end].Id) && chain[end + 1].Point &&
                        Math.Abs(chain[end + 1].Along - chain[end].Along - pitch) <= EqualPitch)
                        end++;
                int count = end - i;
                double step = (chain[end].Along - chain[i].Along) / count;
                Prefixes.Add(count > 1 ? $"{step:0.###}x{count}=" : "");
                Nodes.Add((chain[end].Id, chain[end].Along));
                i = end;
            }
            return null;
        }
    }
}
