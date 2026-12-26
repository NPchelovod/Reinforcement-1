using System;
using System.Collections.Generic;
using System.Globalization;

namespace LiraSapr.Core
{
    /// <summary>Точка в плане (мм).</summary>
    public struct Pt2 : IEquatable<Pt2>
    {
        public readonly double X;
        public readonly double Y;

        public Pt2(double x, double y) { X = x; Y = y; }

        public static Pt2 operator +(Pt2 a, Pt2 b) { return new Pt2(a.X + b.X, a.Y + b.Y); }
        public static Pt2 operator -(Pt2 a, Pt2 b) { return new Pt2(a.X - b.X, a.Y - b.Y); }
        public static Pt2 operator *(Pt2 a, double k) { return new Pt2(a.X * k, a.Y * k); }

        public double Length { get { return Math.Sqrt(X * X + Y * Y); } }

        public Pt2 Normalized()
        {
            double l = Length;
            if (l < 1e-9) return new Pt2(0, 0);
            return new Pt2(X / l, Y / l);
        }

        public double DistanceTo(Pt2 other)
        {
            double dx = X - other.X;
            double dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        public bool Equals(Pt2 other) { return Math.Abs(X - other.X) < 1e-6 && Math.Abs(Y - other.Y) < 1e-6; }
        public override bool Equals(object obj) { return obj is Pt2 && Equals((Pt2)obj); }
        public override int GetHashCode() { return X.GetHashCode() ^ (Y.GetHashCode() << 2); }
        public override string ToString()
        {
            return X.ToString("0.###", CultureInfo.InvariantCulture) + "," + Y.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Полилиния в плане (мм). Используется как контур элемента для SAPFIR.</summary>
    public sealed class Poly2
    {
        public List<Pt2> Points = new List<Pt2>();
        public bool Closed = true;

        public Poly2() { }

        public Poly2(IEnumerable<Pt2> points, bool closed)
        {
            Points = new List<Pt2>(points);
            Closed = closed;
        }

        public double MinX
        {
            get
            {
                double v = double.MaxValue;
                for (int i = 0; i < Points.Count; i++) if (Points[i].X < v) v = Points[i].X;
                return v;
            }
        }

        public double MinY
        {
            get
            {
                double v = double.MaxValue;
                for (int i = 0; i < Points.Count; i++) if (Points[i].Y < v) v = Points[i].Y;
                return v;
            }
        }

        public double MaxX
        {
            get
            {
                double v = double.MinValue;
                for (int i = 0; i < Points.Count; i++) if (Points[i].X > v) v = Points[i].X;
                return v;
            }
        }

        public double MaxY
        {
            get
            {
                double v = double.MinValue;
                for (int i = 0; i < Points.Count; i++) if (Points[i].Y > v) v = Points[i].Y;
                return v;
            }
        }

        /// <summary>Убирает повторяющиеся подряд вершины (в т.ч. замыкающую).</summary>
        public Poly2 RemoveDuplicates(double tolerance = 0.5)
        {
            var result = new List<Pt2>(Points.Count);
            for (int i = 0; i < Points.Count; i++)
            {
                if (result.Count == 0 || result[result.Count - 1].DistanceTo(Points[i]) > tolerance)
                    result.Add(Points[i]);
            }
            if (Closed && result.Count > 1 && result[0].DistanceTo(result[result.Count - 1]) <= tolerance)
                result.RemoveAt(result.Count - 1);
            return new Poly2(result, Closed);
        }

        public bool IsValid { get { return Points != null && Points.Count >= (Closed ? 3 : 2); } }
    }

    /// <summary>Ломаная с накопленными длинами — нужна для проекции проёмов на ось стены.</summary>
    public sealed class Path2
    {
        public readonly List<Pt2> Points = new List<Pt2>();
        private readonly List<double> _cumulative = new List<double>();

        public Path2() { }

        public Path2(IEnumerable<Pt2> points)
        {
            foreach (var p in points)
            {
                if (Points.Count > 0 && Points[Points.Count - 1].DistanceTo(p) < 1e-6) continue;
                if (Points.Count == 0) _cumulative.Add(0.0);
                else _cumulative.Add(_cumulative[_cumulative.Count - 1] + Points[Points.Count - 1].DistanceTo(p));
                Points.Add(p);
            }
        }

        public int Count { get { return Points.Count; } }

        public double Length
        {
            get { return _cumulative.Count == 0 ? 0.0 : _cumulative[_cumulative.Count - 1]; }
        }

        public Pt2 PointAt(double along)
        {
            if (Points.Count == 0) return new Pt2(0, 0);
            if (Points.Count == 1) return Points[0];
            if (along <= 0) return Points[0];
            double len = Length;
            if (along >= len) return Points[Points.Count - 1];

            for (int i = 1; i < Points.Count; i++)
            {
                double segEnd = _cumulative[i];
                if (segEnd >= along)
                {
                    double segStart = _cumulative[i - 1];
                    double segLen = segEnd - segStart;
                    if (segLen < 1e-9) return Points[i];
                    double t = (along - segStart) / segLen;
                    return Points[i - 1] + (Points[i] - Points[i - 1]) * t;
                }
            }
            return Points[Points.Count - 1];
        }

        /// <summary>Проекция точки на ломаную: расстояние вдоль и поперечное смещение.</summary>
        public bool Project(Pt2 point, out double along, out double offset)
        {
            along = 0;
            offset = double.MaxValue;
            if (Points.Count == 0) return false;
            if (Points.Count == 1)
            {
                along = 0;
                offset = Points[0].DistanceTo(point);
                return true;
            }

            bool found = false;
            for (int i = 1; i < Points.Count; i++)
            {
                Pt2 a = Points[i - 1];
                Pt2 b = Points[i];
                Pt2 ab = b - a;
                double len2 = ab.X * ab.X + ab.Y * ab.Y;
                if (len2 < 1e-12) continue;

                double t = ((point.X - a.X) * ab.X + (point.Y - a.Y) * ab.Y) / len2;
                if (t < 0) t = 0;
                if (t > 1) t = 1;

                Pt2 proj = a + ab * t;
                double dist = proj.DistanceTo(point);
                if (!found || dist < offset)
                {
                    found = true;
                    offset = dist;
                    along = _cumulative[i - 1] + t * Math.Sqrt(len2);
                }
            }
            return found;
        }

        /// <summary>Идёт по ломаной и возвращает отрезки, лежащие в диапазоне [from, to] вдоль.</summary>
        public List<Tuple<Pt2, Pt2>> Segments(double from, double to)
        {
            var result = new List<Tuple<Pt2, Pt2>>();
            if (Points.Count < 2 || to <= from) return result;

            double len = Length;
            if (from < 0) from = 0;
            if (to > len) to = len;
            if (to - from < 1e-6) return result;

            Pt2 cur = PointAt(from);
            double pos = from;
            for (int i = 1; i < Points.Count; i++)
            {
                double segEnd = _cumulative[i];
                if (segEnd <= from) continue;
                if (_cumulative[i - 1] >= to) break;
                double end = Math.Min(segEnd, to);
                Pt2 next = (end >= segEnd - 1e-9) ? Points[i] : PointAt(end);
                if (cur.DistanceTo(next) > 1e-6) result.Add(Tuple.Create(cur, next));
                cur = next;
                pos = end;
                if (pos >= to) break;
            }
            return result;
        }
    }

    public static class Geo2
    {
        public static Pt2 Perp(Pt2 direction)
        {
            return new Pt2(-direction.Y, direction.X);
        }

        /// <summary>
        /// Прямоугольник стены (окна, проёма) вокруг участка оси a-b с толщиной thickness (мм).
        /// extendStart / extendEnd — выступ за торцы оси (обычно половина толщины, чтобы углы смыкались).
        /// </summary>
        public static Poly2 RectFromAxis(Pt2 a, Pt2 b, double thickness, double extendStart = 0.0, double extendEnd = 0.0)
        {
            Pt2 dir = b - a;
            double len = dir.Length;
            if (len < 1e-6) return null;
            dir = dir * (1.0 / len);
            Pt2 normal = Perp(dir) * (Math.Abs(thickness) * 0.5);

            Pt2 a2 = a - dir * extendStart;
            Pt2 b2 = b + dir * extendEnd;

            var points = new List<Pt2>(4)
            {
                a2 + normal,
                b2 + normal,
                b2 - normal,
                a2 - normal
            };
            return new Poly2(points, true);
        }

        public static Poly2 RectFromBox(double x0, double y0, double x1, double y1)
        {
            if (x1 < x0) { double t = x0; x0 = x1; x1 = t; }
            if (y1 < y0) { double t = y0; y0 = y1; y1 = t; }
            var points = new List<Pt2>(4)
            {
                new Pt2(x0, y0),
                new Pt2(x1, y0),
                new Pt2(x1, y1),
                new Pt2(x0, y1)
            };
            return new Poly2(points, true);
        }

        /// <summary>Площадь контура (по формуле шнурков), модуль.</summary>
        public static double Area(IList<Pt2> points)
        {
            if (points == null || points.Count < 3) return 0.0;
            double twice = 0.0;
            Pt2 origin = points[0];
            for (int i = 1; i + 1 < points.Count; i++)
            {
                twice += (points[i].X - origin.X) * (points[i + 1].Y - origin.Y)
                       - (points[i].Y - origin.Y) * (points[i + 1].X - origin.X);
            }
            return Math.Abs(twice) * 0.5;
        }

        public static double Snap(double value, double tolerance)
        {
            if (tolerance <= 0) return value;
            return Math.Round(value / tolerance) * tolerance;
        }
    }
}
