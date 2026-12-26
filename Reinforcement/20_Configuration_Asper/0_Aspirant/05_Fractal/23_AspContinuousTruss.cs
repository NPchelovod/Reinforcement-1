using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        private const double MinimumParticipation = 0.015;
        private int _continuousSteps;
        private long _continuousEvaluations;
        private double _roundedMass = double.PositiveInfinity;

        private void SearchContinuous(FractalStart start)
        {
            _settings.GetSection(out double baseArea, out double baseInertia, out _, out _);
            int[] groupByBar = ContinuousSectionGroups(out int groupCount);
            if (groupCount == 0) return;
            int[] offsets = new int[_choices.Length];
            int variables = groupCount;
            var belongsToChoice = new bool[_model.Bars.Count];
            for (int g = 0; g < _choices.Length; g++)
            {
                offsets[g] = variables;
                variables += _choices[g].Length - 1;
                foreach (var branch in _choices[g])
                    foreach (int index in branch) belongsToChoice[index] = true;
            }

            var point = new double[variables];
            for (int i = 0; i < groupCount; i++) point[i] = AreaCoordinate(1);
            if (start != null && !ThinStart)
            {
                foreach (var cluster in start.Model.Bars.Where(b => !b.Disabled).GroupBy(b => groupByBar[b.Index]))
                    point[cluster.Key] = AreaCoordinate(cluster.Average(b => b.A) / baseArea);
            }
            for (int g = 0; g < _choices.Length; g++)
            {
                if (start == null)
                {
                    if (g >= _crossChoiceCount) point[offsets[g]] = 3;
                    else if (g % _choices[g].Length != _choices[g].Length - 1)
                        point[offsets[g] + g % _choices[g].Length] = 0.15;
                    continue;
                }

                int preferred = start.Choices[g];
                double bias = _settings.FractalStartKind == AspFractalStartKind.Hierarchy ? 0.65 : 2.4;
                int last = _choices[g].Length - 1;
                for (int j = 0; j < last; j++)
                    point[offsets[g] + j] = (j == preferred ? bias : 0) - (last == preferred ? bias : 0);
            }

            // При старте с тонкими стержнями масштабируем каждую исходную трубу
            // относительно её собственного A, I и начальной доли участия.
            double[] Participation(double[] x, out double mixed)
            {
                var weights = new double[belongsToChoice.Length];
                for (int i = 0; i < weights.Length; i++) weights[i] = belongsToChoice[i] ? MinimumParticipation : 1;
                mixed = 0;
                for (int g = 0; g < _choices.Length; g++)
                {
                    var p = ChoiceWeights(x, offsets[g], _choices[g].Length);
                    for (int option = 0; option < p.Length; option++)
                    {
                        mixed += p[option] * (1 - p[option]);
                        foreach (int index in _choices[g][option])
                            weights[index] += (1 - MinimumParticipation) * p[option];
                    }
                }
                return weights;
            }
            var initialWeights = ThinStart ? Participation(point, out _) : null;
            using (var phase = CancellationTokenSource.CreateLinkedTokenSource(_token))
            {
                if (_settings.ExhaustiveSeconds > 0)
                    phase.CancelAfter(TimeSpan.FromSeconds(Math.Max(0.1, 0.52 * _settings.ExhaustiveSeconds -
                        _watch.Elapsed.TotalSeconds)));
                var token = phase.Token;
                var working = Copy(_model);
                double normalization = Math.Max(1, _model.GetMassKg());
                try
                {
                    double[] penalties = { 12, 100, 600 };
                    for (int stage = 0; stage < penalties.Length; stage++)
                    {
                        _status?.Invoke(Dimension() + $"\nНепрерывный этап L-BFGS {stage + 1} из {penalties.Length}.");
                        double penalty = penalties[stage];
                        double mixture = 0.02 + stage * 0.09;
                        AspLimitedMemoryBfgs.Minimize(point, x => Evaluate(x, working, penalty, mixture),
                            x => Gradient(x, penalty, mixture), 14, token, value =>
                            {
                                _continuousSteps++;
                                if (_continuousSteps % 5 == 0)
                                    _status?.Invoke($"Непрерывный этап L-BFGS. Шаг {_continuousSteps}, функция {value:F4}.");
                            });
                    }
                }
                catch (OperationCanceledException) when (phase.IsCancellationRequested && !_token.IsCancellationRequested) { }

                double Evaluate(double[] x, FModel model, double penalty, double mixture)
                {
                    // Оставляем часть бюджета на округление и проверку реальных труб.
                    if (_settings.SolveLimit > 0 && _calls.Count >= 0.52 * _settings.SolveLimit)
                        phase.Cancel();
                    token.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref _continuousEvaluations);
                    var weights = Participation(x, out double mixed);
                    foreach (var bar in model.Bars)
                    {
                        if (bar.Disabled) continue;
                        double factor = AreaFactor(x[groupByBar[bar.Index]]);
                        double w = weights[bar.Index];
                        if (ThinStart)
                        {
                            var seed = start.Model.Bars[bar.Index];
                            w /= initialWeights[bar.Index];
                            AspTrussOptimization.SetPipe(bar, _settings,
                                (w * seed.A * factor, w * seed.Iy * factor * factor));
                        }
                        else AspTrussOptimization.SetPipe(bar, _settings,
                            (w * baseArea * factor, w * baseInertia * factor * factor));
                    }
                    AspTrussOptimization.RestoreLoads(model, _settings, _external);
                    var solution = _calls.Solve(model, -1, null, false, token);
                    if (!solution.Converged) return 1e12;

                    var service = _settings.Separate ? _calls.Solve(model, -1, null, false, token,
                        kind: AspLoadCase.Service) : solution;
                    if (!service.Converged) return 1e12;
                    double loss = 0;
                    double limit2 = _settings.TrussDisplacementMm * _settings.TrussDisplacementMm;
                    foreach (var n in model.Nodes)
                    {
                        if (n.Fixed) continue;
                        int i = 6 * n.Index;
                        double x1 = _settings.Separate ? 0 : solution.U[i], x2 = _settings.Separate ? 0 : solution.U[i + 1];
                        double x3 = service.U[i + 2];
                        loss += SmoothPenalty((x1 * x1 + x2 * x2 + x3 * x3) / limit2 - 1);
                    }
                    foreach (var b in model.Bars)
                    {
                        if (b.Disabled) continue;
                        double force = solution.AxialForces[b.Index];
                        if (_settings.TrussCheckSp16)
                        {
                            var resistance = new AspTrussResistance(model, b, _lengths[b.Index], _settings);
                            loss += weights[b.Index] * SmoothPenalty(resistance.Utilization(force) - 1);
                            continue;
                        }
                        double axial = b.A * _settings.TrussResistanceMPa;
                        double euler = Math.PI * Math.PI * _settings.E_MPa * b.Iy /
                            (_settings.TrussBucklingReserve * _lengths[b.Index] * _lengths[b.Index]);
                        loss += weights[b.Index] *
                            (SmoothPenalty(force / axial - 1) + SmoothPenalty(-force / axial - 1) +
                             SmoothPenalty(-force / euler - 1));
                    }
                    return model.GetMassKg() / normalization + penalty * loss +
                        mixture * mixed / Math.Max(1, _choices.Length);
                }

                double[] Gradient(double[] x, double penalty, double mixture)
                {
                    var derivative = new double[x.Length];
                    var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = token };
                    Parallel.For(0, x.Length, options, () => (Model: Copy(_model), Point: (double[])x.Clone()), (index, loop, local) =>
                    {
                        double center = x[index];
                        double step = 1e-4 * Math.Max(1, Math.Abs(center));
                        local.Point[index] = center + step;
                        double high = Evaluate(local.Point, local.Model, penalty, mixture);
                        local.Point[index] = center - step;
                        double low = Evaluate(local.Point, local.Model, penalty, mixture);
                        local.Point[index] = center;
                        derivative[index] = (high - low) / (2 * step);
                        return local;
                    }, _ => { });
                    return derivative;
                }
            }

            _token.ThrowIfCancellationRequested();
            _status?.Invoke($"Непрерывный этап завершён. Шагов L-BFGS: {_continuousSteps}. Подбор реальных труб и проверка.");
            double massBeforeRounding = _bestMass;
            RoundContinuous(point, offsets, groupCount, groupByBar, baseArea, baseInertia, ThinStart ? start.Model : null);
            if (_bestMass < massBeforeRounding) _roundedMass = _bestMass;
            if (_best == null) ProbeLayouts(null);
            SearchNeighborhood(Encode(_bestModel));
        }

        private int[] ContinuousSectionGroups(out int count)
        {
            var keys = new int[_model.Bars.Count];
            count = 0;
            foreach (var level in _model.Bars.Where(b => !b.Disabled).GroupBy(b => b.Level))
            {
                var roles = level.GroupBy(b => b.Role).OrderBy(g => g.Key).ToArray();
                int first = count;
                count += Math.Min(roles.Length, _settings.TrussPipeTypesPerLevel);
                for (int i = 0; i < roles.Length; i++)
                    foreach (var b in roles[i])
                        keys[b.Index] = first + Math.Min(i, _settings.TrussPipeTypesPerLevel - 1);
            }
            return keys;
        }

        private void RoundContinuous(double[] point, int[] offsets, int groupCount, int[] groupByBar,
            double baseArea, double baseInertia, FModel thin)
        {
            var working = Copy(_model);
            var random = new Random(721);
            var weights = _choices.Select((branches, i) => ChoiceWeights(point, offsets[i], branches.Length)).ToArray();
            var order = weights.Select(p => Enumerable.Range(0, p.Length).OrderByDescending(i => p[i]).ToArray()).ToArray();
            double[] correction = { 0.85, 1, 1.12, 1.30, 1.55, 2, 3, 5, 8 };
            var candidatePipes = correction.Select(scale => Enumerable.Range(0, thin == null ? groupCount : thin.Bars.Count).Select(i =>
            {
                double f = AreaFactor(point[thin == null ? i : groupByBar[i]]) * scale;
                return thin == null ? RoundPipe(baseArea * f, baseInertia * f * f)
                    : RoundPipe(thin.Bars[i].A * f, thin.Bars[i].Iy * f * f);
            }).ToArray()).ToArray();

            for (int attempt = 0; attempt < (_choices.Length == 0 ? 1 : 64); attempt++)
            {
                _token.ThrowIfCancellationRequested();
                int[] layout = order.Select(g => g[0]).ToArray();
                if (attempt > 0)
                {
                    for (int g = 0; g < layout.Length; g++)
                    {
                        if (random.Next(100) >= (attempt < 16 ? 18 : 55)) continue;
                        // A uniform component permits alternatives to a sharply polarized relaxation.
                        double draw = random.NextDouble();
                        for (int i = 0; i < weights[g].Length; i++)
                        {
                            draw -= 0.8 * weights[g][i] + 0.2 / weights[g].Length;
                            if (draw > 0 && i < weights[g].Length - 1) continue;
                            layout[g] = i;
                            break;
                        }
                    }
                }
                if (!CompleteProbe(layout, random, false)) continue;
                var active = Layout(working, layout, layout.Length, false);
                if (!CanSurviveRemoval(active)) continue;
                Interlocked.Increment(ref _layouts);
                foreach (var b in working.Bars) b.Disabled = true;
                foreach (var b in active) b.Disabled = false;
                foreach (var pipes in candidatePipes)
                {
                    _token.ThrowIfCancellationRequested();
                    if (thin != null)
                    {
                        // Сохраняем ограничение K даже после возврата исключённых стержней.
                        foreach (var level in active.GroupBy(b => b.Level))
                        {
                            var allowed = level.Select(b => pipes[b.Index]).Distinct().OrderByDescending(i => i)
                                .Take(_settings.TrussPipeTypesPerLevel).ToArray();
                            foreach (var bar in level)
                            {
                                int chosen = allowed.Last(i => i >= pipes[bar.Index]);
                                AspTrussOptimization.SetPipe(bar, _settings, _pipes[chosen]);
                            }
                        }
                    }
                    else foreach (var b in active)
                        AspTrussOptimization.SetPipe(b, _settings, _pipes[pipes[groupByBar[b.Index]]]);
                    if (CheckCandidate(working, active)) break;
                }
            }
        }

        private int RoundPipe(double area, double inertia)
        {
            for (int i = 0; i < _pipes.Length; i++)
                if (_pipes[i].Area >= area && _pipes[i].Inertia >= inertia) return i;

            int best = 0;
            double coverage = 0;
            for (int i = 0; i < _pipes.Length; i++)
            {
                double score = Math.Min(_pipes[i].Area / area, _pipes[i].Inertia / inertia);
                if (score <= coverage) continue;
                coverage = score;
                best = i;
            }
            return best;
        }

        private static double AreaFactor(double coordinate) => 0.04 + 15.96 / (1 + Math.Exp(-coordinate));

        private static double AreaCoordinate(double factor)
        {
            double fraction = Math.Max(1e-4, Math.Min(1 - 1e-4, (factor - 0.04) / 15.96));
            return Math.Log(fraction / (1 - fraction));
        }

        private static double[] ChoiceWeights(double[] point, int offset, int count)
        {
            var values = new double[count];
            double max = 0;
            for (int i = 0; i < count - 1; i++) max = Math.Max(max, values[i] = point[offset + i]);
            double sum = 0;
            for (int i = 0; i < values.Length; i++) sum += values[i] = Math.Exp(values[i] - max);
            for (int i = 0; i < values.Length; i++) values[i] /= sum;
            return values;
        }

        private static double SmoothPenalty(double excess)
        {
            double positive = 0.5 * (excess + Math.Sqrt(excess * excess + 1e-6));
            return positive * positive;
        }
    }
}

