using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    /// <summary>Фоновый расчёт фрактальной схемы и пошаговый показ деформирования.</summary>
    public static class AspFractalRunner
    {
        public static void Start(FModel model, AspFractalSettings settings)
        {
            AspFractalSession.EnsureEvent();
            AspFractalSession.Cancellation = new CancellationTokenSource();
            var token = AspFractalSession.Cancellation.Token;
            Task.Run(() => Run(model, settings, token));
        }

        private static void Run(FModel model, AspFractalSettings settings, CancellationToken token)
        {
            var window = AspFractalSession.Window;
            try
            {
                if (window != null)
                {
                    window.SetStatus("МКЭ: сборка матрицы жёсткости…");
                    window.SetDetail("Жёсткие узлы, 12 степеней свободы на стержень.");
                }

                var solver = new FCgSolver();
                var lastUpdate = DateTime.MinValue;
                var result = solver.Solve(model, 1e-8, 20000,
                    delegate(int iteration, double residual)
                    {
                        if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                        if (window == null) return;
                        if ((DateTime.Now - lastUpdate).TotalMilliseconds < 700) return;
                        lastUpdate = DateTime.Now;
                        window.SetDetail(string.Format(
                            "Сопряжённые градиенты: {0} итераций, относительная невязка {1:E2}",
                            iteration, residual));
                    });

                AspFractalSession.U = result.U;

                double maxU = result.MaxTranslation;
                double diag = model.GetSize();
                double scale = settings.AutoScale
                    ? Math.Min(settings.MaxScale, 0.03 * diag / Math.Max(maxU, 1e-12))
                    : 1.0;
                AspFractalSession.Scale = scale;

                int frames = Math.Max(1, settings.Frames);
                if (window != null)
                {
                    window.SetStatus(result.Converged
                        ? "Решение получено. Показ деформирования."
                        : "Решение не сошлось. Показ деформирования.");
                    window.SetDetail(string.Format(
                        "Итераций: {0}; невязка {1:E2}; максимум перемещений {2:F2} мм; масштаб показа 1:{3:F0}.",
                        result.Iterations, result.Residual, result.MaxTranslation, scale));
                }

                for (int frame = 1; frame <= frames; frame++)
                {
                    if (token.IsCancellationRequested) break;

                    var stopwatch = Stopwatch.StartNew();
                    AspFractalSession.Factor = (double)frame / frames;
                    AspFractalSession.Applied.Reset();
                    if (AspFractalSession.Event != null) AspFractalSession.Event.Raise();

                    try { AspFractalSession.Applied.Wait(15000, token); }
                    catch (OperationCanceledException) { break; }

                    if (window != null)
                    {
                        window.SetProgress((double)frame / frames);
                        window.SetStatus(string.Format("Шаг нагружения {0} из {1} ({2:P0})",
                            frame, frames, (double)frame / frames));
                    }

                    double remaining = settings.IntervalSeconds - stopwatch.Elapsed.TotalSeconds;
                    if (remaining > 0 && frame < frames)
                    {
                        if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(remaining))) break;
                    }
                }

                if (window != null)
                {
                    window.SetFinished();
                    if (token.IsCancellationRequested)
                    {
                        window.SetStatus("Расчёт остановлен.");
                    }
                    else
                    {
                        window.SetProgress(1.0);
                        window.SetStatus("Готово.");
                        window.SetDetail(BuildSummary(model, result, scale));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (window != null)
                {
                    window.SetFinished();
                    window.SetStatus("Расчёт остановлен.");
                }
            }
            catch (Exception ex)
            {
                AspFractalSession.LastError = ex.Message;
                AppErrors.LogError(ex);
                if (window != null)
                {
                    window.SetFinished();
                    window.SetStatus("Ошибка расчёта: " + ex.Message);
                    window.SetDetail("Подробности — в журнале ошибок плагина.");
                }
            }
        }

        private static string BuildSummary(FModel model, FSolverResult result, double scale)
        {
            return string.Format(
                "Стержней: {0}; узлов: {1}; масса: {2:F2} т; итераций: {3}; невязка: {4:E2}.\n" +
                "Максимум перемещений: {5:F2} мм (масштаб показа 1:{6:F0}); максимальное усилие: {7:F1} кН; " +
                "максимальный момент: {8:F1} кН·м; сумма реакций: {9:F1} кН; не перенесено: {10}.",
                model.Bars.Count, model.Nodes.Count, model.GetMassKg() / 1000.0,
                result.Iterations, result.Residual, result.MaxTranslation, scale,
                result.MaxAxialForce / 1000.0, result.MaxBendingMoment / 1e6,
                result.TotalReactionZ / 1000.0, AspFractalSession.ApplyFailures);
        }
    }
}
