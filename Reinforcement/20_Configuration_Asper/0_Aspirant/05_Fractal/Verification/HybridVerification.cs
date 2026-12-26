using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using Reinforcement.Aspirant;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        private readonly List<(long calls, double mass)> _trace = new List<(long, double)>();
        partial void TraceImprovement(long calls, double mass) => _trace.Add((calls, mass));

        internal static void CheckHybrid(Action<bool, string> check)
        {
            var token = CancellationToken.None;
            foreach (bool split in new[] { false, true })
            foreach (bool weight in new[] { false, true })
            {
                var s = TestSettings(1, true, 0);
                s.Solver = AspSolverKind.HybridGraph;
                s.SeparateCombinations = split;
                s.IncludeSelfWeight = weight;
                s.ServiceQ = 0.72;
                var model = Rectangle(10000, 15000, s);
                AspTrussOptimization.ApplyWeight(model, s, model.GetLoadVector(), -1);
                var search = new AspDiscreteTrussSearch(model, s, null, token, s.Solver)
                    { _calls = new AspTrussCalls { Settings = s } };
                var problem = new HybridSizing(search, model);
                var x = model.Bars.Where(b => !b.Disabled).Select(b => Math.Sin(b.Index) * 0.23).ToArray();
                problem.Evaluate(x);
                var gradient = problem.Gradient(x);
                check(!problem.Failed && search._calls.Count == 2 && search._hybridBack == 1,
                    "hybrid forward and adjoint both charged");
                double maxError = 0;
                const double h = 1e-5;
                for (int i = 0; i < x.Length; i++)
                {
                    double old = x[i];
                    x[i] = old + h;
                    double plus = problem.Evaluate(x);
                    x[i] = old - h;
                    double minus = problem.Evaluate(x);
                    x[i] = old;
                    double fd = (plus - minus) / (2 * h);
                    maxError = Math.Max(maxError, Math.Abs(gradient[i] - fd) / Math.Max(1, Math.Abs(fd)));
                }
                Console.Error.WriteLine($"Hybrid gradient split={split}, weight={weight}, n={x.Length}, error={maxError:E4}");
                check(maxError < 1e-5 && gradient.Any(g => Math.Abs(g) > 1e-4), "hybrid gradient vs central differences");
            }
            var parallel = TestSettings(1, false, 900);
            parallel.Solver = AspSolverKind.HybridGraph;
            parallel.ExhaustiveWorkers = 2;
            var sample = Rectangle(10000, 15000, parallel);
            var original = sample.GetLoadVector();
            AspTrussOptimization.ApplyWeight(sample, parallel, original, -1);
            var parallelRun = AspTrussMethods.Get(parallel.Solver).Solve(sample, parallel, -1, false, null, token);
            AspTrussOptimization.RestoreLoads(sample, parallel, original);
            check(parallelRun.SolverCalls <= parallel.SolveLimit && parallelRun.Baseline.Converged &&
                GraphComparison.Recheck(sample, parallel), "parallel hybrid shared budget");
            var settings = TestSettings(1, false, 2000);
            settings.Solver = AspSolverKind.HybridGraph;
            var method = AspTrussMethods.Get(settings.Solver);
            check(method.SupportsBudget && method.SupportsFractalStart && !method.SupportsManualFailure &&
                AspFractalSettings.FromText(settings.ToText()).Solver == settings.Solver, "hybrid registration");
            using (var stop = new CancellationTokenSource())
            {
                var cancelled = method.Solve(Rectangle(10000, 15000, settings), settings,
                    -1, false, _ => stop.Cancel(), stop.Token);
                check(cancelled.Interrupted && !cancelled.Baseline.Converged && cancelled.SolverCalls == 0,
                    "hybrid cancellation before first solve");
            }
            foreach (int limit in new[] { 5, 116, 600, 2000 })
            {
                settings.SolveLimit = limit;
                var model = Rectangle(10000, 15000, settings);
                var loads = model.GetLoadVector();
                AspTrussOptimization.ApplyWeight(model, settings, loads, -1);
                var run = method.Solve(model, settings, -1, false, null, token);
                check(run.SolverCalls <= limit && !run.SearchCompleted, "hybrid budget and no false optimality");
                if (limit == 5)
                {
                    check(!run.Baseline.Converged && run.Interrupted && run.FirstFeasibleCall == null, "hybrid incomplete start");
                    continue;
                }
                AspTrussOptimization.RestoreLoads(model, settings, loads);
                check(run.Baseline.Converged && GraphComparison.Recheck(model, settings) &&
                    run.Scenarios.Count == model.Bars.Count(b => !b.Disabled), "hybrid returns fully verified incumbent");
                check(run.MassHistory.Length > 0 && run.MassHistory.Zip(run.MassHistory.Skip(1),
                    (a,b) => b.MassKg < a.MassKg).All(v => v), "hybrid monotone best mass");
            }
        }

        internal static void MeasureHybrid(AspSolverKind kind, int rep, int depth, int limit,
            int width = 10000, int height = 15000, bool intact = false, bool seed = false)
        {
            var settings = TestSettings(depth, intact, limit);
            settings.FailureSpanMm = width;
            settings.ExhaustiveUseFractalSeed = seed;
            settings.Solver = kind;
            var model = Rectangle(width, height, settings);
            var loads = model.GetLoadVector();
            AspTrussOptimization.ApplyWeight(model, settings, loads, -1);
            var sw = Stopwatch.StartNew();
            settings.ValidateTruss();
            var search = new AspDiscreteTrussSearch(model, settings, null, CancellationToken.None, kind);
            var run = search.Solve(CancellationToken.None);
            sw.Stop();
            if (kind == AspSolverKind.HybridGraph && (search._hybridBack == 0 || search._hybridSteps == 0 ||
                search._hybridFailed != 0 || (!intact && search._hybridPaths == 0)))
                throw new InvalidOperationException("Incomplete hybrid diagnostics. " + run.Summary);
            AspTrussOptimization.RestoreLoads(model, settings, loads);
            int active = model.Bars.Count(b => !b.Disabled);
            bool ok = run.Baseline.Converged && GraphComparison.Recheck(model, settings);
            if (run.SolverCalls > limit || !ok || run.Scenarios.Count != (intact ? 0 : active) ||
                search._trace.Count == 0 || Math.Abs(model.GetMassKg() - search._trace.Last().mass) > 1e-5)
                throw new InvalidOperationException($"Recheck failed {kind}, {depth}, {limit}. {run.Summary}");
            string trace = string.Join("|", search._trace.Select(x => $"{x.calls}:{x.mass:F4}"));
            string MassAt(long calls) => search._trace.Where(x => x.calls <= calls)
                .Select(x => x.mass.ToString("F4")).LastOrDefault() ?? "";
            Console.WriteLine($"{rep};{width};{height};{depth};{seed};{intact};{limit};{kind};{model.GetMassKg():F4};" +
                $"{run.SolverCalls};{run.FirstFeasibleCall};{active};{run.Scenarios.Count};{ok};{sw.Elapsed.TotalSeconds:F7};" +
                $"{run.MassHistory.First().Seconds:F7};{run.MassHistory.FirstOrDefault(x=>x.MassKg<=9000)?.Seconds:F7};" +
                $"{MassAt(500)};{MassAt(1000)};{MassAt(2000)};{search._hybridForward};{search._hybridBack};" +
                $"{search._hybridSteps};{search._hybridProposals};{search._hybridAccepted};{search._hybridPaths};" +
                $"{search._hybridFailed};{trace}");
        }
    }
}

