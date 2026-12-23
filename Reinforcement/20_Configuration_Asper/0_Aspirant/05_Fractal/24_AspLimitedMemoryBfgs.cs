using System;
using System.Collections.Generic;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal static class AspLimitedMemoryBfgs
    {
        private sealed class Correction
        {
            internal double[] Step, GradientDelta;
            internal double InverseCurvature;
        }

        internal static void Minimize(double[] point, Func<double[], double> objective, Func<double[], double[]> gradient,
            int iterations, CancellationToken token, Action<double> accepted)
        {
            var history = new List<Correction>(6);
            double value = objective(point);
            var slope = gradient(point);
            var trial = new double[point.Length];

            for (int iteration = 0; iteration < iterations; iteration++)
            {
                token.ThrowIfCancellationRequested();
                double norm = Dot(slope, slope);
                if (!(norm > 1e-12) || !AspFractalSettings.IsFinite(norm)) break;
                var direction = Direction(slope, history);
                if (!(Dot(direction, slope) < 0))
                {
                    history.Clear();
                    for (int i = 0; i < slope.Length; i++) direction[i] = -slope[i];
                }
                double max = 0;
                foreach (double entry in direction) max = Math.Max(max, Math.Abs(entry));
                if (!AspFractalSettings.IsFinite(max)) break;
                // Unconstrained coordinates are scaled so one line search need not cross the sigmoid in one jump.
                double scale = Math.Min(1, 1.5 / max);
                double directionalSlope = scale * Dot(direction, slope);
                double stepSize = 1;
                double trialValue = value;
                for (; stepSize >= 1e-6; stepSize *= 0.5)
                {
                    for (int i = 0; i < point.Length; i++) trial[i] = point[i] + stepSize * scale * direction[i];
                    trialValue = objective(trial);
                    if (trialValue <= value + 1e-4 * stepSize * directionalSlope) break;
                }
                if (stepSize < 1e-6) break;

                var step = Difference(trial, point);
                Array.Copy(trial, point, trial.Length);
                value = trialValue;
                accepted?.Invoke(value);
                var nextSlope = gradient(point);
                var delta = Difference(nextSlope, slope);
                double curvature = Dot(step, delta);
                if (curvature > 1e-10 * Math.Sqrt(Dot(step, step) * Dot(delta, delta)) && curvature > 0)
                {
                    if (history.Count == 6) history.RemoveAt(0);
                    history.Add(new Correction { Step = step, GradientDelta = delta, InverseCurvature = 1 / curvature });
                }
                slope = nextSlope;
            }
        }

        private static double[] Direction(double[] slope, List<Correction> history)
        {
            var result = (double[])slope.Clone();
            var alpha = new double[history.Count];
            for (int i = history.Count - 1; i >= 0; i--)
            {
                var c = history[i];
                alpha[i] = c.InverseCurvature * Dot(c.Step, result);
                AddScaled(result, c.GradientDelta, -alpha[i]);
            }
            if (history.Count > 0)
            {
                var last = history[history.Count - 1];
                double scale = 1 / (last.InverseCurvature * Dot(last.GradientDelta, last.GradientDelta));
                for (int i = 0; i < result.Length; i++) result[i] *= scale;
            }
            for (int i = 0; i < history.Count; i++)
            {
                var c = history[i];
                double beta = c.InverseCurvature * Dot(c.GradientDelta, result);
                AddScaled(result, c.Step, alpha[i] - beta);
            }
            for (int i = 0; i < result.Length; i++) result[i] = -result[i];
            return result;
        }

        private static double[] Difference(double[] a, double[] b)
        {
            var result = new double[a.Length];
            for (int i = 0; i < result.Length; i++) result[i] = a[i] - b[i];
            return result;
        }

        private static void AddScaled(double[] target, double[] source, double factor)
        {
            for (int i = 0; i < target.Length; i++) target[i] += factor * source[i];
        }

        private static double Dot(double[] a, double[] b)
        {
            double result = 0;
            for (int i = 0; i < a.Length; i++) result += a[i] * b[i];
            return result;
        }
    }
}

