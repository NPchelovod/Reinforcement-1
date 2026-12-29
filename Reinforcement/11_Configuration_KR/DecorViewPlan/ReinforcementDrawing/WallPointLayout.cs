using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Координаты в миллиметрах от начала общей части двух боковых граней.
    internal sealed class WallPointLayout
    {
        internal enum PointKind { Regular, Frame, Junction }

        internal const double Tolerance = 1e-6;
        // Геометрический допуск для границ примыканий, отдельно от точности самих позиций.
        internal const double DefaultJoinTolerance = 10.0;
        internal List<(double Start, double End)> Junctions { get; } = new List<(double, double)>();
        internal List<string> JunctionWarnings { get; } = new List<string>();
        private readonly List<(double Start, double Pitch, int First, int Count, PointKind Kind)> _runs =
            new List<(double, double, int, int, PointKind)>();

        private readonly List<(int First, int Limit, bool Start, bool End)> _sections =
            new List<(int, int, bool, bool)>();
        private bool _hasBefore, _hasAfter;
        private double _length, _before, _after;
        private double _multiple;
        internal bool HasEndReferences => _before > 0 || _after > 0;
        internal double StartGap => End + _before;
        internal double FinishGap => _length - Position(2 * CountPerRow - 1).Along + _after;
        internal bool ReducedFrame { get; private set; }
        internal int SkippedSegments { get; private set; }
        internal double Step { get; private set; }
        private double Side { get; set; }
        private double Width { get; set; }
        internal double FirstPitch => _runs[0].Pitch;
        internal double End => _runs[0].Start;
        internal int CountPerRow { get; private set; }
        internal HashSet<int> Occupied { get; } = new HashSet<int>();
        internal List<(double Along, double Across)> Extra { get; } = new List<(double, double)>();
        internal int Copies => 2 * CountPerRow - Occupied.Count + Extra.Count;
        internal string SpacingWarning { get; private set; }

        // Нумерация позиций попарно, сначала у первой грани, затем у второй.
        internal (double Along, double Across, PointKind Kind) Position(int i)
        {
            int column = i / 2;
            var run = _runs.First(r => column < r.First + r.Count);
            return (run.Start + (column - run.First) * run.Pitch, i % 2 == 0 ? Side : Width - Side, run.Kind);
        }

        // В месте стыка тел или слоёв стены проёма нет.
        internal static List<(double Start, double End)> MergePiers(
            IEnumerable<(double Start, double End)> segments, double length)
        {
            var piers = new List<(double Start, double End)>();
            foreach (var part in segments.OrderBy(s => s.Start))
            {
                double start = Math.Max(0, part.Start), end = Math.Min(length, part.End);
                if (end - start <= Tolerance) continue;
                int last = piers.Count - 1;
                if (last < 0 || start > piers[last].End + Tolerance)
                    piers.Add((start, end));
                else
                    piers[last] = (piers[last].Start, Math.Max(piers[last].End, end));
            }
            return piers;
        }

        internal static bool ValidTolerance(double value) => value >= 0 && !double.IsInfinity(value);

        internal static string Calculate(double length, double width, double step, double side, double minEnd,
            IEnumerable<(double Along, double Across)> existing, out WallPointLayout result,
            List<(double Start, double End)> piers = null, double frameStep = 0, double offset = 0, int rows = 0,
            List<(double Start, double End)> joins = null, bool frameOpenings = true,
            IEnumerable<(double Along, double Across)> endPoints = null, double? multiple = null,
            double joinTolerance = DefaultJoinTolerance, double duplicateRadius = WallPointIndex.DefaultRadius)
        {
            result = null;
            if (!ValidTolerance(joinTolerance) || !ValidTolerance(duplicateRadius))
                return "Допуски должны быть неотрицательными числами.";
            joinTolerance += Tolerance; // включаем границу после пересчёта из футов
            if (!(step > 0) || double.IsInfinity(step))
                return "Шаг должен быть больше нуля.";
            if (multiple.HasValue && (!(multiple.Value > 0) || double.IsInfinity(multiple.Value)))
                return "Задайте положительную кратность в миллиметрах.";
            if (!(side >= 0 && minEnd >= 0))
                return "Отступы должны быть неотрицательными.";
            if (width - 2 * side <= Tolerance)
                return "Для двух рядов отступ от грани должен быть меньше половины толщины стены.";
            if (length - 2 * minEnd < -Tolerance)
                return "Два минимальных отступа не помещаются по длине стены.";

            var layout = new WallPointLayout
            {
                Step = step, Side = side, Width = width, _length = length, _multiple = multiple ?? 0
            };
            if (endPoints != null)
            {
                // Берём продольную координату ближайшей точки за каждым торцом.
                // У соседней стены отступы от боковых граней могут отличаться.
                double before = double.PositiveInfinity, after = double.PositiveInfinity;
                foreach (var point in endPoints)
                {
                    if (point.Across < -Tolerance || point.Across > width + Tolerance) continue;
                    if (point.Along <= Tolerance) before = Math.Min(before, Math.Max(0, -point.Along));
                    if (point.Along >= length - Tolerance) after = Math.Min(after, Math.Max(0, point.Along - length));
                }
                if (before <= step + Tolerance) { layout._before = before; layout._hasBefore = true; }
                if (after <= step + Tolerance) { layout._after = after; layout._hasAfter = true; }
            }
            if (piers != null && piers.Count == 0)
                return "Не удалось получить сечение стены. Проверьте высоту секущей плоскости плана.";
            bool frame = frameOpenings && piers != null && piers.Count > 1;
            if (frame && (!(frameStep > 0) || double.IsInfinity(frameStep) || !(offset >= 0) || rows < 1))
                return "Задайте положительный шаг, неотрицательный отступ и целое число рядов от 1.";

            if (frame && rows > 1 && frameStep > step + Tolerance)
                return "Шаг обрамления превышает максимальный шаг. Уменьшите шаг обрамления.";

            // Храним участки с постоянным шагом, не разворачивая длинные ряды в массивы точек.
            if (length / step + 4.0 * (joins?.Count ?? 0) + ((piers?.Count ?? 1) * (frame ? 2.0 * rows + 2 : 2.0)) >= int.MaxValue / 2)
                return "Слишком много точек. Проверьте шаг и число рядов.";

            var parts = piers ?? new List<(double Start, double End)> { (0, length) };
            // Стык на ус занимает продолжение простенка за общей частью двух граней.
            if (joins != null && joins.Count > 0)
            {
                joins = joins.OrderBy(j => j.Start).ThenBy(j => j.End).ToList();
                parts = parts.ToList();
                var first = parts[0];
                if (Math.Abs(joins[0].Start) <= joinTolerance && Math.Abs(joins[0].End - first.Start) <= joinTolerance)
                    parts[0] = (0, first.End);
                var last = parts.Last();
                if (Math.Abs(joins.Last().End - length) <= joinTolerance && Math.Abs(joins.Last().Start - last.End) <= joinTolerance)
                    parts[parts.Count - 1] = (last.Start, length);
                layout.PrepareJunctions(joins, parts, joinTolerance);
            }

            if (layout.Junctions.Any(j => j.End - j.Start - 2 * side <= Tolerance))
                return "Отступ от грани слишком велик для двух рядов в примыкающей стене.";

            int nextJoin = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var pier = parts[i];
                double start = pier.Start;
                bool leftOpening = frame && i > 0;
                double before = start <= Tolerance ? layout._before : 0;
                double after = pier.End >= length - Tolerance ? layout._after : 0;
                int firstColumn = layout.CountPerRow;
                while (nextJoin < layout.Junctions.Count && layout.Junctions[nextJoin].Start < pier.End - Tolerance)
                {
                    var join = layout.Junctions[nextJoin++];
                    layout.AddPier(start, join.Start, leftOpening, false, minEnd, frameStep, offset, rows, before, side);

                    // Две оси поперечной стены продолжаются в обоих рядах продольной.
                    double distance = join.End - join.Start - 2 * side;
                    int intervals = layout.RequiredIntervals(distance);
                    layout.Add(join.Start + side, intervals + 1, distance / intervals, PointKind.Junction);
                    before = side;
                    start = join.End;
                    leftOpening = false;
                }
                layout.AddPier(start, pier.End, leftOpening, frame && i < parts.Count - 1,
                    minEnd, frameStep, offset, rows, before, after);
                if (layout.CountPerRow > firstColumn)
                    layout._sections.Add((firstColumn, layout.CountPerRow, pier.Start <= Tolerance, pier.End >= length - Tolerance));
            }

            if (layout.CountPerRow == 0)
                return "В простенках недостаточно места для заданных отступов.";
            // Для предпросмотра используем тот же радиус, что и на плане.
            // При размещении общий индекс всех стен проверяется в координатах проекта.
            if (existing != null)
            {
                var occupied = new WallPointIndex(duplicateRadius);
                foreach (var point in existing)
                    occupied.AddExisting(point.Along, point.Across);
                layout.ResolvePositions((x, y) =>
                {
                    bool added = occupied.TryAdd(x, y, out var match);
                    return (added, match.X);
                });
            }
            result = layout;
            return null;
        }

        // Если позицию заменяет уже стоящая рядом точка, проверяем фактическую
        // продольную координату отдельно в каждом ряду. Проёмы разрывают ряды.
        // null от вызывающего кода означает отмену размещения пользователем.
        internal bool ResolvePositions(Func<double, double, (bool Added, double Along)?> reserve, bool singleRow = false)
        {
            double worst = 0;
            foreach (var section in _sections)
            for (int row = 0; row < (singleRow ? 1 : 2); row++)
            {
                double across = row == 0 ? Side : Width - Side;
                double previous = section.Start && _hasBefore ? -_before : double.NaN;
                double previousTarget = double.NaN;
                for (int column = section.First; column < section.Limit; column++)
                {
                    int index = 2 * column + row;
                    double target = Position(index).Along;
                    var point = reserve(target, across);
                    if (!point.HasValue) return false;
                    if (!point.Value.Added) Occupied.Add(index);
                    double along = point.Value.Along;
                    double gap = along - previous;
                    if (gap > Step + Tolerance && target - previousTarget <= Step + Tolerance)
                    {
                        // Совпадение в пределах допуска удлинило интервал. Добавляем
                        // точку только между расчётными позициями этого простенка.
                        double middle = (along + previous) / 2;
                        if (middle > previousTarget && middle < target)
                        {
                            var extra = reserve(middle, across);
                            if (!extra.HasValue) return false;
                            if (extra.Value.Added) Extra.Add((middle, across));
                            gap = Math.Max(extra.Value.Along - previous, along - extra.Value.Along);
                        }
                    }
                    if (gap > worst) worst = gap;
                    previous = along;
                    previousTarget = target;
                }
                if (section.End && _hasAfter) worst = Math.Max(worst, _length + _after - previous);
            }
            if (worst > Step + Tolerance)
                SpacingWarning = $"Интервал {worst:0.###} мм превышает шаг {Step:0.###} мм. Проверьте отступы и существующие точки.";
            return true;
        }

        private void PrepareJunctions(List<(double Start, double End)> joins,
            List<(double Start, double End)> parts, double joinTolerance)
        {
            var candidates = new List<(double Start, double End)>();
            foreach (var join in joins)
            {
                // Выравниваем только погрешность на границе одного простенка.
                // Реальный проём нельзя перекрывать даже частично.
                int index = parts.FindIndex(p => join.Start >= p.Start - joinTolerance &&
                    join.End <= p.End + joinTolerance);
                if (index < 0)
                {
                    JunctionWarnings.Add($"Примыкание {join.Start:0.##}–{join.End:0.##} мм выходит за границу простенка. Раскладка по сечению стены.");
                    continue;
                }
                var part = parts[index];
                double a = Math.Abs(join.Start - part.Start) <= joinTolerance ? part.Start : join.Start;
                double b = Math.Abs(join.End - part.End) <= joinTolerance ? part.End : join.End;
                if (candidates.Any(j => Math.Abs(j.Start - a) <= joinTolerance &&
                    Math.Abs(j.End - b) <= joinTolerance)) continue;
                candidates.Add((a, b));
            }

            // Не выбираем произвольно одну из пересекающихся стен. Только для
            // спорной группы снимаем привязку к поперечным рядам.
            for (int i = 0; i < candidates.Count;)
            {
                var current = candidates[i++];
                double end = current.End;
                int next = i;
                while (i < candidates.Count && candidates[i].Start < end - joinTolerance)
                    end = Math.Max(end, candidates[i++].End);
                if (i != next)
                {
                    JunctionWarnings.Add($"Наложение примыканий {current.Start:0.##}–{end:0.##} мм. Применён основной шаг без привязки к ним.");
                    continue;
                }
                double start = Junctions.Count == 0 ? current.Start : Math.Max(current.Start, Junctions.Last().End);
                Junctions.Add((start, end));
            }
        }

        private int Intervals(double distance) => (int)Math.Floor((distance + Tolerance) / Step);

        private void Add(double start, int count, double pitch = 0, PointKind kind = PointKind.Regular)
        {
            if (count <= 0) return;
            if (pitch == 0) pitch = Step;
            if (_runs.Count > 0)
            {
                var last = _runs[_runs.Count - 1];
                if (Math.Abs(last.Start + (last.Count - 1) * last.Pitch - start) <= Tolerance)
                {
                    start += pitch;
                    if (--count == 0) return;
                }
            }
            _runs.Add((start, pitch, CountPerRow, count, kind));
            CountPerRow += count;
        }

        internal int RequiredIntervals(double distance) =>
            Math.Max(1, (int)Math.Ceiling((distance - Tolerance) / Step));

        private double RoundStart(double first, double origin, double total, double low, double high, double center)
        {
            // Крайние промежутки в сумме дают остаток после всех полных шагов.
            // Проверяем кратность с каждой стороны, даже когда середина недоступна.
            double best = first, bestDiff = double.PositiveInfinity;
            void TryEdge(bool fromStart)
            {
                double minUnits = Math.Ceiling(((fromStart ? low : total - high) - Tolerance) / _multiple);
                double maxUnits = Math.Floor(((fromStart ? high : total - low) + Tolerance) / _multiple);
                if (minUnits > maxUnits) return;
                double units = Math.Max(minUnits, Math.Min(maxUnits, Math.Round(total / 2 / _multiple)));
                double left = fromStart ? units * _multiple : total - units * _multiple;
                double candidate = origin + left;
                double diff = Math.Abs(total - 2 * left);
                if (diff < bestDiff - Tolerance || (Math.Abs(diff - bestDiff) <= Tolerance &&
                    Math.Abs(candidate - center) < Math.Abs(best - center)))
                {
                    best = candidate;
                    bestDiff = diff;
                }
            }
            TryEdge(true);
            TryEdge(false);
            return best;
        }

        private void AddPier(double start, double end, bool leftOpening, bool rightOpening,
            double minEnd, double frameStep, double offset, int rows, double before, double after)
        {
            if (end <= start + Tolerance) return;
            double depth = offset + (rows - 1) * frameStep;
            double left = start + (leftOpening ? depth : minEnd);
            double right = end - (rightOpening ? depth : minEnd);
            double available = right - left;
            if (available < -Tolerance)
            {
                if (leftOpening || rightOpening)
                {
                    ReducedFrame = true;
                    AddPier(start, end, false, false, minEnd, frameStep, offset, rows, before, after);
                }
                else SkippedSegments++;
                return;
            }

            // Считаем до осей ближайших точек, включая точки поперечной стены.
            // У обрамления край фиксирован. Минимальный отступ нарушать нельзя.
            double origin = start - before, finish = end + after;
            double latestFirst = leftOpening ? left : Math.Max(left, origin + Step);
            double earliestLast = rightOpening ? right : Math.Min(right, finish - Step);
            double shift = Math.Abs(after - before);
            bool free = !leftOpening && !rightOpening;
            int intervals = Intervals(free && shift <= available ? available - shift : available);
            double pitch = Step;
            double span = intervals * pitch;

            // Симметричная схема иногда теряет целый шаг. Сначала возвращаем его,
            // затем, если полных шагов недостаточно, делим доступную длину поровну.
            if (span < earliestLast - latestFirst - Tolerance)
            {
                intervals = Intervals(available);
                span = intervals * Step;
                if (span < earliestLast - latestFirst - Tolerance)
                {
                    intervals++;
                    pitch = available / intervals;
                    span = available;
                }
            }

            double low = Math.Max(left, earliestLast - span);
            double high = Math.Min(latestFirst, right - span);
            double first = Math.Max(low, Math.Min(high, (origin + finish - span) / 2));
            if (free && _multiple > 0 && high > low + Tolerance)
                first = RoundStart(first, origin, finish - origin - span, low - origin, high - origin,
                    (start + end - span) / 2);

            // Крайние точки обрамления уже входят в рассчитанное число интервалов.
            if (leftOpening) Add(start + offset, rows, frameStep, PointKind.Frame);
            Add(leftOpening ? first + pitch : first,
                intervals + 1 - (leftOpening ? 1 : 0) - (rightOpening ? 1 : 0), pitch);
            if (rightOpening) Add(right, rows, frameStep, PointKind.Frame);
        }
    }

    // Общий для всех стен набор занятых позиций на плане, в миллиметрах.
    internal sealed class WallPointIndex
    {
        internal const double DefaultRadius = 15.0;
        private readonly double _cellSize;
        private readonly Dictionary<(long X, long Y), List<(double X, double Y)>> _cells =
            new Dictionary<(long, long), List<(double, double)>>();

        internal WallPointIndex(double radius = DefaultRadius)
        {
            if (!WallPointLayout.ValidTolerance(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
            _cellSize = radius + WallPointLayout.Tolerance;
        }

        private long Cell(double mm) => (long)Math.Floor(mm / _cellSize);

        // Близкие точки, уже имеющиеся на виде, сохраняем все: каждая
        // закрывает собственную область для размещения новых экземпляров.
        internal void AddExisting(double x, double y)
        {
            var key = (Cell(x), Cell(y));
            if (!_cells.TryGetValue(key, out var points))
                _cells.Add(key, points = new List<(double, double)>());
            points.Add((x, y));
        }

        internal bool TryAdd(double x, double y) => TryAdd(x, y, out _);

        internal bool TryAdd(double x, double y, out (double X, double Y) match)
        {
            match = (x, y);
            double nearest = double.PositiveInfinity;
            long ix = Cell(x), iy = Cell(y);
            for (long i = ix - 1; i <= ix + 1; i++)
            for (long j = iy - 1; j <= iy + 1; j++)
            {
                if (!_cells.TryGetValue((i, j), out var points)) continue;
                foreach (var p in points)
                {
                    double dx = p.X - x, dy = p.Y - y;
                    double distance = dx * dx + dy * dy;
                    if (distance <= _cellSize * _cellSize && distance < nearest)
                    {
                        nearest = distance;
                        match = p;
                    }
                }
            }
            if (!double.IsPositiveInfinity(nearest)) return false;
            AddExisting(x, y);
            return true;
        }
    }
}
