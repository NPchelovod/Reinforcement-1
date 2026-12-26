using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    // Translational diagonal block of K with the neighbouring nodes held fixed.
    // Its eigenvalues are directional stiffnesses, never a global stability test.
    internal struct AspNodeStiffness
    {
        private double xx, yy, zz, xy, xz, yz;
        internal double Trace => xx + yy + zz;

        internal AspNodeStiffness With(FVec3 n, double k)
        {
            var h = this;
            h.xx += k * n.X * n.X;
            h.yy += k * n.Y * n.Y;
            h.zz += k * n.Z * n.Z;
            h.xy += k * n.X * n.Y;
            h.xz += k * n.X * n.Z;
            h.yz += k * n.Y * n.Z;
            return h;
        }

        internal double Minimum()
        {
            // Closed form for a real symmetric 3x3 matrix, centred and scaled.
            double q = Trace / 3;
            double a = xx - q, b = yy - q, c = zz - q;
            double p = Math.Sqrt((a * a + b * b + c * c + 2 * (xy * xy + xz * xz + yz * yz)) / 6);
            if (p <= 1e-14 * Math.Abs(q)) return Math.Max(0, q);
            double det = a * b * c + 2 * xy * xz * yz - a * yz * yz - b * xz * xz - c * xy * xy;
            double angle = Math.Acos(Math.Max(-1, Math.Min(1, det / (2 * p * p * p)))) / 3;
            return Math.Max(0, q + 2 * p * Math.Cos(angle + 2 * Math.PI / 3));
        }
    }

    internal sealed partial class AspDiscreteTrussSearch
    {
        internal static AspTrussRun RunAdaptiveGraph(FModel model, AspFractalSettings settings,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.AdaptiveGraph).Solve(token);
        }

        private long _graphAnalyses, _graphUpdates, _graphAccepted, _graphUphill, _graphTopology;

        private string GraphSummary() =>
            $"Граф. Оценок жёсткости сети {_graphAnalyses}, обновлений весов {_graphUpdates}, " +
            $"проверок с изменением топологии {_graphTopology}. Принято переходов {_graphAccepted}, " +
            $"из них с увеличением массы {_graphUphill}.";

        private void SearchAdaptiveGraph(Design guide)
        {
            // Find one fully checked state before spending calls on independent chains.
            if (_best == null) GraphStart(guide);
            if (_best == null) return;
            _status?.Invoke("Анализ жёсткости узлов. Адаптивный подбор связей и труб с отжигом.");
            var seed = Encode(_bestModel);
            if (seed == null) throw new InvalidOperationException("Не удалось восстановить проверенный вариант графа.");
            var initial = _best;
            double mass = _bestMass;
            var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = _token };
            Parallel.For(0, _workers, options, worker => GraphWalk(seed.Copy(), initial, mass, worker));
        }

        private void GraphStart(Design guide)
        {
            var work = Copy(_model);
            var random = new Random(313);
            var sizes = _pipes.Length <= 9 ? Enumerable.Range(0, _pipes.Length).ToArray() :
                new[] { 0, 10, 25, 45, 65, 80, 90, 97, 100 }
                    .Select(p => (_pipes.Length - 1) * p / 100).Distinct().ToArray();
            var seen = new HashSet<string>();
            for (int attempt = 0; attempt < 96; attempt++)
            {
                _token.ThrowIfCancellationRequested();
                var layout = guide == null ? new int[_choices.Length] : (int[])guide.Layout.Clone();
                if (attempt > 0)
                    for (int g = _crossChoiceCount; g < layout.Length; g++) layout[g] = 0;
                if (!CompleteProbe(layout, random, attempt > 0) || !seen.Add(string.Join(",", layout))) continue;
                var bars = Layout(work, layout, layout.Length, false);
                if (!CanSurviveRemoval(bars)) continue;
                _layouts++;
                foreach (var b in work.Bars) b.Disabled = true;
                foreach (var b in bars) b.Disabled = false;
                if (guide != null && RespectsPipeLimit(guide, bars))
                {
                    foreach (var b in bars) AspTrussOptimization.SetPipe(b, _settings, _pipes[guide.Pipes[b.Index]]);
                    if (CheckCandidate(work, bars)) return;
                }
                foreach (int size in sizes)
                {
                    foreach (var b in bars) AspTrussOptimization.SetPipe(b, _settings, _pipes[size]);
                    if (CheckCandidate(work, bars)) return;
                }
            }
        }

        private sealed class GraphState
        {
            internal double[] Exposure;
            internal int[] Target;
            internal int[] Active;
            internal int[][] ByNode;
        }

        private GraphState GraphAnalyze(FModel model, AspTrussRun run, Design current)
        {
            Interlocked.Increment(ref _graphAnalyses);
            var nodes = new AspNodeStiffness[model.Nodes.Count];
            var adjacent = model.Nodes.Select(n => new List<int>()).ToArray();
            var active = model.Bars.Where(b => !b.Disabled).ToArray();
            var axis = new FVec3[model.Bars.Count];
            var stiffness = new double[axis.Length];
            var exposure = new double[axis.Length];
            var target = (int[])current.Pipes.Clone();
            var envelope = new AspTrussEnvelope(model, run.Baseline, run.Scenarios, _settings);
            foreach (var b in active)
            {
                _token.ThrowIfCancellationRequested();
                int i = b.Index;
                axis[i] = (model.Nodes[b.NodeB].Position - model.Nodes[b.NodeA].Position).Normalized();
                stiffness[i] = b.E * b.A / _lengths[i];
                nodes[b.NodeA] = nodes[b.NodeA].With(axis[i], stiffness[i]);
                nodes[b.NodeB] = nodes[b.NodeB].With(axis[i], stiffness[i]);
                adjacent[b.NodeA].Add(i);
                adjacent[b.NodeB].Add(i);

                // Catalogue order is by area. Inertia and slenderness need not be monotone.
                for (int j = 0; j < current.Pipes[i]; j++)
                {
                    var r = new AspTrussResistance(model, b, _lengths[i], _pipes[j].Area, _pipes[j].Inertia, _settings);
                    if (r.Utilization(envelope.Minimum[i]) > 1 || r.Utilization(envelope.Maximum[i]) > 1) continue;
                    target[i] = j;
                    break;
                }
            }
            foreach (var n in model.Nodes.Where(n => !n.Fixed))
            {
                _token.ThrowIfCancellationRequested();
                var h = nodes[n.Index];
                double floor = h.Minimum();
                foreach (int i in adjacent[n.Index])
                {
                    // A near-rank loss makes the edge costly to remove, even at zero intact force.
                    double remaining = h.With(axis[i], -stiffness[i]).Minimum();
                    double loss = 1 - Math.Min(1, remaining / Math.Max(1e-12, floor));
                    double weak = 1 - Math.Min(1, 3 * floor / Math.Max(1e-12, h.Trace));
                    exposure[i] = Math.Max(exposure[i], loss * (0.7 + 0.3 * weak));
                }
            }
            foreach (var b in active)
                exposure[b.Index] = 0.55 * exposure[b.Index] + 0.45 * envelope.Importance[b.Index];
            return new GraphState
            {
                Exposure = exposure, Target = target, Active = active.Select(b => b.Index).ToArray(),
                ByNode = adjacent.Select(a => a.ToArray()).ToArray()
            };
        }

        private enum GraphMove { ResizeLevel, ResizeGroup, Incident, Topology, Exchange, Explore }

        private void GraphWalk(Design current, AspTrussRun run, double mass, int worker)
        {
            var random = new Random(4253 + worker * 7919);
            var work = Copy(_model);
            var seen = new HashSet<string>();
            int historyLimit = Math.Max(8, Math.Min(4096, 250000 / Math.Max(1, work.Bars.Count)));
            var weights = new[] { 3.0, 2.0, 1.5, 1.0, 1.0, 0.6 };
            int[] group = Enumerable.Repeat(-1, work.Bars.Count).ToArray();
            for (int g = 0; g < _choices.Length; g++)
                foreach (var option in _choices[g])
                    foreach (int i in option) group[i] = g;
            var active = Apply(current);
            if (active == null || active.Count == 0) return;
            string currentKey = Key(current, active);
            seen.Add(currentKey);
            var state = GraphAnalyze(work, run, current);
            double typicalRise = 0.02;
            const int steps = 3000;
            for (int step = 0, stale = 0; step < steps && stale < 500; step++, stale++)
            {
                _token.ThrowIfCancellationRequested();
                ReportProgress();
                var trial = current.Copy();
                var op = step == 0 && worker == 0 ? GraphMove.ResizeLevel : Draw();
                if (!GraphChange(trial, state, group, op, random)) continue;
                var bars = Apply(trial);
                if (bars == null) continue;
                string key = Key(trial, bars);
                if (seen.Count >= historyLimit) seen.Clear();
                if (key == currentKey || seen.Contains(key)) continue;
                double candidate = work.GetMassKg();
                double rise = (candidate - mass) / Math.Max(1e-9, mass);
                if (rise > 0)
                {
                    typicalRise = 0.9 * typicalRise + 0.1 * Math.Min(0.25, rise);
                    double progress = (double)step / steps;
                    if (_settings.SolveLimit > 0) progress = Math.Max(progress, (double)_calls.Count / _settings.SolveLimit);
                    if (_settings.ExhaustiveSeconds > 0)
                        progress = Math.Max(progress, _watch.Elapsed.TotalSeconds / _settings.ExhaustiveSeconds);
                    double temperature = Math.Max(0.003, typicalRise) * Math.Pow(0.01, progress);
                    if (random.NextDouble() >= Math.Exp(-rise / temperature)) continue;
                }
                seen.Add(key);
                Interlocked.Increment(ref _layouts);
                if (!trial.Layout.SequenceEqual(current.Layout)) Interlocked.Increment(ref _graphTopology);
                var result = VerifyCandidate(work, bars);
                bool record = result != null && PublishCandidate(work, result, candidate);
                // Failures add one solve per member. Discount costly gains but keep every move reachable.
                double reward = result == null ? 0 : (record ? 3 : 0.25) +
                    Math.Min(6, Math.Max(0, -rise) * 100) / Math.Sqrt(1 + result.Scenarios.Count / 50.0);
                int k = (int)op;
                weights[k] = 0.82 * weights[k] + 0.18 * (0.15 + reward);
                Interlocked.Increment(ref _graphUpdates);
                if (result == null) continue;
                if (record) stale = 0;
                if (rise > 0) Interlocked.Increment(ref _graphUphill);
                Interlocked.Increment(ref _graphAccepted);
                current = trial;
                mass = candidate;
                currentKey = key;
                state = GraphAnalyze(work, result, current);
            }

            GraphMove Draw()
            {
                double draw = random.NextDouble() * weights.Sum();
                for (int i = 0; i < weights.Length; i++)
                    if ((draw -= weights[i]) <= 0) return (GraphMove)i;
                return GraphMove.Explore;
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

        private bool GraphChange(Design d, GraphState s, int[] group, GraphMove op, Random random)
        {
            if (op == GraphMove.Explore) return Move(d, random.Next(5) == 0 ? 2 : 1, random);
            if (op == GraphMove.Topology && _choices.Length == 0) return false;
            if (op != GraphMove.Topology && _pipes.Length < 2) return false;

            // Tournament among edges. Favour mass savings away from fragile nodes.
            int edge = -1;
            double best = double.NegativeInfinity;
            for (int pick = 0; pick < 12; pick++)
            {
                int i = s.Active[random.Next(s.Active.Length)];
                if (op == GraphMove.Topology && group[i] < 0) continue;
                double saving = op == GraphMove.Topology ? _pipes[d.Pipes[i]].Area :
                    _pipes[d.Pipes[i]].Area - _pipes[s.Target[i]].Area;
                double score = _lengths[i] * (saving + 0.01 * _pipes[d.Pipes[i]].Area) *
                    (1.05 - s.Exposure[i]) * (0.5 + random.NextDouble());
                if (score > best) { edge = i; best = score; }
            }
            if (edge < 0) return false;
            var bar = _model.Bars[edge];
            int old = d.Pipes[edge];
            int cap = _settings.TrussPipeTypesPerLevel;
            var level = s.Active.Where(i => _model.Bars[i].Level == bar.Level).ToArray();
            var sizes = level.Select(i => d.Pipes[i]).Distinct().OrderBy(i => i).ToArray();

            if (op == GraphMove.Topology)
            {
                // Occasionally reintroduce an inactive optional edge at this node.
                int g = group[edge];
                if (random.Next(3) == 0)
                {
                    int node = Endpoint();
                    var add = Enumerable.Range(_crossChoiceCount, _choices.Length - _crossChoiceCount)
                        .Where(j => d.Layout[j] != 0 && Touches(_model.Bars[_choices[j][0][0]], node)).ToArray();
                    if (add.Length > 0) g = add[random.Next(add.Length)];
                }
                d.Layout[g] = (d.Layout[g] + random.Next(1, _choices[g].Length)) % _choices[g].Length;
                if (!CompleteProbe(d.Layout, random, false)) return false;
                foreach (int i in _choices[g][d.Layout[g]])
                {
                    var allowed = s.Active.Where(j => _model.Bars[j].Level == _model.Bars[i].Level)
                        .Select(j => d.Pipes[j]).Distinct().ToArray();
                    if (allowed.Length > 0) d.Pipes[i] = allowed.Max();
                }
                return true;
            }
            if (op == GraphMove.ResizeLevel)
            {
                // Quantize the envelope targets to at most K catalogue indices per level.
                // Never infer resistance from the index. The candidate is re-solved in full.
                double fraction = random.Next(4) == 0 ? 1 : 0.25 + 0.7 * random.NextDouble();
                bool all = random.Next(2) == 0;
                foreach (var cluster in s.Active.GroupBy(i => _model.Bars[i].Level))
                {
                    if (!all && cluster.Key != bar.Level) continue;
                    var sorted = cluster.OrderBy(i => s.Target[i]).ToArray();
                    int count = Math.Min(cap, sorted.Length);
                    for (int j = 0; j < count; j++)
                    {
                        var batch = sorted.Skip(j * sorted.Length / count)
                            .Take((j + 1) * sorted.Length / count - j * sorted.Length / count).ToArray();
                        int high = batch.Max(i => d.Pipes[i]);
                        int low = batch.Max(i => s.Target[i]);
                        int next = high - (int)Math.Ceiling((high - low) * fraction);
                        foreach (int i in batch) d.Pipes[i] = next;
                    }
                }
                return true;
            }

            if (op == GraphMove.ResizeGroup || cap == 1)
            {
                int target = level.Where(i => d.Pipes[i] == old).Max(i => s.Target[i]);
                int stride = random.Next(1, Math.Max(2, old - target + 1));
                int next = Math.Max(0, old - stride);
                foreach (int i in level)
                    if (d.Pipes[i] == old) d.Pipes[i] = next;
                return next != old;
            }

            int pivot = Endpoint();
            var nearby = s.ByNode[pivot].Where(i => _model.Bars[i].Level == bar.Level).ToArray();
            int smaller = sizes.Length < cap ? Math.Max(0, old - random.Next(1, Math.Max(2, old - s.Target[edge] + 1))) :
                sizes.Where(size => size < old).DefaultIfEmpty(old).Max();
            if (op == GraphMove.Incident)
            {
                foreach (int i in nearby)
                    if (d.Pipes[i] == old && s.Exposure[i] <= s.Exposure[edge] + 0.1) d.Pipes[i] = smaller;
                return smaller != old;
            }
            // Transfer section to a more exposed neighbour or strengthen it alone.
            int other = nearby.OrderByDescending(i => s.Exposure[i]).First();
            int larger = sizes.Where(size => size > d.Pipes[other]).DefaultIfEmpty(d.Pipes[other]).Min();
            if (larger == d.Pipes[other] && sizes.Length < cap) larger = Math.Min(_pipes.Length - 1, larger + 1);
            if (larger == d.Pipes[other]) return false;
            d.Pipes[other] = larger;
            if (other != edge && sizes.Contains(smaller)) d.Pipes[edge] = smaller;
            return true;

            int Endpoint() => _model.Nodes[bar.NodeA].Fixed ? bar.NodeB :
                _model.Nodes[bar.NodeB].Fixed || random.Next(2) == 0 ? bar.NodeA : bar.NodeB;
            bool Touches(FBar b, int node) => b.NodeA == node || b.NodeB == node;
        }
    }
}
