using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        private long _ntpPrefixCalls;
        private double _ntpPrefixMass = double.PositiveInfinity;
        private int _ntpMasks, _ntpAssignments;
        private bool _ntpRetry;
        private string _ntpStop;
        private double[] _ntpRisk;
        private string _ntpSeedInfo;
        private bool IsNtp => _searchKind == AspSolverKind.Ntp || _searchKind == AspSolverKind.MultiNtp;

        internal static AspTrussRun RunNtp(FModel model, AspFractalSettings settings, bool multi,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            if (settings.RefinementSeed < 0 || (multi && (settings.RefinementBudget < 48 ||
                settings.RefinementBudget > 4096 || settings.GeneratorCalls < 0)))
                throw new InvalidOperationException("Проверьте параметры уточнения и начальное число.");
            return new AspDiscreteTrussSearch(model, settings, status, token,
                multi ? AspSolverKind.MultiNtp : AspSolverKind.Ntp).Solve(token);
        }

        private string NtpSummary() =>
            (_ntpSeedInfo ?? "") + (_searchKind == AspSolverKind.MultiNtp ? $"АГО-С/М-МС · МКЭ {_ntpPrefixCalls}, " +
                (double.IsInfinity(_ntpPrefixMass) ? "нет допустимого старта. " : $"масса {_ntpPrefixMass:F4} кг. ") : "") +
            $"НТП-У · МКЭ {_calls.Count - _ntpPrefixCalls}, топологий {_ntpMasks}, назначений {_ntpAssignments}. " +
            (_ntpRetry ? "Использована резервная последовательность направлений раскосов. " : "") +
            (_ntpStop ?? "Поиск прерван по общему ограничению.") + " Глобальность не доказана.";

        // Уточняем копию полной исходной сетки. Удалённые при старте связи остаются кандидатами на возврат.
        private void NtpPrefix()
        {
            var s = _settings.BranchCopy();
            s.Solver = AspSolverKind.MultiStart;
            if (s.SolveLimit > 0) s.SolveLimit = Math.Max(1, (int)(s.SolveLimit * 7L / 10));
            if (s.ExhaustiveSeconds > 0) s.ExhaustiveSeconds = Math.Max(1, (int)(s.ExhaustiveSeconds * .7));
            var m = Copy(_model);
            var child = new AspDiscreteTrussSearch(m, s, _status, _token, s.Solver);
            var r = child.Solve(_token);
            _calls.IncludeBranch(r.SolverCalls);
            _ntpPrefixCalls = r.SolverCalls;
            _ntpSeedInfo = child.ScaleSummary() + Environment.NewLine;
            _layouts += child._layouts;
            _candidates += child._candidates;
            if (r.Baseline.Converged)
            {
                if (MatchChoices(m) == null || (!_settings.IntactOnly && r.Scenarios.Count != m.Bars.Count(b => !b.Disabled)))
                    throw new InvalidOperationException("Неполная проверка исходного решения НТП-У.");
                _ntpPrefixMass = m.GetMassKg();
                foreach (var point in r.MassHistory) AspMassPoint.Record(_massHistory, point.Seconds, point.MassKg);
                PublishCandidate(m, r, _ntpPrefixMass);
                _firstFeasible = r.FirstFeasibleCall;
            }
            _token.ThrowIfCancellationRequested();
        }

        // Оптимальное округление индексов вверх при фиксированном векторе требуемых индексов.
        // DP[g,j] хранит минимум объёма первых j классов при g различных профилях.
        // Для немонотонного сортамента замена большим индексом может нарушать устойчивость.
        // Фактические сопротивления и перемещения заново проверяются в VerifyCandidate.
        internal static int[] NtpRound(int[] need, double[] length, double[] area, int limit, int[][] levels)
        {
            var result = (int[])need.Clone();
            foreach (var level in levels)
            {
                var groups = level.Where(i => need[i] >= 0).GroupBy(i => need[i]).OrderBy(g => g.Key).ToArray();
                int n = groups.Length;
                if (n <= limit) continue;
                var sum = new double[n + 1];
                for (int i = 0; i < n; i++) sum[i+1] = sum[i] + groups[i].Sum(t => length[t]);
                var dp = new double[limit + 1, n + 1];
                var back = new int[limit + 1, n + 1];
                for (int j = 1; j <= n; j++) dp[0,j] = double.PositiveInfinity;
                for (int g = 1; g <= limit; g++)
                    for (int j = g; j <= n; j++)
                    {
                        dp[g,j] = double.PositiveInfinity;
                        for (int t = g - 1; t < j; t++)
                        {
                            double cost = dp[g-1,t] + area[groups[j-1].Key] * (sum[j] - sum[t]);
                            if (cost >= dp[g,j]) continue;
                            dp[g,j] = cost;
                            back[g,j] = t;
                        }
                    }
                int end = n;
                for (int g = limit; g > 0; g--)
                {
                    int from = back[g,end];
                    for (int i = from; i < end; i++)
                        foreach (var id in groups[i]) result[id] = groups[end-1].Key;
                    end = from;
                }
            }
            return result;
        }

        private void SearchNtp()
        {
            if (_searchKind == AspSolverKind.MultiNtp) NtpPrefix();
            var w = Copy(_model);
            int n = w.Bars.Count, last = _pipes.Length - 1;
            var rng = new Random(_settings.RefinementSeed);
            var levels = w.Bars.GroupBy(b => b.Level).Select(g => g.Select(b => b.Index).ToArray()).ToArray();
            var area = _pipes.Select(p => p.Area).ToArray();
            var optional = _settings.RotateRoofGroups ? RotationGroups() : _availableOptional.Select(i => new[] { i }).ToArray();
            var basis = Enumerable.Repeat(-1, n).ToArray();
            var demand = (int[])basis.Clone();
            var imp = new double[n];
            var resist = new AspTrussResistance[n][];
            var masks = new HashSet<string>();
            var checkedSets = new HashSet<string>();
            int age = 0;
            int[] Group(int[] v) => NtpRound(v, _lengths, area, _settings.TrussPipeTypesPerLevel, levels);
            AspTrussResistance[] Capacity(int i) => resist[i] ?? (resist[i] = _pipes.Select(p =>
                new AspTrussResistance(w, w.Bars[i], _lengths[i], p.Area, p.Inertia, _settings)).ToArray());
            int[] Demand(int[] v, AspTrussEnvelope env)
            {
                var a = (int[])v.Clone();
                for (int i = 0; i < n; i++)
                {
                    if (v[i] < 0) continue;
                    var rr = Capacity(i);
                    int k = 0;
                    while (k <= last && !(rr[k].Utilization(env.Minimum[i]) <= 1 && rr[k].Utilization(env.Maximum[i]) <= 1)) k++;
                    a[i] = Math.Min(k, last);
                }
                return a;
            }
            void Remember(int[] v, AspTrussRun run, AspTrussEnvelope env, int[] req)
            {
                age = 0; imp = env.Importance; demand = req; basis = (int[])v.Clone();
                if (_settings.IntactOnly) return;
                _ntpRisk = new double[n];
                foreach (var loss in run.Scenarios)
                {
                    _token.ThrowIfCancellationRequested();
                    var z = loss.Solution;
                    double risk = _settings.Separate ? z.MaxVerticalDisplacement / (_settings.FailureSpanMm / 30)
                        : z.MaxTranslation / _settings.TrussDisplacementMm;
                    for (int i = 0; i < n; i++)
                        if (v[i] >= 0 && i != loss.BarIndex)
                            risk = Math.Max(risk, Capacity(i)[v[i]].Utilization(z.AxialForces[i]));
                    _ntpRisk[loss.BarIndex] = risk;
                }
            }
            void Assess(int[] proposal, int depth, bool initial = false)
            {
                var v = Group(proposal);
                var active = SetScaleState(w, v);
                if (!CanSurviveRemoval(active)) return;
                var key = new string(v.Select(x => x < 0 ? '0' : '1').ToArray());
                if (masks.Add(key)) { _layouts++; _ntpMasks++; }
                for (int t = 0; t < depth; t++)
                {
                    _token.ThrowIfCancellationRequested();
                    if (!checkedSets.Add(new string(v.Select(x => (char)(x + 1)).ToArray()))) break;
                    if (t != 0) active = SetScaleState(w, v);
                    _ntpAssignments++;
                    AspTrussEnvelope env = null;
                    var run = initial ? VerifyCandidate(w, active, e => env = e) : VerifyCandidate(w, active);
                    if (run != null) env = new AspTrussEnvelope(w, run.Baseline, run.Scenarios, _settings);
                    if (env == null) break;
                    var req = Demand(v, env);
                    if (run != null && PublishCandidate(w, run, w.GetMassKg())) Remember(v, run, env, req);
                    if (run == null)
                    {
                        bool drift = !active.Any(b => req[b.Index] > v[b.Index]);
                        foreach (var b in active)
                        {
                            int i = b.Index;
                            req[i] = Math.Max(v[i], req[i]);
                            if (drift) req[i] = Math.Min(last, req[i] + 1);
                        }
                    }
                    v = Group(req);
                }
            }

            if (_bestModel != null)
            {
                var v = _bestModel.Bars.Select(b => b.Disabled ? -1 : Array.IndexOf(_pipes, (b.A,b.Iy))).ToArray();
                if (_bestModel.Bars.Any(b => !b.Disabled && v[b.Index] < 0))
                    throw new InvalidOperationException("Сечение стартовой схемы отсутствует в сортаменте.");
                var env = new AspTrussEnvelope(_bestModel, _best.Baseline, _best.Scenarios, _settings);
                Remember(v, _best, env, Demand(v,env));
                Assess(demand, 2);
            }
            // В резервной очереди сначала разбираем узлы с малым числом лишних связей.
            // Перестановка панелей сохраняет исходные индексы и ограничения раскосов.
            bool Constrained(int[] cursor, Random gen)
            {
                int reserve = _preserveOnFailure ? 1 : 0;
                var support = (int[])_availableSupports.Clone();
                int Slack(int k) => support[k] - (k % 4 == 0 ? 3 : 1) - reserve;
                if (_model.Nodes.Any(node => !node.Fixed && Enumerable.Range(4*node.Index,4).Any(k => Slack(k)<0)))
                    return false;
                var order = Enumerable.Range(0,_crossChoiceCount).OrderBy(g =>
                    _supportReductions[g].SelectMany(k => k).Select(Slack).DefaultIfEmpty(int.MaxValue).Min())
                    .ThenBy(g => gen.Next()).ToArray();
                foreach (int g in order)
                {
                    _token.ThrowIfCancellationRequested();
                    bool found = false;
                    foreach (int opt in Enumerable.Range(0,_choices[g].Length)
                        .OrderBy(j => _supportReductions[g][j].Sum(key => 1.0/(1+Slack(key))) + 0.2*gen.NextDouble()))
                    {
                        if (ApplySupportChoice(support,g,opt))
                        {
                            found = true;
                            cursor[g] = opt;
                            break;
                        }
                        UndoSupportChoice(support,g,opt);
                    }
                    if (!found) return false;
                }
                return true;
            }
            for (int round = 0; _bestModel == null && round < 2; round++)
            {
                if (round == 1)
                {
                    if (_crossChoiceCount == 0 || _ntpAssignments > 0) break;
                    _ntpRetry = true;
                }
                var layoutRng = round == 0 ? rng : new Random(_settings.RefinementSeed == 313 ? 4253 : 313);
                for (int attempt = 0; _bestModel == null && attempt < (_crossChoiceCount == 0 ? 4 : 96); attempt++)
                {
                    _token.ThrowIfCancellationRequested();
                    var cursor = new int[_choices.Length];
                    if (!(round == 0 ? CompleteProbe(cursor,layoutRng,attempt > 0) : Constrained(cursor,layoutRng))) continue;
                    var v = Enumerable.Repeat(-1,n).ToArray();
                    int k = attempt == 0 ? last : (int)((long)last * (4 - attempt % 4) / 4);
                    foreach (var b in Layout(w,cursor,cursor.Length,false)) v[b.Index] = k;
                    Assess(v,10,true);
                }
            }
            if (_bestModel == null)
            {
                _ntpStop = _ntpAssignments == 0
                    ? "Ни одна из пробных топологий не прошла предварительный фильтр."
                    : "Исчерпаны попытки получить допустимый старт.";
                return;
            }
            var steps = new[] {8,4,2,1,16,3,1,2};
            int stale = 0;
            for (int t = 0; t < 50000 && stale < 512; t++)
            {
                _token.ThrowIfCancellationRequested();
                long before = _calls.Count;
                var v = (int[])basis.Clone();
                int size = steps[t % steps.Length];
                if (!_settings.IntactOnly) size = Math.Min(3,size);
                int MaxInLevel(int id) => levels.First(l => Array.IndexOf(l,id) >= 0).Select(i => basis[i])
                    .DefaultIfEmpty(last).Max();
                if (_crossChoiceCount > 0 && (optional.Length == 0 || t % 3 == 0))
                {
                    for (int j = 0; j < size; j++)
                    {
                        var group = _choices[rng.Next(_crossChoiceCount)];
                        int old = Array.FindIndex(group, opt => opt.All(i => v[i] >= 0) &&
                            opt.Length == group.SelectMany(o => o).Distinct().Count(i => v[i] >= 0));
                        int choice = rng.Next(group.Length-1);
                        if (choice >= old) choice++;
                        foreach (var i in group.SelectMany(o => o)) v[i] = -1;
                        foreach (var i in group[choice]) v[i] = basis[i] >= 0 ? basis[i] : Math.Max(0,MaxInLevel(i));
                    }
                }
                else if (optional.Length > 0 && t % 9 != 8)
                {
                    var live = optional.Where(g => basis[g[0]] >= 0).OrderBy(g =>
                        g.Max(i => imp[i]) * (.45 + rng.NextDouble()) /
                        g.Sum(i => _lengths[i] * area[basis[i]])).ToArray();
                    var gone = optional.Where(g => basis[g[0]] < 0).ToArray();
                    if (t % 11 != 10 || gone.Length == 0)
                        for (int j = 0; j < size && live.Length > 0; j++)
                        {
                            int ix = rng.Next(Math.Min(live.Length,j==0 && age<16 ? 10 : Math.Min(200,20+age)));
                            foreach (var i in live[ix]) v[i] = -1;
                        }
                    if (gone.Length > 0 && (t%3 == 2 || t%11 == 10))
                        foreach (int i in gone[rng.Next(gone.Length)]) v[i] = Math.Max(0,MaxInLevel(i));
                }
                else
                {
                    // На фиксированной топологии остаётся поиск по уровням и подгруппам сечений.
                    var level = levels[rng.Next(levels.Length)].Where(i => basis[i] >= 0).OrderBy(i => imp[i]).ToArray();
                    int step = Math.Max(1, (last+1) >> (1 + rng.Next(6)));
                    int count = Math.Max(1,level.Length >> rng.Next(5));
                    if (_settings.TrussPipeTypesPerLevel == 1) count = level.Length;
                    int direction = rng.Next(5) == 0 ? 1 : -1;
                    foreach (int i in level.Take(count)) v[i] = Math.Max(0,Math.Min(last,basis[i]+direction*step));
                }
                if (t % 4 == 1)
                    for (int i = 0; i < n; i++)
                        if (v[i] >= 0 && demand[i] >= 0 && imp[i] < .65) v[i] = demand[i];
                age++;
                Assess(v,_settings.IntactOnly ? 4 : 2);
                stale = before == _calls.Count ? stale+1 : 0;
            }
            _ntpStop = stale >= 512 ? "512 проб подряд не потребовали нового вызова МКЭ."
                : "Достигнуто 50 000 проб основного цикла.";
        }
    }
}
