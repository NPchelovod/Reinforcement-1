using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal static partial class AspTrussSolver
    {
        internal sealed partial class TrussSystem
        {
            // K is symmetric. Reuse the intact Cholesky factor, permutation and scaling.
            // The adjoint RHS is dJ/du, so no load combinations or self-weight are applied here.
            internal double[] SolveAdjoint(double[] rhs, CancellationToken token)
            {
                var y = new double[_lower.Length];
                for (int i = 0; i < y.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int d = 6 * _ordered[i / 3] + i % 3;
                    double sum = rhs[d] / _scale[i];
                    for (int j = 1; j < _lower[i].Length; j++) sum -= _lower[i][j] * y[i - j];
                    y[i] = sum / _lower[i][0];
                }
                BackSubstitute(y, y.Length - 1);
                var lambda = new double[rhs.Length];
                for (int i = 0; i < y.Length; i++)
                    lambda[6 * _ordered[i / 3] + i % 3] = y[i] / _scale[i];

                var check = InternalForces(lambda, null);
                double error = 0, magnitude = 0;
                foreach (int node in _ordered)
                    for (int d = 6 * node; d < 6 * node + 3; d++)
                    {
                        magnitude = Math.Max(magnitude, Math.Abs(rhs[d]));
                        error = Math.Max(error, Math.Abs(check[d] - rhs[d]));
                    }
                return AspFractalSettings.IsFinite(error) && error <= 1e-7 * Math.Max(1, magnitude) ? lambda : null;
            }
        }
    }

    internal sealed partial class AspDiscreteTrussSearch
    {
        internal static AspTrussRun RunAdjoint(FModel model, AspFractalSettings settings,
            Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.Adjoint).Solve(token);
        }

        private int _adjointVariables, _factorizations, _forwardCalls, _adjointCalls;
        private bool _badAdjoint, _adjointFallback;

        private string AdjointSummary() =>
            $"Сопряжённый метод. Переменных {_adjointVariables}, разложений {_factorizations}, " +
            $"прямых правых частей {_forwardCalls}, сопряжённых {_adjointCalls}." +
            (_badAdjoint ? " Невязка сопряжённой системы недопустима. Непрерывный этап остановлен." : "") +
            (_adjointFallback ? " После округления нет допустимой схемы. Запущен поиск дискретного старта." : "");

        private void SearchAdjoint(FractalStart start)
        {
            var problem = new AdjointProblem(this, start);
            if (problem.Groups == 0) return;
            var point = problem.Point;
            _adjointVariables = point.Length;
            using (var phase = CancellationTokenSource.CreateLinkedTokenSource(_token))
            {
                if (_settings.ExhaustiveSeconds > 0)
                    phase.CancelAfter(TimeSpan.FromSeconds(Math.Max(0.1,
                        0.52 * _settings.ExhaustiveSeconds - _watch.Elapsed.TotalSeconds)));
                try
                {
                    double[] penalties = { 12, 100, 600 };
                    for (int stage = 0; stage < penalties.Length; stage++)
                    {
                        _status?.Invoke(Dimension() + $"\nL-BFGS с сопряжёнными переменными. Этап {stage + 1} из 3.");
                        problem.Penalty = penalties[stage];
                        problem.Mixture = 0.02 + stage * 0.09;
                        AspLimitedMemoryBfgs.Minimize(point, x => problem.Evaluate(x, phase),
                            x => problem.Gradient(x, phase), 14, phase.Token, value =>
                            {
                                _continuousSteps++;
                                if (_continuousSteps % 5 == 0)
                                    _status?.Invoke($"Сопряжённый L-BFGS. Шаг {_continuousSteps}, функция {value:F4}.");
                            });
                    }
                }
                catch (OperationCanceledException) when (phase.IsCancellationRequested && !_token.IsCancellationRequested) { }
            }
            _token.ThrowIfCancellationRequested();
            _status?.Invoke($"Шагов L-BFGS: {_continuousSteps}. Подбор реальных труб и проверка.");
            double before = _bestMass;
            RoundContinuous(point, problem.Offsets, problem.Groups, problem.ByBar,
                problem.BaseArea, problem.BaseInertia, problem.Thin);
            if (_bestMass < before) _roundedMass = _bestMass;
            if (_best == null)
            {
                _adjointFallback = true;
                ProbeLayouts(null);
            }
            SearchNeighborhood(Encode(_bestModel));
        }

        // Same change of variables and objective as SearchContinuous. Only accepted line
        // search points require a backward solve. Rejected trial points need forward solves only.
        private sealed class AdjointProblem
        {
            private readonly AspDiscreteTrussSearch _search;
            private readonly AspFractalSettings _s;
            private readonly FModel _work;
            private readonly double _normalization;
            private readonly double[] _minimum, _initial;
            private readonly double[][] _probabilities;
            private double[] _weights, _lastPoint;
            private AspTrussSolver.TrussSystem _system;
            private FSolverResult _strength, _service;
            internal readonly int[] Offsets, ByBar;
            internal readonly int Groups;
            internal readonly double BaseArea, BaseInertia;
            internal readonly double[] Point;
            internal readonly FModel Thin;
            internal double Penalty, Mixture;

            internal AdjointProblem(AspDiscreteTrussSearch search, FractalStart start)
            {
                _search = search;
                _s = search._settings;
                _work = Copy(search._model);
                Thin = search.ThinStart ? start.Model : null;
                _normalization = Math.Max(1, _work.GetMassKg());
                _s.GetSection(out BaseArea, out BaseInertia, out _, out _);
                ByBar = search.ContinuousSectionGroups(out Groups);
                var choices = search._choices;
                Offsets = new int[choices.Length];
                _probabilities = new double[choices.Length][];
                _minimum = Enumerable.Repeat(1.0, _work.Bars.Count).ToArray();
                int size = Groups;
                for (int g = 0; g < choices.Length; g++)
                {
                    Offsets[g] = size;
                    size += choices[g].Length - 1;
                    foreach (var option in choices[g])
                        foreach (int i in option) _minimum[i] = MinimumParticipation;
                }

                Point = new double[size];
                for (int i = 0; i < Groups; i++) Point[i] = AreaCoordinate(1);
                if (start != null && Thin == null)
                    foreach (var cluster in start.Model.Bars.Where(b => !b.Disabled).GroupBy(b => ByBar[b.Index]))
                        Point[cluster.Key] = AreaCoordinate(cluster.Average(b => b.A) / BaseArea);
                for (int g = 0; g < choices.Length; g++)
                {
                    int last = choices[g].Length - 1;
                    if (start == null)
                    {
                        int j = g % choices[g].Length;
                        if (g >= search._crossChoiceCount) Point[Offsets[g]] = 3;
                        else if (j != last) Point[Offsets[g] + j] = 0.15;
                        continue;
                    }
                    int preferred = start.Choices[g];
                    double bias = _s.FractalStartKind == AspFractalStartKind.Hierarchy ? 0.65 : 2.4;
                    for (int j = 0; j < last; j++)
                        Point[Offsets[g] + j] = (j == preferred ? bias : 0) - (last == preferred ? bias : 0);
                }
                if (Thin != null) _initial = Participation(Point, out _);
            }

            private double[] Participation(double[] x, out double mixed)
            {
                var weights = (double[])_minimum.Clone();
                mixed = 0;
                for (int g = 0; g < Offsets.Length; g++)
                {
                    var options = _search._choices[g];
                    var p = _probabilities[g] = ChoiceWeights(x, Offsets[g], options.Length);
                    for (int j = 0; j < p.Length; j++)
                    {
                        mixed += p[j] * (1 - p[j]);
                        foreach (int i in options[j]) weights[i] += (1 - MinimumParticipation) * p[j];
                    }
                }
                return weights;
            }

            private void Charge(CancellationTokenSource phase, bool backward)
            {
                if (_s.SolveLimit > 0 && _search._calls.Count >= 0.52 * _s.SolveLimit) phase.Cancel();
                _search._calls.Reserve(phase.Token);
                if (backward) _search._adjointCalls++;
                else _search._forwardCalls++;
            }

            internal double Evaluate(double[] x, CancellationTokenSource phase)
            {
                Charge(phase, false);
                var token = phase.Token;
                _search._continuousEvaluations++;
                _lastPoint = null;
                _weights = Participation(x, out double mixed);
                foreach (var b in _work.Bars)
                {
                    if (b.Disabled) continue;
                    int i = b.Index;
                    double f = AreaFactor(x[ByBar[i]]);
                    double w = _weights[i] / (_initial?[i] ?? 1);
                    var seed = Thin?.Bars[i];
                    AspTrussOptimization.SetPipe(b, _s,
                        (w * (seed?.A ?? BaseArea) * f, w * (seed?.Iy ?? BaseInertia) * f * f));
                }
                AspTrussOptimization.RestoreLoads(_work, _s, _search._external);
                _system = new AspTrussSolver.TrussSystem(_work, -1, new HashSet<int>(), token);
                _search._factorizations++;
                if (_system.Members.Count == 0 || _system.Factor(token) >= 0) return 1e12;
                _strength = _system.Solve(null, null, -1, token, _s, AspLoadCase.Strength);
                if (!_strength.Converged) return 1e12;
                _service = _strength;
                if (_s.Separate)
                {
                    Charge(phase, false);
                    _service = _system.Solve(null, null, -1, token, _s, AspLoadCase.Service);
                    if (!_service.Converged) return 1e12;
                }

                double loss = Displacements(null);
                foreach (var b in _system.Members)
                    loss += _weights[b.Index] * MemberPenalty(b).Value;
                double value = _work.GetMassKg() / _normalization + Penalty * loss +
                    Mixture * mixed / Math.Max(1, Offsets.Length);
                if (!AspFractalSettings.IsFinite(value)) return 1e12;
                _lastPoint = (double[])x.Clone();
                return value;
            }

            private double Displacements(double[] rhs)
            {
                double limit2 = _s.TrussDisplacementMm * _s.TrussDisplacementMm;
                double loss = 0;
                foreach (var n in _work.Nodes)
                {
                    if (n.Fixed) continue;
                    int d = 6 * n.Index;
                    double a = _s.Separate ? 0 : _strength.U[d], b = _s.Separate ? 0 : _strength.U[d + 1];
                    double c = _service.U[d + 2];
                    double excess = (a * a + b * b + c * c) / limit2 - 1;
                    loss += SmoothPenalty(excess);
                    if (rhs == null) continue;
                    double slope = 2 * Penalty * PenaltySlope(excess) / limit2;
                    rhs[d] += slope * a;
                    rhs[d + 1] += slope * b;
                    rhs[d + 2] += slope * c;
                }
                return loss;
            }

            private MemberLoss MemberPenalty(FBar b) => MemberLoss.Compute(_work, b, _search._lengths[b.Index],
                _strength.AxialForces[b.Index], _s);

            internal double[] Gradient(double[] x, CancellationTokenSource phase)
            {
                // L-BFGS copies the accepted point from the last trial before asking for its gradient.
                var result = new double[x.Length];
                if (_lastPoint == null) return result;
                if (!_lastPoint.SequenceEqual(x)) throw new InvalidOperationException("Точка расчёта градиента изменилась.");
                var forceRhs = new double[_work.DofCount];
                var serviceRhs = _s.Separate ? new double[forceRhs.Length] : forceRhs;
                Displacements(serviceRhs);
                var area = new double[_weights.Length];
                var inertia = new double[_weights.Length];
                var participation = new double[_weights.Length];

                foreach (var b in _system.Members)
                {
                    phase.Token.ThrowIfCancellationRequested();
                    int i = b.Index;
                    double length = _search._lengths[i];
                    var loss = MemberPenalty(b);
                    double multiplier = Penalty * _weights[i];
                    double dn = multiplier * loss.Force;
                    // Direct terms at fixed u. N = EA/L times the extension.
                    area[i] = b.MassPerMm * length / _normalization +
                        multiplier * loss.LogArea + dn * _strength.AxialForces[i];
                    inertia[i] = multiplier * loss.LogInertia;
                    participation[i] = Penalty * loss.Value;
                    var vector = Direction(b) * (dn * b.E * b.A / length);
                    Add(forceRhs, b.NodeA, -1 * vector);
                    Add(forceRhs, b.NodeB, vector);
                }

                // K^T lambda = dJ/du. Accumulate lambda^T (df - dK u) per load case.
                if (!Backward(forceRhs, _strength, _s.Separate ? _s.SteelWeightGamma : 1) ||
                    (_s.Separate && !Backward(serviceRhs, _service, 1)))
                {
                    _search._badAdjoint = true;
                    phase.Cancel();
                    phase.Token.ThrowIfCancellationRequested();
                }
                foreach (var b in _system.Members)
                {
                    int i = b.Index, group = ByBar[i];
                    double f = AreaFactor(x[group]);
                    double logSlope = (f - 0.04) * (16 - f) / (15.96 * f);
                    // A proportional to w*f, I proportional to w*f^2, also for thin starts.
                    result[group] += logSlope * (area[i] + 2 * inertia[i]);
                    participation[i] += (area[i] + inertia[i]) / _weights[i];
                }
                for (int g = 0; g < Offsets.Length; g++)
                {
                    var p = _probabilities[g];
                    var slope = new double[p.Length];
                    double average = 0;
                    for (int j = 0; j < p.Length; j++)
                    {
                        slope[j] = Mixture * (1 - 2 * p[j]) / Offsets.Length;
                        foreach (int i in _search._choices[g][j])
                            slope[j] += (1 - MinimumParticipation) * participation[i];
                        average += p[j] * slope[j];
                    }
                    // Last logit is fixed at zero, but contributes to the softmax mean.
                    for (int j = 0; j < p.Length - 1; j++)
                        result[Offsets[g] + j] = p[j] * (slope[j] - average);
                }
                return result;

                bool Backward(double[] rhs, FSolverResult solution, double weightFactor)
                {
                    Charge(phase, true);
                    var lambda = _system.SolveAdjoint(rhs, phase.Token);
                    if (lambda == null) return false;
                    foreach (var b in _system.Members)
                    {
                        int i = b.Index, a = b.NodeA * 6, c = b.NodeB * 6;
                        var jump = new FVec3(lambda[c] - lambda[a], lambda[c + 1] - lambda[a + 1],
                            lambda[c + 2] - lambda[a + 2]);
                        area[i] -= solution.AxialForces[i] * Direction(b).Dot(jump);
                        if (_s.IncludeSelfWeight)
                            area[i] -= (lambda[a + 2] + lambda[c + 2]) * weightFactor *
                                b.MassPerMm * _search._lengths[i] * 9.80665 / 2;
                    }
                    return true;
                }
            }

            private FVec3 Direction(FBar b) =>
                (_work.Nodes[b.NodeB].Position - _work.Nodes[b.NodeA].Position).Normalized();

            private static void Add(double[] rhs, int node, FVec3 v)
            {
                rhs[6 * node] += v.X;
                rhs[6 * node + 1] += v.Y;
                rhs[6 * node + 2] += v.Z;
            }
        }

        private static double PenaltySlope(double excess) =>
            2 * SmoothPenalty(excess) / Math.Sqrt(excess * excess + 1e-6);

        // Partial derivatives with N, log(A), log(I) treated as independent variables.
        private struct MemberLoss
        {
            internal double Value, Force, LogArea, LogInertia;

            private void Accumulate(double utilization, double dn, double da, double di)
            {
                double slope = PenaltySlope(utilization - 1);
                Value += SmoothPenalty(utilization - 1);
                Force += slope * dn;
                LogArea += slope * da;
                LogInertia += slope * di;
            }

            internal static MemberLoss Compute(FModel model, FBar bar, double length, double n, AspFractalSettings s)
            {
                var loss = new MemberLoss();
                if (!s.TrussCheckSp16)
                {
                    double axial = bar.A * s.TrussResistanceMPa;
                    double euler = Math.PI * Math.PI * s.E_MPa * bar.Iy / (s.TrussBucklingReserve * length * length);
                    loss.Accumulate(n / axial, 1 / axial, -n / axial, 0);
                    loss.Accumulate(-n / axial, -1 / axial, n / axial, 0);
                    loss.Accumulate(-n / euler, -1 / euler, 0, n / euler);
                    return loss;
                }
                var r = new AspTrussResistance(model, bar, length, s);
                double eta = r.Utilization(n);
                if (Math.Abs(n) <= 1e-9 * r.Tension) n = 0;
                if (n > 0)
                {
                    if (n / r.Tension >= eta) loss.Accumulate(eta, 1 / r.Tension, -eta, 0);
                    else loss.Accumulate(eta, 0, eta / 2, -eta / 2);
                    return loss;
                }

                double ratio = -n / r.Compression;
                double lambda = r.Slenderness * Math.Sqrt(s.TrussResistanceMPa / s.E_MPa);
                double slopePhi = LogPhiSlope(lambda);
                double dn = -1 / r.Compression;
                double da = -ratio * (1 + slopePhi / 2);
                double di = ratio * slopePhi / 2;
                if (ratio >= eta) loss.Accumulate(eta, dn, da, di);
                else
                {
                    // Slenderness / (limit - 60*clamp(ratio,0.5,1)).
                    double factor = ratio > 0.5 && ratio < 1 ? 60 * eta * eta / r.Slenderness : 0;
                    loss.Accumulate(eta, factor * dn, eta / 2 + factor * da, -eta / 2 + factor * di);
                }
                return loss;
            }

            // d log(phi) / d log(lambda) on the active branch of AspTrussResistance.Phi.
            private static double LogPhiSlope(double x)
            {
                if (x < 0.6) return 0;
                double square = x * x;
                double delta = 9.87 * (0.97 + 0.06 * x) + square;
                double root = Math.Sqrt(delta * delta - 39.48 * square);
                if (x > 3.8 && 7.6 / square <= 19.74 / (delta + root)) return -2;
                double d = 9.87 * 0.06 + 2 * x;
                return -x * (d + (delta * d - 39.48 * x) / root) / (delta + root);
            }
        }
    }
}
