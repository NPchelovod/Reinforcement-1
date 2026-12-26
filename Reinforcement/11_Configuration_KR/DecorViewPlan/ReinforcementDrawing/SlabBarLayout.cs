using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Reinforcement
{
    // Координаты вдоль осей активного плана в миллиметрах.
    internal sealed class SlabBarLayout
    {
        internal const double Tolerance = 0.001;

        internal struct Bar
        {
            internal readonly Point A, B;
            internal Bar(Point a, Point b) { A = a; B = b; }
            internal double Length => (B - A).Length;
            internal bool Matches(Bar other) =>
                (Near(A, other.A) && Near(B, other.B)) || (Near(A, other.B) && Near(B, other.A));
        }

        internal readonly List<Bar> Bars = new List<Bar>();
        internal readonly HashSet<int> Existing = new HashSet<int>();
        internal int Copies => Bars.Count - Existing.Count;

        private static bool Near(Point a, Point b) => (a - b).Length <= Tolerance;
        private static double Cross(Vector a, Vector b) => Vector.CrossProduct(a, b);
        private static Vector Unit(Vector v) => v / v.Length;

        internal static double SignedArea(IList<Point> points)
        {
            double area = 0;
            for (int i = 2; i < points.Count; i++)
                area += Cross(points[i - 1] - points[0], points[i] - points[0]);
            return area / 2;
        }

        // Удаляем разбиение одной прямой стороны на несколько рёбер.
        internal static List<Point> Corners(IEnumerable<Point> vertices)
        {
            var points = new List<Point>();
            foreach (var v in vertices)
                if (points.Count == 0 || !Near(points.Last(), v)) points.Add(v);
            if (points.Count > 1 && Near(points[0], points.Last())) points.RemoveAt(points.Count - 1);
            if (SignedArea(points) < 0) points.Reverse();
            return points.Where((p, i) =>
            {
                Vector before = p - points[(i + points.Count - 1) % points.Count];
                Vector after = points[(i + 1) % points.Count] - p;
                return before * after <= 0 || Math.Abs(Cross(Unit(before), Unit(after))) > 1e-8;
            }).ToList();
        }

        internal static string Calculate(List<Point> outline, double offset, double minLength,
            List<Bar> existing, out SlabBarLayout result)
        {
            result = null;
            if (!(offset >= 0) || double.IsInfinity(offset))
                return "Укажите отступ от края в миллиметрах.";
            if (outline.Count < 3 || SignedArea(outline) <= Tolerance)
                return "Не удалось определить внешний контур плиты.";

            const string invalid = "При этом отступе контур пересекается или теряет сторону. Уменьшите отступ.";
            int n = outline.Count;
            var corners = new Point[n];
            for (int i = 0; i < n; i++)
            {
                Point p = outline[i];
                Vector prev = Unit(p - outline[(i + n - 1) % n]);
                Vector next = Unit(outline[(i + 1) % n] - p);
                // Пересечение смещённых внутрь прямых, включая входящие углы.
                double denominator = 1 + prev * next;
                if (!(denominator > 1e-12)) return invalid;
                Vector normals = new Vector(-prev.Y - next.Y, prev.X + next.X);
                corners[i] = p + normals * (offset / denominator);
            }

            var layout = new SlabBarLayout();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                var bar = new Bar(corners[i], corners[j]);
                if (!((bar.B - bar.A) * Unit(outline[j] - outline[i]) > minLength)) return invalid;
                for (int k = 0; k < i - 1; k++)
                    if (!(i == n - 1 && k == 0) && Distance(bar, layout.Bars[k]) < Tolerance) return invalid;
                if (offset > 0)
                {
                    for (int k = 0; k < n; k++)
                        if (Distance(bar, new Bar(outline[k], outline[(k + 1) % n])) < offset - Tolerance)
                            return invalid;
                }
                if (existing.Any(bar.Matches)) layout.Existing.Add(i);
                layout.Bars.Add(bar);
            }
            result = layout;
            return null;
        }

        // Вершины обходятся против часовой стрелки. Для распределений сохраняем
        // направление образца относительно ближайшей параллельной стороны.
        internal static int ReferenceSide(List<Point> outline, Bar sample)
        {
            int index = -1;
            double nearest = double.PositiveInfinity;
            var middle = sample.A + (sample.B - sample.A) / 2;
            for (int i = 0; i < outline.Count; i++)
            {
                Vector edge = outline[(i + 1) % outline.Count] - outline[i];
                Vector axis = Unit(edge);
                if (Math.Abs(Cross(axis, Unit(sample.B - sample.A))) > 1e-6) continue;
                Vector relative = middle - outline[i];
                double along = relative * axis;
                if (along < -Tolerance || along > edge.Length + Tolerance) continue;
                double distance = Math.Abs(Cross(axis, relative));
                if (distance >= nearest) continue;
                nearest = distance;
                index = i;
            }
            return index;
        }

        internal static string CalculateStaples(List<Point> outline, double offset, double trim,
            double minLength, List<Bar> existing, Bar sample, int reference, bool skip, bool flip,
            out SlabBarLayout result)
        {
            result = null;
            if (!(trim >= 0) || double.IsInfinity(trim))
                return "Укажите отступ от концов участка в миллиметрах.";
            string error = Calculate(outline, offset, minLength, new List<Bar>(), out var layout);
            if (error != null) return error;

            bool reverse = flip;
            if (reference >= 0)
            {
                Bar edge = layout.Bars[reference];
                if ((edge.B - edge.A) * (sample.B - sample.A) < 0) reverse = !reverse;
            }

            for (int i = 0; i < layout.Bars.Count; i++)
            {
                var edge = layout.Bars[i];
                if (i == reference && skip)
                {
                    layout.Bars[i] = sample;
                    layout.Existing.Add(i);
                    continue;
                }
                if (edge.Length - 2 * trim <= minLength)
                    return $"Участок № {i + 1} длиной {edge.Length:0.##} мм слишком короткий. Уменьшите отступ от концов.";
                var shift = Unit(edge.B - edge.A) * trim;
                var bar = new Bar(edge.A + shift, edge.B - shift);
                if (existing.Any(bar.Matches)) layout.Existing.Add(i);
                layout.Bars[i] = reverse ? new Bar(bar.B, bar.A) : bar;
            }
            result = layout;
            return null;
        }

        private static double Distance(Bar a, Bar b)
        {
            Vector u = a.B - a.A, v = b.B - b.A, delta = b.A - a.A;
            double det = Cross(u, v);
            if (Math.Abs(det) > 1e-10)
            {
                double s = Cross(delta, v) / det, t = Cross(delta, u) / det;
                if (s >= 0 && s <= 1 && t >= 0 && t <= 1) return 0;
            }
            double ToEdge(Point p, Bar edge)
            {
                Vector d = edge.B - edge.A;
                double t = Math.Max(0, Math.Min(1, (p - edge.A) * d / d.LengthSquared));
                return (p - (edge.A + t * d)).Length;
            }
            return Math.Min(Math.Min(ToEdge(a.A, b), ToEdge(a.B, b)),
                Math.Min(ToEdge(b.A, a), ToEdge(b.B, a)));
        }
    }
}
