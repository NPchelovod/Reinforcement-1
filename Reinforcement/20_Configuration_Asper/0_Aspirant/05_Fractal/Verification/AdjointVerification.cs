using System;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    // Only compiled into the verification executable. Access the actual continuous
    // objective, without publishing test switches or diagnostics in the Revit API.
    internal sealed partial class AspDiscreteTrussSearch
    {
        internal static void CheckAdjoint(Action<bool, string> check)
        {
            var token = CancellationToken.None;
            foreach (bool sp in new[] { false, true })
            foreach (bool split in new[] { false, true })
            foreach (bool weight in new[] { false, true })
            {
                var s = TestSettings(1, true, 0);
                s.TrussCheckSp16 = sp;
                s.SeparateCombinations = split;
                s.IncludeSelfWeight = weight;
                s.TrussDisplacementMm = 3.5;
                s.SteelWeightGamma = 1.45;
                s.LongLoadKPa = 0.4;
                s.ServiceQ = 0.65;
                s.ExhaustiveUseFractalSeed = split && weight;
                s.FractalStartKind = AspFractalStartKind.Thin;
                var m = Rectangle(8200, 11300, s);
                foreach (var n in m.Nodes.Where(n => !n.Fixed))
                {
                    n.Fx += 27 * n.Index;
                    n.Fy -= 79;
                    n.Fz -= 314 * n.Index;
                }
                var search = new AspDiscreteTrussSearch(m, s, null, token, s.Solver)
                    { _calls = new AspTrussCalls { Settings = s } };
                var start = search.UsesFractalStart ? search.PrepareFractalStart() : null;
                var problem = new AdjointProblem(search, start) { Penalty = 12, Mixture = 0.11 };
                var x = problem.Point.Select((v, i) => v + 0.31 * Math.Sin(i + 1.1)).ToArray();
                using (var phase = new CancellationTokenSource())
                {
                    long before = search._calls.Count;
                    double f = problem.Evaluate(x, phase);
                    var grad = problem.Gradient(x, phase);
                    check(f > 0 && f < 1e12 && search._factorizations == 1 && search._calls.Count - before == (split ? 4 : 2),
                        "one factorization for primal and dual load cases");
                    double error = 0, norm = 0, max = 0;
                    for (int j = 0; j < x.Length; j++)
                    {
                        double old = x[j], h = 5e-5;
                        x[j] = old + h;
                        double high = problem.Evaluate(x, phase);
                        x[j] = old - h;
                        double low = problem.Evaluate(x, phase);
                        x[j] = old;
                        double fd = (high - low) / (2 * h);
                        error += Math.Pow(grad[j] - fd, 2);
                        norm += fd * fd;
                        max = Math.Max(max, Math.Abs(grad[j] - fd) / Math.Max(1, Math.Abs(fd)));
                    }
                    double relative = Math.Sqrt(error / Math.Max(1e-24, norm));
                    Console.WriteLine($"Gradient SP={sp}, separate={split}, weight={weight}, n={x.Length}, rel={relative:E3}, max={max:E3}");
                    check(relative < 2e-5 && max < 2e-4, "componentwise finite difference vs adjoint");
                }
            }

            // Isolate constitutive terms even if a particular grid never activates these branches.
            var settings = TestSettings(0, true, 0);
            var sample = Rectangle(6000, 6000, settings);
            var bar = sample.Bars.First();
            foreach (bool sp in new[] { false, true })
            foreach (double slenderness in new[] { 10.0, 65.0, 155.0, 470.0 })
            foreach (double fraction in new[] { -4.0, -0.77, -0.2, 0.9, 1.3 })
            {
                settings.TrussCheckSp16 = sp;
                double area = bar.A, inertia = bar.Iy;
                double length = slenderness * Math.Sqrt(inertia / area);
                var resistance = new AspTrussResistance(sample, bar, length, settings);
                double n = fraction * (fraction > 0 ? resistance.Tension : resistance.Compression);
                var analytic = MemberLoss.Compute(sample, bar, length, n, settings);
                double Value(double a, double i, double force)
                {
                    var copy = bar.Copy();
                    copy.A *= Math.Exp(a);
                    copy.Iy = copy.Iz = inertia * Math.Exp(i);
                    return MemberLoss.Compute(sample, copy, length, n * Math.Exp(force), settings).Value;
                }
                const double h = 1e-6;
                bool Close(double actual, double fd) => Math.Abs(actual - fd) < 1e-5 * Math.Max(1, Math.Abs(fd));
                check(Close(analytic.LogArea, (Value(h,0,0)-Value(-h,0,0))/(2*h)) &&
                    Close(analytic.LogInertia, (Value(0,h,0)-Value(0,-h,0))/(2*h)) &&
                    Close(n * analytic.Force, (Value(0,0,h)-Value(0,0,-h))/(2*h)),
                    $"member sensitivity, sp={sp}, lambda={slenderness}, force={fraction}");
            }

            var mechanism = new FModel();
            mechanism.AddNode(0, 0, 0).Fixed = true;
            mechanism.AddNode(0, 0, 1000).Fz = -100;
            settings.GetSection(out double a0, out double i0, out _, out _);
            settings.SetBarSectionAndStiffness(mechanism.AddBar(0, 1, 0), a0, i0);
            var singular = new AspDiscreteTrussSearch(mechanism, settings, null, token, settings.Solver)
                { _calls = new AspTrussCalls { Settings = settings } };
            var invalid = new AdjointProblem(singular, null);
            using (var phase = new CancellationTokenSource())
                check(invalid.Evaluate(invalid.Point, phase) == 1e12 &&
                    invalid.Gradient(invalid.Point, phase).All(x => x == 0) && singular._adjointCalls == 0,
                    "rank loss does not reuse a factor or publish a false adjoint");
            var runSettings = TestSettings(1, false, 2000);
            var method = AspTrussMethods.Get(runSettings.Solver);
            check(method.SupportsBudget && method.SupportsFractalStart && !method.SupportsManualFailure &&
                AspFractalSettings.FromText(runSettings.ToText()).Solver == AspSolverKind.Adjoint, "adjoint registration");
            var model = Rectangle(10000, 15000, runSettings);
            var run = method.Solve(model, runSettings, -1, false, null, token);
            check(run.Baseline.Converged && !run.SearchCompleted && run.SolverCalls <= 2000 &&
                run.Scenarios.Count == model.Bars.Count(b => !b.Disabled) && GraphComparison.Recheck(model, runSettings) &&
                run.MassHistory.Length > 0 && Math.Abs(run.MassHistory.Last().MassKg - model.GetMassKg()) < 1e-7 &&
                run.Summary.Contains("Сопряжённый метод") && !run.Summary.Contains("сопряжённых 0."),
                "adjoint publishes a verified discrete result including every failure");
            runSettings.SolveLimit = 5;
            var stopped = method.Solve(Rectangle(10000, 15000, runSettings), runSettings, -1, false, null, token);
            check(stopped.Interrupted && stopped.SolverCalls == 5 && stopped.FirstFeasibleCall == null &&
                !stopped.Baseline.Converged && stopped.Scenarios.Count == 0, "interrupt inside adjoint before rounding");
        }

        private static AspFractalSettings TestSettings(int depth, bool intact, int limit) => new AspFractalSettings
        {
            Solver = AspSolverKind.Adjoint, TrussMode = true, Depth = depth, IntactOnly = intact,
            ExhaustiveWorkers = 1, ExhaustiveSeconds = 0, ExhaustiveRemoveOtherBars = depth != 0,
            ExhaustiveUseFractalSeed = false, TrussUseCatalog = true, TrussCheckSp16 = true,
            SeparateCombinations = true, FailureSpanMm = 10000, TrussPipeTypesPerLevel = depth == 0 ? 1 : 3,
            AllowedTrussPipes = depth == 0 ? "89x3 114x4 159x4 219x5 325x6 426x9" : "", SolveLimit = limit
        };

        private static FModel Rectangle(int width, int height, AspFractalSettings settings)
        {
            var p = new[] { new FVec3(0,0,0), new FVec3(width,0,0),
                new FVec3(width,height,0), new FVec3(0,height,0) };
            return FractalGridBuilder.Build(p, p, settings).Model;
        }

        public static void Main()
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Console.WriteLine("width_mm;height_mm;depth;seed;intact_only;limit;method;mass_kg;calls;first;active;failures;" +
                "verified;steps;evals;factorizations;forward;adjoint;rounded_kg;seconds;variables;fallback");
            Compare(6000, 6000, 0, true, false, 2000);
            foreach (int d in new[] { 1, 2 })
            {
                Compare(10000, 15000, d, false, false, 2000);
                Compare(10000, 15000, d, false, true, 2000);
                Compare(10000, 15000, d, false, false, 5000);
            }
            Compare(8000, 12000, 1, false, false, 2000);
            Compare(12000, 12000, 2, false, false, 2000);
            Compare(10000, 15000, 2, true, false, 2000);
        }

        private static void Compare(int width, int height, int depth, bool intact, bool seed, int limit)
        {
            foreach (var kind in new[] { AspSolverKind.Continuous, AspSolverKind.Adjoint, AspSolverKind.AdaptiveGraph })
            {
                var s = TestSettings(depth, intact, limit);
                s.ExhaustiveUseFractalSeed = seed;
                s.Solver = kind;
                s.FailureSpanMm = width;
                s.ValidateTruss();
                var m = Rectangle(width, height, s);
                var loads = m.GetLoadVector();
                AspTrussOptimization.ApplyWeight(m, s, loads, -1);
                var search = new AspDiscreteTrussSearch(m, s, null, CancellationToken.None, kind);
                search.ContinuousSectionGroups(out int groups);
                string variables = kind == AspSolverKind.AdaptiveGraph ? "" :
                    (groups + search._choices.Sum(g => g.Length - 1)).ToString();
                var r = search.Solve(CancellationToken.None);
                AspTrussOptimization.RestoreLoads(m, s, loads);
                bool ok = r.Baseline.Converged && GraphComparison.Recheck(m, s);
                int n = m.Bars.Count(b => !b.Disabled);
                if (r.SolverCalls > limit || search._badAdjoint ||
                    r.Baseline.Converged && (!ok || r.Scenarios.Count != (intact ? 0 : n)))
                    throw new InvalidOperationException("Verification: " + kind);
                string mass = ok ? m.GetMassKg().ToString("F4") : "";
                string rounded = double.IsInfinity(search._roundedMass) ? "" : search._roundedMass.ToString("F4");
                string counts = kind == AspSolverKind.Adjoint ?
                    $"{search._factorizations};{search._forwardCalls};{search._adjointCalls}" : ";;";
                string fallback = kind == AspSolverKind.Adjoint ? search._adjointFallback.ToString() : "";
                Console.WriteLine($"{width};{height};{depth};{seed};{intact};{limit};{kind};{mass};{r.SolverCalls};" +
                    $"{r.FirstFeasibleCall};{n};{r.Scenarios.Count};{ok};{search._continuousSteps};{search._continuousEvaluations};" +
                    $"{counts};{rounded};{r.OptimizationSeconds:F4};{variables};{fallback}");
            }
        }
    }
}
