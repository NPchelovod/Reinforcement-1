using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Reinforcement.Aspirant
{
    // Нативный АГО-С/М. Ветви изолированы, МКЭ и критерии приёмки общие с АГО-С.
    internal sealed partial class AspDiscreteTrussSearch
    {
        private bool IsMultiscale => _searchKind == AspSolverKind.Multiscale || _searchKind == AspSolverKind.MultiStart;
        private readonly StringBuilder _scaleLog = new StringBuilder();
        private int _evaluations, _distinctStarts;
        private long _generationCalls;
        private string _leader;
        private int[][] _rotation;

        internal static AspTrussRun RunMultiscale(FModel model, AspFractalSettings settings, bool multi,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            if (settings.RefinementBudget < 48 || settings.RefinementBudget > 4096 ||
                settings.GeneratorCalls < 0 || settings.RefinementSeed < 0)
                throw new InvalidOperationException("Проверьте лимиты и начальное число для " + (multi ? "АГО-С/М-МС." : "АГО-С/М."));
            return new AspDiscreteTrussSearch(model, settings, status, token,
                multi ? AspSolverKind.MultiStart : AspSolverKind.Multiscale).Solve(token);
        }

        private string ScaleSummary() => _scaleLog.ToString() +
            $"Различных стартов {_distinctStarts}. Уточнение {_evaluations}/{_settings.RefinementBudget}, число {_settings.RefinementSeed}. " +
            $"МКЭ на старты {_generationCalls}, на уточнение {_calls.Count - _generationCalls}. " +
            (_leader == null ? "" : $"Источник лучшего решения — {_leader}.");

        private sealed class ScaleState
        {
            internal string Source;
            internal int[] Pipes; // -1 означает отсутствие связи
            internal double Mass;
            internal AspTrussEnvelope Envelope;
            internal int[][] Groups;
            internal double[] Reserve;
        }

        private void SearchMultiscale()
        {
            _token.ThrowIfCancellationRequested();
            if (_settings.RotateRoofGroups) _rotation = RotationGroups();
            var kinds = _searchKind == AspSolverKind.MultiStart
                ? new[] { AspSolverKind.HybridGraph, AspSolverKind.AdaptiveGraph, AspSolverKind.Adjoint }
                : new[] { AspSolverKind.HybridGraph };
            int cap = _settings.GeneratorCalls, total = _settings.SolveLimit;
            if (cap == 0 && total > 0)
            {
                // Не дробим короткий лимит ниже стоимости проверки одного старта.
                int minimum = (_settings.Separate ? 2 : 1) + (_settings.IntactOnly ? 0 :
                    (_preserveOnFailure ? 3 * _freeNodes + 1 : 2));
                cap = Math.Min(total, Math.Max(minimum, (int)(2L * total / (3 * kinds.Length))));
            }
            var starts = new List<ScaleState>();
            var signatures = new HashSet<string>();
            var graphs = new HashSet<string>();
            _scaleLog.AppendLine($"Генераторов {kinds.Length}, лимит на один {cap} (0 — без ограничения МКЭ). " +
                $"Фрактальный старт {(_settings.ExhaustiveUseFractalSeed ? _settings.FractalStartKind.ToString() : "нет")}. " +
                (_rotation == null ? "Без группировки по повороту." : "Сохранён верхний пояс, группы по 90°."));
            foreach (var kind in kinds)
            {
                _token.ThrowIfCancellationRequested();
                if (total > 0 && _calls.Count >= total) _calls.Reserve(_token);
                var s = _settings.BranchCopy();
                s.Solver = kind;
                s.SolveLimit = total > 0 ? Math.Min(cap, total - (int)_calls.Count) : cap;
                s.ExhaustiveSeconds = 0;
                if (_rotation != null) s.ExhaustiveRemoveOtherBars = false;
                var m = Copy(_model);
                string name = kind == AspSolverKind.HybridGraph ? "АГО-С" :
                    kind == AspSolverKind.AdaptiveGraph ? "АГО" : "сопряжённый L-BFGS";
                _status?.Invoke($"{SearchName} · старт {name}. Уже израсходовано {_calls.Count} вызовов МКЭ.");
                _token.ThrowIfCancellationRequested();
                var branch = new AspDiscreteTrussSearch(m, s, line => _status?.Invoke($"{SearchName} · старт {name}. " + line), _token, kind);
                double begin = _watch.Elapsed.TotalSeconds;
                AspTrussRun run;
                using (var phase = CancellationTokenSource.CreateLinkedTokenSource(_token))
                {
                    if (_settings.ExhaustiveSeconds > 0)
                        phase.CancelAfter(Math.Max(1, (int)(_settings.ExhaustiveSeconds * 2000.0 / (3 * kinds.Length))));
                    run = branch.Solve(phase.Token);
                }
                long before = _calls.Count;
                _calls.IncludeBranch(run.SolverCalls);
                _generationCalls = _calls.Count;
                if (s.ExhaustiveUseFractalSeed)
                {
                    if (s.FractalStartKind == AspFractalStartKind.Hierarchy)
                        _scaleLog.AppendLine($"{name} · иерархия EA без удаления стержней.");
                    else if (!double.IsPositiveInfinity(branch._fractalMass))
                        _scaleLog.AppendLine($"{name} · Проверенная масса фрактального варианта: {branch._fractalMass:F3} кг.");
                }
                _layouts += branch._layouts;
                _candidates += branch._candidates;
                _scaleLog.Append($"{name} · МКЭ {run.SolverCalls}, {_watch.Elapsed.TotalSeconds - begin:F2} с. ");
                if (!run.Baseline.Converged)
                {
                    _scaleLog.AppendLine("Допустимого старта нет.");
                    continue;
                }
                var design = Encode(m);
                if (design == null) throw new InvalidOperationException("Не удалось сопоставить старт с исходной решёткой.");
                var active = m.Bars.Where(b => !b.Disabled).ToList();
                if (!RespectsPipeLimit(design, active) || (!_settings.IntactOnly && run.Scenarios.Count != active.Count))
                    throw new InvalidOperationException("Неполная проверка стартового решения.");
                foreach (var b in m.Bars) if (b.Disabled) design.Pipes[b.Index] = -1;
                var ordered = active.OrderBy(b => Math.Min(b.NodeA, b.NodeB)).ThenBy(b => Math.Max(b.NodeA, b.NodeB))
                    .ThenBy(b => b.Level).ThenBy(b => design.Pipes[b.Index]).ToArray();
                string graph = string.Join(";", ordered.Select(b => $"{Math.Min(b.NodeA,b.NodeB)},{Math.Max(b.NodeA,b.NodeB)},{b.Level}"));
                graphs.Add(graph);
                double mass = m.GetMassKg();
                _scaleLog.Append($"{mass:F3} кг. ");
                if (!signatures.Add(graph + "|" + string.Join(",", ordered.Select(b => design.Pipes[b.Index]))))
                {
                    _scaleLog.AppendLine("Повтор.");
                    continue;
                }
                _scaleLog.AppendLine();
                var state = new ScaleState { Source = name, Mass = mass, Pipes = design.Pipes };
                starts.Add(state);
                _distinctStarts++;
                long? first = _firstFeasible ?? (before + run.FirstFeasibleCall);
                foreach (var point in run.MassHistory)
                    if (point.MassKg < _bestMass && (_massHistory.Count == 0 || point.MassKg < _massHistory.Last().MassKg))
                        AspMassPoint.Record(_massHistory, begin + point.Seconds, point.MassKg);
                if (PublishCandidate(m, run, mass))
                {
                    _leader = name;
                    _firstFeasible = first;
                }
            }
            _token.ThrowIfCancellationRequested();
            _scaleLog.AppendLine($"Различных исходных решёток {graphs.Count}.");
            if (starts.Count == 0)
            {
                if (total > 0 && _calls.Count >= total) _calls.Reserve(_token);
                return;
            }
            int budget = _settings.RefinementBudget;
            var best = starts.OrderBy(t => t.Mass).First();
            for (int i = 0; i < starts.Count; i++)
            {
                var state = starts[i];
                state.Groups = _rotation ?? _availableOptional.Where(k => state.Pipes[k] >= 0).Select(k => new[] { k }).ToArray();
                int limit = starts.Count == 1 ? budget : budget / (2 * starts.Count);
                var result = Refine(state, limit, unchecked(_settings.RefinementSeed + 104729 * i), "Проба");
                if (result.Mass < best.Mass) best = result;
            }
            if (starts.Count > 1 && budget - _evaluations >= 8)
                Refine(best, budget - _evaluations, unchecked(_settings.RefinementSeed + 314159), "Продолжение");
        }


        private List<FBar> SetScaleState(FModel work, int[] pipes)
        {
            var active = new List<FBar>();
            foreach (var b in work.Bars)
            {
                int k = pipes[b.Index];
                b.Disabled = k < 0;
                if (b.Disabled) continue;
                AspTrussOptimization.SetPipe(b, _settings, _pipes[k]);
                active.Add(b);
            }
            return active;
        }

        private ScaleState Refine(ScaleState start, int limit, int seed, string phase)
        {
            var random = new Random(seed);
            var work = Copy(_model);
            var seen = new HashSet<string>();
            int historyLimit = Math.Max(16, Math.Min(limit, 500000 / Math.Max(1, work.Bars.Count)));
            var best = start;
            int begin = _evaluations, end = begin + limit;
            _status?.Invoke($"{SearchName} · {phase}, {start.Source}. До {limit} оценок, лучшая масса {_bestMass:F3} кг.");
            ScaleState Attempt(int[] pipes, int rounds)
            {
                ScaleState accepted = null;
                for (int k = 0; k < rounds && _evaluations < end; k++)
                {
                    _token.ThrowIfCancellationRequested();
                    if (seen.Count >= historyLimit) seen.Clear();
                    if (!seen.Add(string.Join(",", pipes))) break;
                    var active = SetScaleState(work, pipes);
                    if (!CanSurviveRemoval(active) || active.GroupBy(b => b.Level).Any(level =>
                        level.Select(b => pipes[b.Index]).Distinct().Count() > _settings.TrussPipeTypesPerLevel)) break;
                    _layouts++;
                    _evaluations++;
                    AspTrussEnvelope rejected = null;
                    bool retry = k + 1 < rounds && _evaluations < end;
                    var run = VerifyCandidate(work, active, retry ? new Action<AspTrussEnvelope>(e => rejected = e) : null);
                    if (run == null)
                    {
                        if (rejected == null) break;
                        pipes = ProjectProfiles(new ScaleState { Pipes = pipes, Envelope = rejected }, 1);
                        continue;
                    }
                    var candidate = new ScaleState { Source = start.Source, Groups = start.Groups, Pipes = pipes,
                        Mass = work.GetMassKg(), Envelope = new AspTrussEnvelope(work, run.Baseline, run.Scenarios, _settings) };
                    if (accepted == null || candidate.Mass < accepted.Mass) accepted = candidate;
                    if (candidate.Mass < best.Mass) best = candidate;
                    if (candidate.Mass < _bestMass - 1e-7 && PublishCandidate(work, run, candidate.Mass))
                        _leader = start.Source;
                    if (k + 1 < rounds && _evaluations < end) pipes = ProjectProfiles(candidate, 1);
                }
                return accepted;
            }
            try
            {
                best = Attempt(start.Pipes, 9) ?? throw new InvalidOperationException($"Повторная проверка старта «{SearchName}» не пройдена.");
                var current = best;
                var levels = _model.Bars.Select(b => b.Level).Distinct().ToArray();
                if (levels.Length == 1 && _settings.TrussPipeTypesPerLevel == 1 && start.Groups.Length == 0)
                {
                    for (int k = 0; k < best.Pipes.First(p => p >= 0) && _evaluations < end; k++)
                        Attempt(start.Pipes.Select(p => p < 0 ? -1 : k).ToArray(), 1);
                    return best;
                }
                for (int t = 1; t < limit * 6 && _evaluations < end; t++)
                {
                    _token.ThrowIfCancellationRequested();
                    double fraction = (double)(_evaluations - begin) / limit;
                    int[] v;
                    if (start.Groups.Length > 0 && (_rotation != null || t % 3 != 0))
                        v = ChangeBlock(current, work, fraction, t, random);
                    else if (t % 5 == 0)
                        v = ProjectProfiles(current, .92 + .18 * random.NextDouble());
                    else
                    {
                        v = (int[])current.Pipes.Clone();
                        int level = levels[random.Next(levels.Length)];
                        var ids = _model.Bars.Where(b => b.Level == level && v[b.Index] >= 0).Select(b => b.Index).ToArray();
                        if (ids.Length == 0) continue;
                        var used = ids.Select(i => v[i]).Distinct().ToArray();
                        int prev = used[random.Next(used.Length)];
                        int shift = (random.Next(2) == 0 ? -1 : 1) * random.Next(1, 5) * (t > 24 ? random.Next(1, 5) : 1);
                        foreach (int i in ids) if (v[i] == prev) v[i] = Math.Max(0, Math.Min(_pipes.Length - 1, prev + shift));
                    }
                    var good = v == null ? null : Attempt(v, 4);
                    if (good != null && (good.Mass <= current.Mass ||
                        random.NextDouble() < Math.Exp((1 - good.Mass / current.Mass) / (.008 * Math.Pow(.02, fraction)))))
                        current = good;
                    if (t % 13 == 0) current = best;
                }
                return best;
            }
            finally
            {
                _scaleLog.AppendLine($"{phase} · {start.Source}, оценок {_evaluations - begin}/{limit}, {start.Mass:F3} → {best.Mass:F3} кг.");
            }
        }

        // При фиксированной огибающей более лёгкая труба, покрывающая все те же стержни,
        // доминирует над тяжёлой. Монотонности по инерции здесь предполагать нельзя.
        private int[] ProjectProfiles(ScaleState state, double threshold)
        {
            int[] result = (int[])state.Pipes.Clone();
            foreach (var level in _model.Bars.Where(b => result[b.Index] >= 0).GroupBy(b => b.Level))
            {
                var ids = level.Select(b => b.Index).ToArray();
                int k = _settings.TrussPipeTypesPerLevel;
                var profiles = new List<int>();
                var masks = new List<bool[]>();
                for (int j = 0; j < _pipes.Length; j++)
                {
                    _token.ThrowIfCancellationRequested();
                    var ok = new bool[ids.Length];
                    for (int t = 0; t < ids.Length; t++)
                    {
                        int i = ids[t];
                        var r = new AspTrussResistance(_model, _model.Bars[i], _lengths[i], _pipes[j].Area, _pipes[j].Inertia, _settings);
                        ok[t] = r.Utilization(state.Envelope.Minimum[i]) <= threshold &&
                            r.Utilization(state.Envelope.Maximum[i]) <= threshold;
                    }
                    if (k == 1)
                    {
                        if (!ok.All(x => x)) continue;
                        foreach (int i in ids) result[i] = j;
                        break;
                    }
                    if (!ok.Any(x => x) || masks.Any(prev => !ok.Where((yes,t) => yes && !prev[t]).Any())) continue;
                    profiles.Add(j);
                    masks.Add(ok);
                }
                if (profiles.Count == 0) continue;
                if (k > 3)
                {
                    // Для больших K — улучшение по отдельности в пределах действующего набора.
                    var used = ids.Select(i => result[i]).Distinct().ToArray();
                    for (int t = 0; t < ids.Length; t++)
                        for (int j = 0; j < profiles.Count; j++)
                            if (masks[j][t] && profiles[j] < result[ids[t]] && used.Contains(profiles[j]))
                            { result[ids[t]] = profiles[j]; break; }
                    continue;
                }
                int count = Math.Min(k, profiles.Count);
                var choice = new int[count];
                var next = new int[ids.Length];
                double minimum = double.PositiveInfinity;
                void Visit(int depth, int offset)
                {
                    _token.ThrowIfCancellationRequested();
                    if (depth < count)
                    {
                        for (int j = offset; j <= profiles.Count - count + depth; j++)
                        {
                            choice[depth] = j;
                            Visit(depth + 1, j + 1);
                        }
                        return;
                    }
                    double cost = 0;
                    for (int t = 0; t < ids.Length; t++)
                    {
                        int r = 0;
                        while (r < count && !masks[choice[r]][t]) r++;
                        if (r == count) return;
                        next[t] = profiles[choice[r]];
                        cost += _pipes[next[t]].Area * _lengths[ids[t]];
                        if (cost >= minimum) return;
                    }
                    minimum = cost;
                    for (int t = 0; t < ids.Length; t++) result[ids[t]] = next[t];
                }
                Visit(0, 0);
            }
            return result;
        }

        // Остаток 1 − k bᵀ K⁻¹ b влияет только на очередность проб. Для каждой
        // правой части используем одну факторизацию и учитываем вызов в общем лимите.
        private double[] Redundancy(ScaleState state, FModel work)
        {
            var rho = Enumerable.Repeat(1.0, state.Pipes.Length).ToArray();
            if (_settings.IntactOnly) return rho;
            SetScaleState(work, state.Pipes);
            var system = new AspTrussSolver.TrussSystem(work, -1, new HashSet<int>(), _token);
            if (system.Factor(_token) >= 0) return new double[rho.Length];
            foreach (int i in state.Groups.SelectMany(group => group).Where(j => state.Pipes[j] >= 0))
            {
                _calls.Reserve(_token);
                var b = work.Bars[i];
                var u = (work.Nodes[b.NodeB].Position - work.Nodes[b.NodeA].Position).Normalized();
                var rhs = new double[6 * work.Nodes.Count];
                int a = 6 * b.NodeA, z = 6 * b.NodeB;
                rhs[z] = u.X; rhs[z + 1] = u.Y; rhs[z + 2] = u.Z;
                rhs[a] = -u.X; rhs[a + 1] = -u.Y; rhs[a + 2] = -u.Z;
                var x = system.SolveAdjoint(rhs, _token);
                if (x == null) { rho[i] = 0; continue; }
                double shift = u.X * (x[z] - x[a]) + u.Y * (x[z + 1] - x[a + 1]) + u.Z * (x[z + 2] - x[a + 2]);
                rho[i] = Math.Max(0, Math.Min(1, 1 - b.E * b.A / _lengths[i] * shift));
            }
            return rho;
        }

        private int[] ChangeBlock(ScaleState state, FModel work, double fraction, int step, Random rng)
        {
            if (state.Reserve == null) state.Reserve = Redundancy(state, work);
            var v = (int[])state.Pipes.Clone();
            var enabled = state.Groups.Where(g => v[g[0]] >= 0).ToArray();
            bool rotate = _rotation != null;
            int depth = Math.Min(rotate ? 4 : 5, 1 + (int)(fraction * (rotate ? 5 : 4)));
            int divisions = 1 << depth;
            double X(int i) => (_model.Nodes[_model.Bars[i].NodeA].X + _model.Nodes[_model.Bars[i].NodeB].X) / 2;
            double Y(int i) => (_model.Nodes[_model.Bars[i].NodeA].Y + _model.Nodes[_model.Bars[i].NodeB].Y) / 2;
            double xmin = _model.Nodes.Min(n => n.X), ymin = _model.Nodes.Min(n => n.Y);
            double dx = Math.Max(1, _model.Nodes.Max(n => n.X) - xmin), dy = Math.Max(1, _model.Nodes.Max(n => n.Y) - ymin);
            int Cell(int i) => Math.Min(divisions - 1, (int)((X(i) - xmin) * divisions / dx)) +
                divisions * Math.Min(divisions - 1, (int)((Y(i) - ymin) * divisions / dy));
            double Score(int[] g)
            {
                double score = ((rotate ? 1.03 : 1.05) - g.Max(i => state.Envelope.Importance[i])) *
                    Math.Pow(Math.Max(.001, g.Min(i => state.Reserve[i])) + (rotate ? .08 : 0), .6);
                if (rotate) score *= Math.Sqrt(g.Average(i => _lengths[i] * _pipes[v[i]].Area));
                double normal = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
                return score * Math.Exp((rotate ? .35 : .6) * normal);
            }
            var removed = state.Groups.Where(g => v[g[0]] < 0).ToArray();
            if (removed.Length > 0 && (enabled.Length == 0 || rng.NextDouble() < (rotate ? .15 : .25)))
            {
                foreach (int i in removed[rng.Next(removed.Length)])
                {
                    var level = _model.Bars[i].Level;
                    v[i] = _model.Bars.Where(b => b.Level == level && v[b.Index] >= 0)
                        .Select(b => v[b.Index]).DefaultIfEmpty(0).Max();
                }
            }
            if (enabled.Length == 0) return v;
            var order = enabled.OrderByDescending(Score).ToArray();
            int cell = Cell(order[0][0]);
            int size = rotate ? (fraction < .75 ? rng.Next(1, 7 - depth) : 1) :
                step % 2 == 0 ? Math.Max(1, 3 - (int)(4 * fraction)) : 1;
            foreach (var group in order.Where(g => Cell(g[0]) == cell).Take(size))
                foreach (int i in group) v[i] = -1;
            return v;
        }

        private int[][] RotationGroups()
        {
            const string error = "Для режима МАрхИ нужны поворотно-симметричные узлы, нагрузки, опоры и связи без альтернативных панелей. Проверьте схему или отключите группировку по 90°.";
            if (!_settings.ExhaustiveRemoveOtherBars || _crossChoiceCount > 0 || !_model.Bars.Any(b => !b.Disabled && b.Role == FBarRole.UpperChord))
                throw new InvalidOperationException(error + " Включите разрешение удаления прочих стержней.");
            var nodes = _model.Nodes;
            double cx = (nodes.Min(n => n.X) + nodes.Max(n => n.X)) / 2;
            double cy = (nodes.Min(n => n.Y) + nodes.Max(n => n.Y)) / 2;
            var turn = new int[nodes.Count];
            foreach (var n in nodes)
            {
                _token.ThrowIfCancellationRequested();
                var found = nodes.Where(q => Math.Abs(q.X - cx + n.Y - cy) < 1e-6 &&
                    Math.Abs(q.Y - cy - n.X + cx) < 1e-6 && Math.Abs(n.Z - q.Z) < 1e-6).ToArray();
                if (found.Length != 1) throw new InvalidOperationException(error);
                var other = found[0];
                if (other.Fixed != n.Fixed || Math.Abs(other.Fx + n.Fy) > 1e-7 || Math.Abs(other.Fy - n.Fx) > 1e-7 ||
                    Math.Abs(other.Fz - n.Fz) > 1e-7 || Math.Abs(other.ShortZ - n.ShortZ) > 1e-7 ||
                    Math.Abs(other.LongZ - n.LongZ) > 1e-7 || Math.Abs(other.WeightZ - n.WeightZ) > 1e-7)
                    throw new InvalidOperationException(error);
                turn[n.Index] = other.Index;
            }
            var active = _model.Bars.Where(b => !b.Disabled).ToArray();
            var allowed = new HashSet<int>(_availableOptional);
            var groups = new List<int[]>();
            foreach (var b in active)
            {
                _token.ThrowIfCancellationRequested();
                var orbit = new HashSet<int>();
                int a = b.NodeA, z = b.NodeB;
                for (int j = 0; j < 4; j++)
                {
                    var found = active.Where(q => (q.NodeA == a && q.NodeB == z) || (q.NodeA == z && q.NodeB == a)).ToArray();
                    if (found.Length != 1 || found[0].Level != b.Level || found[0].Role != b.Role)
                        throw new InvalidOperationException(error);
                    orbit.Add(found[0].Index);
                    a = turn[a]; z = turn[z];
                }
                if (orbit.Min() == b.Index && b.Role != FBarRole.UpperChord && orbit.All(allowed.Contains))
                    groups.Add(orbit.OrderBy(i => i).ToArray());
            }
            if (groups.Count == 0) throw new InvalidOperationException("Нет групп, разрешённых к удалению при сохранении верхнего пояса.");
            return groups.ToArray();
        }
    }
}