internal static class HybridVerification
{
    public static void Main()
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine("rep;width_mm;height_mm;depth;seed;intact;limit;method;mass_kg;calls;first;active;failures;" +
            "verified;seconds;tfirst;t9;kg500;kg1000;kg2000;forward;back;steps;rounded;accepted;paths;bad;trace");
        var methods = new[] { AspSolverKind.AdaptiveGraph, AspSolverKind.HybridGraph,
            AspSolverKind.Adjoint, AspSolverKind.Continuous };
        for (int rep = -1; rep < 8; rep++)
            foreach (int d in new[] { 1, 2 })
                for (int j = 0; j < methods.Length; j++)
                    AspDiscreteTrussSearch.MeasureHybrid(methods[(rep + methods.Length + j) % methods.Length], rep, d, 2000);
        foreach (var m in methods)
        {
            foreach (int d in new[] { 1, 2 })
            {
                AspDiscreteTrussSearch.MeasureHybrid(m, 0, d, 5000);
                AspDiscreteTrussSearch.MeasureHybrid(m, 0, d, 2000, seed: true);
            }
            AspDiscreteTrussSearch.MeasureHybrid(m, 0, 1, 2000, 8000, 12000);
            AspDiscreteTrussSearch.MeasureHybrid(m, 0, 2, 2000, 12000, 12000);
            AspDiscreteTrussSearch.MeasureHybrid(m, 0, 2, 2000, intact: true);
            AspDiscreteTrussSearch.MeasureHybrid(m, 0, 0, 2000, 6000, 6000, true);
        }
    }
}
