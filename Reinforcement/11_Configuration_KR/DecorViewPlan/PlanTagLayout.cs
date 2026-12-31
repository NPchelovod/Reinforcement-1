using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Координаты в плоскости вида, в миллиметрах после печати.
    internal sealed class PlanTagLayout
    {
        internal struct Point
        {
            internal readonly double X, Y;
            internal Point(double x, double y) { X = x; Y = y; }
            internal Point Shift(double x, double y) => new Point(X + x, Y + y);
        }

        internal struct Box
        {
            internal readonly double Left, Bottom, Right, Top;
            internal Box(Point a, Point b, double margin = 0)
            {
                Left = Math.Min(a.X, b.X) - margin;
                Right = Math.Max(a.X, b.X) + margin;
                Bottom = Math.Min(a.Y, b.Y) - margin;
                Top = Math.Max(a.Y, b.Y) + margin;
            }
            internal bool Touches(Box b) =>
                Left <= b.Right && Right >= b.Left && Bottom <= b.Top && Top >= b.Bottom;
            internal bool Contains(Box b) =>
                Left <= b.Left && Right >= b.Right && Bottom <= b.Bottom && Top >= b.Top;
        }

        internal struct Stroke
        {
            internal readonly Point A, B;
            internal readonly Box Bounds;
            internal Stroke(Point a, Point b) { A = a; B = b; Bounds = new Box(a,b); }
            private double Side(Point p) => (B.X-A.X)*(p.Y-A.Y) - (B.Y-A.Y)*(p.X-A.X);
            internal bool Crosses(Stroke s) => Bounds.Touches(s.Bounds)
                && Side(s.A)*Side(s.B) <= 0 && s.Side(A)*s.Side(B) <= 0;
            internal bool Hits(Box box)
            {
                if (!Bounds.Touches(box)) return false;
                double dx = B.X - A.X, dy = B.Y - A.Y;
                double mid = dx*(box.Bottom + box.Top - 2*A.Y) - dy*(box.Left + box.Right - 2*A.X);
                return Math.Abs(mid) <= Math.Abs(dx)*(box.Top-box.Bottom) + Math.Abs(dy)*(box.Right-box.Left);
            }
        }

        internal sealed class Position
        {
            internal Point Head, Bend;
            internal Box Body;
            internal Stroke Leader;
            internal double Cost;

            internal Position(Point end, Point head, double width, double projection, Point? bend = null)
            {
                Head = head;
                double half = width / 2;
                // У ADSK точка вставки находится в середине полки. Колено задаём
                // на той же высоте со стороны элемента, чтобы стрелка не обрывалась.
                Bend = bend ?? head.Shift((head.X >= end.X ? -1 : 1) * (half + projection), 0);
                Body = new Box(head.Shift(-half - 0.65, -0.65), head.Shift(half + 0.65, 5.15));
                if (Math.Abs(Bend.Y-head.Y) < 0.2)
                    Body = new Box(head.Shift(Math.Min(-half, Bend.X-head.X) - 0.55, -0.65),
                        head.Shift(Math.Max(half, Bend.X-head.X) + 0.55, 5.15));
                Leader = new Stroke(end, Bend);
            }

            internal int Conflict(Position other)
            {
                if (Body.Touches(other.Body)) return 200000;
                if (Leader.Hits(other.Body) || other.Leader.Hits(Body)) return 100000;
                if (Leader.Crosses(other.Leader)) return 65000;
                return 0;
            }
        }

        internal readonly List<Box> Text = new List<Box>();
        internal readonly List<Stroke> Dimensions = new List<Stroke>();
        internal readonly List<Stroke> Witness = new List<Stroke>();
        internal readonly List<Box> Objects = new List<Box>();
        internal readonly List<Stroke> Axes = new List<Stroke>();
        internal readonly List<Position> Fixed = new List<Position>();
        internal Box? Crop;
        private readonly List<Target> _targets = new List<Target>();
        internal sealed class Target
        {
            internal long Id;
            internal Point End;
            internal Func<double,double,Point> Contour;
            internal double Width, Projection;
            internal Position Best;
            internal readonly List<Position> Options = new List<Position>();
            internal readonly List<Target> Nearby = new List<Target>();
        }
        internal void Add(long id, Point end, double width, double projection, Func<double,double,Point> contour = null) =>
            _targets.Add(new Target { Id=id, End=end, Width=width, Projection=projection, Contour=contour });

        private static bool NearEnd(Stroke line, Point origin)
        {
            // Выносная линия размера проходит по оси самого кубика.
            // Общая точка выхода из кубика не является пересечением.
            double dx = line.B.X - line.A.X, dy = line.B.Y - line.A.Y;
            double area = dx*(origin.Y-line.A.Y) - dy*(origin.X-line.A.X);
            return area*area < 0.01*(dx*dx + dy*dy);
        }

        private void Generate(Target t)
        {
            double reach = 36 + t.Width;
            var area = new Box(t.End,t.End,reach);
            var text = Text.Where(r=>r.Touches(area)).ToList();
            var lines = Dimensions.Where(s=>s.Bounds.Touches(area)).ToList();
            var tails = Witness.Where(s=>s.Bounds.Touches(area)).ToList();
            var axes = Axes.Where(s=>s.Bounds.Touches(area)).ToList();
            var objects = Objects.Where(r=>r.Touches(area)).ToList();
            var fixedTags = Fixed.Where(f=>f.Body.Touches(area)||f.Leader.Bounds.Touches(area)).ToList();

            foreach (var other in _targets)
            {
                if (other == t) continue;
                if (Math.Abs(other.End.X-t.End.X) < reach + 36 + other.Width &&
                    Math.Abs(other.End.Y-t.End.Y) < reach + 36 + other.Width) t.Nearby.Add(other);
            }
            // Сначала короткие выноски, затем более длинные в тесных местах.
            foreach (double x in new double[] { 3.5, 5, 7, 9, 2, 12, 15, 19, 23, 1.3, 2.7, 4.3, 6, 8, 10.5, 13.5, 17 })
            foreach (double y in new double[] { 4, 6, 8, 3, 10, 12, 15, 18, 22, 25, 2, 5, 7, 9, 11, 13.5, 16.5, 20 })
            foreach (int sx in new[] { 1, -1 })
            foreach (int sy in new[] { 1, -1 })
            {
                if (x*x+y*y > 26*26) continue;
                var tip = t.Contour == null ? t.End : t.Contour(sx*x, sy*y);
                var head = tip.Shift(sx*(x + t.Width/2 + t.Projection), sy*y);
                var p = new Position(tip,head,t.Width,t.Projection);
                double cost = Math.Sqrt(x*x+y*y)*2 + Math.Abs(x-y)*0.7 + (x < 2 || y < 3 ? 25 : 0) + (sx<0 ? 0.3 : 0) + (sy<0 ? 0.4 : 0);
                if (t.Contour != null && x*x+y*y < 42.25) cost += 180;
                if (Crop.HasValue && !Crop.Value.Contains(p.Body)) cost += 80000;
                foreach (var rect in text)
                {
                    if (rect.Touches(p.Body)) cost += 60000;
                    if (p.Leader.Hits(rect)) cost += 5500;
                }
                foreach (var line in lines)
                {
                    if (line.Hits(p.Body)) cost += 50000;
                    if (line.Crosses(p.Leader)) cost += 3200;
                }
                foreach (var line in tails)
                {
                    if (line.Hits(p.Body)) cost += 45000;
                    if (line.Crosses(p.Leader) && !NearEnd(line,tip)) cost += 900;
                }
                if (objects.Any(item => item.Touches(p.Body))) cost += 600;
                if (axes.Any(axis => axis.Hits(p.Body))) cost += 65;
                foreach (var item in fixedTags) cost += p.Conflict(item);
                p.Cost = cost;
                t.Options.Add(p);
            }
            t.Options.Sort((a,b)=>a.Cost.CompareTo(b.Cost));
            // Оставляем разные направления, но ограничиваем память на больших планах.
            if (t.Options.Count > 480)
            {
                t.Options.RemoveRange(480,t.Options.Count-480);
                t.Options.TrimExcess();
            }
        }

        private static bool Choose(Target t)
        {
            double min = double.MaxValue;
            Position best = null;
            foreach (var candidate in t.Options)
            {
                if (candidate.Cost >= min) break;
                double score = candidate.Cost;
                foreach (var other in t.Nearby)
                {
                    if (other.Best != null) score += candidate.Conflict(other.Best);
                    if (score >= min) break;
                }
                if (score < min) { min = score; best = candidate; }
            }
            if (best == t.Best) return false;
            t.Best = best;
            return true;
        }

        // В тесном ряду одного свободного места для марки может не быть.
        // Пробуем сначала изменить соседей. Применяем только целую комбинацию,
        // без новых пересечений. Лимит относится к одному проблемному месту.
        private static bool Repack(Target target, List<(Target Item, Position Previous)> moves,
            ref int budget, int depth)
        {
            var blockers = new List<Target>();
            foreach (var option in target.Options)
            {
                if (option.Cost >= 900 || --budget < 0) break;
                blockers.Clear();
                bool allowed = true;
                foreach (var other in target.Nearby)
                {
                    if (option.Conflict(other.Best) == 0) continue;
                    if (depth == 0 || blockers.Count == 2 || moves.Any(m => m.Item == other))
                    {
                        allowed = false;
                        break;
                    }
                    blockers.Add(other);
                }
                if (!allowed) continue;

                int checkpoint = moves.Count;
                moves.Add((target, target.Best));
                target.Best = option;
                foreach (var other in blockers)
                {
                    if (option.Conflict(other.Best) == 0) continue;
                    if (Repack(other, moves, ref budget, depth - 1)) continue;
                    allowed = false;
                    break;
                }
                if (allowed) return true;
                for (int i = moves.Count - 1; i >= checkpoint; --i)
                    moves[i].Item.Best = moves[i].Previous;
                moves.RemoveRange(checkpoint, moves.Count - checkpoint);
            }
            return false;
        }

        internal Dictionary<long,Position> Solve()
        {
            foreach (var t in _targets) Generate(t);
            var order = _targets.OrderBy(t=>t.Options.Count(p=>p.Cost < 900))
                .ThenByDescending(t=>t.Nearby.Count).ThenBy(t=>t.Id).ToList();
            // Длинные ряды облегчают расстановку в одном направлении.
            // Сравниваем проходы по двум координатам и по плотности окружения.
            var sequences = new[] { order, _targets.OrderBy(t=>t.End.Y).ThenBy(t=>t.End.X).ToList(),
                _targets.OrderBy(t=>t.End.X).ThenBy(t=>t.End.Y).ToList() };
            double bestCost = double.MaxValue;
            Dictionary<long,Position> best = null;
            foreach (var sequence in sequences)
            {
                for (int direction=0; direction<2; direction++)
                {
                    foreach (var t in sequence) t.Best = null;
                    for (int pass=0; pass<4; pass++)
                    {
                        bool changed = false;
                        foreach (var t in sequence) changed |= Choose(t);
                        if (!changed) break;
                    }
                    Refine(sequence);
                    double cost = 0;
                    foreach (var t in sequence)
                    {
                        cost += t.Best.Cost;
                        foreach (var other in t.Nearby)
                            if (other.Id < t.Id) cost += t.Best.Conflict(other.Best);
                    }
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = sequence.ToDictionary(t=>t.Id,t=>t.Best);
                    }
                    sequence.Reverse();
                }
            }
            return best;
        }

        private static void Refine(List<Target> order)
        {
            foreach (var t in order)
            {
                if (t.Best.Cost < 900 && t.Nearby.All(n=>t.Best.Conflict(n.Best)==0)) continue;
                int budget = 10000;
                Repack(t, new List<(Target,Position)>(), ref budget, 4);
            }
        }

        internal string Audit(IEnumerable<Position> tags)
        {
            var list = tags.ToList();
            int heads=0, leads=0, cross=0, bodyDim=0, lineDim=0;
            for (int i=0; i<list.Count; ++i)
            {
                var a = list[i];
                if (Text.Any(r=>r.Touches(a.Body)) || Dimensions.Any(s=>s.Hits(a.Body)) ||
                    Witness.Any(s=>s.Hits(a.Body))) bodyDim++;
                if (Text.Any(r=>a.Leader.Hits(r)) || Dimensions.Any(s=>s.Crosses(a.Leader)) ||
                    Witness.Any(s=>s.Crosses(a.Leader) && !NearEnd(s,a.Leader.A))) lineDim++;
                for (int j=0; j<i; ++j)
                {
                    var b = list[j];
                    if (a.Body.Touches(b.Body)) heads++;
                    if (a.Leader.Hits(b.Body) || b.Leader.Hits(a.Body)) leads++;
                    if (a.Leader.Crosses(b.Leader)) cross++;
                }
            }
            return $"bodies={heads} leaderBody={leads} leaderLeader={cross} bodyDim={bodyDim} leaderDim={lineDim}";
        }
    }
}
