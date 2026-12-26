using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        internal static AspTrussRun RunHybrid(FModel model, AspFractalSettings settings,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.HybridGraph).Solve(token);
        }

        private int _hybridForward, _hybridBack, _hybridSteps, _hybridPaths, _hybridFailed;
        private int _hybridProposals, _hybridAccepted;

        private string HybridSummary() =>
            $"АГО-С. Локальных шагов L-BFGS {_hybridSteps}, прямых решений уточнения {_hybridForward}, " +
            $"сопряжённых {_hybridBack}, оценок перераспределения {_hybridPaths}, " +
            $"проб после округления {_hybridProposals}, принято {_hybridAccepted}, " +
            $"пропущено уточнений {_hybridFailed}.\n" + GraphSummary();

        // Local sizing on the current active graph. One independent coordinate per bar.
        // A/A0 = 2 sigmoid(x). J/n = M/M0 + 0.06 sum(u_z^4)/sum(u_z0^4).
        // This smooth merit function guides moves. Only VerifyCandidate decides feasibility.
        private sealed class HybridSizing
        {
            private readonly AspDiscreteTrussSearch _owner;
            private readonly FModel _model;
            private readonly FBar[] _bars;
            private readonly double[] _area, _inertia, _factor;
            private readonly double _mass0;
            private double _norm4;
            private AspTrussSolver.TrussSystem _system;
            private FSolverResult _solution;
            internal readonly double[] Influence;
            internal bool Failed;

            internal HybridSizing(AspDiscreteTrussSearch owner, FModel model)
            {
                _owner = owner;
                _model = Copy(model);
                _bars = _model.Bars.Where(b => !b.Disabled).ToArray();
                _area = _bars.Select(b => b.A).ToArray();
                _inertia = _bars.Select(b => b.Iy).ToArray();
                _factor = new double[_bars.Length];
                Influence = new double[model.Bars.Count];
                _mass0 = Math.Max(1e-12, model.GetMassKg());
            }

            internal static double Scale(double x) => 2.0 / (1.0 + Math.Exp(-x));

            internal double Evaluate(double[] point)
            {
                var s = _owner._settings;
                var token = _owner._token;
                _owner._calls.Reserve(token);
                Interlocked.Increment(ref _owner._hybridForward);
                _solution = null;
                for (int j = 0; j < _bars.Length; j++)
                {
                    double f = _factor[j] = Scale(point[j]);
                    AspTrussOptimization.SetPipe(_bars[j], s, (_area[j] * f, _inertia[j] * f * f));
                }
                AspTrussOptimization.RestoreLoads(_model, s, _owner._external);
                _system = new AspTrussSolver.TrussSystem(_model, -1, new HashSet<int>(), token);
                if (_system.Factor(token) >= 0) return 1e30;
                var r = _system.Solve(null, null, -1, token, s,
                    s.Separate ? AspLoadCase.Service : AspLoadCase.Strength);
                if (!r.Converged) return 1e30;
                double fourth = 0;
                foreach (var node in _model.Nodes)
                {
                    double z = r.U[6 * node.Index + 2];
                    fourth += z * z * z * z;
                }
                if (_norm4 == 0) _norm4 = Math.Max(1e-12, fourth);
                double value = _bars.Length * (_model.GetMassKg() / _mass0 + 0.06 * fourth / _norm4);
                if (!AspFractalSettings.IsFinite(value)) return 1e30;
                _solution = r;
                return value;
            }

            // Called only at the last evaluated point. Reuse its Cholesky factor.
            internal double[] Gradient(double[] point)
            {
                var g = new double[point.Length];
                if (_solution == null) { Failed = true; return g; }
                var rhs = new double[_model.DofCount];
                foreach (var node in _model.Nodes)
                {
                    int d = 6 * node.Index + 2;
                    double z = _solution.U[d];
                    rhs[d] = 0.24 * z * z * z / _norm4;
                }
                _owner._calls.Reserve(_owner._token);
                Interlocked.Increment(ref _owner._hybridBack);
                var lambda = _system.SolveAdjoint(rhs, _owner._token);
                if (lambda == null) { Failed = true; return g; }
                for (int j = 0; j < _bars.Length; j++)
                {
                    var b = _bars[j];
                    int a = b.NodeA * 6, c = b.NodeB * 6;
                    var n = (_model.Nodes[b.NodeB].Position - _model.Nodes[b.NodeA].Position).Normalized();
                    var jump = new FVec3(lambda[c] - lambda[a], lambda[c + 1] - lambda[a + 1],
                        lambda[c + 2] - lambda[a + 2]);
                    double kg = b.MassPerMm * _owner._lengths[b.Index];
                    // Derivative with respect to log area includes both K and self-weight.
                    double response = -_solution.AxialForces[b.Index] * n.Dot(jump);
                    if (_owner._settings.IncludeSelfWeight)
                        response -= (lambda[a + 2] + lambda[c + 2]) * kg * 9.80665 / 2;
                    double ratio = kg / _mass0;
                    g[j] = _bars.Length * (ratio + response) * (1 - 0.5 * _factor[j]);
                    if (!AspFractalSettings.IsFinite(g[j])) { Failed = true; return new double[g.Length]; }
                    double benefit = Math.Max(0, -response);
                    Influence[b.Index] = benefit / Math.Max(1e-15, benefit + ratio);
                }
                return g;
            }
        }

        private void SearchHybrid(Design guide)
        {
            if (_best == null) GraphStart(guide);
            if (_best == null) return;
            var seed = Encode(_bestModel);
            if (seed == null) throw new InvalidOperationException("АГО-С. Не удалось восстановить проверенную схему.");
            var start = _best;
            double mass = _bestMass;
            _status?.Invoke("АГО-С. Анализ узлов, резервных путей и уточнение сечений.");
            var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = _token };
            Parallel.For(0, _workers, options, worker => HybridWalk(seed.Copy(), start, mass, worker));
        }

        // Reuse the verified outage envelope. Only the common pre-loss load case may require one extra solve.
        private double[] HybridTransfer(FModel work, AspTrussRun run, int[] active)
        {
            var transfer = new double[work.Bars.Count];
            if (run.Scenarios.Count == 0) return transfer;
            var reference = !_settings.Separate ? run.Baseline : run.Baseline.BeforeFailure ??
                _calls.Solve(work, -1, null, false, _token, kind: AspLoadCase.Accident);
            if (!reference.Converged) return transfer;
            Interlocked.Increment(ref _hybridPaths);
            var capacity = new AspTrussResistance[work.Bars.Count];
            foreach (int i in active)
                capacity[i] = new AspTrussResistance(work, work.Bars[i], _lengths[i], _settings);
            foreach (var failure in run.Scenarios)
            {
                _token.ThrowIfCancellationRequested();
                var r = failure.Solution;
                var lost = r.RemovedNodes.Length == 0 ? null : new HashSet<int>(r.RemovedNodes);
                foreach (int i in active)
                {
                    if (!AspTrussSolver.IsActive(work.Bars[i], failure.BarIndex, lost)) continue;
                    double change = r.AxialForces[i] - reference.AxialForces[i];
                    double reserve = Math.Abs(change) / (change < 0 ? capacity[i].Compression : capacity[i].Tension);
                    transfer[i] = Math.Max(transfer[i], Math.Min(1, reserve));
                }
            }
            return transfer;
        }

        // Shrink towards the local proposal, never below the envelope suggestion.
        // Enlargement and changes of connectivity are handled by GraphChange.
        // Compress target sizes to K catalogue entries by merging adjacent groups.
        // The cost is extra volume of steel. Recheck inertia, buckling and all failures afterwards.
        private void HybridRound(Design trial, GraphState state, double[] point, double fraction)
        {
            var wanted = (int[])trial.Pipes.Clone();
            for (int j = 0; j < state.Active.Length; j++)
            {
                int i = state.Active[j], old = trial.Pipes[i];
                double area = _pipes[old].Area * (1 + fraction * (HybridSizing.Scale(point[j]) - 1));
                int next = state.Target[i];
                while (next < old && _pipes[next].Area < area) next++;
                wanted[i] = next;
            }
            foreach (var level in state.Active.GroupBy(i => _model.Bars[i].Level))
            {
                var batches = level.GroupBy(i => wanted[i]).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
                var lengths = batches.Select(g => g.Sum(i => _lengths[i])).ToList();
                while (batches.Count > _settings.TrussPipeTypesPerLevel)
                {
                    _token.ThrowIfCancellationRequested();
                    double minimum = double.PositiveInfinity;
                    int merge = 0;
                    for (int j = 0; j + 1 < batches.Count; j++)
                    {
                        double extra = lengths[j] * (_pipes[wanted[batches[j + 1][0]]].Area -
                            _pipes[wanted[batches[j][0]]].Area);
                        if (extra < minimum) { minimum = extra; merge = j; }
                    }
                    batches[merge + 1].AddRange(batches[merge]);
                    lengths[merge + 1] += lengths[merge];
                    batches.RemoveAt(merge);
                    lengths.RemoveAt(merge);
                }
                foreach (var batch in batches)
                    foreach (int i in batch) trial.Pipes[i] = wanted[batch[0]];
            }
        }

        private void HybridWalk(Design current, AspTrussRun run, double mass, int worker)
        {
            var random = new Random(4253 + worker * 7919);
            var work = Copy(_model);
            var seen = new HashSet<string>();
            int historyLimit = Math.Max(8, Math.Min(4096, 250000 / Math.Max(1, work.Bars.Count)));
            var weights = new[] { 3.0, 2.0, 1.5, 1.0, 1.0, 0.6 };
            var group = Enumerable.Repeat(-1, work.Bars.Count).ToArray();
            for (int g = 0; g < _choices.Length; g++)
                foreach (var option in _choices[g])
                    foreach (int i in option) group[i] = g;

            var active = Apply(current);
            if (active == null || active.Count == 0) return;
            string key = Key(current, active);
            seen.Add(key);
            GraphState state = null;
            double[] sizing = null;
            double typical = 0.02;
            int damp = 0, sinceSizing = 3;
            bool changed = true;
            const int steps = 3000;
            for (int step = 0, stale = 0; step < steps && stale < 500; step++, stale++)
            {
                _token.ThrowIfCancellationRequested();
                ReportProgress();
                if (changed)
                {
                    // work still contains the accepted design. Never use the last rejected trial for analysis.
                    AspTrussOptimization.RestoreLoads(work, _settings, _external);
                    state = GraphAnalyze(work, run, current);
                    var transfer = HybridTransfer(work, run, state.Active);
                    bool refine = sinceSizing >= 3 && _pipes.Length > 1 &&
                        (_settings.SolveLimit <= 0 || _settings.SolveLimit - _calls.Count > run.Scenarios.Count + 24);
                    var problem = new HybridSizing(this, work);
                    var point = new double[state.Active.Length];
                    double[] influence = null;
                    AspLimitedMemoryBfgs.Minimize(point, problem.Evaluate, x =>
                    {
                        var grad = problem.Gradient(x);
                        if (influence == null) influence = (double[])problem.Influence.Clone();
                        return grad;
                    }, refine ? 4 : 0, _token, _ => Interlocked.Increment(ref _hybridSteps));
                    if (problem.Failed) Interlocked.Increment(ref _hybridFailed);
                    if (refine) sinceSizing = 0;
                    sizing = refine && !problem.Failed ? point : null;
                    damp = 0;
                    // GraphAnalyze already combines joint stiffness and utilization (55/45).
                    // With outages the four shares are 33%, 27%, 20%, 20%.
                    foreach (int i in state.Active)
                    {
                        double adj = problem.Failed ? 0 : 0.2;
                        double path = run.Scenarios.Count == 0 ? 0 : 0.2;
                        state.Exposure[i] = (1 - adj - path) * state.Exposure[i] +
                            adj * influence[i] + path * transfer[i];
                    }
                    changed = false;
                }

                var trial = current.Copy();
                bool local = sizing != null && damp < 3;
                int k = -1;
                if (local)
                {
                    HybridRound(trial, state, sizing, Math.Pow(0.5, damp++));
                }
                else
                {
                    double draw = random.NextDouble() * weights.Sum();
                    k = 0;
                    while (k + 1 < weights.Length && (draw -= weights[k]) > 0) k++;
                    if (!GraphChange(trial, state, group, (GraphMove)k, random)) continue;
                }
                var bars = Apply(trial);
                if (bars == null) continue;
                string next = Key(trial, bars);
                if (key == next || seen.Contains(next)) continue;
                double candidate = work.GetMassKg();
                double rise = (candidate - mass) / Math.Max(1e-9, mass);
                if (rise > 0)
                {
                    typical = 0.9 * typical + 0.1 * Math.Min(0.25, rise);
                    double p = (double)step / steps;
                    if (_settings.SolveLimit > 0) p = Math.Max(p, (double)_calls.Count / _settings.SolveLimit);
                    if (_settings.ExhaustiveSeconds > 0)
                        p = Math.Max(p, _watch.Elapsed.TotalSeconds / _settings.ExhaustiveSeconds);
                    if (random.NextDouble() >= Math.Exp(-rise / (Math.Max(0.003, typical) * Math.Pow(0.01, p))))
                        continue;
                }
                if (seen.Count >= historyLimit) seen.Clear();
                seen.Add(next);
                Interlocked.Increment(ref _layouts);
                if (local) Interlocked.Increment(ref _hybridProposals);
                bool topology = !trial.Layout.SequenceEqual(current.Layout);
                if (topology) Interlocked.Increment(ref _graphTopology);
                var result = VerifyCandidate(work, bars);
                bool record = result != null && PublishCandidate(work, result, candidate);
                if (!local)
                {
                    double reward = result == null ? 0 : (record ? 3 : 0.25) +
                        Math.Min(6, Math.Max(0, -rise) * 100) / Math.Sqrt(1 + result.Scenarios.Count / 50.0);
                    weights[k] = 0.82 * weights[k] + 0.18 * (0.15 + reward);
                    Interlocked.Increment(ref _graphUpdates);
                }
                if (result == null) continue;
                if (local) Interlocked.Increment(ref _hybridAccepted);
                if (record) stale = 0;
                if (rise > 0) Interlocked.Increment(ref _graphUphill);
                Interlocked.Increment(ref _graphAccepted);
                current = trial;
                run = result;
                key = next;
                mass = candidate;
                changed = true;
                sinceSizing = topology ? 3 : sinceSizing + 1;
            }

            List<FBar> Apply(Design d)
            {
                var bars = Layout(work, d.Layout, d.Layout.Length, false);
                if (!CanSurviveRemoval(bars) || !RespectsPipeLimit(d, bars)) return null;
                foreach (var bar in work.Bars) bar.Disabled = true;
                foreach (var b in bars)
                {
                    b.Disabled = false;
                    AspTrussOptimization.SetPipe(b, _settings, _pipes[d.Pipes[b.Index]]);
                }
                return bars;
            }

            string Key(Design d, List<FBar> bars) => string.Join(",", d.Layout) + ":" +
                string.Join(",", bars.Select(b => d.Pipes[b.Index]));
        }
    }
}
