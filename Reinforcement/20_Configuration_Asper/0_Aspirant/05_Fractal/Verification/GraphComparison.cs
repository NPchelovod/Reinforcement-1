using System;
using System.Linq;
using System.Threading;
using System.Globalization;
using Reinforcement.Aspirant;

// Independent re-analysis of the returned model, outside each search budget.
internal static class GraphComparison
{
    internal static bool Recheck(FModel m, AspFractalSettings s)
    {
        var calls = new AspTrussCalls { Settings = s };
        var active = m.Bars.Where(b => !b.Disabled).ToArray();
        var pipes = s.GetTrussPipes();
        if (active.Length == 0 || active.Any(b => !pipes.Contains((b.A, b.Iy))) ||
            active.GroupBy(b => b.Level).Any(g => g.Select(b => (b.A, b.Iy)).Distinct().Count() > s.TrussPipeTypesPerLevel))
            return false;
        var token = CancellationToken.None;
        var intact = calls.Solve(m, -1, null, false, token);
        if (s.Separate) intact.Service = calls.Solve(m, -1, null, false, token, kind: AspLoadCase.Service);
        if (!Pass(intact, -1)) return false;
        if (!s.IntactOnly)
            foreach (var bar in active)
                if (!Pass(calls.Solve(m, bar.Index, intact, s.AllowLocalLoss, token, s.MaxLostNodes, s.FailurePullDown),
                    bar.Index)) return false;
        return true;

        bool Pass(FSolverResult r, int excluded)
        {
            if (!s.AcceptsLoss(m, r) || !s.PassMovement(r, excluded >= 0)) return false;
            var lost = new System.Collections.Generic.HashSet<int>(r.RemovedNodes);
            foreach (var b in active)
            {
                if (!AspTrussSolver.IsActive(b, excluded, lost)) continue;
                double length = (m.Nodes[b.NodeB].Position - m.Nodes[b.NodeA].Position).Length;
                if (!(new AspTrussResistance(m, b, length, s).Utilization(r.AxialForces[b.Index]) <= 1)) return false;
            }
            return true;
        }
    }

    public static void Main()
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine("width_mm;height_mm;depth;seed;intact_only;method;mass_kg;calls;first;active;failures;verified;exact;seconds");
        Run(6000, 6000, 0, false, true);
        foreach (int depth in new[] { 1, 2 })
            foreach (bool seed in new[] { false, true })
                Run(10000, 15000, depth, seed, false);
        Run(8000, 12000, 1, false, false);
        Run(12000, 12000, 2, false, false);
        Run(10000, 15000, 2, false, true);
    }

    private static void Run(int width, int height, int depth, bool seed, bool intact)
    {
        foreach (var method in AspTrussMethods.All)
        {
            if (method.Kind == AspSolverKind.Fractal && seed) continue;
            var s = new AspFractalSettings
            {
                Solver = method.Kind, TrussMode = true, Depth = depth, IntactOnly = intact,
                ExhaustiveWorkers = 1, ExhaustiveSeconds = 0, ExhaustiveRemoveOtherBars = depth != 0,
                ExhaustiveUseFractalSeed = seed, TrussUseCatalog = true, TrussCheckSp16 = true,
                SeparateCombinations = true, FailureSpanMm = width, TrussPipeTypesPerLevel = depth == 0 ? 1 : 3,
                AllowedTrussPipes = depth == 0 ? "89x3 114x4 159x4 219x5 325x6 426x9" : "",
                SolveLimit = 2000
            };
            var p = new[] { new FVec3(0,0,0), new FVec3(width,0,0), new FVec3(width,height,0), new FVec3(0,height,0) };
            var model = FractalGridBuilder.Build(p, p, s).Model;
            var loads = model.GetLoadVector();
            AspTrussOptimization.ApplyWeight(model, s, loads, -1);
            var r = method.Solve(model, s, -1, false, null, CancellationToken.None);
            // Rebuild self-weight from the returned sections and the original external loads.
            AspTrussOptimization.RestoreLoads(model, s, loads);
            bool ok = r.Baseline.Converged && Recheck(model, s);
            int n = model.Bars.Count(b => !b.Disabled);
            if (method.SupportsBudget && (r.SolverCalls > s.SolveLimit ||
                r.Baseline.Converged && (!ok || r.Scenarios.Count != (intact ? 0 : n))))
                throw new InvalidOperationException("Bad result: " + method.Name);
            string mass = ok ? model.GetMassKg().ToString("F4") : "";
            Console.WriteLine($"{width};{height};{depth};{seed};{intact};{method.Kind};{mass};{r.SolverCalls};{r.FirstFeasibleCall};" +
                $"{n};{r.Scenarios.Count};{ok};{r.SearchCompleted};{r.OptimizationSeconds:F4}");
        }
    }
}
