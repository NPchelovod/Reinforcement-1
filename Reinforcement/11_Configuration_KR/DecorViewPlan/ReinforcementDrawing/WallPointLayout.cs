using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Координаты в миллиметрах от начала общей части двух боковых граней.
    internal sealed class WallPointLayout
    {
        internal enum PointKind { Regular, Frame, Junction }

        private const double Tolerance = 1e-6;
        private readonly List<(double Start, double Pitch, int First, int Count, PointKind Kind)> _runs =
            new List<(double, double, int, int, PointKind)>();

        internal double Step { get; private set; }
        private double Side { get; set; }
        private double Width { get; set; }
        internal double End => _runs[0].Start;
        internal int CountPerRow { get; private set; }
        internal HashSet<int> Occupied { get; } = new HashSet<int>();
        internal int Copies => 2 * CountPerRow - Occupied.Count;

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

        internal static string Calculate(double length, double width, double step, double side, double minEnd,
            IEnumerable<(double Along, double Across)> existing, out WallPointLayout result,
            List<(double Start, double End)> piers = null, double frameStep = 0, double offset = 0, int rows = 0,
            List<(double Start, double End)> joins = null)
        {
            result = null;
            if (!(step > 0) || double.IsInfinity(step))
                return "Шаг должен быть больше нуля.";
            if (!(side >= 0 && minEnd >= 0))
                return "Отступы должны быть неотрицательными.";
            if (width - 2 * side <= Tolerance)
                return "Для двух рядов отступ от грани должен быть меньше половины толщины стены.";
            if (length - 2 * minEnd < -Tolerance)
                return "Два минимальных отступа не помещаются по длине стены.";

            var layout = new WallPointLayout { Step = step, Side = side, Width = width };
            if (piers != null)
            {
                if (piers.Count == 0)
                    return "Не удалось получить сечение стены. Проверьте высоту секущей плоскости плана.";
                if (piers.Count == 1)
                    return "На секущей плоскости проёмов не найдено. Для обычной раскладки снимите галочку.";
                if (!(frameStep > 0) || double.IsInfinity(frameStep) || !(offset >= 0) || rows < 1)
                    return "Задайте положительный шаг, неотрицательный отступ и целое число рядов от 1.";
            }

            if (joins != null && joins.Any(j => j.End - j.Start - 2 * side <= Tolerance))
                return "Отступ от грани слишком велик для двух рядов в примыкающей стене.";

            // Храним участки с постоянным шагом, не разворачивая длинные ряды в массивы точек.
            if (length / step + 3.0 * (joins?.Count ?? 0) + (piers == null ? 1.0 : 2.0 * piers.Count * rows) >= int.MaxValue / 2)
                return "Слишком много точек. Проверьте шаг и число рядов.";

            var parts = piers ?? new List<(double Start, double End)> { (0, length) };
            int nextJoin = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                var pier = parts[i];
                double start = pier.Start;
                bool leftOpening = i > 0;
                while (joins != null && nextJoin < joins.Count && joins[nextJoin].Start < pier.End - Tolerance)
                {
                    var join = joins[nextJoin++];
                    if (join.Start < start - Tolerance || join.End > pier.End + Tolerance)
                        return "Примыкания пересекаются между собой или с проёмом. Проверьте контуры стен.";
                    if (!layout.AddPier(start, join.Start, leftOpening, false, minEnd, frameStep, offset, rows))
                        return "Между проёмом и примыканием мало места для обрамления. Уменьшите отступы или число рядов.";

                    // Две оси поперечной стены продолжаются в обоих рядах продольной.
                    layout.Add(join.Start + side, 2, join.End - join.Start - 2 * side, PointKind.Junction);
                    start = join.End;
                    leftOpening = false;
                }
                if (!layout.AddPier(start, pier.End, leftOpening, i < parts.Count - 1,
                    minEnd, frameStep, offset, rows))
                    return $"На участке длиной {pier.End - start:0.##} мм обрамление не помещается. " +
                        "Уменьшите число рядов, шаг обрамления или отступы.";
            }

            foreach (var point in existing)
            {
                int row = point.Across < width / 2 ? 0 : 1;
                if (Math.Abs(point.Across - (row == 0 ? side : width - side)) > Tolerance) continue;
                foreach (var run in layout._runs)
                {
                    double index = Math.Round((point.Along - run.Start) / run.Pitch);
                    if (index < 0 || index >= run.Count) continue;
                    if (Math.Abs(point.Along - (run.Start + index * run.Pitch)) <= Tolerance)
                        layout.Occupied.Add(2 * (run.First + (int)index) + row);
                }
            }
            result = layout;
            return null;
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

        private bool AddPier(double start, double end, bool leftOpening, bool rightOpening,
            double minEnd, double frameStep, double offset, int rows)
        {
            if (!leftOpening && !rightOpening)
            {
                // Свободные участки до и после примыкания центрируются независимо.
                double available = end - start - 2 * minEnd;
                if (available >= -Tolerance && end > start + Tolerance)
                {
                    int intervals = Intervals(available);
                    Add((start + end - intervals * Step) / 2, intervals + 1);
                }
                return true;
            }

            double depth = offset + (rows - 1) * frameStep;
            double left = start + (leftOpening ? depth : minEnd);
            double right = end - (rightOpening ? depth : minEnd);
            double gap = right - left;
            if (gap < -Tolerance) return false;

            if (leftOpening) Add(start + offset, rows, frameStep, PointKind.Frame);
            if (!leftOpening)
            {
                int count = Intervals(gap);
                Add(right - count * Step, count);
            }
            else if (!rightOpening)
                Add(left + Step, Intervals(gap));
            else
            {
                // Между проёмами идём от обеих зон к середине. Если последние
                // пары ближе шага, заменяем их одной парой в центре простенка.
                int count = Intervals(gap / 2);
                bool center = count > 0 && gap - 2 * count * Step < Step - Tolerance;
                if (center) count--;
                Add(left + Step, count);
                if (center) Add((left + right) / 2, 1);
                Add(right - count * Step, count);
            }
            if (rightOpening)
            {
                Add(right, rows, frameStep, PointKind.Frame);
            }
            return true;
        }
    }
}
