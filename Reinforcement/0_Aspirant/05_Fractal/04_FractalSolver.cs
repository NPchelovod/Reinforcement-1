using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Reinforcement.Aspirant
{
    /// <summary>Результаты расчёта фрактальной схемы.</summary>
    public sealed class FSolverResult
    {
        public double[] U;              // перемещения по всем степеням свободы, мм
        public int Iterations;
        public double Residual;
        public double MaxTranslation;   // мм
        public double MaxReaction;      // Н
        public double TotalReactionZ;   // Н
        public double MaxAxialForce;    // Н
        public double MaxBendingMoment; // Н·мм
        public double ElapsedMs;
        public bool Converged;
        public string Message = "";
    }

    /// <summary>
    /// Решатель МКЭ: метод сопряжённых градиентов с диагональным предобусловливанием.
    /// Глобальная матрица не собирается — на каждой итерации только поэлементные умножения.
    /// </summary>
    public sealed class FCgSolver
    {
        private readonly List<FFrameElement> _elements = new List<FFrameElement>();
        private FModel _model;
        private int[] _map;
        private int[] _freeDof;
        private double[] _diag;
        private double[] _local = new double[12];
        private double[] _localRes = new double[12];

        public FSolverResult Solve(FModel model, double tolerance, int maxIterations,
                                   Action<int, double> progress)
        {
            var watch = Stopwatch.StartNew();
            _model = model;
            var result = new FSolverResult();
            int n = model.DofCount;

            _elements.Clear();
            for (int i = 0; i < model.Bars.Count; i++)
            {
                var bar = model.Bars[i];
                var element = new FFrameElement();
                element.Build(model, bar.NodeA, bar.NodeB, bar.E, bar.G, bar.A, bar.Iy, bar.Iz, bar.J);
                _elements.Add(element);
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

            if (nf == 0)
            {
                result.U = new double[n];
                result.Converged = true;
                result.Message = "Все степени свободы закреплены.";
                result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
                return result;
            }

            double[] b = model.GetLoadVector();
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
                if (_diag[i] <= 0)
                {
                    throw new InvalidOperationException(
                        "Матрица жёсткости вырождена (диагональ ≤ 0): в схеме есть незакреплённые " +
                        "степени свободы или механизм. Проверьте опоры и связность стержней.");
                }
            }

            if (bNorm < 1e-12)
            {
                result.U = new double[n];
                result.Converged = true;
                result.Message = "Нагрузки отсутствуют.";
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
                Array.Clear(fullP, 0, n);
                for (int i = 0; i < nf; i++) fullP[_freeDof[i]] = p[i];
                Multiply(fullP, kp);

                double pKp = 0;
                for (int i = 0; i < nf; i++) pKp += p[i] * kp[i];

                if (pKp <= 1e-18)
                {
                    result.Message = "Итерационный процесс остановлен: матрица не положительно определена.";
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
                if (relRes <= tolerance)
                {
                    result.Converged = true;
                    break;
                }

                for (int i = 0; i < nf; i++) z[i] = r[i] / _diag[i];
                double rzNew = Dot(r, z);
                if (Math.Abs(rz) < 1e-30) break;
                double beta = rzNew / rz;
                for (int i = 0; i < nf; i++) p[i] = z[i] + beta * p[i];
                rz = rzNew;
            }

            result.U = x;
            result.Iterations = Math.Min(iter, maxIterations);
            result.Residual = relRes;
            result.Converged = relRes <= tolerance;
            if (!result.Converged && string.IsNullOrEmpty(result.Message))
                result.Message = "Достигнуто предельное число итераций; решение приближённое.";

            ComputeSummary(result, b);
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
            for (int i = 0; i < nf; i++)
                if (_diag[i] <= 1e-12) _diag[i] = 1e-12;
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
            for (int i = 0; i < _model.Nodes.Count; i++)
            {
                double ux = u[i * 6], uy = u[i * 6 + 1], uz = u[i * 6 + 2];
                double mag = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                if (mag > maxU) maxU = mag;
            }
            result.MaxTranslation = maxU;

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

            double maxN = 0, maxM = 0;
            for (int e = 0; e < _elements.Count; e++)
            {
                double[] f = _elements[e].GetLocalEndForces(u);
                double n = Math.Max(Math.Abs(f[0]), Math.Abs(f[6]));
                double my = Math.Max(Math.Abs(f[4]), Math.Abs(f[10]));
                double mz = Math.Max(Math.Abs(f[5]), Math.Abs(f[11]));
                if (n > maxN) maxN = n;
                double m = Math.Max(my, mz);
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
}
