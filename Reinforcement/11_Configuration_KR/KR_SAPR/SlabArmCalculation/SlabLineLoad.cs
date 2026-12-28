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

        // Точный интервал по геометрии плит. Точки пересечения внутренних швов
        // делят отрезок, но не удваивают нагрузку на стыке двух Floor.
        private static List<(double lo,double hi)> Material(SlabPoint a, double dx, double dy,
            IReadOnlyList<SlabRegion> regions)
        {
            var cuts = new List<double>{0,1};
            void Edge(SlabPoint p, SlabPoint q)
            {
                double ex=q.X-p.X, ey=q.Y-p.Y, det=dx*ey-dy*ex;
                if (Math.Abs(det)<1e-10) return;
                double u=((p.X-a.X)*dy-(p.Y-a.Y)*dx)/det;
                if (u < -1e-9 || u > 1+1e-9) return;
                double t=((p.X-a.X)*ey-(p.Y-a.Y)*ex)/det;
                if (t>0 && t<1) cuts.Add(t);
            }
            void Edges(List<SlabTriangle2> faces)
            {
                foreach(var f in faces) { Edge(f.A,f.B); Edge(f.B,f.C); Edge(f.C,f.A); }
            }
            foreach(var region in regions)
            {
                Edges(region.FaceTriangles);
                foreach(var cut in region.Openings.Cuts) Edges(cut);
                foreach(var loop in region.Openings.Loops)
                    for(int k=0;k<loop.Count;k++) Edge(loop[k],loop[(k+1)%loop.Count]);
            }
            cuts.Sort();
            var spans = new List<(double lo,double hi)>();
            double length=Math.Sqrt(dx*dx+dy*dy);
            for(int i=1;i<cuts.Count;i++)
            {
                double left=cuts[i-1],right=cuts[i],t=(left+right)/2;
                if (right-left<1e-11) continue;
                double x=a.X+dx*t,y=a.Y+dy*t;
                // Ось точно по кромке относится к материалу по любую её сторону.
                double px=dy/length*1e-5,py=-dx/length*1e-5;
                bool inside=false;
                foreach(var r in regions)
                    if (r.Contains(x,y) || r.Contains(x+px,y+py) || r.Contains(x-px,y-py))
                    { inside=true; break; }
                if (!inside) continue;
                int last=spans.Count-1;
                if (last>=0 && left-spans[last].hi<1e-10) spans[last]=(spans[last].lo,right);
                else spans.Add((left,right));
            }
            return spans;
        }

        // Короткая полоса реального материала у ступенчатого выреза бывает вне Q4.
        // Распределяем равнодействующую по трём видимым узлам в радиусе 1,75 шага, только если её центр
        // внутри их треугольника. Сохраняем оба момента без отрицательных весов.
        private static bool Transfer(SlabFeMesh mesh, IReadOnlyList<SlabRegion> regions,
            SlabPoint center, double force, double[] loads)
        {
            var points = new List<(int n,double x,double y,double d)>();
            double h = mesh.CharacteristicSizeMm;
            for (int i=0;i<mesh.Nodes.Count;i++)
            {
                var p=mesh.Nodes[i];
                double x=p.X-center.X,y=p.Y-center.Y,d=x*x+y*y;
                if (d>3.0625*h*h) continue;
                bool eligible=false;
                foreach (var r in regions)
                    if (r.NodeIndices.Contains(i)) { eligible=true; break; }
                if (eligible) points.Add((i,x,y,d));
            }
            points.Sort((a,b)=>a.d.CompareTo(b.d));
            var visible = new List<(int n,double x,double y)>();
            foreach (var p in points)
            {
                if (p.d<1e-12) { loads[p.n]+=force; return true; }
                var spans=Material(center,p.x,p.y,regions);
                if (spans.Count!=1 || spans[0].lo>1e-8 || spans[0].hi<1-1e-8) continue;
                for(int i=0;i<visible.Count;i++)
                for(int j=0;j<i;j++)
                {
                    var a=visible[i]; var b=visible[j];
                    double det=(a.x-p.x)*(b.y-p.y)-(a.y-p.y)*(b.x-p.x);
                    if (Math.Abs(det)<1e-8) continue;
                    double u=(b.x*p.y-b.y*p.x)/det, v=(p.x*a.y-p.y*a.x)/det;
                    if (u<0 || v<0 || u+v>1) continue;
                    loads[a.n]+=u*force; loads[b.n]+=v*force; loads[p.n]+=(1-(u+v))*force;
                    return true;
                }
                visible.Add((p.n,p.x,p.y));
            }
            return false;
        }

        public static double ApplyToSlab(SlabFeMesh mesh, IList<SlabPoint> axis, double knPerM,
            double[] loads, IReadOnlyList<SlabRegion> regions, SlabWallTrace trace)
        {
            double used=0;
            bool OnLevel(int[] indices)
            {
                foreach(var r in regions)
                    if (Array.TrueForAll(indices,r.NodeIndices.Contains)) return true;
                return false;
            }
            for(int k=1;k<axis.Count;k++)
            {
                var a=axis[k-1];
                double dx=axis[k].X-a.X,dy=axis[k].Y-a.Y,length=Math.Sqrt(dx*dx+dy*dy);
                if(length<1e-6) continue;
                SlabPoint At(double t) => new SlabPoint(a.X+t*dx,a.Y+t*dy);
                foreach(var span in Material(a,dx,dy,regions))
                {
                    trace.OnSlabM+=(span.hi-span.lo)*length/1000;
                    var segment=new SlabWallTrace();
                    used+=Apply(mesh,new[]{At(span.lo),At(span.hi)},knPerM,loads,OnLevel,segment);
                    double taken=span.lo;
                    double Param(SlabPoint p) => ((p.X-a.X)*dx+(p.Y-a.Y)*dy)/(length*length);
                    void Gap(double to)
                    {
                        if ((to-taken)*length<1e-5) return;
                        int count=Math.Max(1,(int)Math.Ceiling((to-taken)*length/(mesh.CharacteristicSizeMm*0.5)));
                        double dt=(to-taken)/count,meters=dt*length/1000;
                        for (int j=0;j<count;j++)
                        {
                            double start=taken+j*dt;
                            if (!Transfer(mesh,regions,At(start+dt/2),knPerM*meters,loads)) continue;
                            trace.Append(At(start),At(start+dt),j>0);
                            trace.TransferredM+=meters;
                            used+=meters;
                        }
                    }
                    foreach(var path in segment.Paths)
                    {
                        Gap(Param(path[0]));
                        trace.Append(path[0],path[path.Count-1],false);
                        taken=Param(path[path.Count-1]);
                    }
                    Gap(span.hi);
                }
            }
            return used;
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
