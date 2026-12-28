using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Расчёт в миллиметрах. До успешной проверки меняются только рабочие координаты.
    internal static class PileLayout
    {
        internal const double Tolerance = 0.001;

        internal static double Shift(CoordElement p) =>
            Math.Sqrt(Square(p.X - p.pX) + Square(p.Y - p.pY) + Square(p.Z - p.pZ));

        private static double Square(double x) => x * x;
        private static double Snap(double x, double step) =>
            step > 0 ? Math.Round(x / step, MidpointRounding.AwayFromZero) * step : x;

        internal static void Plan(List<CoordElement> points, bool[] movable, int count, double step,
            bool roundZ, double minimum, bool staggered, double maxShift, RaftBoundary boundary = null)
        {
            if (step > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (!movable[i]) continue;
                    var p = points[i];
                    p.X = Snap(p.X, step);
                    p.Y = Snap(p.Y, step);
                    if (roundZ) p.Z = Snap(p.Z, step);
                }
            }
            if (minimum <= 0) return;

            var sets = new DisjointSetUnion(points.Count);
            var conflict = new bool[points.Count];
            if (boundary != null)
            {
                for (int i = 0; i < count; i++)
                {
                    var p = points[i];
                    if (boundary.Accepts(p.X, p.Y)) continue;
                    if (!movable[i]) throw new InvalidOperationException(
                        $"Неподвижная свая Id {p.IdValue} нарушает отступ от края ростверка.");
                    conflict[i] = true;
                }
            }
            foreach (var pair in PileNeighbors.Find(points, minimum))
            {
                if (pair.Left >= count || pair.SquaredDistance >= Square(minimum - Tolerance)) continue;
                if (!movable[pair.Left] && !movable[pair.Right])
                    throw TooClose(points[pair.Left], points[pair.Right], minimum);
                sets.Join(pair.Left, pair.Right, int.MaxValue);
                conflict[pair.Left] = conflict[pair.Right] = true;
            }

            var occupied = new Obstacles(minimum);
            for (int i = 0; i < points.Count; i++)
                if (!conflict[i] || !movable[i]) occupied.Add(points[i]);

            var groups = Enumerable.Range(0, points.Count).Where(i => conflict[i]).GroupBy(sets.Find)
                .OrderByDescending(group => group.Count());
            foreach (var group in groups)
            {
                var fixedPoint = group.Where(i => !movable[i]).Select(i => points[i]).FirstOrDefault();
                var moving = group.Where(i => movable[i]).Select(i => points[i]).ToList();
                FitGrid(moving, fixedPoint, occupied, step, minimum, staggered, maxShift, boundary);
                foreach (var p in moving) occupied.Add(p);
            }
            var far = points.Take(count).FirstOrDefault(p => Shift(p) > maxShift + Tolerance);
            if (far != null)
                throw new InvalidOperationException($"Сдвиг сваи Id {far.IdValue} превышает {maxShift:0.##} мм. Проверьте шаг округления.");
            CheckSpacing(points, count, minimum);
        }

        internal static void CheckSpacing(List<CoordElement> points, int count, double minimum)
        {
            if (minimum <= 0) return;
            foreach (var pair in PileNeighbors.Find(points, minimum))
                if (pair.Left < count && pair.SquaredDistance < Square(minimum - Tolerance))
                    throw TooClose(points[pair.Left], points[pair.Right], minimum);
        }

        private static Exception TooClose(CoordElement a, CoordElement b, double minimum) =>
            new InvalidOperationException($"Между сваями Id {a.IdValue} и {b.IdValue} всего {a.Dist(b):0.##} мм. " +
                $"Требуется {minimum:0.##} мм. Проверьте закрепление и состав выбора.");

        private static void FitGrid(List<CoordElement> piles, CoordElement anchor, Obstacles occupied,
            double step, double minimum, bool staggered, double maxShift, RaftBoundary boundary)
        {
            // Для шахматной схемы и половина шага должна лежать на сетке округления.
            double unit = staggered ? 2 * step : step;
            double pitch = unit > 0 ? Math.Ceiling(minimum / unit) * unit : minimum;
            double offset = staggered ? pitch / 2 : 0;
            double row = staggered ? Math.Sqrt(3) * pitch / 2 : pitch;
            if (step > 0) row = Math.Ceiling((row - 1e-9) / step) * step;
            double cx = anchor?.X ?? piles.Average(p => p.X);
            double cy = anchor?.Y ?? piles.Average(p => p.Y);
            bool vertical = piles.Max(p => p.Y) - piles.Min(p => p.Y) > piles.Max(p => p.X) - piles.Min(p => p.X);
            if (anchor != null && piles.Count == 1)
                vertical = Math.Abs(piles[0].Y - cy) > Math.Abs(piles[0].X - cx);

            // Несколько положений сетки относительно центра и два направления заполнения.
            // При равной сумме квадратов сдвигов сохраняем первый вариант.
            var ordered = piles.OrderBy(p => vertical ? p.Y : p.X).ThenBy(p => vertical ? p.X : p.Y).ToArray();
            double best = double.PositiveInfinity;
            (double X, double Y)[] result = null;
            int phases = anchor == null ? (staggered ? 8 : 4) : (step > 0 ? 4 : 1);
            // Привязка к крайним сваям позволяет сдвинуть ряд вдоль границы,
            // когда центрированная раскладка нарушает отступ всего на несколько мм.
            int extra = boundary == null ? 0 : Math.Min(2, ordered.Length);
            for (int phase = 0; phase < phases + extra; phase++)
            {
                double u = vertical ? cy : cx;
                double v = vertical ? cx : cy;
                if (phase >= phases)
                {
                    var end = phase == phases ? ordered[0] : ordered[ordered.Length - 1];
                    var seed = boundary.Inset(end.X, end.Y, step);
                    u = vertical ? seed.Y : seed.X;
                    v = vertical ? seed.X : seed.Y;
                }
                else if (anchor == null)
                {
                    u = Snap(u + (phase % 2) * pitch / 2 + (phase / 4) * pitch / 4, step);
                    v = Snap(v + (phase / 2 % 2) * row / 2, step);
                }
                else if (step > 0)
                {
                    // Ближайший узел к неподвижной свае иногда уменьшает зазор.
                    // Проверяем все четыре угла ячейки, в которой лежит её ось.
                    u = (phase % 2 == 0 ? Math.Floor(u / step) : Math.Ceiling(u / step)) * step;
                    v = (phase < 2 ? Math.Floor(v / step) : Math.Ceiling(v / step)) * step;
                }
                for (int direction = 0; direction < 2; direction++)
                {
                    var used = new HashSet<(int, int)>();
                    var plan = new (double X, double Y)[ordered.Length];
                    double score = 0;
                    for (int k = 0; k < ordered.Length; k++)
                    {
                        int index = direction == 0 ? k : ordered.Length - 1 - k;
                        var p = ordered[index];
                        double cost = NearestSlot(p, vertical, u, v, row, pitch, offset,
                            maxShift, occupied, used, boundary, out plan[index]);
                        score += cost;
                        if (score >= best) break;
                    }
                    if (score >= best) continue;
                    best = score;
                    result = plan;
                }
            }
            if (result == null)
                throw new InvalidOperationException($"Для группы у сваи Id {ordered[0].IdValue} не найдено размещение " +
                    $"с шагом от {minimum:0.##} мм и сдвигом до {maxShift:0.##} мм. Проверьте выбор, отступ, схему и ограничение сдвига.");
            for (int i = 0; i < ordered.Length; i++)
            {
                ordered[i].X = result[i].X;
                ordered[i].Y = result[i].Y;
            }
        }

        // Индексы узлов от ближайшего к дальнему. Для каждой оси поиск
        // прекращается, когда уже нельзя улучшить найденный вариант.
        private static IEnumerable<int> ByDistance(double target)
        {
            int left = (int)Math.Floor(target);
            int right = left + 1;
            while (true)
                yield return target - left <= right - target ? left-- : right++;
        }

        private static double NearestSlot(CoordElement p, bool vertical, double u, double v, double row,
            double pitch, double offset, double maxShift, Obstacles occupied, HashSet<(int, int)> used,
            RaftBoundary boundary, out (double X, double Y) point)
        {
            double along = vertical ? p.pY : p.pX;
            double across = vertical ? p.pX : p.pY;
            double budget = Square(maxShift + Tolerance) - Square(p.Z - p.pZ);
            double nearest = double.PositiveInfinity;
            point = default;
            var slot = (0, 0);
            foreach (int r in ByDistance((across - v) / row))
            {
                double y = v + r * row;
                double dy2 = Square(y - across);
                if (dy2 > budget || dy2 >= nearest) break;
                double start = u + (r & 1) * offset;
                foreach (int c in ByDistance((along - start) / pitch))
                {
                    double x = start + c * pitch;
                    double cost = Square(x - along) + dy2;
                    if (cost > budget || cost >= nearest) break;
                    if (used.Contains((r, c))) continue;
                    double px = vertical ? y : x, py = vertical ? x : y;
                    if (occupied.Blocked(px, py) || boundary != null && !boundary.Accepts(px, py)) continue;
                    nearest = cost;
                    slot = (r, c);
                    point = (px, py);
                    break;
                }
            }
            if (!double.IsInfinity(nearest)) used.Add(slot);
            return nearest;
        }

        private sealed class Obstacles
        {
            private readonly double size;
            private readonly Dictionary<(long, long), List<CoordElement>> cells =
                new Dictionary<(long, long), List<CoordElement>>();

            internal Obstacles(double minimum) => size = minimum;
            private long Cell(double coordinate) => (long)Math.Floor(coordinate / size);

            internal void Add(CoordElement p)
            {
                var key = (Cell(p.X), Cell(p.Y));
                if (!cells.TryGetValue(key, out var bucket)) cells.Add(key, bucket = new List<CoordElement>());
                bucket.Add(p);
            }

            internal bool Blocked(double x, double y)
            {
                long i = Cell(x), j = Cell(y);
                for (long a = i - 1; a <= i + 1; a++)
                for (long b = j - 1; b <= j + 1; b++)
                {
                    if (!cells.TryGetValue((a, b), out var bucket)) continue;
                    foreach (var p in bucket)
                        if (Square(x - p.X) + Square(y - p.Y) < Square(size - Tolerance)) return true;
                }
                return false;
            }
        }
    }
}
