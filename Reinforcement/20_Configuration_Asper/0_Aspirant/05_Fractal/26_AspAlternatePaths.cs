using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        // AP = alternate paths, DS = directed search. The redundant ground structure
        // is an influence probe only. Crossed alternatives cannot enter the incumbent together.
        internal static AspTrussRun RunAlternatePaths(FModel model, AspFractalSettings settings,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.AlternatePaths).Solve(token);
        }

        private int _pathCases, _pathInvalid, _pathReturns, _pathSwaps, _pathTrials;
        private bool _pathReady;
        private int[] _pathLeaders = Array.Empty<int>();

        private string PathSummary()
        {
            string name = UsesFractalStart ? "FD+AP+DS" : "AP+DS";
            string step = !_pathReady ? "Оценка резерва не завершена." :
                _settings.IntactOnly ? "Ранжирование по целой схеме, отказы отключены." :
                $"Диагностических отказов {_pathCases}, без допустимого равновесия {_pathInvalid}. " +
                "Наибольшее перераспределение у стержней № " +
                (_pathLeaders.Length == 0 ? "—" : string.Join(", ", _pathLeaders)) + ".";
            return $"{name}. {step} В восстановленной пробе добавлено связей {_pathReturns}, " +
                $"заменено направлений {_pathSwaps}. Направленных проб {_pathTrials}.";
        }

        // Backtrack when the preferred diagonal would leave too few members
        // in a later panel. Use an explicit stack for deep grids.
        private IEnumerable<Design> RankedLayouts(Design target, Func<int, double> score)
        {
            int count = _choices.Length;
            var order = new int[count][];
            for (int g = 0; g < count; g++)
            {
                _token.ThrowIfCancellationRequested();
                order[g] = Enumerable.Range(0, _choices[g].Length)
                    .OrderByDescending(j => j == target.Layout[g])
                    .ThenByDescending(j => _choices[g][j].Sum(score)).ToArray();
            }
            var remaining = (int[])_availableSupports.Clone();
            var layout = target.Copy();
            var next = new int[count];
            int depth = 0;
            int limit = 20000 + 4 * count;
            while (depth >= 0 && limit-- > 0)
            {
                _token.ThrowIfCancellationRequested();
                if (depth == count || next[depth] == order[depth].Length)
                {
                    if (depth == count) yield return layout.Copy();
                    else next[depth] = 0;
                    depth--;
                    if (depth >= 0) UndoSupportChoice(remaining, depth, layout.Layout[depth]);
                    continue;
                }
                int option = order[depth][next[depth]++];
                if (!ApplySupportChoice(remaining, depth, option))
                {
                    UndoSupportChoice(remaining, depth, option);
                    continue;
                }
                layout.Layout[depth++] = option;
            }
        }

        private void SearchAlternatePaths(Design seed)
        {
            _token.ThrowIfCancellationRequested();
            var work = Copy(_model);
            var pipes = seed == null ? work.Bars.Select(b => RoundPipe(b.A, b.Iy)).ToArray() :
                (int[])seed.Pipes.Clone();
            foreach (var bar in work.Bars.Where(b => !b.Disabled))
                AspTrussOptimization.SetPipe(bar, _settings, _pipes[pipes[bar.Index]]);
            AspTrussOptimization.RestoreLoads(work, _settings, _external);
            _status?.Invoke("Оценка работы стержней исходной решётки.");
            var intact = _calls.Solve(work, -1, null, false, _token);
            if (!intact.Converged) return;

            var bars = work.Bars.Where(b => !b.Disabled).ToArray();
            var demand = new double[work.Bars.Count];
            var transfer = new double[work.Bars.Count];
            var capacity = work.Bars.Select(b => new AspTrussResistance(work, b, _lengths[b.Index], _settings)).ToArray();
            // Direction-dependent axial demand. A slender but unloaded member
            // must not be classified as a load path solely because of slenderness.
            double Ratio(int i, double force) =>
                Math.Abs(force) / (force < 0 ? capacity[i].Compression : capacity[i].Tension);
            foreach (var b in bars) demand[b.Index] = Ratio(b.Index, intact.AxialForces[b.Index]);
            if (!_settings.IntactOnly)
            {
                _status?.Invoke("Поиск резервных путей при одиночных отказах.");
                var reference = _settings.Separate ?
                    _calls.Solve(work, -1, null, false, _token, kind: AspLoadCase.Accident) : intact;
                if (!reference.Converged) return;
                if (_settings.Separate) intact.BeforeFailure = reference;
                foreach (var lost in bars.OrderByDescending(b => demand[b.Index]))
                {
                    ReportProgress();
                    var after = _calls.Solve(work, lost.Index, intact, _settings.AllowLocalLoss, _token,
                        _settings.MaxLostNodes, _settings.FailurePullDown);
                    _pathCases++;
                    if (!_settings.AcceptsLoss(work, after)) { _pathInvalid++; continue; }
                    var removed = after.RemovedNodes.Length == 0 ? null : new HashSet<int>(after.RemovedNodes);
                    foreach (var b in bars)
                    {
                        if (!AspTrussSolver.IsActive(b, lost.Index, removed)) continue;
                        int i = b.Index;
                        double change = after.AxialForces[i] - reference.AxialForces[i];
                        transfer[i] = Math.Max(transfer[i], Ratio(i, change));
                    }
                }
                _pathLeaders = bars.Select(b => b.Index).Where(i => transfer[i] > 1e-10)
                    .OrderByDescending(i => transfer[i]).Take(5).Select(i => i + 1).ToArray();
            }
            _pathReady = true;
            _status?.Invoke("Возврат связей и проверка вариантов по сортаменту.");
            double Score(int i) => demand[i] + transfer[i];
            int Preferred(int g, Func<int, double> rank) => Enumerable.Range(0, _choices[g].Length)
                .OrderByDescending(j => _choices[g][j].Sum(rank)).First();
            var basis = seed?.Copy() ?? new Design(new int[_choices.Length], pipes);
            if (seed == null)
            {
                for (int g = 0; g < _crossChoiceCount; g++)
                    basis.Layout[g] = Preferred(g, i => demand[i]);
                // Only optional members may be pruned. Keep the strongest first.
                for (int g = _crossChoiceCount; g < _choices.Length; g++)
                    if (demand[_choices[g][0][0]] <= 1e-10) basis.Layout[g] = 1;
            }
            var repair = basis.Copy();
            for (int g = 0; g < _crossChoiceCount; g++)
            {
                int next = Preferred(g, Score);
                if (_choices[g][next].Sum(Score) > _choices[g][repair.Layout[g]].Sum(Score) + 1e-10)
                {
                    repair.Layout[g] = next;
                }
            }
            var optional = Enumerable.Range(_crossChoiceCount, _choices.Length - _crossChoiceCount)
                .OrderByDescending(g => Score(_choices[g][0][0])).ToArray();
            foreach (int g in optional)
            {
                int i = _choices[g][0][0];
                if (repair.Layout[g] != 0 && transfer[i] > demand[i] + 1e-10)
                    repair.Layout[g] = 0;
            }
            // Enumerate a bounded set by descending preference. The all-optional
            // layout remains a fallback even when a released member carries no load.
            var ranked = RankedLayouts(repair, Score).Take(24).ToArray();
            if (ranked.Length > 0) repair = ranked[0];
            _pathSwaps = Enumerable.Range(0, _crossChoiceCount).Count(g => basis.Layout[g] != repair.Layout[g]);
            _pathReturns = optional.Count(g => basis.Layout[g] != 0 && repair.Layout[g] == 0);
            var dense = repair.Copy();
            foreach (int g in optional) dense.Layout[g] = 0;
            var seen = new HashSet<string>();
            void Try(Design d)
            {
                _token.ThrowIfCancellationRequested();
                if (!seen.Add(string.Join(",", d.Layout))) return;
                var active = Layout(work, d.Layout, d.Layout.Length, false);
                if (!CanSurviveRemoval(active)) return;
                _layouts++;
                _pathTrials++;
                foreach (var b in work.Bars) b.Disabled = true;
                foreach (var b in active) b.Disabled = false;
                var trial = d.Copy();
                // A restored member may come from a group that has used up its
                // section allowance. Reuse a level section before the first solve.
                foreach (var level in active.GroupBy(b => b.Level))
                {
                    int[] items = level.Select(b => trial.Pipes[b.Index]).GroupBy(v => v)
                        .OrderByDescending(v => v.Count()).Take(_settings.TrussPipeTypesPerLevel).Select(v => v.Key).ToArray();
                    foreach (var b in level)
                        if (!items.Contains(trial.Pipes[b.Index])) trial.Pipes[b.Index] = items[0];
                }
                foreach (var b in active)
                    AspTrussOptimization.SetPipe(b, _settings, _pipes[trial.Pipes[b.Index]]);
                if (CheckCandidate(work, active)) return;
                // Re-size the actual layout. Forces on the saturated probe are
                // not valid after removing members or changing orientation.
                AspTrussOptimization.RestoreLoads(work, _settings, _external);
                var response = _calls.Solve(work, -1, null, false, _token);
                if (!response.Converged) return;
                foreach (var group in active.GroupBy(b => (b.Level, trial.Pipes[b.Index])))
                {
                    _token.ThrowIfCancellationRequested();
                    int size = 0;
                    while (size < _pipes.Length - 1 && group.Any(b =>
                        new AspTrussResistance(work, b, _lengths[b.Index], _pipes[size].Area,
                            _pipes[size].Inertia, _settings).Utilization(response.AxialForces[b.Index]) > 1))
                        size++;
                    foreach (var b in group) trial.Pipes[b.Index] = size;
                }
                for (int step = 0; ; step = Math.Min(_pipes.Length - 1, 2 * step + 1))
                {
                    foreach (var b in active)
                        AspTrussOptimization.SetPipe(b, _settings,
                            _pipes[Math.Min(_pipes.Length - 1, trial.Pipes[b.Index] + step)]);
                    if (AboveBest(work.GetMassKg()) || CheckCandidate(work, active) || step == _pipes.Length - 1) break;
                }
            }

            Try(repair);
            Try(basis);
            Try(dense);
            foreach (var candidate in ranked.Skip(1)) Try(candidate);
            // Explore competing directions and member removal, including the
            // possibility of returning a weak link missed by the force criterion.
            var focus = ReadBest(out _) ?? repair;
            var moves = Enumerable.Range(0, _choices.Length)
                .SelectMany(g => Enumerable.Range(0, _choices[g].Length).Where(j => j != focus.Layout[g])
                    .Select(j => new { Group = g, Option = j, Gain = _choices[g][j].Sum(Score) -
                        _choices[g][focus.Layout[g]].Sum(Score) }))
                .OrderByDescending(x => x.Gain).Take(64).ToArray();
            foreach (var move in moves)
            {
                var trial = focus.Copy();
                trial.Layout[move.Group] = move.Option;
                Try(trial);
            }
            ProbeLayouts(repair);
            ProbeSectionPairs(repair, false);
        }
    }
}