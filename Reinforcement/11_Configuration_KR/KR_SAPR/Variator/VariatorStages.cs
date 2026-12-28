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

        private static ulong Signature(List<DjAxis> axes)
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
                double ratio = load * 1000 / (o.Stress * o.BottomWidth * p.Length);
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
                    // Идентификатор восстановим по индексу после отбора.
                    axes[index] = p;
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

        private List<Plan> Generate(int t, Action<string> report, List<DjAxis> global,
            Dictionary<DjAxis,List<DjAxis>> local, List<DjAxis> initial)
        {
            var rng = new Random(17041 + t);
            var probes = Probes(80);
            var distances = new Dictionary<DjAxis,double[]>();
            var gap = new double[probes.Length];
            var hashes = new HashSet<ulong>();
            var pool = new List<Plan>();
            int count = o.Budget, retain = count/10, refine = count/100;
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
            return Shortlist(result,Math.Min(100, count/1000));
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
            if(o.Elastic) Log.Add($"Финал по худшей оценке из двух схем, без укорочения и с вертикальными пружинами. Этаж {o.Level}/{o.Floors}, h этажа {o.StoreyMm:0} мм, E опор {o.ModulusMpa/1000:0.##} ГПа. Повторение нагрузок. Без ползучести и стадий монтажа.");
            var coarse = Coarse(initial);
            Log.Add($"Укрупнённая сетка {coarse.mesh.Elements.Count} КЭ, шаг {coarse.mesh.CharacteristicSizeMm:0} мм.");
            foreach (int t in o.Thicknesses)
            {
                token.ThrowIfCancellationRequested();
                DjVariant basis = o.Mode!=DjMode.Replace && initial.Any(p=>p.Pylon) ? FinalCheck(t,Seed(t,-1)) : null;
                if (basis != null) { basis.Baseline=true; all.Add(basis); }
                var plans = Generate(t,progress,global,local,initial);
                if (plans.Count==0) { Log.Add($"{t} мм · нет отличающихся схем. Проверьте участки АР и режим."); continue; }
                var roughBase = basis==null ? null : coarse.Solve(t,CloneAxes(initial));
                var passed = new List<Plan>();
                int step=0;
                foreach (var plan in plans)
                {
                    token.ThrowIfCancellationRequested();
                    progress($"{t} мм · 4/5 · Укрупнённый МКЭ {++step} / {plans.Count}");
                    var v = coarse.Solve(t,plan.Axes);
                    if (v==null) continue;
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
                    if (Resize(revised) && keys.Add(Signature(revised))) fine[i].Axes=revised;
                }
                // Если грубая сетка потеряла опоры, свободные места заполняет геометрический отбор.
                foreach (var plan in plans)
                {
                    if (fine.Count>=limit) break;
                    if (!passed.Contains(plan)) fine.Add(plan);
                }
                var detailed = new List<DjVariant>();
                step = 0;
                foreach (var plan in fine)
                {
                    token.ThrowIfCancellationRequested();
                    progress($"{t} мм · 5/5 · Подробный МКЭ {++step} / {fine.Count}");
                    var v=FinalCheck(t,plan.Axes);
                    if (v!=null) detailed.Add(v);
                }
                var top=detailed.OrderBy(v=>FinalScore(v,basis)).Take(3).ToList();
                // Исключённые Дж возвращаются только после ранжирования и только для сравнения.
                if(o.Mode==DjMode.Replace && (input.Replaced.Count>0 || input.Existing.Count>0))
                {
                    var before=input.Supports.Concat(input.Existing).Concat(input.Replaced).Select(p=>p.Copy()).ToList();
                    foreach(var p in before)p.Fixed=true;
                    basis=FinalCheck(t,before);
                    if(basis!=null){basis.Baseline=true;all.Add(basis);}
                    else Log.Add($"{t} мм · исходная схема не рассчитана. Проверьте контакт опор.");
                }
                Log.Add($"{t} мм · укрупнённый МКЭ {passed.Count}/{plans.Count}, подробный {detailed.Count}/{fine.Count}, финалистов {top.Count}.");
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
