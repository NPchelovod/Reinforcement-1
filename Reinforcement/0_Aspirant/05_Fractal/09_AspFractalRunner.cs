using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;

namespace Reinforcement.Aspirant
{
    public static class AspFractalRunner
    {
        private static readonly object RunLock = new object();
        private static CancellationTokenSource _running;
        private static Document _runningDocument;

        public static bool IsRunning
        {
            get { lock (RunLock) return _running != null; }
        }

        internal static void Start(Document document, AspFractalSession.DocumentScheme scheme, AspFractalSettings settings,
            int selectedBar, bool exclude, AspFractalWindow window)
        {
            AspFractalSession.EnsureEvent();
            lock (RunLock)
            {
                if (_running != null) throw new InvalidOperationException("Расчёт уже выполняется.");
                var archive = scheme.Archive;
                var cancellation = new CancellationTokenSource();
                _running = cancellation;
                _runningDocument = document;
                Task.Run(() => RunAsync(document, scheme, archive, settings, selectedBar, exclude, window, cancellation));
            }
        }

        internal static bool Stop(Document document)
        {
            lock (RunLock)
            {
                if (_running == null || document == null || !document.Equals(_runningDocument)) return false;
                _running.Cancel();
                return true;
            }
        }

        private static async Task RunAsync(Document document, AspFractalSession.DocumentScheme scheme, AspArchive archive,
            AspFractalSettings settings, int selectedBar, bool exclude, AspFractalWindow window, CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            bool saved = false;
            try
            {
                var model = archive.CreateModel(settings);
                int excluded = exclude ? selectedBar : -1;
                window.SetStatus(exclude ? "МКЭ. Расчёт с исключённым стержнем…" : "МКЭ. Расчёт исходной схемы…");
                window.SetDetail("Пространственная линейно-упругая рама с жёсткими узлами.");

                var solver = new FCgSolver();
                var lastUpdate = Stopwatch.StartNew();
                var baseline = solver.Solve(model, 1e-8, 20000, (iteration, residual) =>
                {
                    if (lastUpdate.ElapsedMilliseconds < 700) return;
                    lastUpdate.Restart();
                    window.SetDetail($"Итерация {iteration}, относительная невязка {residual:E2}.");
                }, excluded, token);

                var paths = baseline.Converged ? FFractalAnalysis.FindLoadPaths(model, baseline.AxialForces, token, excluded) : null;
                var cases = new List<AspResultCase>
                {
                    MakeCase(model, settings, baseline, excluded, paths)
                };
                IList<FBarFailureResult> scenarios = Array.Empty<FBarFailureResult>();
                if (baseline.Converged && !exclude)
                {
                    scenarios = FFractalAnalysis.CheckBarFailures(model, baseline, paths, settings.FailureScenarioCount, selectedBar,
                        (number, bar) => window.SetDetail($"Сценарий {number}. Проверяется стержень №{bar + 1}."), token);
                    cases.AddRange(scenarios.Select(item => MakeCase(model, settings, item.Solution, item.BarIndex, null)));
                }

                int numberOfRun = archive.Calculations.Select(item => item.Number).DefaultIfEmpty().Max() + 1;
                var run = new AspCalculation
                {
                    Number = numberOfRun,
                    Settings = settings.ToText(),
                    Nodes = model.Nodes.ToArray(),
                    Bars = model.Bars.ToArray(),
                    Cases = cases.ToArray(),
                    Summary = BuildSummary(model, cases[0], scenarios, archive.Beams)
                };
                var updated = archive.Copy();
                updated.Calculations = archive.Calculations.Concat(new[] { run }).ToArray();
                updated.Validate();
                var payload = AspArchiveFiles.Pack(updated);
                await AspFractalSession.StoreCalculationAsync(document, scheme, updated, payload, token).ConfigureAwait(false);
                saved = true;
                window.PublishCalculation(scheme, run);

                if (!baseline.Converged)
                {
                    window.SetStatus(run.Title + " сохранён. Равновесие не подтверждено.");
                    return;
                }

                int skipped = 0;
                for (int frame = 1; frame <= settings.Frames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    var watch = Stopwatch.StartNew();
                    double fraction = (double)frame / settings.Frames;
                    skipped = await AspFractalSession.ApplyFrameAsync(document, scheme, run, cases[0],
                            fraction * cases[0].Scale, frame == settings.Frames, token).ConfigureAwait(false);
                    window.SetProgress(fraction);
                    window.SetStatus($"{run.Title}. Кадр {frame} из {settings.Frames}.");
                    var remaining = TimeSpan.FromSeconds(settings.IntervalSeconds) - watch.Elapsed;
                    if (remaining > TimeSpan.Zero && frame < settings.Frames)
                        await Task.Delay(remaining, token).ConfigureAwait(false);
                }
                window.SetStatus(skipped == 0 ? run.Title + " сохранён."
                    : $"{run.Title} сохранён. Балок без доступных точек: {skipped}.");
            }
            catch (OperationCanceledException)
            {
                window.SetStatus(saved ? "Показ остановлен. Расчёт сохранён." : "Расчёт остановлен.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                window.SetStatus(saved ? "Расчёт сохранён. Ошибка показа: " + ex.Message : "Ошибка расчёта: " + ex.Message);
            }
            finally
            {
                lock (RunLock)
                {
                    _running = null;
                    _runningDocument = null;
                    cancellation.Dispose();
                }
                window.SetFinished();
            }
        }

        private static AspResultCase MakeCase(FModel model, AspFractalSettings settings, FSolverResult solution,
            int excludedBar, ISet<int> paths) =>
            new AspResultCase(excludedBar < 0 ? "Полная схема" : "Без стержня №" + (excludedBar + 1), solution, excludedBar, paths)
            {
                Scale = settings.AutoScale && solution.Converged && solution.MaxTranslation > 0
                    ? Math.Min(settings.MaxScale, 0.03 * model.GetSize() / solution.MaxTranslation) : 1.0
            };

        private static string BuildSummary(FModel model, AspResultCase main, IList<FBarFailureResult> scenarios, AspBeamIdentity[] beams)
        {
            var baseline = main.Solution;
            var output = new StringBuilder(main.Name).AppendLine();
            if (!baseline.Converged) return output.AppendLine("Равновесие не подтверждено.").Append(baseline.Message).ToString();
            output.AppendFormat("Масса исходной сетки {0:F2} т, итераций {1}, невязка {2:E2}. Стержней в силовых путях {3}.",
                model.GetMassKg() / 1000, baseline.Iterations, baseline.Residual, main.Paths.Count);
            output.AppendLine();
            output.AppendFormat("Макс. |Uz| {0:F2} мм, |U| {1:F2} мм (показ ×{2:F2}), |N| {3:F1} кН, |M| {4:F1} кН·м.",
                baseline.MaxVerticalDisplacement, baseline.MaxTranslation, main.Scale, baseline.MaxAxialForce / 1000,
                baseline.MaxBendingMoment / 1e6);
            output.AppendLine();
            output.AppendFormat("ΣFz {0:F3} кН, ΣRz {1:F3} кН, дисбаланс по Z {2:E2} Н.",
                baseline.TotalAppliedLoadZ / 1000, baseline.TotalReactionZ / 1000, baseline.VerticalEquilibriumError);
            if (scenarios.Count == 0) return output.ToString();

            output.AppendLine().AppendLine("Квазистатическая проверка одиночных удалений при тех же нагрузках.");
            foreach (var scenario in scenarios)
            {
                var result = scenario.Solution;
                output.AppendFormat("№{0}, Id {1}, уровень {2}. ", scenario.BarIndex + 1,
                    beams[scenario.BarIndex].RevitId, model.Bars[scenario.BarIndex].Level);
                if (result.Converged)
                {
                    output.AppendFormat("Макс. |Uz| {0:F2} мм, |N| {1:F1} кН, |M| {2:F1} кН·м.",
                        result.MaxVerticalDisplacement, result.MaxAxialForce / 1000, result.MaxBendingMoment / 1e6);
                    if (baseline.MaxVerticalDisplacement > 1e-9)
                        output.AppendFormat(" Отношение |Uz| {0:F2}.", result.MaxVerticalDisplacement / baseline.MaxVerticalDisplacement);
                }
                else output.Append("Равновесие не подтверждено. ").Append(result.Message);
                output.AppendLine();
            }
            return output.ToString().TrimEnd();
        }
    }
}
