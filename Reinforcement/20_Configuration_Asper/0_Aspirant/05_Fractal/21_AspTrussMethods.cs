using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Reinforcement.Aspirant
{
    internal delegate AspTrussRun AspSolveTruss(FModel model, AspFractalSettings settings, int selected, bool exclude,
        Action<string> status, CancellationToken token);

    internal sealed class AspTrussMethod
    {
        internal AspTrussMethod(AspSolverKind kind, string name, AspSolveTruss solve,
            bool supportsBudget, bool supportsManualFailure, bool supportsFractalStart = true)
        {
            Kind = kind;
            Name = name;
            Solve = solve;
            SupportsBudget = supportsBudget;
            SupportsManualFailure = supportsManualFailure;
            SupportsFractalStart = supportsBudget && supportsFractalStart;
        }

        public AspSolverKind Kind { get; }
        public string Name { get; }
        internal AspSolveTruss Solve { get; }
        internal bool SupportsBudget { get; }
        internal bool SupportsManualFailure { get; }
        internal bool SupportsFractalStart { get; }
    }

    internal static class AspTrussMethods
    {
        internal static IReadOnlyList<AspTrussMethod> All { get; } = Array.AsReadOnly(new[]
        {
            new AspTrussMethod(AspSolverKind.Fractal, "Фрактальный",
                (m, s, selected, exclude, status, token) => AspTrussOptimization.Run(m, s, selected, exclude, status, token),
                supportsBudget: false, supportsManualFailure: true),
            new AspTrussMethod(AspSolverKind.Exhaustive, "Полный перебор",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.Run(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.AlternatePaths, "Резервные пути + направленный поиск",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunAlternatePaths(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.AdaptiveGraph, "Адаптивная графовая оптимизация",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunAdaptiveGraph(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.HybridGraph, "АГО-С — графовый + сопряжённый L-BFGS",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunHybrid(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Multiscale, "АГО-С/М — один старт",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunMultiscale(m, s, false, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.MultiStart, "АГО-С/М-МС — мультистарт",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunMultiscale(m, s, true, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Ntp, "НТП-У — топология и сечения по усилиям",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunNtp(m, s, false, status, token),
                supportsBudget: true, supportsManualFailure: false, supportsFractalStart: false),
            new AspTrussMethod(AspSolverKind.MultiNtp, "АГО-С/М-МС + НТП-У",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunNtp(m, s, true, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Neighborhood, "Поиск по окрестностям",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunNeighborhood(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Annealing, "Имитация отжига",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunAnnealing(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Continuous, "Непрерывная оптимизация L-BFGS",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunContinuous(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false),
            new AspTrussMethod(AspSolverKind.Adjoint, "L-BFGS с сопряжёнными переменными",
                (m, s, _, exclude, status, token) => AspDiscreteTrussSearch.RunAdjoint(m, s, status, token),
                supportsBudget: true, supportsManualFailure: false)
        });

        internal static AspTrussMethod Get(AspSolverKind kind) => All.FirstOrDefault(m => m.Kind == kind)
            ?? throw new InvalidOperationException("Неизвестный метод оптимизации фермы.");
    }
}

