using System;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal sealed partial class AspDiscreteTrussSearch
    {
        internal static void CheckMultiscale(Action<bool,string> check)
        {
            var old = AspFractalSettings.FromText("Solver=8\r\nTrussMode=True");
            check(old.Solver == AspSolverKind.HybridGraph && old.RefinementBudget == 64 &&
                old.RefinementSeed == 4253 && !old.RotateRoofGroups, "legacy solver IDs and defaults");
            foreach (var kind in new[] { AspSolverKind.Multiscale, AspSolverKind.MultiStart })
            {
                var s = TestSettings(0, true, 10000);
                s.FailureSpanMm = 6000;
                s.Solver = kind;
                s.GeneratorCalls = 2000;
                s.RefinementSeed = 12172;
                s.RefinementBudget = 48;
                s.RotateRoofGroups = true;
                var restored = AspFractalSettings.FromText(s.ToText());
                check(restored.Solver == kind && restored.RefinementBudget == 48 &&
                    restored.GeneratorCalls == 2000 && restored.RefinementSeed == 12172 &&
                    restored.RotateRoofGroups, "multiscale settings round trip");
                var method = AspTrussMethods.Get(kind);
                bool rejected = false;
                try { method.Solve(Rectangle(6000,9000,s), s,-1,false,null,CancellationToken.None); }
                catch (InvalidOperationException e) { rejected = e.Message.Contains("МАрхИ"); }
                check(rejected, "quarter turn cannot be imposed on a rectangle");
                s.RotateRoofGroups = false;
                var m = Rectangle(6000,6000,s);
                var run = method.Solve(m,s,-1,false,null,CancellationToken.None);
                check(!run.SearchCompleted && run.Baseline.Converged && GraphComparison.Recheck(m,s) &&
                    Math.Abs(m.GetMassKg() - 2687.4825253) < 1e-5 && run.Summary.Contains("Различных стартов 1.") &&
                    run.SolverCalls <= s.SolveLimit && run.FirstFeasibleCall > 0 && run.FirstFeasibleCall <= run.SolverCalls,
                    "one unique start, exact six-pipe reference");
                using (var stop = new CancellationTokenSource())
                {
                    var trial = Rectangle(6000,6000,s);
                    var cancelled = method.Solve(trial,s,-1,false,
                        line => { if (line.Contains("· Проба")) stop.Cancel(); },stop.Token);
                    check(cancelled.Interrupted && cancelled.Baseline.Converged && GraphComparison.Recheck(trial,s),
                        "cancellation during refinement preserves the verified incumbent");
                }
                s = TestSettings(1,false,5);
                s.Solver = kind;
                var early = method.Solve(Rectangle(10000,15000,s),s,-1,false,null,CancellationToken.None);
                check(early.SolverCalls <= 5 && !early.Baseline.Converged && early.FirstFeasibleCall == null,
                    "partial failure envelope never becomes an incumbent");
                s.SolveLimit = 2200;
                s.ExhaustiveWorkers = 2;
                s.ExhaustiveUseFractalSeed = true;
                s.FractalStartKind = AspFractalStartKind.Hierarchy;
                m = Rectangle(10000,15000,s);
                var text = s.ToText();
                run = method.Solve(m,s,-1,false,null,CancellationToken.None);
                check(run.SolverCalls <= s.SolveLimit && !run.SearchCompleted && s.ToText() == text &&
                    run.Baseline.Converged && run.Scenarios.Count == m.Bars.Count(b => !b.Disabled) &&
                    GraphComparison.Recheck(m,s) && run.MassHistory.Length > 0 &&
                    run.MassHistory.Zip(run.MassHistory.Skip(1),(a,b) => a.MassKg > b.MassKg && a.Seconds <= b.Seconds).All(x => x),
                    "parallel multiscale generators, FD, shared cap, monotone history and all outages");
            }
        }
    }
}
