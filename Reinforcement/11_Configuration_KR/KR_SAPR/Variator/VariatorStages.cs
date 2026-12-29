using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed partial class DjSearch
    {
        // Зафиксированный порядок и seed позволяют воспроизводить поиск на одной геометрии.
        private sealed class Plan
        {
            public List<DjAxis> Axes;
            public double Value;
            public int Extra;
            public ulong Key;
        }

        private static List<DjAxis> CloneAxes(List<DjAxis> axes) => axes.Select(a => a.Copy()).ToList();

        private ulong Signature(List<DjAxis> axes)
        {
            // Канонические концы оси с точностью до мм. Порядок добавления новых Дж не важен.
            unchecked
            {
                ulong result = 0;
                foreach (var p in axes)
                {
                    if (!p.Pylon) continue;
                    var a = p.At(-p.Length / 2); var b = p.At(p.Length / 2);
                    if (a.X > b.X || (a.X == b.X && a.Y > b.Y)) { var tmp = a; a = b; b = tmp; }
                    ulong h = 14695981039346656037UL;
                    foreach (var x in new[] { a.X, a.Y, b.X, b.Y, p.Width })
                        h = (h ^ (ulong)(long)Math.Round(x)) * 1099511628211UL;
                    // Две перестановки равной геометрии могут иметь разные допустимые N/A.
                    h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(o.LimitFor(p))) * 1099511628211UL;
                    h ^= h >> 30; h *= 0xbf58476d1ce4e5b9UL; h ^= h >> 27;
                    result += h;
                }
                return result;
            }
        }

        private sealed class Probe
        {
            public SlabPoint Point;
            public double Area;
        }

        // Стратифицированная выборка центров КЭ. Вес пробы равен сумме площадей её группы.
        private Probe[] Probes(int n)
        {
            n = Math.Min(n, samples.Count);
            var result = new Probe[n];
            var rng = new Random(461);
            for (int k = 0; k < n; k++)
            {
                int start = k * samples.Count / n, end = (k + 1) * samples.Count / n;
                double a = 0;
                for (int i = start; i < end; i++) a += mesh.Area(i);
                result[k] = new Probe { Point = samples[rng.Next(start,end)], Area = a / 1e6 };
            }
            return result;
        }

        // На первом проходе запоминаем расстояния до повторно используемых осей.
        private double Coverage(List<DjAxis> axes, Probe[] probes, double span,
            Dictionary<DjAxis,double[]> cache, double[] gap)
        {
            for (int i = 0; i < gap.Length; i++) gap[i] = double.MaxValue;
            double length = 0;
            foreach (var p in axes)
            {
                if (!cache.TryGetValue(p, out double[] d))
                {
                    d = new double[gap.Length];
                    for (int i = 0; i < gap.Length; i++) d[i] = p.Distance2(probes[i].Point);
                    cache.Add(p, d);
                }
                for (int i = 0; i < gap.Length; i++) if (gap[i] > d[i]) gap[i] = d[i];
                if (p.Pylon) length += p.Length;
            }
            double high = 0, sum = 0;
            for (int i = 0; i < gap.Length; i++)
            {
                double r = gap[i] / (span * span);
                sum += probes[i].Area * r * r; high = Math.Max(high, r);
            }
            return sum / area + high * .015 + .00032 * length / 1000;
        }

        private double Zones(List<DjAxis> axes, Probe[] probes, int t, double relaxation)
        {
            var mass = new double[axes.Count]; var offset = new double[axes.Count];
            double span = t * o.SpanFactor, peak = 0, sum = 0;
            foreach (var q in probes)
            {
                int k = Nearest(axes, q.Point);
                var a = axes[k];
                double d = a.Distance2(q.Point) / (span * span);
                peak = Math.Max(peak, d); sum += q.Area * d * d;
                mass[k] += q.Area;
                if (relaxation > 0) offset[k] += q.Area * a.Along(q.Point);
            }
            double deficit = 0, length = 0;
            for (int k = 0; k < axes.Count; k++)
            {
                var p = axes[k];
                if (!p.Pylon) continue;
                length += p.Length;
                double load = mass[k] * (o.Load + .025 * t) * o.Floors;
                double ratio = load * 1000 / (o.LimitFor(p) * o.BaseWidth(p) * p.Length);
                deficit += Math.Pow(Math.Max(0, ratio - 1), 2);
                if (relaxation <= 0 || p.Fixed || p.EdgeEnd!=0 || p.Lane == null || mass[k] == 0) continue;
                // Ллойд с проекцией на отрезок АР, без перемещения к центру шахты.
                double dx = Math.Round(offset[k] / mass[k] * relaxation / 50) * 50;
                if (Math.Abs(dx) < 1) continue;
                var next = p.Lane.Fit(p.Length, p.Lane.Along(p.Center) + dx);
                if (next == null || Math.Abs(next.Along(p.Center)) < 1 || !Fits(next, axes, p)) continue;
                next.Id = p.Id; axes[k] = next;
            }
            return sum / area + peak * .025 + .00032 * length / 1000 + .00065 * deficit;
        }

        private List<DjAxis> Pool(List<DjAxis> rails, List<DjAxis> frozen)
        {
            var items = new List<DjAxis>();
            foreach (var lane in rails)
            {
                token.ThrowIfCancellationRequested();
                var sizes = o.Lengths.Where(l => l <= lane.Length + .01).ToArray();
                if (sizes.Length == 0) continue;
                if(lane.EdgeEnd!=0)
                {
                    foreach(int length in sizes)
                    {
                        var extended=lane.Fit(length,0);
                        if(Fits(extended,frozen))items.Add(extended);
                    }
                    continue;
                }
                int n = Math.Max(1, (int)Math.Ceiling((lane.Length - sizes[0]) / 350));
                for (int k = 0; k <= n; k++)
                {
                    int count = Math.Min(sizes.Length, 5);
                    for (int j = 0; j < count; j++)
                    {
                        double length = sizes[(j * (sizes.Length - 1) + Math.Max(0,count-2)/2) / Math.Max(1,count-1)];
                        if (k > 0 && lane.Length - length < 1) continue;
                        var p = lane.Fit(length, (lane.Length - length) * (k / (double)n - .5));
                        if (Fits(p, frozen)) items.Add(p);
                    }
                }
            }
            return items;
        }

        private bool Mutate(List<DjAxis> axes, Random rng, List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local, int original, int t)
        {
            bool add = o.Mode != DjMode.ExistingOnly && axes.Count - original < o.Limit &&
                global.Count > 0 && (axes.Count == original ? rng.Next(3) == 0 || o.Mode == DjMode.KeepAndAdd : rng.Next(4) == 0);
            int index = -1;
            if (!add)
            {
                int start = rng.Next(axes.Count);
                for (int j = 0; j < axes.Count; j++)
                {
                    int k = (start + j) % axes.Count;
                    if (axes[k].Pylon && !axes[k].Fixed) { index = k; break; }
                }
                if (index < 0)
                {
                    if (global.Count == 0 || o.Mode == DjMode.ExistingOnly || axes.Count - original >= o.Limit) return false;
                    add = true;
                }
            }
            var old = add ? null : axes[index];
            var options = global;
            if (old != null && (old.EdgeEnd!=0 || o.Mode == DjMode.ExistingOnly || rng.Next(4) != 0 || global.Count == 0))
            {
                if (old.Lane == null || !local.TryGetValue(old.Lane, out options) || options.Count == 0)
                {
                    if (old.EdgeEnd!=0 || o.Mode == DjMode.ExistingOnly) return false;
                    options = global;
                }
            }
            if (options.Count == 0) return false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var p = options[rng.Next(options.Count)];
                if (old != null && p.Lane == old.Lane && Math.Abs(old.Along(p.Center)) < 1 && Math.Abs(old.Length-p.Length)<1) continue;
                bool free = true;
                for (int k = 0; k < axes.Count; k++)
                {
                    if (k == index) continue;
                    if (axes[k].Intersects(p) || ((add || old.Lane != p.Lane) &&
                        axes[k].Distance2(p.Center) < Math.Pow(t * o.SpanFactor * .30, 2)))
                    { free = false; break; }
                }
                if (!free) continue;
                if (add) axes.Add(p);
                else
                {
                    // Сохраняем класс уже при оценке зон. Сам кандидат общий для разных проб.
                    var moved=p.Copy();
                    moved.Id=old.Id;
                    axes[index] = moved;
                }
                return true;
            }
            return false;
        }

        // Раздельные квоты не дают вариантам с максимальным числом Дж вытеснить переносы.
        private static List<Plan> Shortlist(List<Plan> pool, int limit)
        {
            var sorted = pool.OrderBy(p => p.Value).ThenBy(p => p.Key).ToList();
            if (sorted.Count <= limit) return sorted;
            var groups = sorted.GroupBy(p=>p.Extra).ToList();
            var keep = new HashSet<Plan>(groups.SelectMany(g=>g.Take(limit / (groups.Count * 2))));
            foreach (var p in sorted) { if (keep.Count >= limit) break; keep.Add(p); }
            return sorted.Where(keep.Contains).ToList();
        }

        // Одна и та же основная сетка на всех стадиях, в том числе перед грубым МКЭ.
        internal sealed class Geometry
        {
            public double Span, Free, Loss;
            public SlabPoint A,B,C,D;
            internal bool OK => Loss==0;
        }
        private List<int>[] adjacent;
        private readonly List<SlabPoint> boundary=new List<SlabPoint>();
        private void PrepareGeometry()
        {
            adjacent=new List<int>[samples.Count];
            var edges=new Dictionary<long,int>();
            for(int e=0;e<samples.Count;e++)
            {
                adjacent[e]=new List<int>(2);
                var ns=mesh.Elements[e].Nodes;
                for(int j=0;j<4;j++)
                {
                    int a=ns[j],b=ns[(j+1)%4];
                    long key=((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
                    if(edges.TryGetValue(key,out int other))adjacent[e].Add(other);
                    else edges.Add(key,e);
                }
            }
            boundary.Clear();
            if(input.Outline==null||input.Outline.Count<3)
                throw new InvalidOperationException("Нет наружного контура для проверки консолей.");
            var prev=input.Outline.Last();
            foreach(var q in input.Outline)
            {
                int n=Math.Max(1,(int)Math.Ceiling(Math.Sqrt(D2(prev,q))/200));
                for(int i=0;i<n;i++)boundary.Add(new SlabPoint(prev.X+(q.X-prev.X)*i/n,prev.Y+(q.Y-prev.Y)*i/n));
                prev=q;
            }
        }
        private static double D2(SlabPoint a,SlabPoint b)
        {
            double x=a.X-b.X,y=a.Y-b.Y;
            return x*x+y*y;
        }
        // Край может опираться на две опоры. Соединяем ближайшие к точке
        // проекции только в пределах допустимого шага, длинные разрывы не перекрываем.
        internal static SlabPoint EdgeFoot(SlabPoint q,List<DjAxis> axes,double span,SlabPoint[] close)
        {
            double best=double.PositiveInfinity;
            SlabPoint foot=axes[0].Center;
            int n=0;
            foreach(var a in axes)
            {
                var p=a.Project(q);
                double d=D2(p,q);
                if(d<best){best=d;foot=p;}
                if(d<=span*span*4)close[n++]=p;
            }
            for(int i=0;i<n;i++)
            for(int j=0;j<i;j++)
            {
                var u=close[i];var v=close[j];
                double d=D2(u,v);
                if(d<1 || d>span*span)continue;
                double t=((q.X-u.X)*(v.X-u.X)+(q.Y-u.Y)*(v.Y-u.Y))/d;
                if(t<=0||t>=1)continue;
                var z=new SlabPoint(u.X+t*(v.X-u.X),u.Y+t*(v.Y-u.Y));
                double r=D2(q,z);
                if(r<best){best=r;foot=z;}
            }
            return foot;
        }
        internal Geometry Measure(List<DjAxis> axes,int t)
        {
            token.ThrowIfCancellationRequested();
            if(adjacent==null)PrepareGeometry();
            if(axes.Count==0)throw new InvalidOperationException("Нет опор.");
            double span=o.SpanFactor*t,free=o.FreeLimit(t);
            if(!(span>0 && free>0))throw new InvalidOperationException("Проверьте пределы шага и консоли.");
            var g=new Geometry();
            int[] owner=new int[samples.Count];
            double worst=0;
            for(int i=0;i<samples.Count;i++)
            {
                var q=samples[i];
                int k=owner[i]=Nearest(axes,q);
                foreach(int j in adjacent[i])
                {
                    if(owner[j]==k)continue;
                    var a=axes[k].Project(q);var b=axes[owner[j]].Project(q);
                    double d=D2(a,b);
                    if(d>g.Span*g.Span){g.Span=Math.Sqrt(d);g.A=a;g.B=b;}
                    if(d>span*span+.001)
                    {
                        double over=Math.Sqrt(d)/span-1;
                        worst=Math.Max(worst,over);
                        g.Loss+=.04*(over*over+.0001);
                    }
                }
            }
            var close=new SlabPoint[axes.Count];
            foreach(var q in boundary)
            {
                var foot=EdgeFoot(q,axes,span,close);
                double d=D2(foot,q);
                if(d>g.Free*g.Free){g.Free=Math.Sqrt(d);g.C=q;g.D=foot;}
                if(d>free*free+.001)
                {
                    double over=Math.Sqrt(d)/free-1;
                    worst=Math.Max(worst,over);
                    g.Loss+=.02*(over*over+.0001);
                }
            }
            g.Loss+=worst*worst;
            return g;
        }

        private void Warn(string message)
        {
            Warnings.Add(message);
            Log.Add(message);
        }

        private void WarnGeometry(int t,Geometry g,string stage)
        {
            if(g!=null && g.OK)return;
            var issues=new List<string>();
            double span=t*o.SpanFactor,free=o.FreeLimit(t);
            if(g==null)issues.Add("нет опор для измерения шага");
            else
            {
                if(g.Span>span)
                {
                    issues.Add($"шаг опор {g.Span/1000:0.00} м > {span/1000:0.00} м");
                    Log.Add($"Разрыв по сетке, мм · ({g.A.X:0}, {g.A.Y:0}) — ({g.B.X:0}, {g.B.Y:0}).");
                }
                if(g.Free>free)
                {
                    issues.Add($"консоль {g.Free/1000:0.00} м > {free/1000:0.00} м");
                    Log.Add($"Край плиты, мм · ({g.C.X:0}, {g.C.Y:0}).");
                }
            }
            bool thicker=g!=null && t<250 && g.Span<=250*o.SpanFactor && g.Free<=o.FreeLimit(250);
            string hint=thicker?"Проверьте вариант 250 мм или добавьте опоры.":
                (g!=null && t<=250?"Даже при 250 мм есть превышение. ":"")+"Измените расстановку опор или планировку.";
            Warn($"{t} мм · {stage} · "+string.Join(", ",issues)+". "+hint);
        }

        // Свободное размещение только после исчерпания вариантов по стенам.
        // Локальная ось нужна для Fit и изменения длины. В полосы кладки она не попадает.
        private IEnumerable<DjAxis> RoomChoices(List<DjAxis> axes,SlabPoint target,int t,int pass)
        {
            var outline=input.Outline;
            int i=Enumerable.Range(0,outline.Count)
                .OrderByDescending(k=>D2(outline[k],outline[(k+1)%outline.Count])).First();
            var side=new DjAxis(outline[i],outline[(i+1)%outline.Count],250);
            double minGap=.25*t*o.SpanFactor;
            int size=o.Lengths[Math.Min(pass%2,o.Lengths.Length-1)];
            double half=o.Lengths.Last()*.5;
            var points=new[]{target}.Concat(samples.OrderBy(q=>D2(q,target)).Take(100));
            int found=0;
            foreach(var q in points)
            {
                token.ThrowIfCancellationRequested();
                if(axes.Any(a=>a.Distance2(q)<minGap*minGap))continue;
                bool any=false;
                for(int k=0;k<2;k++)
                {
                    bool along=(k+pass)%2==0;
                    double x=half*(along?side.U:-side.V),y=half*(along?side.V:side.U);
                    var lane=new DjAxis(new SlabPoint(q.X-x,q.Y-y),new SlabPoint(q.X+x,q.Y+y),250){InRoom=true};
                    var a=lane.Fit(size,0);
                    if(!Fits(a,axes))continue;
                    any=true;
                    yield return a;
                }
                if(any && ++found>=3)yield break;
            }
        }

        private List<DjAxis> FillGaps(List<DjAxis> seed,int original,int t,int pass)
        {
            var axes=CloneAxes(seed);
            var g=axes.Count==0?null:Measure(axes,t);
            while(axes.Count-original<o.Limit && (g==null || !g.OK))
            {
                token.ThrowIfCancellationRequested();
                SlabPoint q;
                if(g==null)q=new SlabPoint(samples.Average(p=>p.X),samples.Average(p=>p.Y));
                else if(g.Free/o.FreeLimit(t)>g.Span/(t*o.SpanFactor) &&
                    !(pass>=2 && g.Span>t*o.SpanFactor))
                {
                    // Смещаем цель от кромки к внутренним КЭ.
                    var near=samples.OrderBy(p=>D2(p,g.C)).Take(pass%2==0?12:32).ToArray();
                    q=new SlabPoint(near.Average(p=>p.X),near.Average(p=>p.Y));
                }
                else
                {
                    double f=pass==0?.5:1/Math.Ceiling(g.Span/(t*o.SpanFactor));
                    q=new SlabPoint(g.A.X+f*(g.B.X-g.A.X),g.A.Y+f*(g.B.Y-g.A.Y));
                    if(pass>=2)
                    {
                        // На широких параллельных опорах соседние зоны имеют длинную
                        // общую границу. Пробуем разделить шаг также в середине этой полосы.
                        double x=g.B.X-g.A.X,y=g.B.Y-g.A.Y;
                        var middle=samples.Where(p=>Math.Abs((p.X-q.X)*x+(p.Y-q.Y)*y)<mesh.CharacteristicSizeMm*g.Span &&
                            D2(p,q)<=.25*t*o.SpanFactor*t*o.SpanFactor).ToArray();
                        if(middle.Length>0)q=new SlabPoint(middle.Average(p=>p.X),middle.Average(p=>p.Y));
                    }
                }
                DjAxis chosen=null;
                Geometry next=null;
                foreach(var a in RoomChoices(axes,q,t,pass))
                {
                    axes.Add(a);
                    var test=Measure(axes,t);
                    axes.RemoveAt(axes.Count-1);
                    if(next==null || test.Loss<next.Loss){chosen=a;next=test;}
                    if(test.OK)break;
                }
                // Один Дж может ещё не перекрыть разрыв, превышающий два шага.
                if(chosen==null)return null;
                axes.Add(chosen);
                g=next;
            }
            if(g==null || !g.OK || axes.Count==seed.Count)return null;
            // Убираем лишние свободные Дж, только если все разрывы остаются закрыты.
            for(int i=axes.Count-1;i>=seed.Count && axes.Count>seed.Count+1;i--)
            {
                var a=axes[i];axes.RemoveAt(i);
                if(!Measure(axes,t).OK)axes.Insert(i,a);
            }
            return axes;
        }

        // Исправляем худший разрыв до расчёта. Используются только проверенные
        // позиции на доступных полосах. Защищённые торцы не переносятся.
        private List<Plan> Screen(List<Plan> pool,int t,List<DjAxis> initial,List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local,int limit)
        {
            int original=initial.Count;
            var ok=new List<Plan>();
            var seen=new HashSet<ulong>();
            var rejected=new List<Tuple<Plan,Geometry>>();
            int trials=0;
            void Accept(List<DjAxis> axes,double score)
            {
                ulong key=Signature(axes);
                if(seen.Add(key))ok.Add(new Plan{Axes=CloneAxes(axes),Value=score,Key=key,Extra=axes.Count-original});
            }
            foreach(var p in pool)
            {
                var test=Measure(p.Axes,t);
                if(test.OK)Accept(p.Axes,p.Value);
                else rejected.Add(Tuple.Create(p,test));
            }
            var sorted=rejected.OrderBy(p=>p.Item2.Loss).ToList();
            var best=sorted.FirstOrDefault()?.Item2;
            var closest=sorted.FirstOrDefault()?.Item1.Axes;
            int attempts=Math.Min(sorted.Count,Math.Min(32,Math.Max(10,limit/2)));
            for(int i=0;i<attempts&&ok.Count<limit;i++)
            {
                var start=sorted[i];
                var axes=CloneAxes(start.Item1.Axes);
                var g=start.Item2;
                for(int r=0;r<16&&!g.OK;r++)
                {
                    var q=g.Free/o.FreeLimit(t)>g.Span/(t*o.SpanFactor)?g.C:
                        new SlabPoint((g.A.X+g.B.X)*.5,(g.A.Y+g.B.Y)*.5);
                    List<DjAxis> chosen=null;
                    var next=g;
                    void Test(DjAxis item,int slot)
                    {
                        if(next.OK)return;
                        for(int a=0;a<axes.Count;a++)
                            if(a!=slot && axes[a].Intersects(item))return;
                        var change=new List<DjAxis>(axes);
                        var p=item.Copy();
                        if(slot<0)change.Add(p);
                        else {p.Id=axes[slot].Id;change[slot]=p;}
                        var updated=Measure(change,t);trials++;
                        if(updated.Loss<next.Loss){next=updated;chosen=change;}
                    }
                    if(o.Mode!=DjMode.ExistingOnly && axes.Count-original<o.Limit)
                    {
                        foreach(var p in global.Where(a=>axes.All(z=>!z.Intersects(a)))
                            .OrderBy(a=>a.Distance2(q)-a.Length*120).Take(5))Test(p,-1);
                    }
                    foreach(int k in Enumerable.Range(0,axes.Count).Where(k=>axes[k].Pylon&&!axes[k].Fixed&&axes[k].Lane!=null)
                        .OrderBy(k=>axes[k].Distance2(q)).Take(5))
                    {
                        var a=axes[k];
                        if(!local.TryGetValue(a.Lane,out var list))continue;
                        foreach(var p in list.Where(p=>!DjChanges.Same(a,p))
                            .OrderBy(p=>p.Distance2(q)+.25*D2(a.Center,p.Center)-p.Length*250).Take(2))Test(p,k);
                    }
                    if(chosen==null)break;
                    axes=chosen;g=next;
                    if(g.Loss<best.Loss){best=g;closest=axes;}
                }
                if(g.OK)Accept(axes,start.Item1.Value);
            }
            if(ok.Count==0)
            {
                var start=original>0?Measure(initial,t):null;
                if(best==null || (start!=null && start.OK)){best=start;closest=initial;}
                if(best==null || !best.OK)
                {
                    WarnGeometry(t,best,"По стенам");
                    if(o.CanRoom)
                    {
                        var seeds=new[]{closest}.Concat(sorted.Select(p=>p.Item1.Axes))
                            .Where(a=>a!=null && a.Count-original<o.Limit).Distinct().Take(2).ToList();
                        if(seeds.Count==0)seeds.Add(initial);
                        var probes=Probes(420);
                        foreach(var seed in seeds)
                        for(int pass=0;pass<4;pass++)
                        {
                            var filled=FillGaps(seed,original,t,pass);
                            if(filled!=null)Accept(filled,Zones(filled,probes,t,0)+filled.Count(a=>a.InRoom));
                        }
                        if(ok.Count==0)Warn($"{t} мм · Свободные Дж не закрыли разрывы. Проверьте препятствия, длины и лимит новых Дж ({o.Limit}).");
                    }
                    else Log.Add(o.Mode==DjMode.ExistingOnly || o.Limit==0
                        ?"Добавление Дж запрещено режимом или лимитом."
                        :"Для поиска вне стен включите «Принудительное введение пилонов в комнату».");
                }
            }
            Log.Add($"{t} мм · фильтр до МКЭ · шаг ≤ {t*o.SpanFactor:0} мм, консоль ≤ {o.FreeLimit(t):0} мм. Проверено {pool.Count}, отклонено {rejected.Count}, локальных проб {trials}, допущено {ok.Count}.");

            if(ok.Count==0 && closest!=null && best!=null && !best.OK && Signature(closest)!=Signature(initial))
                Diagnostic(GeometryView(closest,t,best),$"Геометрия · шаг {best.Span:0}/{t*o.SpanFactor:0} мм, консоль {best.Free:0}/{o.FreeLimit(t):0} мм. Минимум суммы нарушений до МКЭ.");
            return Shortlist(ok,limit);
        }

        private List<Plan> Generate(int t, Action<string> report, List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local, List<DjAxis> initial)
        {
            var rng = new Random(17041 + t);
            var probes = Probes(80);
            var distances = new Dictionary<DjAxis,double[]>();
            var gap = new double[probes.Length];
            var hashes = new HashSet<ulong>();
            var pool = new List<Plan>();
            int count = Math.Max(1000,o.Budget), retain = count/10, refine = count/100;
            var seeds = new List<List<DjAxis>>();
            int original = initial.Count;
            if (initial.Any(p=>p.Pylon)) { seeds.Add(initial); hashes.Add(Signature(initial)); }
            void Add(List<DjAxis> axes)
            {
                if (!axes.Any(a=>a.Pylon)) return;
                ulong key = Signature(axes);
                if (!hashes.Add(key)) return;
                double score = Coverage(axes,probes,t*o.SpanFactor,distances,gap);
                pool.Add(new Plan { Axes=axes, Key=key, Extra=axes.Count-original, Value=score });
            }
            for (int i = 0; i < 3; i++)
            {
                var seed = Seed(t, i);
                if (seed.Any(p=>p.Pylon)) { seeds.Add(seed); Add(seed); }
            }
            if (seeds.Count == 0) seeds.Add(initial);
            int tries = 0;
            bool canChange = global.Count > 0 && o.Mode != DjMode.ExistingOnly && (o.Limit > 0 ||
                initial.Any(p=>p.Pylon && !p.Fixed)) || local.Values.Any(x=>x.Count > 0);
            for (; canChange && tries < count; tries++)
            {
                if (tries % 1000 == 0)
                {
                    token.ThrowIfCancellationRequested();
                    report($"{t} мм · 1/5 · Генерация {tries} / {count}");
                    if (pool.Count > 2 * retain) pool = Shortlist(pool,retain);
                }
                var parent = pool.Count > 0 && rng.Next(3)==0 ? pool[rng.Next(pool.Count)].Axes : seeds[rng.Next(seeds.Count)];
                var axes = new List<DjAxis>(parent);
                int n = 1 + rng.Next(1 + Math.Min(6,axes.Count/6));
                bool changed = false;
                for (int i=0; i<n; i++) changed |= Mutate(axes,rng,global,local,original,t);
                if (changed) Add(axes);
            }
            pool = Shortlist(pool,retain);
            Log.Add($"{t} мм · попыток {tries}, уникальных альтернатив со стартовыми {hashes.Count-(initial.Any(p=>p.Pylon)?1:0)}, на оценку зон {pool.Count}.");
            probes = Probes(420);
            int step = 0;
            foreach (var plan in pool)
            {
                if (++step % 200 == 1) report($"{t} мм · 2/5 · Вороной {step} / {pool.Count}");
                token.ThrowIfCancellationRequested();
                plan.Value = Zones(plan.Axes,probes,t,0);
            }
            pool = Shortlist(pool,refine);
            hashes.Clear();
            var result = new List<Plan>();
            step = 0;
            foreach (var plan in pool)
            {
                token.ThrowIfCancellationRequested();
                if (++step % 50 == 1) report($"{t} мм · 3/5 · Ллойд {step} / {pool.Count}");
                // Генератор хранит ссылки на неподвижный пул. Восстанавливаем ID по исходным слотам.
                var axes = CloneAxes(plan.Axes);
                for (int k=0;k<original;k++) axes[k].Id = initial[k].Id;
                var best = new List<DjAxis>(axes);
                for (int round=0; round<2; round++)
                {
                    Zones(axes,probes,t,.65);
                    double value = Zones(axes,probes,t,0);
                    if (value < plan.Value) { best = new List<DjAxis>(axes); plan.Value = value; }
                }
                plan.Axes = best;
                plan.Key = Signature(best);
                if (hashes.Add(plan.Key) && plan.Key != Signature(initial)) result.Add(plan);
            }
            Log.Add($"{t} мм · Ллойд {pool.Count}, после объединения совпадений {result.Count}.");
            report($"{t} мм · Проверка пролётов и консолей");
            return Screen(result,t,initial,global,local,Math.Min(100,count/1000));
        }

        private DjSearch Coarse(List<DjAxis> initial)
        {
            var s = input.Plate;
            foreach (double h in new[] { Math.Max(700, o.Step*1.65), Math.Max(520,o.Step*1.25), Math.Max(425,o.Step*1.1) })
            {
                token.ThrowIfCancellationRequested();
                var m = PlateGrid.BuildMeshFromTriangles(s.FaceTriangles,s.MinX,s.MaxX,s.MinY,s.MaxY,
                    s.AreaMm2,h,16000,s.TopZmm,"плиты",s.Openings);
                if (m.Elements.Count==0 || !SlabSupportBuilder.IsConnected(m)) continue;
                var coarse = new DjSearch(input,token) {mesh=m};
                for (int e=0;e<m.Elements.Count;e++)
                {
                    coarse.samples.Add(PlateSection.Center(m,e));
                    coarse.area += m.Area(e)/1e6;
                }
                if (Math.Abs(coarse.area-area) > area*.08) continue;
                // В режиме замены начальный набор не содержит внутренних Дж. Его провисание
                // не характеризует качество сетки, проверяем решения уже с новыми опорами.
                if (o.Mode!=DjMode.Replace && initial.Any(p=>p.Pylon) && coarse.Solve(o.Thicknesses[0],CloneAxes(initial))==null)
                {
                    Log.Add($"Пропуск шага {h:0} мм. Не удалось проверить исходные опоры на укрупнённой сетке.");
                    continue;
                }
                return coarse;
            }
            Log.Add("Укрупнение меняет связность или площадь. Предварительный расчёт на основной сетке.");
            return this;
        }

        private static double Change(double x,double y) => (x-y) / Math.Max(.001,Math.Abs(y));
        private static double TotalLength(DjVariant v) => v.Layout.Where(p=>p.Pylon).Sum(p=>p.Length);
        private static double Stress(DjVariant v) => v.Layout.Where(p=>p.Pylon).Max(p=>p.Target/p.Length);
        private double Score(DjVariant v, DjVariant basis)
        {
            if (basis == null) return v.Cost;
            double w=Change(v.W,basis.W),m=Change(v.M,basis.M),a=Change(v.As,basis.As);
            double exceed = Math.Max(0, v.Span/(o.SpanFactor*v.Thickness)-1);
            double before = Math.Max(0, basis.Span/(o.SpanFactor*v.Thickness)-1);
            double deficit(DjVariant x) => x.Layout.Where(p=>p.Pylon).Sum(p=>Math.Max(0,p.Target/p.Length-1));
            return .28*w+.21*m+.20*a + .12*Change(v.Span,basis.Span)+.12*Change(v.PeakZone,basis.PeakZone)
                + .07*Change(Stress(v),Stress(basis))+.4*Math.Max(0,Math.Max(w,Math.Max(m,a))-.05)
                + .08*Change(TotalLength(v),TotalLength(basis)) + .012*(v.Layout.Count-basis.Layout.Count)
                + .25*(exceed-before) + .01*(deficit(v)-deficit(basis))
                + .15*v.Layout.Count(p=>p.Pylon && p.N<=0);
        }

        private DjVariant FinalCheck(int t,List<DjAxis> layout)
        {
            var variant=Solve(t,layout,true);
            if (variant==null || !o.Elastic) return variant;
            variant.Immovable=Solve(t,CloneAxes(layout));
            // Не сравниваем альтернативу без пары с вариантами, проверенными в обеих схемах.
            return variant.Immovable==null ? null : variant;
        }

        private double FinalScore(DjVariant v,DjVariant basis)
        {
            double score=Score(v,basis);
            return v.Immovable==null ? score : Math.Max(score,Score(v.Immovable,basis?.Immovable));
        }

        // Проверка нижнего яруса повторяющегося дома. Сохраняем отдельно
        // N по этажной оценке, чтобы не подменять реакции в отчёте типовой плиты.
        internal DjVariant Rejected {get;private set;}
        private int increases,additions,attempts;
        private double Pressure(DjAxis p) => p.BottomForce*1000/(p.Length*o.BaseWidth(p));
        private double MaxPressure(List<DjAxis> layout) =>
            layout.Where(p=>p.Pylon).Select(Pressure).DefaultIfEmpty(0).Max();

        private bool Gravity(List<DjAxis> axes,int t,double step,out int indirect)
        {
            indirect=0;
            token.ThrowIfCancellationRequested();
            try
            {
                var grid=SlabAssembly.BuildMesh(new[]{input.Plate},step,16000,DjSupportModel.Walls(axes));
                if(!SlabSupportBuilder.IsConnected(grid))
                    throw new InvalidOperationException("Разрыв сетки плиты.");
                var supports=DjSpatialMesh.Contact(grid,axes,o,out var nodes);
                if(supports==null)throw new InvalidOperationException("Нет контакта Дж или колонны.");
                var cfg=new DjSpaceInput{Floors=o.Floors,Level=Math.Max(1,o.Level),
                    H=o.StoreyMm,E=o.ModulusMpa,HeightsMm=o.HeightsMm,BottomWidth=o.BottomWidth,
                    MemberWeight=true,JoinWalls=true,FlexibleJoint=true,Rigidity=o.Rigidity};
                var house=new DjSpace(grid,axes,nodes,cfg,token);
                if(house.Isolated!=0)throw new InvalidOperationException("Нет пути к плите у опор "+
                    string.Join(", ",house.Detached.Select(i=>axes[i].Id)));
                var plate=SlabPlateSolver.Solve(grid,supports,new SlabArmOptions{
                    ThicknessMm=t,BarDiameterMm=8,CoverMm=30,IncludeSelfWeight=true,LoadKnPerM2=o.Load},
                    cfg.Rigidity.Plate(SlabMaterialTable.Get(o.Concrete)),SlabRebarTable.Get("A500C"),
                    spatialSolve:house.Solve,cancellation:token);
                if(!plate.Success || house.Forces==null)throw new InvalidOperationException(plate.Message);
                var forces=house.Forces[1];
                if(forces.Any(x=>!PlateSection.Finite(x)))throw new InvalidOperationException("Недостоверная реакция.");
                indirect=house.Indirect;
                for(int i=0;i<axes.Count;i++) axes[i].Gravity=forces[i];
                return true;
            }
            catch(OperationCanceledException){throw;}
            catch(InvalidOperationException ex){Log.Add($"{t} мм · 3D, шаг {step:0} мм. "+ex.Message);return false;}
            catch(ArgumentException ex){Log.Add($"{t} мм · 3D, шаг {step:0} мм. "+ex.Message);return false;}
        }

        private bool VerifyGravity(DjVariant v,bool check)
        {
            if(!Gravity(v.Layout,v.Thickness,o.Step,out var indirect))return false;
            v.Indirect=indirect;
            v.PeakStress=MaxPressure(v.Layout);
            if(check && v.Layout.Where(p=>p.Pylon).All(p=>Pressure(p)<=o.LimitFor(p)))
            {
                // Уточняем только прошедших. При разрыве сетки пробуем меньший шаг.
                var control=CloneAxes(v.Layout);
                var step=Math.Max(100,Math.Round(.85*o.Step/25)*25);
                if(!Gravity(control,v.Thickness,step,out var via))
                {
                    if(step<=125 || !Gravity(control,v.Thickness,step-50,out via))return false;
                    step-=50;
                }
                v.CheckStep=step; v.CheckIndirect=via;
                v.CheckStress=MaxPressure(control);
                if(v.Layout.Concat(control).Any(a=>a.Pylon && a.BottomForce<=0))
                {
                    Log.Add($"{v.Thickness} мм · нет сжатия у Дж хотя бы на одной из сеток.");
                    return false;
                }
                for(int i=0;i<control.Count;i++)
                    v.Layout[i].Gravity=Math.Max(control[i].BottomForce,v.Layout[i].BottomForce);
            }
            foreach(var a in v.Layout.Where(p=>p.Pylon))
                a.Target=Math.Max(0,a.BottomForce)*1000/(o.LimitFor(a)*o.BaseWidth(a));
            return true;
        }

        // Увеличение сохраняет всё прежнее пятно. Положение закреплённого
        // торца задаёт Fit. Перед каждым новым расчётом повторяем оба предела.
        private bool Grow(List<DjAxis> axes,int i,int t,bool neighbour=false)
        {
            var p=axes[i];
            if(p.Fixed || p.Lane==null || !p.Pylon)return false;
            double need=neighbour?o.Lengths.Max():p.Length*Pressure(p)/o.LimitFor(p)*1.04;
            foreach(int size in o.Lengths.Where(x=>x>p.Length+.1)
                .OrderBy(x=>x<need?1:0).ThenBy(x=>x<need?-x:x))
            {
                double shift=(size-p.Length)*.5;
                foreach(double delta in new[]{0.0,-shift,shift})
                {
                    var a=p.Lane.Fit(size,p.Lane.Along(p.Center)+delta);
                    if(a==null || Math.Abs(a.Along(p.Center))>shift+.01 || !Fits(a,axes,p))continue;
                    a.Id=p.Id;axes[i]=a;
                    if(Measure(axes,t).OK){increases++;return true;}
                    axes[i]=p;
                }
            }
            return false;
        }

        // Абсолютное количество Дж, без деления на число добавленных опор.
        // В оценке 10 % суммарного превышения и 5 % превышения пика
        // эквивалентны одному перегруженному Дж. Не меняет критерии допуска.
        internal struct Overload
        {
            public int Count, Missing;
            public double SumMpa, PeakMpa, Score, LengthMm;
            public bool BetterThan(Overload other)
            {
                if(Missing!=other.Missing)return Missing<other.Missing;
                if(Score!=other.Score)return Score<other.Score;
                if(PeakMpa!=other.PeakMpa)return PeakMpa<other.PeakMpa;
                return LengthMm<other.LengthMm;
            }
        }

        internal static Overload EvaluateLoad(IEnumerable<DjAxis> layout,DjOptions options)
        {
            var result=new Overload();
            double sumRelative=0,maxRelative=0;
            foreach(var p in layout.Where(a=>a.Pylon))
            {
                double pressure=p.BottomForce*1000/(p.Length*options.BaseWidth(p));
                result.LengthMm+=p.Length;
                if(pressure<=0)result.Missing++;
                result.PeakMpa=Math.Max(result.PeakMpa,pressure);
                double limit=options.LimitFor(p);
                if(pressure<=limit)continue;
                double relative=(pressure-limit)/limit;
                sumRelative+=relative;
                maxRelative=Math.Max(maxRelative,relative);
                result.Count++;
                result.SumMpa+=pressure-limit;
            }
            result.Score=result.Count+10*sumRelative+20*maxRelative;
            return result;
        }

        // Эвристика порядка проб. Группы перегруженных Дж ценнее одиночной
        // опоры, при этом учитывается и тяжесть каждого превышения.
        // Окончательная оценка делается заново через МКЭ и реакции дома.
        private bool RelieveGroups(List<DjAxis> axes,List<DjAxis> blocked,int t,int original,
            List<DjAxis> pool,int candidate)
        {
            if(o.Mode==DjMode.ExistingOnly || blocked.Count==0 || pool.Count==0)return false;
            var range=t*o.SpanFactor;
            double spacing=.30*range;
            int cap=Math.Min(o.Limit-(axes.Count-original),Math.Min(candidate%3==0?5:3,(blocked.Count+2)/3));
            if(cap<=0)return false;
            var pending=new List<DjAxis>(blocked);
            double Benefit(DjAxis a)
            {
                double total=0,worst=0;
                foreach(var hot in pending)
                {
                    double d=Math.Sqrt(hot.Distance2(a.Center))/range;
                    if(d>1)continue;
                    double ratio=Pressure(hot)/o.LimitFor(hot)-1;
                    double near=(1-d)*(1-d);
                    total+=near*(1+10*ratio);
                    worst=Math.Max(worst,near*ratio);
                }
                // Длинный доступный участок предпочтительнее короткого.
                return (total+20*worst)*Math.Sqrt(a.Length*o.BaseWidth(a));
            }
            bool added=false;
            for(int n=0;n<cap && pending.Count>0;n++)
            {
                token.ThrowIfCancellationRequested();
                var ranked=pool.Where(a=>axes.All(p=>!a.Intersects(p) && p.Distance2(a.Center)>=spacing*spacing))
                    .Select(a=>new {Axis=a,Gain=Benefit(a)}).Where(r=>r.Gain>0)
                    .OrderByDescending(r=>r.Gain).Take(40);
                bool found=false;
                foreach(var r in ranked)
                {
                    axes.Add(r.Axis.Copy());
                    if(!Measure(axes,t).OK){axes.RemoveAt(axes.Count-1);continue;}
                    additions++;added=found=true;
                    // До следующего расчёта не сосредоточиваем все добавления в одном месте.
                    var nearest=pending.OrderBy(h=>h.Distance2(r.Axis.Center)).First();
                    pending.RemoveAll(h=>h==nearest || h.Distance2(r.Axis.Center)<.36*range*range);
                    break;
                }
                if(!found)break;
            }
            return added;
        }

        private bool Relieve(List<DjAxis> axes,DjAxis hot,int t,int original,List<DjAxis> pool,int choice)
        {
            if(o.Mode==DjMode.ExistingOnly || axes.Count-original>=o.Limit)return false;
            var range=t*o.SpanFactor;
            double spacing=.30*range;
            // Сначала опоры со стороны грузовой зоны перегруженного Дж.
            var side=samples.Where(q=>axes[Nearest(axes,q)]==hot).ToList();
            double x=side.Count>0?side.Average(q=>q.X):hot.Center.X;
            double y=side.Count>0?side.Average(q=>q.Y):hot.Center.Y;
            var target=new SlabPoint(x,y);
            var candidatesNear=pool.Where(a=>hot.Distance2(a.Center)<=range*range &&
                axes.All(p=>!a.Intersects(p) && p.Distance2(a.Center)>=spacing*spacing))
                .OrderBy(a=>Math.Sqrt(a.Distance2(target))-.2*a.Length).Take(40).ToList();
            // При повторной попытке меняем сторону или полосу.
            foreach(var a in candidatesNear.Skip(choice).Concat(candidatesNear.Take(choice)))
            {
                axes.Add(a.Copy());
                if(Measure(axes,t).OK){additions++;return true;}
                axes.RemoveAt(axes.Count-1);
            }
            return false;
        }

        private DjVariant ControlLoad(DjVariant start,int t,int original,List<DjAxis> pool,Action<string> progress,int candidate)
        {
            var current=start;
            for(int round=0;round<=5;round++)
            {
                if(round>0)progress($"{t} мм · повторная проверка дома 3D после коррекции Дж {round}/5");
                attempts++;
                if(!VerifyGravity(current,true))return null;
                Record(current,"house",candidate,round);
                var load=EvaluateLoad(current.Layout,o);
                Log.Add($"{t} мм · 3D · проверка {attempts}, коррекция {round} · Дж {current.Layout.Count(a=>a.Pylon)}, пик N/A {load.PeakMpa:0.000} МПа, превышений {load.Count}, сумма {load.SumMpa:0.000} МПа, оценка {load.Score:0.00}, без сжатия {load.Missing}.");
                if(load.Count==0 && load.Missing==0)return current;
                if(Rejected==null || load.BetterThan(EvaluateLoad(Rejected.Layout,o)))Rejected=current;
                if(round==5)break;
                var axes=CloneAxes(current.Layout);
                var hot=Enumerable.Range(0,axes.Count).Where(k=>axes[k].Pylon && Pressure(axes[k])>o.LimitFor(axes[k]))
                    .OrderByDescending(k=>Pressure(axes[k])/o.LimitFor(axes[k])).ToList();
                bool changed=false;
                var blocked=new List<DjAxis>();
                foreach(var k in hot)
                    if(Grow(axes,k,t))changed=true;else blocked.Add(axes[k]);
                // Сравниваем экономный путь по одному Дж и групповые коррекции.
                if(candidate%3!=1 && RelieveGroups(axes,blocked,t,original,pool,candidate))changed=true;
                else foreach(var a in blocked)
                    if(Relieve(axes,a,t,original,pool,round*3)){changed=true;break;}
                // На третьем пути пробуем перераспределить нагрузку с короткого
                // простенка на соседнюю новую опору. Только прежние доступные полосы.
                if(candidate%3==0 && blocked.Count>0 && (!changed || round>=2))
                {
                    var worst=blocked.OrderByDescending(p=>Pressure(p)/o.LimitFor(p)).First();
                    var near=Enumerable.Range(original,current.Layout.Count-original)
                        .Where(i=>axes[i]!=worst && axes[i].Pylon && !axes[i].Fixed &&
                            !blocked.Contains(axes[i]) && worst.Distance2(axes[i].Center)<=Math.Pow(t*o.SpanFactor,2))
                        .OrderBy(i=>worst.Distance2(axes[i].Center));
                    foreach(int i in near)
                        if(Grow(axes,i,t,true)){changed=true;break;}
                }
                if(!changed)break;
                current=FinalCheck(t,axes);
                if(current==null)break;
            }
            return null;
        }

        // Эскиз оставляет геометрический отбор и расчёт плиты. Не выдаём
        // реакции одной плиты за контроль нижнего сечения пространственной схемы.
        private readonly System.Diagnostics.Stopwatch timer=new System.Diagnostics.Stopwatch();
        private void Record(DjVariant v,string stage,int candidate,int round=0)
        {
            var pylons=v.Layout.Where(a=>a.Pylon).ToList();
            var peak=pylons.OrderByDescending(Pressure).FirstOrDefault();
            var load=EvaluateLoad(v.Layout,o);
            input.Attempts.Add(new {
                sumExcessMpa=load.SumMpa,overloadScore=load.Score,
                elapsedMs=timer.ElapsedMilliseconds,stage,candidate,round,v.Thickness,
                meshStep=v.Mesh?.CharacteristicSizeMm,elements=v.Mesh?.Elements.Count,
                v.W,v.M,v.As,v.PeakStress,v.CheckStress,estimatedOrCheckedPeakMpa=MaxPressure(v.Layout),
                withoutCompression=pylons.Count(a=>a.BottomForce<=0),overLimit=pylons.Count(a=>Pressure(a)>o.LimitFor(a)),
                xMm=peak?.Center.X,yMm=peak?.Center.Y,wallId=peak?.Id,
                count=pylons.Count,lengthMm=pylons.Sum(a=>a.Length),
                pylonIds=pylons.Select(a=>a.Id).ToArray(),limitsMpa=pylons.Select(o.LimitFor).ToArray(),
                positions=pylons.Select(a=>new[]{a.Center.X,a.Center.Y,a.Length,a.Width,a.U,a.V,a.BottomForce}).ToArray()
            });
        }

        // Схемы для разбора отделены от допущенных вариантов, включая возврат Run.
        internal readonly List<DjVariant> Diagnostics=new List<DjVariant>();
        private DjVariant GeometryView(List<DjAxis> axes,int t,Geometry g)
        {
            var layout=CloneAxes(axes);
            foreach(var p in layout){p.Gravity=null;p.N=p.Zone=p.Target=0;}
            return new DjVariant{Thickness=t,Layout=layout,GeometryOnly=true,Mesh=mesh,Stage="Геометрия",
                Span=g.Span,Free=g.Free,Owner=samples.Select(q=>Nearest(layout,q)).ToArray()};
        }

        private void Diagnostic(DjVariant v,string why)
        {
            if(v==null || Diagnostics.Any(x=>x.Thickness==v.Thickness))return;
            v.Rejection=why;
            Diagnostics.Add(v);
            Log.Add($"{v.Thickness} мм · Только для разбора · "+why);
        }

        private List<DjVariant> Preliminary(Action<string> progress,List<DjAxis> initial,List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local)
        {
            var result=new List<DjVariant>();
            bool geometry=o.Depth==DjDepth.Geometry;
            var solver=geometry?null:Coarse(initial);
            Warn(geometry?"Только геометрия. Без МКЭ и проверки нагрузок.":"Укрупнённый МКЭ. Без подробного расчёта, укорочения опор и проверки дома 3D.");
            foreach(int t in o.Thicknesses)
            {
                var before=input.Supports.Concat(input.Existing).Concat(input.Replaced).Select(p=>p.Copy()).ToList();
                DjVariant Evaluate(List<DjAxis> axes)
                {
                    var g=Measure(axes,t);
                    if(geometry)return GeometryView(axes,t,g);
                    var v=solver.Solve(t,CloneAxes(axes));
                    if(v!=null){v.Free=g.Free;v.Span=g.Span;v.Stage="Укрупнённый МКЭ";}
                    return v;
                }
                var basis=before.Any(p=>p.Pylon)?Evaluate(before):null;
                if(basis!=null){basis.Baseline=true;result.Add(basis);}
                var plans=Generate(t,progress,global,local,initial);
                var ranked=new List<DjVariant>();
                foreach(var p in plans)
                {
                    token.ThrowIfCancellationRequested();
                    if(!geometry)progress($"{t} мм · Укрупнённый МКЭ · {ranked.Count+1}/{plans.Count}");
                    var v=Evaluate(p.Axes);
                    if(v!=null){ranked.Add(v);if(!geometry)Record(v,"coarse",ranked.Count);}
                    if(geometry && ranked.Count==3)break;
                }
                if(!geometry)ranked=ranked.OrderBy(v=>Score(v,basis)).Take(3).ToList();
                for(int i=0;i<ranked.Count;i++){ranked[i].Rank=i+1;result.Add(ranked[i]);}
                if(ranked.Count==0 && plans.Count>0)
                    Diagnostic(GeometryView(plans[0].Axes,t,Measure(plans[0].Axes,t)),"Укрупнённый МКЭ не дал решения. Проверьте журнал и контакт опор.");
            }
            if(solver!=null && solver!=this)Log.AddRange(solver.Log.Distinct());
            return result;
        }

        private List<DjVariant> Sketch(Action<string> progress,List<DjAxis> initial,List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local)
        {
            var results=new List<DjVariant>();
            Warn("Эскиз · N ≈ R × этажность. Без веса опор, контроля N/A в доме 3D и коррекции перегрузок. Перепроверьте в обычном режиме.");
            foreach(int t in o.Thicknesses)
            {
                var before=input.Supports.Concat(input.Existing).Concat(input.Replaced).Select(p=>p.Copy()).ToList();
                if(before.Any(a=>a.Pylon))
                {
                    progress($"{t} мм · Эскиз исходной плиты");
                    var basis=Solve(t,before,true);
                    if(basis!=null){basis.Baseline=true;results.Add(basis);}
                }
                var plans=Generate(t,progress,global,local,initial);
                token.ThrowIfCancellationRequested();
                foreach(var plan in plans)
                {
                    progress($"{t} мм · Эскиз · МКЭ одной плиты");
                    var v=Solve(t,plan.Axes,true);
                    if(v==null)continue;
                    v.Rank=1;
                    Record(v,"sketch",1);
                    v.Comparison="Эскиз. Для сравнения с контролем N/A запустите обычный подбор.";
                    int bad=v.Layout.Count(a=>a.Pylon && (a.Short || a.N<=0));
                    if(bad>0)Warn($"{t} мм · У {bad} Дж превышено ориентировочное N/A или нет сжатия.");
                    if(v.Layout.Any(a=>a.InRoom))Warn($"{t} мм · Проверьте Дж вне стен с АР.");
                    results.Add(v);
                    break;
                }
                Log.Add($"{t} мм · Эскиз · после геометрии {plans.Count}, предложений {results.Count(v=>v.Thickness==t && !v.Baseline)}.");
            }
            return results;
        }

        private List<DjVariant> Multistage(Action<string> progress)
        {
            var all = new List<DjVariant>();
            var initial = input.Supports.Select(x=>x.Copy()).ToList();
            foreach (var x in input.Existing)
            {
                if(o.Mode==DjMode.Replace && x.EdgeEnd==0)continue;
                var p = x.Copy(); p.Fixed |= o.Mode==DjMode.KeepAndAdd || p.Lane==null;
                initial.Add(p);
            }
            if(o.Mode==DjMode.Replace)
                Log.Add($"Новый подбор. Сохранено торцевых Дж {initial.Count(p=>p.Pylon)}, исключено Дж {input.Replaced.Select(p=>p.Id).Distinct().Count()}, новых до {o.Limit}. Исходная схема считается отдельно.");
            var frozen = initial.Where(p=>!p.Pylon || p.Fixed).ToList();
            var local = new Dictionary<DjAxis,List<DjAxis>>();
            foreach (var lane in initial.Where(a=>a.Pylon && !a.Fixed).Select(a=>a.Lane).Distinct())
                local[lane] = Pool(new List<DjAxis>{lane},frozen);
            var global = o.Mode==DjMode.ExistingOnly ? new List<DjAxis>() : Pool(input.Rails,frozen);
            foreach (var group in global.GroupBy(p=>p.Lane)) local[group.Key]=group.ToList();
            if(o.Sketch)return Sketch(progress,initial,global,local);
            if(o.Depth==DjDepth.Geometry || o.Depth==DjDepth.Coarse)return Preliminary(progress,initial,global,local);
            bool house=o.Depth==DjDepth.House;
            if(!house)Warn("Подробный МКЭ плиты. N ≈ R × этажность. Без контроля и коррекции Дж в доме 3D.");
            if(o.Elastic) Log.Add($"Финал по худшей оценке из двух схем, без укорочения и с вертикальными пружинами. Этаж {o.Level}/{o.Floors}, h этажа {o.StoreyMm:0} мм, E опор {o.ModulusMpa/1000:0.##} ГПа. Повторение нагрузок. Без ползучести и стадий монтажа.");
            var coarse = Coarse(initial);
            Log.Add($"Укрупнённая сетка {coarse.mesh.Elements.Count} КЭ, шаг {coarse.mesh.CharacteristicSizeMm:0} мм.");
            foreach (int t in o.Thicknesses)
            {
                Rejected=null;attempts=increases=additions=0;
                token.ThrowIfCancellationRequested();
                DjVariant basis = o.Mode!=DjMode.Replace && initial.Any(p=>p.Pylon) ? FinalCheck(t,Seed(t,-1)) : null;
                if (basis != null) { basis.Baseline=true; all.Add(basis); }
                var plans = Generate(t,progress,global,local,initial);
                if (plans.Count==0) Log.Add($"{t} мм · нет допущенных схем. Исходная схема только для сравнения.");
                var roughBase = basis==null ? null : coarse.Solve(t,CloneAxes(initial));
                var passed = new List<Plan>();
                int step=0;
                foreach (var plan in plans)
                {
                    token.ThrowIfCancellationRequested();
                    progress($"{t} мм · 4/5 · Укрупнённый МКЭ {++step} / {plans.Count}");
                    var v = coarse.Solve(t,plan.Axes);
                    if (v==null) continue;
                    Record(v,"coarse",step);
                    Log.Add($"{t} мм · проба {step} · укрупнённый МКЭ · w {v.W:0.00} мм · M {v.M:0.00} · As {v.As:0.00} · N/A по R × этажность {MaxPressure(v.Layout):0.000} МПа.");
                    plan.Value=Score(v,roughBase);
                    passed.Add(plan);
                }
                int limit = Math.Min(10,Math.Max(3,o.Budget/10000));
                var fine = Shortlist(passed,limit);
                // В части финалистов корректируем размеры по реакциям укрупнённого расчёта.
                // Лучший вариант оставляем для независимого повторения без смены геометрии.
                var keys = new HashSet<ulong>(fine.Select(p=>p.Key)) { Signature(initial) };
                for (int i=1;i<fine.Count;i+=2)
                {
                    var revised=CloneAxes(fine[i].Axes);
                    if (Resize(revised) && keys.Add(Signature(revised)) && Measure(revised,t).OK) fine[i].Axes=revised;
                }
                // Если грубая сетка потеряла опоры, свободные места заполняет геометрический отбор.
                foreach (var plan in plans)
                {
                    if (fine.Count>=limit) break;
                    if (!passed.Contains(plan)) fine.Add(plan);
                }
                // После отсева по реакциям не теряем запасные варианты со свободными
                // Дж. Если основной набор прошёл, стоимость обычного поиска не меняется.
                int primary=fine.Count;
                if(plans.Any(p=>p.Axes.Any(a=>a.InRoom)))
                    fine.AddRange(plans.Except(fine).OrderBy(p=>p.Axes.Count(a=>a.InRoom)).ThenBy(p=>p.Value));
                var detailed = new List<DjVariant>();
                step = 0;
                foreach (var plan in fine)
                {
                    if(step>=primary && detailed.Count>0)break;
                    token.ThrowIfCancellationRequested();
                    progress($"{t} мм · 5/5 · Подробный МКЭ {++step} / {fine.Count}");
                    var v=FinalCheck(t,plan.Axes);
                    if(v==null)continue;
                    Record(v,"detailed",step);
                    Log.Add($"{t} мм · проба {step} · подробный МКЭ · w {v.W:0.00} мм · M {v.M:0.00} · As {v.As:0.00} · N/A по R × этажность {MaxPressure(v.Layout):0.000} МПа.");
                    if(!house){v.Stage="Подробный МКЭ";detailed.Add(v);continue;}
                    progress($"{t} мм · проверка N/A в доме 3D и коррекция Дж {step} / {fine.Count}");
                    var ok=ControlLoad(v,t,initial.Count,global,progress,step);
                    if(ok!=null && !detailed.Any(d=>Signature(d.Layout)==Signature(ok.Layout)))detailed.Add(ok);
                }
                var top=detailed.OrderBy(v=>v.Layout.Count(p=>p.InRoom)).ThenBy(v=>FinalScore(v,basis)).Take(3).ToList();
                if(top.Any(v=>v.Layout.Any(p=>p.InRoom)))
                    Warn($"{t} мм · Найдены схемы с Дж вне стен. Согласуйте проходы и опирание по этажам с АР.");
                else if(plans.Any(p=>p.Axes.Any(a=>a.InRoom)) && top.Count==0)
                    Warn($"{t} мм · Свободные Дж прошли геометрию, но не прошли расчёт. "+
                        (Rejected!=null?$"Проверьте реакции и N/A, выбранный пик {MaxPressure(Rejected.Layout):0.###} МПа.":"Проверьте контакт опор и журнал."));
                // Исключённые Дж возвращаются только после ранжирования и только для сравнения.
                if(o.Mode==DjMode.Replace && (input.Replaced.Count>0 || input.Existing.Count>0))
                {
                    var before=input.Supports.Concat(input.Existing).Concat(input.Replaced).Select(p=>p.Copy()).ToList();
                    foreach(var p in before)p.Fixed=true;
                    basis=FinalCheck(t,before);
                    if(basis!=null){basis.Baseline=true;all.Add(basis);}
                    else Log.Add($"{t} мм · исходная схема не рассчитана. Проверьте контакт опор.");
                }
                if(basis!=null && house)VerifyGravity(basis,false);
                if(top.Count==0 && Rejected!=null)
                {
                    var load=EvaluateLoad(Rejected.Layout,o);
                    Diagnostic(Rejected,$"Дом 3D · выше предела у {load.Count} Дж, сумма превышений {load.SumMpa:0.000} МПа, пик {load.PeakMpa:0.000} МПа. Без сжатия {load.Missing} Дж.");
                }
                if(top.Count==0 && plans.Count>0 && Rejected==null)
                    Diagnostic(GeometryView(plans[0].Axes,t,Measure(plans[0].Axes,t)),"Проверка МКЭ или контакта опор не завершена. Смотрите журнал.");
                if(attempts>0)Log.Add($"{t} мм · контроль N/A · проверок 3D {attempts}, проб удлинения {increases}, добавления {additions}, допущено {top.Count}.");
                if(Rejected!=null && top.Count==0)
                {
                    Log.Add($"{t} мм · отсев по N/A или знаку реакции. Пик выбранной пробы {MaxPressure(Rejected.Layout):0.###} МПа. Проверьте длины, предел добавлений и доступные стены.");
                    foreach(var p in Rejected.Layout.Where(a=>a.Pylon && Pressure(a)>o.LimitFor(a)).OrderByDescending(p=>Pressure(p)/o.LimitFor(p)).Take(8))
                        Log.Add($"Дж {(p.Id==0?"новый":p.Id.ToString())} · X {p.Center.X:0}, Y {p.Center.Y:0} мм · {p.Length:0} мм · {Pressure(p):0.###} / {o.LimitFor(p):0.###} МПа · {o.Grade(p.Id)??o.SourceFor(p.Id)}.");
                }
                Log.Add($"{t} мм · укрупнённый МКЭ {passed.Count}/{plans.Count}, подробный {detailed.Count}/{step}, финалистов {top.Count}.");
                foreach (var v in top)
                {
                    v.Rank=top.IndexOf(v)+1;
                    v.Comparison=basis==null ? "Нет исходной схемы для сравнения." :
                        $"К исходной плите {t} мм: w {Change(v.W,basis.W):+0.0%;-0.0%;0%}, M {Change(v.M,basis.M):+0.0%;-0.0%;0%}, As {Change(v.As,basis.As):+0.0%;-0.0%;0%}, длина Дж {Change(TotalLength(v),TotalLength(basis)):+0.0%;-0.0%;0%}.";
                    all.Add(v);
                }
            }
            if (coarse!=this) Log.AddRange(coarse.Log.Distinct().Select(s=>"Укрупнённый МКЭ · "+s));
            Log.Add("Номера — рейтинг альтернатив одной толщины. Финалисты требуют проверки сочетаний и пространственной схемы в ЛИРА-САПР.");
            return all.OrderBy(v=>v.Thickness).ThenBy(v=>v.Baseline ? 0 : v.Rank).ToList();
        }
    }
}
