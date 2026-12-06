using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;

namespace Reinforcement.Aspirant
{
    /// <summary>Фоновый расчёт схемы и сценариев, затем показ исходного варианта в Revit.</summary>
    public static class AspFractalRunner
    {
        private static readonly object RunLock = new object();
        private static CancellationTokenSource _running;

        public static bool IsRunning
        {
            get { lock (RunLock) return _running != null; }
        }

        public static void Start(Document document, FModel model, AspFractalSettings settings, int selectedBarIndex,
                                 long[] beamIds, AspFractalWindow window)
        {
            AspFractalSession.EnsureEvent();
            lock (RunLock)
            {
                if (_running != null) throw new InvalidOperationException("Расчёт уже выполняется.");
                var cancellation = new CancellationTokenSource();
                _running = cancellation;
                Task.Run(() => RunAsync(document, model, settings, selectedBarIndex, beamIds, window, cancellation));
            }
        }

        public static void Stop()
        {
            lock (RunLock)
            {
                if (_running != null) _running.Cancel();
            }
        }

        private static async Task RunAsync(Document document, FModel model, AspFractalSettings settings, int selectedBarIndex,
                                          long[] beamIds, AspFractalWindow window,
                                          CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            try
            {
                window.SetStatus("МКЭ. Расчёт исходной схемы…");
                window.SetDetail("Пространственная линейно-упругая рама с жёсткими узлами.");

                var solver = new FCgSolver();
                var lastUpdate = Stopwatch.StartNew();
                var baseline = solver.Solve(model, 1e-8, 20000, (iteration, residual) =>
                {
                    if (lastUpdate.ElapsedMilliseconds < 700) return;
                    lastUpdate.Restart();
                    window.SetDetail(string.Format("Итерация {0}, относительная невязка {1:E2}.",
                        iteration, residual));
                }, -1, token);
                if (!baseline.Converged)
                {
                    window.SetStatus("Равновесие исходной схемы не подтверждено.");
                    window.SetDetail(baseline.Message);
                    return;
                }

                window.SetDetail("Выделение силовых путей между опорами.");
                var paths = FFractalAnalysis.FindLoadPaths(model, baseline.AxialForces, token);
                var scenarios = FFractalAnalysis.CheckBarFailures(model, baseline, paths,
                    settings.FailureScenarioCount, selectedBarIndex, (number, bar) =>
                    {
                        window.SetDetail(string.Format("Сценарий {0}. Проверяется стержень №{1}, Id {2}.",
                            number, bar + 1, beamIds[bar]));
                    }, token);

                double scale = settings.AutoScale && baseline.MaxTranslation > 0
                    ? Math.Min(settings.MaxScale, 0.03 * model.GetSize() / baseline.MaxTranslation)
                    : 1.0;
                int frames = Math.Max(1, settings.Frames);
                string summary = BuildSummary(model, baseline, scale, paths, scenarios, beamIds);
                window.SetDetail(summary);
                int skipped = 0;
                for (int frame = 1; frame <= frames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    var watch = Stopwatch.StartNew();
                    double fraction = (double)frame / frames;
                    skipped = await AspFractalSession.ApplyFrameAsync(document, baseline.U, fraction * scale, token)
                        .ConfigureAwait(false);
                    window.SetProgress(fraction);
                    window.SetStatus(string.Format("Исходная схема. Кадр {0} из {1}.", frame, frames));

                    var remaining = TimeSpan.FromSeconds(settings.IntervalSeconds) - watch.Elapsed;
                    if (remaining > TimeSpan.Zero && frame < frames)
                        await Task.Delay(remaining, token).ConfigureAwait(false);
                }
                window.SetStatus("Расчёт завершён.");
                if (skipped > 0)
                    window.SetDetail(summary + "\nБалки без доступных точек размещения: " + skipped + ".");
            }
            catch (OperationCanceledException)
            {
                window.SetStatus("Расчёт остановлен.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                window.SetStatus("Ошибка расчёта или показа: " + ex.Message);
            }
            finally
            {
                window.SetFinished();
                lock (RunLock)
                {
                    _running = null;
                    cancellation.Dispose();
                }
            }
        }

        private static string BuildSummary(FModel model, FSolverResult baseline, double scale,
            ISet<int> paths, IList<FBarFailureResult> scenarios, long[] beamIds)
        {
            var output = new StringBuilder();
            output.AppendFormat("Масса {0:F2} т, итераций {1}, невязка {2:E2}. Стержней в силовых путях {3}.",
                model.GetMassKg() / 1000, baseline.Iterations, baseline.Residual, paths.Count);
            output.AppendLine();
            output.AppendFormat("Макс. перемещение {0:F2} мм (показ ×{1:F2}), |N| {2:F1} кН, |M| {3:F1} кН·м, ΣRz {4:F1} кН.",
                baseline.MaxTranslation, scale, baseline.MaxAxialForce / 1000,
                baseline.MaxBendingMoment / 1e6, baseline.TotalReactionZ / 1000);
            if (scenarios.Count == 0) return output.ToString();

            output.AppendLine().AppendLine("Квазистатическая проверка одиночных удалений при тех же нагрузках.");
            foreach (var scenario in scenarios)
            {
                var result = scenario.Solution;
                output.AppendFormat("№{0}, Id {1}, уровень {2}. ", scenario.BarIndex + 1,
                    beamIds[scenario.BarIndex], model.Bars[scenario.BarIndex].Level);
                if (result.Converged)
                {
                    output.AppendFormat("Макс. перемещение {0:F2} мм, |N| {1:F1} кН, |M| {2:F1} кН·м.",
                        result.MaxTranslation, result.MaxAxialForce / 1000, result.MaxBendingMoment / 1e6);
                    if (baseline.MaxTranslation > 1e-9)
                        output.AppendFormat(" Отношение перемещений {0:F2}.",
                            result.MaxTranslation / baseline.MaxTranslation);
                }
                else
                {
                    output.Append("Равновесие не подтверждено. ").Append(result.Message);
                }
                output.AppendLine();
            }
            return output.ToString().TrimEnd();
        }
    }
}
