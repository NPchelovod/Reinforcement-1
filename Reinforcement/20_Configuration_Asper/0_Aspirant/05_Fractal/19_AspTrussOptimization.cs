using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal sealed class AspTrussEnvelope
    {
        internal readonly double[] Minimum, Maximum, Importance, CompressionPenalty;

        internal AspTrussEnvelope(FModel model, FSolverResult baseline, IEnumerable<FBarFailureResult> scenarios,
            AspFractalSettings settings)
        {
            Minimum = (double[])baseline.AxialForces.Clone();
            Maximum = (double[])baseline.AxialForces.Clone();
            foreach (var scenario in scenarios.Where(s => s.Solution.Converged))
            {
                var removed = new HashSet<int>(scenario.Solution.RemovedNodes ?? Array.Empty<int>());
                foreach (var bar in model.Bars.Where(b => AspTrussSolver.IsActive(b, scenario.BarIndex, removed)))
                {
                    double n = scenario.Solution.AxialForces[bar.Index];
                    Minimum[bar.Index] = Math.Min(Minimum[bar.Index], n);
                    Maximum[bar.Index] = Math.Max(Maximum[bar.Index], n);
                }
            }
            Importance = new double[model.Bars.Count];
            CompressionPenalty = new double[model.Bars.Count];
            foreach (var bar in model.Bars.Where(b => !b.Disabled))
            {
                double length = (model.Nodes[bar.NodeA].Position - model.Nodes[bar.NodeB].Position).Length;
                var resistance = new AspTrussResistance(model, bar, length, settings);
                CompressionPenalty[bar.Index] = resistance.Tension / resistance.Compression;
                Importance[bar.Index] = Math.Max(resistance.Utilization(Minimum[bar.Index]), resistance.Utilization(Maximum[bar.Index]));
            }
        }
    }

    internal sealed class AspTrussRun
    {
        internal FSolverResult Baseline;
        internal IList<FBarFailureResult> Scenarios = Array.Empty<FBarFailureResult>();
        internal string Summary;
        internal AspTrussRun Initial;
        internal bool SearchCompleted;
        internal bool Interrupted;
        internal AspMassPoint[] MassHistory = Array.Empty<AspMassPoint>();
        internal double? OptimizationSeconds;
        internal FModel Model;
    }

    internal static class AspTrussOptimization
    {
        internal static AspTrussRun Run(FModel model, AspFractalSettings settings, int selected, bool onlySelected,
            Action<string> status, CancellationToken token, bool pruneOtherBars = true)
        {
            var watch = Stopwatch.StartNew();
            var massHistory = new List<AspMassPoint>();
            settings.ValidateTruss();
            var prototype = model.Bars.Select(b => b.Copy()).ToArray();
            double initialMass = model.GetMassKg();
            // Rebuild candidate self weights from the unloaded external vector, retaining imported nodal loads.
            var external = model.GetLoadVector();
            ApplyWeight(model, settings, external, -1);
            foreach (var bar in model.Bars)
            {
                bar.StiffnessFactor = onlySelected && settings.TrussCheckSp16 ? 1 : Math.Pow(settings.TrussLevelRatio, bar.Level);
                bar.E = settings.E_MPa * bar.StiffnessFactor;
            }
            var seed = AspTrussSolver.Solve(model, -1, null, true, token);
            if (!seed.Converged || seed.RemovedNodes.Length > 0)
                return new AspTrussRun { Baseline = seed, Summary = "Исходная ферма геометрически изменяема или равновесие не подтверждено. Подбор сечений остановлен." };

            if (onlySelected)
                return new AspTrussRun
                {
                    Baseline = AspTrussSolver.Solve(model, selected, seed, settings.AllowLocalLoss, token, settings.MaxLostNodes, settings.FailurePullDown),
                    Summary = settings.TrussCheckSp16
                        ? "Ручной отказ при исходных трубах. " + settings.TrussChecks + "\n" + settings.FailureLoading
                        : "Ручной отказ при исходной условной жёсткости. Запустите полный расчёт для подбора труб.\n" + settings.FailureLoading
                };

            var paths = SelectScenarios(model, seed, settings, selected, token).ToArray();
            var seedCases = EvaluateFailures(model, seed, paths, settings, token);
            var hierarchy = new AspTrussEnvelope(model, seed, seedCases, settings);
            var original = new FModel();
            original.Nodes.AddRange(model.Nodes.Select(n => n.Copy()));
            original.Bars.AddRange(model.Bars.Select(b => b.Copy()));
            var pairs = settings.Geometry == FractalGeometry.Flat
                ? FindCrossedDiagonals(model) : Array.Empty<(int First, int Second)>();
            var planGroups = FindPlanCrossings(model);
            bool hasCrossings = pairs.Length > 0 || planGroups.Length > 0;
            var protectedDiagonals = new HashSet<int>(pairs.SelectMany(pair => new[] { pair.First, pair.Second }));
            protectedDiagonals.UnionWith(planGroups.SelectMany(group => group.Select(b => b.Index)));
            var layout = hasCrossings ? ChooseSingleDiagonals(model, settings, pairs, planGroups, hierarchy,
                external, selected, status, token) : seed;
            var layoutCases = layout.Converged
                ? EvaluateFailures(model, layout, SelectScenarios(model, layout, settings, selected, token), settings, token)
                : Array.Empty<FBarFailureResult>();
            if (layout.Converged && hasCrossings)
                hierarchy = new AspTrussEnvelope(model, layout, layoutCases, settings);

            var groups = MakePipeGroups(model, hierarchy, 1);
            var catalog = settings.GetTrussPipes();
            var indices = new int[groups.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                double target = prototype[groups[i][0].Index].A * Math.Pow(settings.TrussLevelRatio, groups[i][0].Level);
                if (settings.TrussCheckSp16)
                {
                    indices[i] = Enumerable.Range(0, catalog.Length)
                        .Where(j => groups[i].All(bar =>
                        {
                            double length = (model.Nodes[bar.NodeA].Position - model.Nodes[bar.NodeB].Position).Length;
                            var pipe = catalog[j];
                            var resistance = new AspTrussResistance(model, bar, length, pipe.Area, pipe.Inertia, settings);
                            return resistance.Utilization(hierarchy.Minimum[bar.Index]) <= 1 &&
                                resistance.Utilization(hierarchy.Maximum[bar.Index]) <= 1;
                        }))
                        .OrderBy(j => Math.Abs(catalog[j].Area - target)).DefaultIfEmpty(catalog.Length - 1).First();
                    continue;
                }
                double areaNeeded = groups[i].Max(b =>
                    Math.Max(hierarchy.Maximum[b.Index], -hierarchy.Minimum[b.Index]) / settings.TrussResistanceMPa);
                double inertiaNeeded = groups[i].Max(b =>
                {
                    var axis = model.Nodes[b.NodeA].Position - model.Nodes[b.NodeB].Position;
                    return Math.Max(0, -hierarchy.Minimum[b.Index]) * settings.TrussBucklingReserve *
                        axis.Dot(axis) / (Math.PI * Math.PI * settings.E_MPa);
                });
                indices[i] = Enumerable.Range(0, catalog.Length)
                    .Where(j => catalog[j].Area >= areaNeeded && catalog[j].Inertia >= inertiaNeeded)
                    .OrderBy(j => Math.Abs(catalog[j].Area - target)).DefaultIfEmpty(catalog.Length - 1).First();
            }
            bool[] active = model.Bars.Select(b => !b.Disabled).ToArray();
            var layoutActive = (bool[])active.Clone();
            int evaluations = 0;
            var required = new HashSet<int>(hasCrossings ? layoutCases.Select(c => c.BarIndex) : paths);
            var accepted = Evaluate(indices, active, required);
            if (!accepted.Feasible)
            {
                // Large uniform seed; subsequent downward search chooses distinct sections per level.
                for (int i = 0; i < indices.Length; i++) indices[i] = catalog.Length - 1;
                accepted = Evaluate(indices, active, required);
            }
            Record(accepted);
            Reduce(accepted, 100, pruneOtherBars);

            Candidate Reduce(Candidate candidateResult, int budget, bool prune)
            {
                if (!candidateResult.Feasible) return candidateResult;
                for (int pass = 0; pass < 3 && evaluations < budget; pass++)
                {
                    int previous = evaluations;
                    double previousMass = candidateResult.Mass;
                    foreach (int g in Enumerable.Range(0, groups.Length).OrderBy(i => groups[i].Max(b => hierarchy.Importance[b.Index])))
                    {
                        // Explore smaller areas, including wider/thinner pipes with better Euler resistance.
                        int current = indices[g];
                        int stride = Math.Max(1, current / 8);
                        var candidates = Enumerable.Range(0, current).Where(i => i % stride == 0 || i >= current - 3);
                        foreach (int candidate in candidates)
                        {
                            if (evaluations >= budget) break;
                            indices[g] = candidate;
                            var trial = Evaluate(indices, active, required);
                            if (trial.Feasible && trial.Mass < candidateResult.Mass - 1e-6)
                            {
                                candidateResult = trial;
                                Record(trial);
                                current = candidate;
                                break;
                            }
                        }
                        indices[g] = current;
                    }
                    if (prune)
                    {
                        foreach (int bar in Enumerable.Range(0, model.Bars.Count)
                            .Where(i => active[i] && !required.Contains(i) && !protectedDiagonals.Contains(i)
                                && !IsPerimeterFrameBar(model, model.Bars[i]))
                            .OrderBy(i => candidateResult.Envelope.Importance[i]).ThenBy(i => i).Take(8).ToArray())
                        {
                            if (evaluations >= budget) break;
                            active[bar] = false;
                            var trial = Evaluate(indices, active, required);
                            if (trial.Feasible && trial.Mass < candidateResult.Mass - 1e-6)
                            {
                                candidateResult = trial;
                                Record(trial);
                            }
                            else active[bar] = true;
                        }
                    }
                    if (previous == evaluations || candidateResult.Mass >= previousMass - 1e-6) break;
                }
                return candidateResult;
            }

            var final = Evaluate(indices, active, required);
            if (final.Baseline.Converged)
            {
                foreach (int bar in SelectScenarios(model, final.Baseline, settings, selected, token))
                    required.Add(bar);
                final = Evaluate(indices, active, required);
                // A newly selected failure can expose a force path lost during pruning.
                // A section change alone cannot restore that path.
                foreach (int bar in Enumerable.Range(0, active.Length).Where(i => layoutActive[i] && !active[i])
                    .OrderByDescending(i => hierarchy.Importance[i]).ToArray())
                {
                    if (final.Baseline.Converged && final.Scenarios.All(s => settings.AcceptsLoss(model, s.Solution)))
                        break;
                    active[bar] = true;
                    final = Evaluate(indices, active, required);
                }
                // Re-check updated force paths. Search for a strengthening that retains previously tested scenarios.
                for (int step = 0; !final.Feasible && step < groups.Length; step++)
                {
                    if (final.Scenarios.Any(s => !settings.AcceptsLoss(model, s.Solution))) break;
                    int group = Enumerable.Range(0, groups.Length).Where(i => indices[i] < catalog.Length - 1)
                        .OrderByDescending(i => groups[i].Max(b => final.Envelope.Importance[b.Index])).DefaultIfEmpty(-1).First();
                    if (group < 0) break;
                    indices[group] = catalog.Length - 1;
                    final = Evaluate(indices, active, required);
                }
            }
            if (final.Feasible && settings.TrussPipeTypesPerLevel > 1)
            {
                var refinedGroups = MakePipeGroups(model, final.Envelope, settings.TrussPipeTypesPerLevel);
                if (refinedGroups.Length > groups.Length)
                {
                    var uniformGroups = groups;
                    var uniformIndices = indices;
                    var uniformScenarios = new HashSet<int>(required);
                    double uniformMass = final.Mass;
                    var byLevel = Enumerable.Range(0, groups.Length).ToDictionary(i => groups[i][0].Level, i => indices[i]);
                    groups = refinedGroups;
                    indices = groups.Select(g => byLevel[g[0].Level]).ToArray();
                    Reduce(final, evaluations + 100, false);
                    final = Evaluate(indices, active, required);
                    if (final.Feasible && final.Mass < uniformMass - 1e-6)
                    {
                        foreach (int bar in SelectScenarios(model, final.Baseline, settings, selected, token))
                            required.Add(bar);
                        final = Evaluate(indices, active, required);
                    }
                    if (!final.Feasible || final.Mass >= uniformMass - 1e-6)
                    {
                        groups = uniformGroups;
                        indices = uniformIndices;
                        required = uniformScenarios;
                        final = Evaluate(indices, active, required);
                    }
                }
            }

            var summary = new StringBuilder()
                .AppendLine(final.Feasible ? "В пределах исследовательских ограничений подобран допустимый вариант." :
                    "Подбор не подтвердил допустимый вариант. Ниже последний проверенный вариант для диагностики.")
                .AppendFormat("Масса исходная / итоговая: {0:F1} / {1:F1} кг. Пробных расчётов сечений: {2}. Стержней исключено из итогового варианта: {3}.\n",
                    initialMass, final.Mass, evaluations, active.Count(a => !a))
                .AppendLine(settings.FailureCriterion)
                .AppendFormat("Прямоугольных ячеек с одним направлением в плане: {0}.\n", planGroups.Length)
                .AppendFormat("Вертикальных панелей с одним раскосом: {0}. Максимум типоразмеров на уровень: {1}. {2}\n",
                    pairs.Count(pair => active[pair.First] != active[pair.Second]), settings.TrussPipeTypesPerLevel, settings.TrussUseCatalog ?
                        "Подбор по рабочему сортаменту." : "Подбор по параметрическому ряду диаметров и толщин.")
                .AppendLine(settings.TrussChecks);
            if (!settings.IntactOnly) summary.AppendLine(settings.FailureLoading);
            summary.AppendFormat("Проверено сценариев отказа: {0}. Макс. потеря узлов за сценарий: {1}.\n",
                final.Scenarios.Count, final.Scenarios.Select(item => item.Solution.RemovedNodes.Length).DefaultIfEmpty().Max());
            if (final.Envelope != null)
            {
                foreach (var level in model.Bars.Where(b => !b.Disabled).GroupBy(b => b.Level).OrderBy(g => g.Key))
                foreach (var kept in level.GroupBy(settings.DisplayPipe).OrderBy(g => g.Key.Diameter).ThenBy(g => g.Key.Wall))
                {
                    var pipe = kept.Key;
                    var critical = kept.OrderByDescending(b => final.Envelope.Importance[b.Index]).First();
                    summary.AppendFormat("L{0}: Ø{1:F1}×{2:F1}, {3} шт.; критический №{4}, Nmin {5:F2}, Nmax {6:F2} кН; η {7:F3}.\n",
                        critical.Level, pipe.Diameter, pipe.Wall, kept.Count(), critical.Index + 1,
                        final.Envelope.Minimum[critical.Index] / 1000, final.Envelope.Maximum[critical.Index] / 1000,
                        final.Envelope.Importance[critical.Index]);
                }
            }

            Record(final);
            return new AspTrussRun
            {
                Baseline = final.Baseline, Scenarios = final.Scenarios, Summary = summary.ToString(),
                OptimizationSeconds = watch.Elapsed.TotalSeconds, MassHistory = massHistory.ToArray(),
                Initial = new AspTrussRun
                {
                    Baseline = seed, Scenarios = seedCases, Model = original,
                    Summary = "Исходная ферма с условным EA по уровням. Указанная масса относится к базовым сечениям."
                }
            };

            void Record(Candidate candidate)
            {
                if (candidate.Feasible)
                    AspMassPoint.Record(massHistory, watch.Elapsed.TotalSeconds, candidate.Mass);
            }

            Candidate Evaluate(int[] pipes, bool[] enabled, ISet<int> failures)
            {
                token.ThrowIfCancellationRequested();
                evaluations++;
                if (evaluations % 5 == 0) status?.Invoke($"Подбор уровней и проверка отказов. Вариант {evaluations}.");
                foreach (var bar in model.Bars) bar.Disabled = !enabled[bar.Index];
                for (int g = 0; g < groups.Length; g++)
                {
                    var pipe = catalog[pipes[g]];
                    foreach (var bar in groups[g])
                    {
                        SetPipe(bar, settings, pipe);
                    }
                }
                RestoreLoads(model, settings, external);
                var baseline = AspTrussSolver.Solve(model, -1, null, false, token);
                var result = new Candidate { Baseline = baseline, Mass = model.GetMassKg() };
                if (!baseline.Converged) return result;
                result.Scenarios = EvaluateFailures(model, baseline, failures, settings, token);
                result.Envelope = new AspTrussEnvelope(model, baseline, result.Scenarios, settings);
                result.Feasible = baseline.MaxTranslation <= settings.TrussDisplacementMm &&
                    result.Scenarios.All(s => settings.AcceptsLoss(model, s.Solution) &&
                        s.Solution.MaxTranslation <= settings.TrussDisplacementMm) &&
                    result.Envelope.Importance.All(value => value <= 1);
                return result;
            }
        }

        internal static IGrouping<int, FBar>[] FindPlanCrossings(FModel model) =>
            model.Bars.Where(b => !b.Disabled && b.PlanCrossing != 0)
                .GroupBy(b => Math.Abs(b.PlanCrossing)).OrderBy(group => group.Key).ToArray();

        internal static void ApplyHierarchySections(FModel model, AspFractalSettings settings)
        {
            settings.GetSection(out double area, out double inertia, out _, out _);
            foreach (var bar in model.Bars.Where(b => !b.Disabled))
            {
                // The same hierarchy of EA as the first fractal solve, expressed as similar tube sections.
                double factor = Math.Pow(settings.TrussLevelRatio, bar.Level);
                SetPipe(bar, settings, (area * factor, inertia * factor * factor));
            }
        }

        internal static void SetPipe(FBar bar, AspFractalSettings settings, (double Area, double Inertia) pipe)
        {
            bar.StiffnessFactor = 1;
            bar.E = settings.E_MPa;
            bar.G = settings.E_MPa / (2 * (1 + settings.PoissonRatio));
            bar.A = pipe.Area;
            bar.Iy = bar.Iz = pipe.Inertia;
            bar.J = 2 * pipe.Inertia;
            bar.MassPerMm = settings.DensityKgM3 * pipe.Area * 1e-9;
        }

        internal static (int First, int Second)[] FindCrossedDiagonals(FModel model)
        {
            int lowerCount = model.Nodes.Count / 2;
            if (model.Nodes.Count % 2 != 0 || Enumerable.Range(0, lowerCount).Any(i =>
            {
                var shift = model.Nodes[i + lowerCount].Position - model.Nodes[i].Position;
                return Math.Abs(shift.X) > 1e-6 || Math.Abs(shift.Y) > 1e-6 || shift.Z <= 0;
            }))
                return Array.Empty<(int First, int Second)>();

            var diagonals = new Dictionary<(int Lower, int Upper), int>();
            var pairs = new List<(int First, int Second)>();
            foreach (var bar in model.Bars.Where(b => !b.Disabled && b.Role == FBarRole.Diagonal))
            {
                int lower = Math.Min(bar.NodeA, bar.NodeB);
                int upper = Math.Max(bar.NodeA, bar.NodeB) - lowerCount;
                if (lower >= lowerCount || upper < 0 || lower == upper) continue;
                if (diagonals.TryGetValue((upper, lower), out int opposite))
                    pairs.Add((opposite, bar.Index));
                else
                    diagonals[(lower, upper)] = bar.Index;
            }
            return pairs.ToArray();
        }

        private static FSolverResult ChooseSingleDiagonals(FModel model, AspFractalSettings settings,
            (int First, int Second)[] pairs, IGrouping<int, FBar>[] planGroups, AspTrussEnvelope hierarchy,
            double[] external, int selected, Action<string> status, CancellationToken token)
        {
            var initialDisabled = model.Bars.Select(b => b.Disabled).ToArray();
            var planChoices = planGroups.Select(group =>
            {
                var positive = group.Where(b => b.PlanCrossing > 0).ToArray();
                var negative = group.Where(b => b.PlanCrossing < 0).ToArray();
                bool preferPositive = positive.Any(b => b.Index == selected) ||
                    (!negative.Any(b => b.Index == selected) &&
                    positive.Select(b => hierarchy.Importance[b.Index]).DefaultIfEmpty(-1).Max() >=
                    negative.Select(b => hierarchy.Importance[b.Index]).DefaultIfEmpty(-1).Max());
                return (Positive: positive, Negative: negative, PreferPositive: preferPositive);
            }).ToArray();
            bool[] chosen = null;
            FSolverResult best = null;
            int fewestFailures = int.MaxValue;
            for (int variant = 0; variant < 6; variant++)
            {
                token.ThrowIfCancellationRequested();
                status?.Invoke($"Выбор раскосов в плане и в вертикальных панелях. Вариант {variant + 1}.");
                foreach (var bar in model.Bars) bar.Disabled = initialDisabled[bar.Index];
                for (int i = 0; i < planChoices.Length; i++)
                {
                    var cell = planChoices[i];
                    if (cell.Positive.Length == 0 || cell.Negative.Length == 0) continue;
                    bool positive = ChooseOrientation(cell.PreferPositive, i, variant);
                    foreach (var bar in positive ? cell.Negative : cell.Positive) bar.Disabled = true;
                }
                for (int i = 0; i < pairs.Length; i++)
                {
                    var first = model.Bars[pairs[i].First];
                    var second = model.Bars[pairs[i].Second];
                    if (first.Disabled || second.Disabled) continue;
                    bool preferFirst = first.Index == selected || (second.Index != selected &&
                        hierarchy.Importance[first.Index] >= hierarchy.Importance[second.Index]);
                    if (ChooseOrientation(preferFirst, i + planChoices.Length, variant)) second.Disabled = true;
                    else first.Disabled = true;
                }
                RestoreLoads(model, settings, external);
                var baseline = AspTrussSolver.Solve(model, -1, null, false, token);
                int failures = int.MaxValue;
                if (baseline.Converged)
                {
                    var check = SelectScenarios(model, baseline, settings, selected, token);
                    failures = EvaluateFailures(model, baseline, check, settings, token)
                        .Count(s => !settings.AcceptsLoss(model, s.Solution));
                }
                if (best == null || failures < fewestFailures)
                {
                    chosen = model.Bars.Select(b => b.Disabled).ToArray();
                    best = baseline;
                    fewestFailures = failures;
                }
                if (fewestFailures == 0) break;
            }

            foreach (var bar in model.Bars) bar.Disabled = chosen[bar.Index];
            RestoreLoads(model, settings, external);
            return best;
        }

        private static bool ChooseOrientation(bool preferred, int index, int variant)
        {
            if (variant == 0) return preferred;
            if (variant == 1) return !preferred;
            return (((uint)index * 2654435761u) >> (27 + variant - 2) & 1u) == 0;
        }

        private static FBar[][] MakePipeGroups(FModel model, AspTrussEnvelope envelope, int limit)
        {
            var groups = new List<FBar[]>();
            foreach (var level in model.Bars.Where(b => !b.Disabled).GroupBy(b => b.Level).OrderBy(g => g.Key))
            {
                var ranked = level.OrderBy(b => envelope.Importance[b.Index]).ThenBy(b => b.Index).ToArray();
                int count = Math.Min(limit, ranked.Length);
                int first = 0;
                for (int i = 1; i < ranked.Length; i++)
                {
                    if (i * count / ranked.Length == first * count / ranked.Length ||
                        Math.Abs(envelope.Importance[ranked[i].Index] - envelope.Importance[ranked[i - 1].Index]) < 1e-8)
                        continue;
                    groups.Add(ranked.Skip(first).Take(i - first).ToArray());
                    first = i;
                }
                groups.Add(ranked.Skip(first).ToArray());
            }
            return groups.ToArray();
        }

        internal static void RestoreLoads(FModel model, AspFractalSettings settings, double[] external)
        {
            foreach (var node in model.Nodes)
            {
                int i = node.Index * 6;
                node.Fx = external[i];
                node.Fy = external[i + 1];
                node.Fz = external[i + 2];
            }
            ApplyWeight(model, settings, null, 1);
        }

        private static IEnumerable<int> SelectScenarios(FModel model, FSolverResult baseline, AspFractalSettings settings, int selected,
            CancellationToken token)
        {
            if (settings.IntactOnly || (settings.FailureScenarioCount == 0 && selected < 0)) yield break;
            var path = FFractalAnalysis.FindLoadPaths(model, baseline.AxialForces, token);
            if (selected >= 0 && !model.Bars[selected].Disabled) yield return selected;
            foreach (var bar in model.Bars.Where(b => !b.Disabled && b.Index != selected)
                .OrderByDescending(b => path.Contains(b.Index)).ThenByDescending(b => Math.Abs(baseline.AxialForces[b.Index]))
                .ThenBy(b => b.Index).Take(settings.FailureScenarioCount))
                yield return bar.Index;
        }

        private static IList<FBarFailureResult> EvaluateFailures(FModel model, FSolverResult baseline,
            IEnumerable<int> indices, AspFractalSettings settings, CancellationToken token) =>
            indices.Distinct().OrderBy(i => i).Select(i => new FBarFailureResult(i,
                AspTrussSolver.Solve(model, i, baseline, settings.AllowLocalLoss, token, settings.MaxLostNodes, settings.FailurePullDown))).ToArray();

        internal static void ApplyWeight(FModel model, AspFractalSettings settings, double[] vector, int sign)
        {
            if (!settings.IncludeSelfWeight) return;
            foreach (var bar in model.Bars.Where(b => !b.Disabled))
            {
                double length = (model.Nodes[bar.NodeA].Position - model.Nodes[bar.NodeB].Position).Length;
                double force = sign * length * bar.MassPerMm * 9.80665 / 2;
                if (vector != null)
                {
                    vector[bar.NodeA * 6 + 2] -= force;
                    vector[bar.NodeB * 6 + 2] -= force;
                }
                else
                {
                    model.Nodes[bar.NodeA].Fz -= force;
                    model.Nodes[bar.NodeB].Fz -= force;
                }
            }
        }

        /// <summary>
        /// Несущие стержни наружного контура (пояса и стойки по периметру) не удаляются
        /// при подборе. Это замыкает контур и сохраняет крайние стойки/пояса, которые
        /// могут иметь нулевое усилие в идеализированной ферме, но нужны в конструкции.
        /// Диагонали контура подбор по-прежнему может исключать.
        /// </summary>
        internal static bool IsPerimeterFrameBar(FModel model, FBar bar)
        {
            if (model == null || bar == null) return false;
            if (bar.Role == FBarRole.Diagonal || bar.Role == FBarRole.Surface) return false;
            if (bar.NodeA < 0 || bar.NodeB < 0 || bar.NodeA >= model.Nodes.Count || bar.NodeB >= model.Nodes.Count)
                return false;
            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (var node in model.Nodes)
            {
                if (node.X < minX) minX = node.X;
                if (node.X > maxX) maxX = node.X;
                if (node.Y < minY) minY = node.Y;
                if (node.Y > maxY) maxY = node.Y;
            }
            double tolerance = Math.Max(0.1, (maxX - minX + maxY - minY) * 1e-9);
            FNode a = model.Nodes[bar.NodeA];
            FNode b = model.Nodes[bar.NodeB];
            bool aX = Math.Abs(a.X - minX) <= tolerance || Math.Abs(a.X - maxX) <= tolerance;
            bool bX = Math.Abs(b.X - minX) <= tolerance || Math.Abs(b.X - maxX) <= tolerance;
            bool aY = Math.Abs(a.Y - minY) <= tolerance || Math.Abs(a.Y - maxY) <= tolerance;
            bool bY = Math.Abs(b.Y - minY) <= tolerance || Math.Abs(b.Y - maxY) <= tolerance;
            if (bar.Role == FBarRole.Vertical) return aX || aY;
            return (aX && bX) || (aY && bY);
        }

        private sealed class Candidate
        {
            internal FSolverResult Baseline;
            internal IList<FBarFailureResult> Scenarios = Array.Empty<FBarFailureResult>();
            internal AspTrussEnvelope Envelope;
            internal bool Feasible;
            internal double Mass;
        }
    }
}
