using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        private sealed class Design
        {
            internal readonly int[] Layout;
            internal readonly int[] Pipes;

            internal Design(int[] layout, int[] pipes)
            {
                Layout = layout;
                Pipes = pipes;
            }

            internal Design Copy() => new Design((int[])Layout.Clone(), (int[])Pipes.Clone());
        }

        private long _uphillMoves;

        // Независимые цепочки с общим лучшим проверенным вариантом. Подъём по
        // массе допустим только между схемами, прошедшими весь набор проверок.
        private void SearchAnnealing(Design reference)
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = _token };
            Parallel.For(0, _workers, options, worker =>
            {
                var random = new Random(19937 + worker * 7919);
                var working = Copy(_model);
                var current = ReadBest(out double mass);
                const int steps = 3000;
                for (int step = 0; step < steps; step++)
                {
                    _token.ThrowIfCancellationRequested();
                    ReportProgress();
                    var trial = current?.Copy() ?? RandomStart(reference, random);
                    if (trial == null || (current != null && !Move(trial, random.Next(10) == 0 ? 2 : 1, random))) continue;
                    var active = Layout(working, trial.Layout, trial.Layout.Length, false);
                    if (!CanSurviveRemoval(active) || !RespectsPipeLimit(trial, active)) continue;
                    if (current != null && current.Layout.SequenceEqual(trial.Layout) &&
                        active.All(b => trial.Pipes[b.Index] == current.Pipes[b.Index])) continue;
                    Interlocked.Increment(ref _layouts);
                    foreach (var bar in working.Bars) bar.Disabled = true;
                    foreach (var bar in active)
                    {
                        bar.Disabled = false;
                        AspTrussOptimization.SetPipe(bar, _settings, _pipes[trial.Pipes[bar.Index]]);
                    }
                    double candidate = working.GetMassKg();
                    double temperature = 0.04 * Math.Pow(0.0025, (double)step / (steps - 1));
                    if (candidate > mass && random.NextDouble() >= Math.Exp((mass - candidate) /
                        (Math.Max(mass, 1e-9) * temperature))) continue;
                    var result = VerifyCandidate(working, active);
                    if (result == null) continue;
                    if (candidate > mass) Interlocked.Increment(ref _uphillMoves);
                    PublishCandidate(working, result, candidate);
                    current = trial;
                    mass = candidate;
                }
            });
        }

        private void SearchNeighborhood(Design reference)
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = _token };
            Parallel.For(0, _workers, options, worker => WalkNeighborhood(worker, reference));
        }

        private void WalkNeighborhood(int worker, Design reference)
        {
            const int stallLimit = 2200;
            var random = new Random(317 + 7919 * worker);
            var working = Copy(_model);
            var current = ReadBest(out double currentMass);
            double workerBest = currentMass;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int historyLimit = Math.Max(4, Math.Min(2048, 160000 / Math.Max(1, working.Bars.Count + _choices.Length)));

            for (int stagnant = 0; stagnant < stallLimit; stagnant++)
            {
                _token.ThrowIfCancellationRequested();
                ReportProgress();
                if (stagnant > 0 && stagnant % 160 == 0)
                    current = ReadBest(out currentMass);

                bool restart = current == null || stagnant % 160 == 159;
                bool shake = !restart && stagnant >= 18 && stagnant % 11 == 10;
                int changes = stagnant < 20 ? 1 : (stagnant < 80 ? 2 : 4);
                Design trial = restart ? RandomStart(reference, random) : current.Copy();
                if (trial == null) continue;
                if (!restart && !Move(trial, changes, random)) continue;

                var active = Layout(working, trial.Layout, trial.Layout.Length, false);
                if (!CanSurviveRemoval(active) || !RespectsPipeLimit(trial, active)) continue;
                // Одинаковые активные стержни с одинаковыми трубами дают одну и ту же расчётную схему.
                string key = string.Join(",", trial.Layout) + ":" + string.Join(",", active.Select(b => trial.Pipes[b.Index]));
                if (seen.Count >= historyLimit) seen.Clear();
                if (!seen.Add(key)) continue;
                Interlocked.Increment(ref _layouts);

                foreach (var b in working.Bars) b.Disabled = true;
                foreach (var b in active)
                {
                    b.Disabled = false;
                    AspTrussOptimization.SetPipe(b, _settings, _pipes[trial.Pipes[b.Index]]);
                }
                double mass = working.GetMassKg();
                double best = Volatile.Read(ref _bestMass);
                double localLimit = (shake || restart) ? best * 1.08 : currentMass;
                if (mass >= Math.Max(best, localLimit)) continue;

                var checkedRun = VerifyCandidate(working, active);
                if (checkedRun == null) continue;
                bool improvedGlobal = PublishCandidate(working, checkedRun, mass);
                if (improvedGlobal || current == null || mass < currentMass || shake || restart)
                {
                    current = trial;
                    currentMass = mass;
                }
                if (mass < workerBest - 1e-8)
                {
                    workerBest = mass;
                    stagnant = -1;
                }
            }
        }

        private Design ReadBest(out double mass)
        {
            FModel snapshot;
            lock (_incumbentLock)
            {
                snapshot = _bestModel;
                mass = _bestMass;
            }
            return Encode(snapshot);
        }

        private Design Encode(FModel model)
        {
            if (model == null) return null;
            var layout = MatchChoices(model);
            if (layout == null) return null;
            var pipes = new int[model.Bars.Count];
            foreach (var level in model.Bars.GroupBy(b => b.Level))
            {
                var activePipes = new List<int>();
                foreach (var bar in level.Where(b => !b.Disabled))
                {
                    int i = Array.IndexOf(_pipes, (bar.A, bar.Iy));
                    if (i < 0) return null;
                    pipes[bar.Index] = i;
                    activePipes.Add(i);
                }
                int fallback = activePipes.Count == 0 ? 0 :
                    activePipes.GroupBy(i => i).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
                foreach (var bar in level.Where(b => b.Disabled))
                    pipes[bar.Index] = fallback;
            }
            return new Design(layout, pipes);
        }

        private Design DiscreteGuide(FractalStart start)
        {
            if (start == null) return null;
            if (ThinStart)
            {
                // В дискретной задаче восстанавливаем только разрешённые элементы.
                // Конфликтующие раскосы остаются альтернативами одной панели.
                var layout = (int[])start.Choices.Clone();
                for (int g = _crossChoiceCount; g < layout.Length; g++) layout[g] = 0;
                var thin = start.Model.Bars.Select(b => RoundPipe(b.A, b.Iy)).ToArray();
                foreach (var level in start.Model.Bars.GroupBy(b => b.Level))
                {
                    var kept = level.Where(b => !_disabledAtStart[b.Index]).Select(b => thin[b.Index]).Distinct().ToArray();
                    if (kept.Length < _settings.TrussPipeTypesPerLevel) continue;
                    int smallest = kept.Min();
                    foreach (var bar in level.Where(b => _disabledAtStart[b.Index])) thin[bar.Index] = smallest;
                }
                return new Design(layout, thin);
            }
            var catalogDesign = Encode(start.Model);
            if (catalogDesign != null) return catalogDesign;

            var pipes = new int[_model.Bars.Count];
            foreach (var level in start.Model.Bars.GroupBy(b => b.Level))
            {
                var representative = level.FirstOrDefault(b => !b.Disabled);
                int chosen = representative == null ? 0 : RoundPipe(representative.A, representative.Iy);
                foreach (var bar in level) pipes[bar.Index] = chosen;
            }
            return new Design(start.Choices, pipes);
        }

        private Design RandomStart(Design reference, Random random)
        {
            var layout = reference == null ? new int[_choices.Length] : (int[])reference.Layout.Clone();
            if (!CompleteProbe(layout, random, true)) return null;
            int[] pipes = reference == null ? Enumerable.Repeat(random.Next(_pipes.Length), _model.Bars.Count).ToArray() :
                (int[])reference.Pipes.Clone();
            if (reference != null)
            {
                // При иной ориентации рабочий уровень нагрузки может требовать другой трубы.
                int shift = random.Next(-Math.Max(1, _pipes.Length / 8), Math.Max(2, _pipes.Length / 5));
                for (int i = 0; i < pipes.Length; i++)
                    pipes[i] = Math.Max(0, Math.Min(_pipes.Length - 1, pipes[i] + shift));
            }
            return new Design(layout, pipes);
        }

        private bool Move(Design trial, int changes, Random random)
        {
            for (int move = 0; move < changes; move++)
            {
                if (_choices.Length > 0 && (_pipes.Length == 1 || random.Next(100) < 55))
                {
                    int end = _crossChoiceCount > 0 && random.Next(2) == 0 ? _crossChoiceCount : _choices.Length;
                    int group = random.Next(end);
                    trial.Layout[group] = (trial.Layout[group] + random.Next(1, _choices[group].Length)) % _choices[group].Length;
                }
                else if (_model.Bars.Count > 0 && _pipes.Length > 1)
                {
                    var bar = _model.Bars[random.Next(_model.Bars.Count)];
                    int old = trial.Pipes[bar.Index];
                    int stride = changes == 1 ? random.Next(1, 5) : random.Next(1, Math.Max(2, _pipes.Length / 8));
                    int replacement = Math.Max(0, Math.Min(_pipes.Length - 1,
                        old + (random.Next(4) == 0 ? stride : -stride)));
                    bool oneBar = _settings.TrussPipeTypesPerLevel > 1 && random.Next(2) == 0;
                    if (oneBar) trial.Pipes[bar.Index] = replacement;
                    else
                        foreach (var member in _model.Bars)
                        {
                            if (member.Level != bar.Level) continue;
                            if (_settings.TrussPipeTypesPerLevel == 1 || trial.Pipes[member.Index] == old)
                                trial.Pipes[member.Index] = replacement;
                        }
                }
            }
            // При невозможной комбинации пробуем другие положения в той же группе.
            return CompleteProbe(trial.Layout, random, false);
        }

        private bool RespectsPipeLimit(Design design, IReadOnlyList<FBar> active) =>
            active.GroupBy(b => b.Level).All(group =>
                group.Select(b => design.Pipes[b.Index]).Distinct().Count() <= _settings.TrussPipeTypesPerLevel);
    }
}

