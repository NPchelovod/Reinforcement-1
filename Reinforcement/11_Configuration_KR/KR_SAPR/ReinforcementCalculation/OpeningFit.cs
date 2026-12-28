using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Топология регулярной сетки сохраняется. Узлы контура перемещаются к проёму,
    // а два соседних ряда обеспечивают переход к основному шагу.
    internal sealed class OpeningFit
    {
        private readonly SlabFeMesh _mesh;
        private readonly int _nx, _ny;
        private readonly Dictionary<int,SlabPoint> _targets = new Dictionary<int,SlabPoint>();
        private readonly HashSet<int> _conflicts = new HashSet<int>();
        private int _skipped;

        public OpeningFit(SlabFeMesh mesh, int nx, int ny)
        {
            _mesh = mesh;
            _nx = nx;
            _ny = ny;
        }

        private int Key(int i, int j) => i + (_nx+1)*j;

        public void Add(HashSet<int> cells, double left, double right, double bottom, double top,
            Func<double,double,bool> contains)
        {
            int i0 = cells.Min(v => v%_nx), i1 = cells.Max(v => v%_nx)+1;
            int j0 = cells.Min(v => v/_nx), j1 = cells.Max(v => v/_nx)+1;
            double cx = (left+right)/2, cy = (bottom+top)/2;
            // Для сложных вырезов без центрального ядра оставляем ступенчатое приближение.
            if (i0 == 0 || i1 == _nx || j0 == 0 || j1 == _ny || !contains(cx,cy))
            {
                _skipped++;
                return;
            }
            bool rectangular = cells.Count == (i1-i0)*(j1-j0);
            for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                int n = 0;
                for (int x = i-1; x <= i; x++)
                    for (int y = j-1; y <= j; y++)
                        if (cells.Contains(x+_nx*y)) n++;
                if (n == 0 || n == 4) continue;
                double dx = left + (right-left)*(i-i0)/(i1-i0) - cx;
                double dy = bottom + (top-bottom)*(j-j0)/(j1-j0) - cy;
                if (Math.Abs(dx)+Math.Abs(dy) < 1e-8) continue;
                if (!rectangular || !contains(cx+dx*0.999999,cy+dy*0.999999))
                {
                    // Пересечение луча с криволинейной либо повёрнутой границей.
                    double lo = 0, hi = 1.01 / Math.Max(Math.Abs(dx)/(right-cx),Math.Abs(dy)/(top-cy));
                    for (int k = 0; k < 24; k++)
                    {
                        double t = (lo+hi)*0.5;
                        if (contains(cx+dx*t,cy+dy*t)) lo = t;
                        else hi = t;
                    }
                    dx *= lo;
                    dy *= lo;
                }
                var target = new SlabPoint(cx+dx,cy+dy);
                int id = Key(i,j);
                if (_targets.TryGetValue(id,out SlabPoint old) &&
                    Math.Abs(target.X-old.X)+Math.Abs(target.Y-old.Y) > 0.01)
                    _conflicts.Add(id);
                else _targets[id] = target;
            }
        }

        public void Apply()
        {
            if (_targets.Count == 0)
            {
                if (_skipped > 0)
                    _mesh.OpeningInfo += "\nПроверьте сетку. Для краевых или сложных вырезов сохранена ступенчатая граница.";
                return;
            }
            var nodes = _mesh.Nodes;
            var moves = new SlabPoint[nodes.Count];
            var exterior = SlabSupportBuilder.Build(_mesh,SlabSupportMode.FixedContour,null,0);
            for (int n = 0; n < nodes.Count; n++)
            {
                var a = nodes[n];
                int id = Key(a.I,a.J);
                if (exterior.Rigid[n] || _conflicts.Contains(id)) continue;
                if (_targets.TryGetValue(id,out SlabPoint target))
                {
                    moves[n] = new SlabPoint(target.X-a.X,target.Y-a.Y);
                    continue;
                }
                // Притяжение к ближайшему ряду граничных узлов. Вес убывает наружу.
                double sx = 0, sy = 0, weight = 0;
                for (int i = Math.Max(0,a.I-2); i <= Math.Min(_nx,a.I+2); i++)
                for (int j = Math.Max(0,a.J-2); j <= Math.Min(_ny,a.J+2); j++)
                {
                    int other = Key(i,j);
                    if (_conflicts.Contains(other) || !_targets.TryGetValue(other,out target)) continue;
                    int di = i-a.I, dj = j-a.J;
                    double dist = Math.Sqrt(di*di + dj*dj);
                    if (dist > 2.25) continue;
                    double w = 1/(dist*dist);
                    sx += w*(target.X-a.X);
                    sy += w*(target.Y-a.Y);
                    weight += w*dist;
                }
                if (weight > 0)
                {
                    double factor = 0.28*Math.Min(1,weight/2)/weight;
                    moves[n] = new SlabPoint(sx*factor,sy*factor);
                }
            }

            int adjusted = MoveChecked(_mesh, moves, out int moved);
            if (moved > 0) _mesh.OpeningInfo += "  ·  Смещено узлов " + moved;
            if (_skipped > 0 || adjusted > 0 || _conflicts.Count > 0)
                _mesh.OpeningInfo += "\nПроверьте сетку. У части проёмов привязка к границе ограничена геометрией или качеством КЭ.";

        }

        internal static int MoveChecked(SlabFeMesh mesh, SlabPoint[] moves, out int moved)
        {
            var nodes = mesh.Nodes;
            double hx = mesh.DxMm, hy = mesh.DyMm;
            int adjusted = 0;
            for (int pass = 0; pass < 16; pass++)
            {
                bool valid = true;
                foreach (var element in mesh.Elements)
                {
                    int[] v = element.Nodes;
                    for (int k = 0; k < 4; k++)
                    {
                        SlabPoint a = Position(v[k]), b = Position(v[(k+1)%4]), c = Position(v[(k+3)%4]);
                        double x = b.X-a.X, y = b.Y-a.Y, u = c.X-a.X, w = c.Y-a.Y;
                        double det = x*w-y*u;
                        double l1 = x*x+y*y, l2 = u*u+w*w;
                        // На углах Q4 якобиан достигает экстремумов. Ограничиваем
                        // и минимальную площадь, и искажение углов/длин.
                        if (det >= 0.12*hx*hy && det >= 0.16*(l1+l2)) continue;
                        valid = false;
                        foreach (int index in v)
                        {
                            moves[index].X *= 0.5;
                            moves[index].Y *= 0.5;
                        }
                        adjusted++;
                        break;
                    }
                }
                if (valid) break;
                if (pass == 15)
                    throw new InvalidOperationException("Не удалось получить качественную сетку. Уточните шаг.");
            }
            moved = 0;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (Math.Abs(moves[i].X)+Math.Abs(moves[i].Y) < 1e-7) continue;
                var p = Position(i);
                nodes[i].X = p.X;
                nodes[i].Y = p.Y;
                nodes[i].Moved = true;
                moved++;
            }
            return adjusted;
            SlabPoint Position(int i) => new SlabPoint(nodes[i].X+moves[i].X,nodes[i].Y+moves[i].Y);
        }
    }
}
