using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    // Shared by all four optimization methods and the result table.
    internal readonly struct AspTrussResistance
    {
        internal readonly double Tension, Compression, Slenderness;
        private readonly double _compressionLimit;

        internal AspTrussResistance(FModel model, FBar bar, double length, AspFractalSettings settings)
            : this(model, bar, length, bar.A, Math.Min(bar.Iy, bar.Iz), settings)
        {
        }

        internal AspTrussResistance(FModel model, FBar bar, double length, double area, double inertia,
            AspFractalSettings settings)
        {
            Tension = settings.TrussResistanceMPa * area;
            if (!settings.TrussCheckSp16)
            {
                Compression = Math.Min(Tension, Math.PI * Math.PI * settings.E_MPa * inertia /
                    (settings.TrussBucklingReserve * length * length));
                Slenderness = 0;
                _compressionLimit = 0;
                return;
            }

            Tension *= settings.Sp16GammaC;
            Slenderness = settings.Sp16LengthFactor * length / Math.Sqrt(inertia / area);
            double lambdaBar = Slenderness * Math.Sqrt(settings.TrussResistanceMPa / settings.E_MPa);
            Compression = Tension * Phi(lambdaBar);
            bool primary = bar.Role == FBarRole.Surface || bar.Role == FBarRole.UpperChord ||
                bar.Role == FBarRole.LowerChord || model.Nodes[bar.NodeA].Fixed != model.Nodes[bar.NodeB].Fixed;
            _compressionLimit = primary ? 180 : 210;
        }

        internal double Utilization(double force)
        {
            if (double.IsNaN(force) || double.IsInfinity(force)) return double.PositiveInfinity;
            // Численный шум около нуля не должен переключать предел гибкости
            // между сжатием и растяжением у зеркальных стержней.
            if (_compressionLimit != 0 && Math.Abs(force) <= 1e-9 * Tension) force = 0;
            if (force > 0) return Math.Max(force / Tension, Slenderness / 400.0); // Table 33, static loads.
            double ratio = -force / Compression;
            if (_compressionLimit == 0) return ratio;
            // For ratio > 1 the capacity has already failed. Clamp only to report a finite slenderness limit.
            double limit = _compressionLimit - 60 * Math.Max(0.5, Math.Min(1, ratio)); // Table 32, items 1a and 2a.
            return Math.Max(ratio, Slenderness / limit);
        }

        internal static double Phi(double lambdaBar)
        {
            if (lambdaBar < 0.6) return 1;
            double square = lambdaBar * lambdaBar;
            double delta = 9.87 * (1 - 0.03 + 0.06 * lambdaBar) + square;
            // Rationalized form of SP 16 (8), avoiding subtraction of nearly equal numbers.
            double phi = 19.74 / (delta + Math.Sqrt(delta * delta - 39.48 * square));
            return lambdaBar > 3.8 ? Math.Min(phi, 7.6 / square) : phi;
        }

        internal static bool WallExempt(double area, double inertia, AspFractalSettings settings)
        {
            double outer = Math.Sqrt(8 * inertia / area + 2 * area / Math.PI);
            double inner = Math.Sqrt(Math.Max(0, outer * outer - 4 * area / Math.PI));
            double radiusOverWall = (outer + inner) / (2 * (outer - inner));
            return radiusOverWall <= Math.PI / 2 * Math.Sqrt(settings.E_MPa / settings.TrussResistanceMPa);
        }
    }

    // Three translational DOFs per joint. Keep six output slots for existing displays and archives.
    internal static partial class AspTrussSolver
    {
        private const double PivotTolerance = 1e-10;
        internal const int LocalLossLimit = 24;

        internal static bool IsActive(FBar bar, int excluded, ISet<int> lost) =>
            !bar.Disabled && bar.Index != excluded && (lost == null || (!lost.Contains(bar.NodeA) && !lost.Contains(bar.NodeB)));

        internal static FSolverResult Solve(FModel model, int excluded, FSolverResult reference,
            bool allowLocalLoss, CancellationToken token, int maxLostNodes = LocalLossLimit, bool pullDown = false,
            AspFractalSettings settings = null, AspLoadCase kind = AspLoadCase.Strength)
        {
            var watch = Stopwatch.StartNew();
            var lost = new HashSet<int>();
            double[] release = null;
            if (pullDown && excluded >= 0 && !model.Bars[excluded].Disabled)
            {
                if (reference?.Converged != true)
                    throw new InvalidOperationException("PullDown требует усилий в исходной схеме до отказа.");
                release = AspFailureLoads.FromTruss(model, excluded, reference);
            }
            FSolverResult result;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var system = new TrussSystem(model, excluded, lost, token);
                if (system.Members.Count == 0)
                {
                    result = new FSolverResult { Message = "Не осталось работающих стержней." };
                    break;
                }
                int pivot = system.Factor(token);
                if (pivot < 0)
                {
                    result = system.Solve(reference, release, excluded, token, settings, kind);
                    break;
                }
                int node = system.MechanismNode(pivot);
                if (!allowLocalLoss || lost.Count >= maxLostNodes)
                {
                    result = new FSolverResult
                    {
                        Message = $"Геометрическая изменяемость. Узел №{node + 1} участвует в механизме."
                    };
                    break;
                }
                lost.Add(node);
            }
            result.PullDownLoads = release;
            result.RemovedNodes = lost.OrderBy(i => i).ToArray();
            result.RemovedLoadZ = lost.Sum(i => settings?.LoadZ(model.Nodes[i], kind) ?? model.Nodes[i].Fz);
            result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
            if (lost.Count > 0)
                result.Message += $" Утрачены узлы: {string.Join(", ", result.RemovedNodes.Select(i => i + 1))}." +
                    $" Снятая с ними внешняя нагрузка по Z: {result.RemovedLoadZ / 1000:F3} кН.";
            return result;
        }

        internal sealed partial class TrussSystem
        {
            private readonly FModel _model;
            private readonly ISet<int> _lost;
            private readonly int[] _map;
            private readonly int[] _ordered;
            private readonly int _band;
            private readonly double[][] _lower;
            private readonly double[] _scale;
            internal readonly List<FBar> Members;

            internal TrussSystem(FModel model, int excluded, ISet<int> lost, CancellationToken token)
            {
                _model = model;
                _lost = lost;
                Members = model.Bars.Where(b => IsActive(b, excluded, lost)).ToList();
                var neighbors = model.Nodes.Select(_ => new List<int>()).ToArray();
                int count = model.Nodes.Count;
                foreach (var bar in Members)
                {
                    if (model.Nodes[bar.NodeA].Fixed || model.Nodes[bar.NodeB].Fixed) continue;
                    neighbors[bar.NodeA].Add(bar.NodeB);
                    neighbors[bar.NodeB].Add(bar.NodeA);
                }
                // Reverse Cuthill–McKee ordering keeps factorization within a narrow band.
                var order = new List<int>();
                var seen = model.Nodes.Select(n => n.Fixed || lost.Contains(n.Index)).ToArray();
                var queue = new Queue<int>();
                foreach (int start in Enumerable.Range(0, count).OrderBy(i => neighbors[i].Count).ThenBy(i => i))
                {
                    if (seen[start]) continue;
                    seen[start] = true;
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        int node = queue.Dequeue();
                        order.Add(node);
                        foreach (int next in neighbors[node].OrderBy(i => neighbors[i].Count).ThenBy(i => i))
                        {
                            if (seen[next]) continue;
                            seen[next] = true;
                            queue.Enqueue(next);
                        }
                    }
                }
                order.Reverse();
                _ordered = order.ToArray();
                _map = Enumerable.Repeat(-1, count).ToArray();
                for (int i = 0; i < _ordered.Length; i++) _map[_ordered[i]] = i * 3;
                // Профиль Холецкого ограничен первым связанным узлом каждой строки.
                // У удалённых друг от друга узлов не резервируем общую ширину ленты.
                var first = Enumerable.Range(0, order.Count).Select(i => 3 * i).ToArray();
                foreach (var bar in Members)
                {
                    int a = _map[bar.NodeA], b = _map[bar.NodeB];
                    if (a < 0 || b < 0) continue;
                    int block = Math.Max(a, b) / 3;
                    first[block] = Math.Min(first[block], Math.Min(a, b));
                }
                int length = order.Count * 3;
                _lower = new double[length][];
                for (int i = 0; i < length; i++)
                {
                    int width = i - first[i / 3];
                    _band = Math.Max(_band, width);
                    _lower[i] = new double[width + 1];
                }
                var c = new double[6];
                var indices = new int[2];
                foreach (var bar in Members)
                {
                    token.ThrowIfCancellationRequested();
                    var delta = model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position;
                    double stiffness = bar.E * bar.A / delta.Length;
                    if (!(delta.Length > 1e-6) || !(stiffness > 0) || !AspFractalSettings.IsFinite(stiffness))
                        throw new InvalidOperationException($"Некорректная длина или EA стержня №{bar.Index + 1}.");
                    var d = delta.Normalized();
                    c[0] = -d.X; c[1] = -d.Y; c[2] = -d.Z;
                    c[3] = d.X; c[4] = d.Y; c[5] = d.Z;
                    indices[0] = _map[bar.NodeA];
                    indices[1] = _map[bar.NodeB];
                    for (int i = 0; i < 6; i++)
                    {
                        if (indices[i / 3] < 0) continue;
                        int row = indices[i / 3] + i % 3;
                        for (int j = 0; j < 6; j++)
                        {
                            if (indices[j / 3] < 0) continue;
                            int col = indices[j / 3] + j % 3;
                            if (col <= row) _lower[row][row - col] += stiffness * c[i] * c[j];
                        }
                    }
                }
                _scale = _lower.Select(row => row[0] > 0 ? Math.Sqrt(row[0]) : 1).ToArray();
                for (int i = 0; i < length; i++)
                    for (int j = 0; j < _lower[i].Length; j++) _lower[i][j] /= _scale[i] * _scale[i - j];
            }

            internal int Factor(CancellationToken token)
            {
                for (int i = 0; i < _lower.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var row = _lower[i];
                    int start = i - row.Length + 1;
                    for (int j = start; j < i; j++)
                    {
                        double sum = row[i - j];
                        var other = _lower[j];
                        int common = Math.Max(start, j - other.Length + 1);
                        for (int k = common; k < j; k++) sum -= row[i - k] * other[j - k];
                        row[i - j] = sum / other[0];
                        row[0] -= row[i - j] * row[i - j];
                    }
                    if (!(row[0] > PivotTolerance)) return i;
                    row[0] = Math.Sqrt(row[0]);
                }
                return -1;
            }

            internal int MechanismNode(int pivot)
            {
                // Back-substitute the zero-pivot mode and take its largest physical translation.
                var mode = new double[pivot + 1];
                mode[pivot] = 1;
                BackSubstitute(mode, pivot - 1);
                var magnitudes = new double[_ordered.Length];
                for (int i = 0; i <= pivot; i++)
                    magnitudes[i / 3] += Math.Pow(mode[i] / _scale[i], 2);
                int best = pivot / 3;
                for (int i = 0; i < magnitudes.Length; i++)
                    if (magnitudes[i] > magnitudes[best]) best = i;
                return _ordered[best];
            }

            private void BackSubstitute(double[] values, int start)
            {
                for (int i = start; i >= 0; i--)
                {
                    double sum = values[i];
                    for (int j = i + 1; j < Math.Min(values.Length, i + _band + 1); j++)
                        if (j - i < _lower[j].Length) sum -= _lower[j][j - i] * values[j];
                    values[i] = sum / _lower[i][0];
                }
            }

            internal FSolverResult Solve(FSolverResult reference, double[] release, int excluded, CancellationToken token,
                AspFractalSettings settings, AspLoadCase kind)
            {
                double[] loads = _model.GetLoadVector();
                settings?.Combine(_model, loads, kind);
                if (release != null) AspFailureLoads.Add(loads, _model.Bars[excluded], release);
                double[] initial = reference?.U;
                var result = new FSolverResult
                {
                    U = new double[loads.Length], AxialForces = new double[_model.Bars.Count],
                    BendingMoments = new double[_model.Bars.Count], Iterations = 1,
                    Message = "Равновесие проверено разложением Холецкого."
                };
                // Solve for the increment from u0 under the selected scenario's full load vector.
                var correction = initial == null ? null : InternalForces(initial, null);
                var rhs = new double[_lower.Length];
                for (int i = 0; i < rhs.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int d = _ordered[i / 3] * 6 + i % 3;
                    double sum = (loads[d] - (correction == null ? 0 : correction[d])) / _scale[i];
                    for (int j = 1; j < _lower[i].Length; j++) sum -= _lower[i][j] * rhs[i - j];
                    rhs[i] = sum / _lower[i][0];
                }
                BackSubstitute(rhs, rhs.Length - 1);
                for (int i = 0; i < rhs.Length; i++)
                {
                    int d = _ordered[i / 3] * 6 + i % 3;
                    result.U[d] = rhs[i] / _scale[i] + (initial == null ? 0 : initial[d]);
                }
                double[] balanced = InternalForces(result.U, result.AxialForces);
                double freeError = 0, loadMagnitude = 0;
                foreach (var node in _model.Nodes)
                {
                    if (_lost.Contains(node.Index)) continue;
                    int d = node.Index * 6;
                    double ux = result.U[d], uy = result.U[d + 1], uz = result.U[d + 2];
                    result.MaxTranslation = Math.Max(result.MaxTranslation, Math.Sqrt(ux * ux + uy * uy + uz * uz));
                    result.MaxVerticalDisplacement = Math.Max(result.MaxVerticalDisplacement, Math.Abs(uz));
                    var error = new FVec3(balanced[d] - loads[d], balanced[d + 1] - loads[d + 1], balanced[d + 2] - loads[d + 2]);
                    result.TotalAppliedLoadZ += loads[d + 2];
                    loadMagnitude += new FVec3(loads[d], loads[d + 1], loads[d + 2]).Length;
                    if (!node.Fixed) freeError = Math.Max(freeError, error.Length);
                    else
                    {
                        result.MaxReaction = Math.Max(result.MaxReaction, error.Length);
                        result.TotalReactionZ += error.Z;
                    }
                }
                result.MaxAxialForce = result.AxialForces.Max(n => Math.Abs(n));
                result.VerticalEquilibriumError = Math.Abs(result.TotalAppliedLoadZ + result.TotalReactionZ);
                result.Residual = freeError / Math.Max(1, loadMagnitude);
                result.Converged = result.Residual <= 1e-7 && AspFractalSettings.IsFinite(result.MaxTranslation) &&
                    AspFractalSettings.IsFinite(result.MaxAxialForce);
                if (!result.Converged) result.Message = "Невязка или численная погрешность решения недопустима.";
                return result;
            }

            private double[] InternalForces(double[] u, double[] axial)
            {
                var forces = new double[u.Length];
                foreach (var bar in Members)
                {
                    int a = bar.NodeA * 6, b = bar.NodeB * 6;
                    var delta = _model.Nodes[bar.NodeB].Position - _model.Nodes[bar.NodeA].Position;
                    var direction = delta.Normalized();
                    var shift = new FVec3(u[b] - u[a], u[b + 1] - u[a + 1], u[b + 2] - u[a + 2]);
                    double force = bar.E * bar.A / delta.Length * shift.Dot(direction);
                    if (axial != null) axial[bar.Index] = force;
                    forces[a] -= force * direction.X;
                    forces[a + 1] -= force * direction.Y;
                    forces[a + 2] -= force * direction.Z;
                    forces[b] += force * direction.X;
                    forces[b + 1] += force * direction.Y;
                    forces[b + 2] += force * direction.Z;
                }
                return forces;
            }
        }
    }
}
