// AUDIT 2026-12-19. Линейный квазистатический решатель; это не нормативная проверка
// прогрессирующего обрушения. В FSolverResult не хватает полного вектора усилий,
// проверок СП 16 и K_s. См. 05_Fractal/AUDIT.md, P0.1–P0.4.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    /// <summary>Результаты расчёта фрактальной схемы.</summary>
    public sealed class FSolverResult
    {
        [NonSerialized] internal FSolverResult Service;
        [NonSerialized] internal FSolverResult BeforeFailure;
        public double[] U;              // перемещения по всем степеням свободы, мм
        public int Iterations;
        public double Residual;
        public double MaxTranslation;   // мм
        public double MaxVerticalDisplacement; // мм
        public double TotalAppliedLoadZ; // Н, со знаком
        public double VerticalEquilibriumError; // Н
        public double MaxReaction;      // Н
        public double TotalReactionZ;   // Н
        // AUDIT: это только максимальный результирующий момент. Для СП 16 нужны
        // раздельные My/Mz/Qy/Qz/Mx по концам; добавить EndForces[bar,12].
        public double[] BendingMoments; // Н·мм, наибольший результирующий момент по двум концам
        public double[] AxialForces;  // Н, растяжение положительно, индекс в FModel.Bars
        public double MaxAxialForce;    // Н
        public double MaxBendingMoment; // Н·мм
        public double ElapsedMs;
        public bool Converged;
        public string Message = "";
        public int[] RemovedNodes;
        public double RemovedLoadZ;
        public double[] PullDownLoads; // глобальные Fx, Fy, Fz, Mx, My, Mz на концах A и B
    }

    /// <summary>
    /// Решатель МКЭ: метод сопряжённых градиентов с диагональным предобусловливанием.
    /// Глобальная матрица не собирается — на каждой итерации только поэлементные умножения.
    /// </summary>
    public sealed class FCgSolver
    {
        private readonly List<FFrameElement> _elements = new List<FFrameElement>();
        private readonly List<int> _barIndices = new List<int>();
        private FModel _model;
        private int[] _map;
        private int[] _freeDof;
        private double[] _diag;
        private double[] _local = new double[12];
        private double[] _localRes = new double[12];

        public FSolverResult Solve(FModel model, double tolerance, int maxIterations,
                                   Action<int, double> progress)
        {
            return Solve(model, tolerance, maxIterations, progress, -1, CancellationToken.None);
        }

        public FSolverResult Solve(FModel model, double tolerance, int maxIterations,
                                   Action<int, double> progress, int excludedBarIndex,
                                   CancellationToken token)
        {
            return Solve(model, tolerance, maxIterations, progress, excludedBarIndex, token, null);
        }

        internal FSolverResult Solve(FModel model, double tolerance, int maxIterations,
                                   Action<int, double> progress, int excludedBarIndex,
                                   CancellationToken token, double[] pullDownLoads)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (excludedBarIndex < -1 || excludedBarIndex >= model.Bars.Count)
                throw new ArgumentOutOfRangeException(nameof(excludedBarIndex));
            if (!(tolerance > 0 && tolerance < 1)) throw new ArgumentOutOfRangeException(nameof(tolerance));
            if (maxIterations < 1) throw new ArgumentOutOfRangeException(nameof(maxIterations));
            token.ThrowIfCancellationRequested();

            var watch = Stopwatch.StartNew();
            _model = model;
            var result = new FSolverResult { Residual = double.PositiveInfinity, PullDownLoads = pullDownLoads };
            int n = model.DofCount;
            if (!FFractalAnalysis.IsSupported(model, excludedBarIndex))
            {
                result.Message = "Есть свободные узлы без связи с закреплёнными опорами.";
                result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
                return result;
            }

            _elements.Clear();
            _barIndices.Clear();
            for (int i = 0; i < model.Bars.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (i == excludedBarIndex) continue;
                var bar = model.Bars[i];
                var element = new FFrameElement();
                element.Build(model, bar.NodeA, bar.NodeB, bar.E, bar.G, bar.A, bar.Iy, bar.Iz, bar.J);
                _elements.Add(element);
                _barIndices.Add(i);
            }

            _map = new int[n];
            var free = new List<int>();
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                bool fixedNode = model.Nodes[i].Fixed;
                for (int k = 0; k < 6; k++)
                {
                    int d = i * 6 + k;
                    if (fixedNode)
                    {
                        _map[d] = -1;
                    }
                    else
                    {
                        _map[d] = free.Count;
                        free.Add(d);
                    }
                }
            }
            _freeDof = free.ToArray();
            int nf = _freeDof.Length;

            double[] b = model.GetLoadVector();
            if (pullDownLoads != null) AspFailureLoads.Add(b, model.Bars[excludedBarIndex], pullDownLoads);
            var bFree = new double[nf];
            double bNorm2 = 0;
            for (int i = 0; i < nf; i++)
            {
                bFree[i] = b[_freeDof[i]];
                bNorm2 += bFree[i] * bFree[i];
            }
            double bNorm = Math.Sqrt(bNorm2);

            BuildDiagonal();

            for (int i = 0; i < nf; i++)
            {
                if (!(_diag[i] > 0) || double.IsInfinity(_diag[i]))
                {
                    result.Message = "Диагональ матрицы жёсткости должна быть конечной и положительной.";
                    result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
                    return result;
                }
            }

            if (bNorm == 0)
            {
                result.U = new double[n];
                result.Converged = true;
                result.Residual = 0;
                result.Message = "Свободные степени свободы не нагружены.";
                ComputeSummary(result, b);
                result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
                return result;
            }

            var x = new double[n];
            var r = new double[nf];
            var z = new double[nf];
            var p = new double[nf];
            var kp = new double[nf];
            var fullP = new double[n];

            for (int i = 0; i < nf; i++) r[i] = bFree[i];
            for (int i = 0; i < nf; i++) z[i] = r[i] / _diag[i];
            for (int i = 0; i < nf; i++) p[i] = z[i];

            double rz = Dot(r, z);
            double relRes = 1.0;
            int iter = 0;

            for (iter = 1; iter <= maxIterations; iter++)
            {
                token.ThrowIfCancellationRequested();
                Array.Clear(fullP, 0, n);
                for (int i = 0; i < nf; i++) fullP[_freeDof[i]] = p[i];
                Multiply(fullP, kp);

                double pKp = 0;
                for (int i = 0; i < nf; i++) pKp += p[i] * kp[i];

                if (!(pKp > 0 && rz > 0) || double.IsInfinity(pKp) || double.IsInfinity(rz))
                {
                    result.Message = "Решатель не подтвердил положительную жёсткость на итерации.";
                    break;
                }

                double alpha = rz / pKp;
                for (int i = 0; i < nf; i++)
                {
                    x[_freeDof[i]] += alpha * p[i];
                    r[i] -= alpha * kp[i];
                }

                double rNorm2 = 0;
                for (int i = 0; i < nf; i++) rNorm2 += r[i] * r[i];
                relRes = Math.Sqrt(rNorm2) / bNorm;

                if (progress != null && (iter % 25 == 0 || iter == 1)) progress(iter, relRes);
                if (relRes <= tolerance) break;

                for (int i = 0; i < nf; i++) z[i] = r[i] / _diag[i];
                double rzNew = Dot(r, z);
                double beta = rzNew / rz;
                for (int i = 0; i < nf; i++) p[i] = z[i] + beta * p[i];
                rz = rzNew;
            }

            // Проверяем невязку по собранному отклику, отдельно от рекуррентной оценки CG.
            Multiply(x, kp);
            for (int i = 0; i < nf; i++) r[i] = bFree[i] - kp[i];
            result.Iterations = Math.Min(iter, maxIterations);
            result.Residual = Math.Sqrt(Dot(r, r)) / bNorm;
            result.Converged = result.Residual <= tolerance;
            if (result.Converged)
            {
                result.U = x;
                ComputeSummary(result, b);
            }
            else if (string.IsNullOrEmpty(result.Message))
            {
                result.Message = "Требуемая точность равновесия не достигнута.";
            }
            result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
            return result;
        }

        private void BuildDiagonal()
        {
            int nf = _freeDof.Length;
            _diag = new double[nf];
            for (int e = 0; e < _elements.Count; e++)
            {
                var element = _elements[e];
                for (int i = 0; i < 12; i++)
                {
                    int m = _map[element.Dofs[i]];
                    if (m >= 0) _diag[m] += element.Kg[i, i];
                }
            }
        }

        private void Multiply(double[] x, double[] result)
        {
            int nf = _freeDof.Length;
            for (int i = 0; i < nf; i++) result[i] = 0;

            for (int e = 0; e < _elements.Count; e++)
            {
                var element = _elements[e];
                for (int i = 0; i < 12; i++) _local[i] = x[element.Dofs[i]];
                element.Multiply(_local, _localRes);
                for (int i = 0; i < 12; i++)
                {
                    int m = _map[element.Dofs[i]];
                    if (m >= 0) result[m] += _localRes[i];
                }
            }
        }

        private void ComputeSummary(FSolverResult result, double[] loadVector)
        {
            var u = result.U;
            double maxU = 0;
            double maxVertical = 0;
            double sumFz = 0;
            for (int i = 0; i < _model.Nodes.Count; i++)
            {
                double ux = u[i * 6], uy = u[i * 6 + 1], uz = u[i * 6 + 2];
                double mag = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                if (mag > maxU) maxU = mag;
                maxVertical = Math.Max(maxVertical, Math.Abs(uz));
                sumFz += loadVector[i * 6 + 2];
            }
            result.MaxTranslation = maxU;
            result.MaxVerticalDisplacement = maxVertical;
            result.TotalAppliedLoadZ = sumFz;

            var full = new double[_model.DofCount];
            for (int e = 0; e < _elements.Count; e++)
            {
                var element = _elements[e];
                for (int i = 0; i < 12; i++) _local[i] = u[element.Dofs[i]];
                element.Multiply(_local, _localRes);
                for (int i = 0; i < 12; i++) full[element.Dofs[i]] += _localRes[i];
            }

            double maxR = 0;
            double sumRz = 0;
            for (int i = 0; i < _model.Nodes.Count; i++)
            {
                if (!_model.Nodes[i].Fixed) continue;
                double rx = full[i * 6] - loadVector[i * 6];
                double ry = full[i * 6 + 1] - loadVector[i * 6 + 1];
                double rz = full[i * 6 + 2] - loadVector[i * 6 + 2];
                sumRz += rz;
                double mag = Math.Sqrt(rx * rx + ry * ry + rz * rz);
                if (mag > maxR) maxR = mag;
            }
            result.MaxReaction = maxR;
            result.TotalReactionZ = sumRz;
            result.VerticalEquilibriumError = Math.Abs(sumRz + sumFz);

            double maxN = 0, maxM = 0;
            result.AxialForces = new double[_model.Bars.Count];
            result.BendingMoments = new double[_model.Bars.Count];
            for (int e = 0; e < _elements.Count; e++)
            {
                double[] f = _elements[e].GetLocalEndForces(u);
                result.AxialForces[_barIndices[e]] = f[6];
                double n = Math.Abs(f[6]);
                if (n > maxN) maxN = n;
                double momentA = Math.Sqrt(f[4] * f[4] + f[5] * f[5]);
                double momentB = Math.Sqrt(f[10] * f[10] + f[11] * f[11]);
                double m = Math.Max(momentA, momentB);
                result.BendingMoments[_barIndices[e]] = m;
                if (m > maxM) maxM = m;
            }
            result.MaxAxialForce = maxN;
            result.MaxBendingMoment = maxM;
        }

        private static double Dot(double[] a, double[] b)
        {
            double s = 0;
            for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
            return s;
        }
    }

    internal static class AspFailureLoads
    {
        // The member acts on the joints with -Ke*u0. The equivalent release is +Ke*u0.
        internal static double[] FromTruss(FModel model, int index, FSolverResult baseline)
        {
            var bar = model.Bars[index];
            var direction = (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Normalized();
            var force = direction * baseline.AxialForces[index];
            return new[] { -force.X, -force.Y, -force.Z, 0, 0, 0, force.X, force.Y, force.Z, 0, 0, 0 };
        }

        internal static double[] FromFrame(FModel model, int index, FSolverResult baseline)
        {
            var bar = model.Bars[index];
            var element = new FFrameElement();
            element.Build(model, bar.NodeA, bar.NodeB, bar.E, bar.G, bar.A, bar.Iy, bar.Iz, bar.J);
            var loads = new double[12];
            element.Multiply(element.Dofs.Select(i => baseline.U[i]).ToArray(), loads);
            return loads;
        }

        internal static void Add(double[] vector, FBar bar, double[] loads)
        {
            for (int component = 0; component < 6; component++)
            {
                vector[6 * bar.NodeA + component] += loads[component];
                vector[6 * bar.NodeB + component] += loads[6 + component];
            }
        }
    }

    public sealed class FBarFailureResult
    {
        public int BarIndex { get; }
        public FSolverResult Solution { get; }

        internal FBarFailureResult(int barIndex, FSolverResult solution)
        {
            BarIndex = barIndex;
            Solution = solution;
        }
    }

    /// <summary>Силовые пути и квазистатический скрининг одиночных отказов.</summary>
    public static class FFractalAnalysis
    {
        public static HashSet<int> FindLoadPaths(FModel model, double[] axialForces,
                                                  CancellationToken token, int excludedBarIndex = -1)
            => FindLoadPaths(model, axialForces, token, excludedBarIndex, null);

        internal static HashSet<int> FindLoadPaths(FModel model, double[] axialForces,
                                                  CancellationToken token, int excludedBarIndex, ISet<int> lost)
        {
            if (axialForces == null || axialForces.Length != model.Bars.Count)
                throw new ArgumentException("Нужны усилия исходной схемы по каждому стержню.", nameof(axialForces));

            var paths = new HashSet<int>();
            var supports = Enumerable.Range(0, model.Nodes.Count).Where(i => model.Nodes[i].Fixed).ToArray();
            if (supports.Length < 2 || axialForces.Length == 0) return paths;

            double maxForce = axialForces.Max(force => Math.Abs(force));
            if (!(maxForce > 0) || double.IsInfinity(maxForce)) return paths;
            double epsilon = Math.Max(1e-9, 0.01 * maxForce);
            var weights = new double[model.Bars.Count];
            var incidence = BuildIncidence(model, excludedBarIndex, lost);
            for (int i = 0; i < weights.Length; i++)
            {
                var bar = model.Bars[i];
                double length = (model.Nodes[bar.NodeB].Position - model.Nodes[bar.NodeA].Position).Length;
                weights[i] = length / (Math.Abs(axialForces[i]) + epsilon);
            }

            for (int start = 0; start < supports.Length - 1; start++)
            {
                var predecessor = FindShortestPaths(model, incidence, weights, supports[start], token);
                for (int end = start + 1; end < supports.Length; end++)
                {
                    int node = supports[end];
                    while (predecessor[node] >= 0)
                    {
                        int barIndex = predecessor[node];
                        paths.Add(barIndex);
                        node = OtherEnd(model.Bars[barIndex], node);
                    }
                }
            }
            return paths;
        }

        // AUDIT: кандидаты выбираются по |N| и loadPathBars, а не по η/K_s.
        // Нужен явный список сценариев и выбор по предельному состоянию; также
        // групповые, опорные и последовательные сценарии. См. AUDIT.md, P0.1/P0.3.
        public static IList<FBarFailureResult> CheckBarFailures(FModel model, FSolverResult baseline,
                      ISet<int> loadPathBars, int automaticCount, int selectedBarIndex,
                      Action<int, int> progress, CancellationToken token, bool pullDown = false)
        {
            if (!baseline.Converged) throw new ArgumentException("Сначала решите исходную схему.", nameof(baseline));
            if (selectedBarIndex < -1 || selectedBarIndex >= model.Bars.Count)
                throw new ArgumentOutOfRangeException(nameof(selectedBarIndex));

            IEnumerable<int> candidates = selectedBarIndex >= 0
                ? new[] { selectedBarIndex }
                : Enumerable.Range(0, model.Bars.Count)
                    .Where(i => Math.Abs(baseline.AxialForces[i]) > 1e-9 ||
                        (pullDown && baseline.BendingMoments[i] > 1e-9))
                    .OrderByDescending(i => loadPathBars.Contains(i))
                    .ThenByDescending(i => Math.Abs(baseline.AxialForces[i]))
                    .ThenBy(i => i)
                    .Take(automaticCount);
            var result = new List<FBarFailureResult>();
            var solver = new FCgSolver();
            foreach (int index in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (progress != null) progress(result.Count + 1, index);
                // Вектор внешних узловых сил сохраняется, включая исходный собственный вес.
                var loads = pullDown ? AspFailureLoads.FromFrame(model, index, baseline) : null;
                var damaged = solver.Solve(model, 1e-8, 20000, null, index, token, loads);
                result.Add(new FBarFailureResult(index, damaged));
            }
            return result;
        }

        // AUDIT: проверяется только связность графа, но не механизм/ранг матрицы.
        // Для ответственных расчётов добавить проверку положительной определённости
        // или поиск кинематических механизмов. См. AUDIT.md, P0.1.
        internal static bool IsSupported(FModel model, int excludedBarIndex)
        {
            var incidence = BuildIncidence(model, excludedBarIndex);
            var seen = new bool[model.Nodes.Count];
            var queue = new Queue<int>();
            for (int i = 0; i < seen.Length; i++)
            {
                if (!model.Nodes[i].Fixed) continue;
                seen[i] = true;
                queue.Enqueue(i);
            }

            int visited = 0;
            while (queue.Count > 0)
            {
                int node = queue.Dequeue();
                visited++;
                foreach (int index in incidence[node])
                {
                    int neighbour = OtherEnd(model.Bars[index], node);
                    if (seen[neighbour]) continue;
                    seen[neighbour] = true;
                    queue.Enqueue(neighbour);
                }
            }
            return visited > 0 && visited == seen.Length;
        }

        private static List<int>[] BuildIncidence(FModel model, int excludedBarIndex, ISet<int> lost = null)
        {
            var incidence = new List<int>[model.Nodes.Count];
            for (int i = 0; i < incidence.Length; i++) incidence[i] = new List<int>();
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                if (!AspTrussSolver.IsActive(bar, excludedBarIndex, lost)) continue;
                incidence[bar.NodeA].Add(i);
                incidence[bar.NodeB].Add(i);
            }
            return incidence;
        }

        private static int[] FindShortestPaths(FModel model, List<int>[] incidence, double[] weights,
                                               int source, CancellationToken token)
        {
            int count = incidence.Length;
            var distance = new double[count];
            var predecessor = new int[count];
            for (int i = 0; i < count; i++)
            {
                distance[i] = double.PositiveInfinity;
                predecessor[i] = -1;
            }

            distance[source] = 0;
            var queue = new SortedSet<Tuple<double, int>> { Tuple.Create(0.0, source) };
            while (queue.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var next = queue.Min;
                queue.Remove(next);
                int node = next.Item2;
                foreach (int index in incidence[node])
                {
                    int neighbour = OtherEnd(model.Bars[index], node);
                    double candidate = distance[node] + weights[index];
                    if (candidate >= distance[neighbour]) continue;
                    queue.Remove(Tuple.Create(distance[neighbour], neighbour));
                    distance[neighbour] = candidate;
                    predecessor[neighbour] = index;
                    queue.Add(Tuple.Create(candidate, neighbour));
                }
            }
            return predecessor;
        }

        private static int OtherEnd(FBar bar, int node)
        {
            return bar.NodeA == node ? bar.NodeB : bar.NodeA;
        }
    }
}
