using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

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
            var archive = scheme.Archive;
            var cancellation = Begin(document);
            Task.Run(() => RunAsync(document, scheme, archive, settings, selectedBar, exclude, window, cancellation));
        }

        internal static void StartBuild(UIDocument uiDocument, AspFractalSettings settings, AspFractalWindow window)
        {
            var input = AspFractalBuildCommand.ReadInput(uiDocument, settings);
            var document = uiDocument.Document;
            var cancellation = Begin(document);
            Task.Run(() => BuildAsync(document, input, settings, window, cancellation));
        }

        private static CancellationTokenSource Begin(Document document)
        {
            lock (RunLock)
            {
                if (_running != null) throw new InvalidOperationException("Построение или расчёт уже выполняется.");
                AspFractalSession.EnsureEvent();
                _running = new CancellationTokenSource();
                _runningDocument = document;
                return _running;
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

        private static async Task BuildAsync(Document document, AspFractalBuildCommand.FractalInput input,
            AspFractalSettings settings, AspFractalWindow window, CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            try
            {
                window.SetStatus("Генерация расчётной сетки…");
                var archive = AspFractalBuildCommand.Prepare(input, settings, token);
                window.SetStatus($"Размещение в Revit. Стержней: {archive.Bars.Length}.");
                window.SetDetail(archive.Summary);
                var watch = Stopwatch.StartNew();
                int missingSections;
                using (var placement = new PlacementProgress(archive.Bars.Length, () => Cancel(cancellation)))
                    missingSections = await AspFractalSession.ReplaceAsync(document, archive, placement.Report, token)
                        .ConfigureAwait(false);

                string report = archive.Summary + $"\nРазмещение и запись в Revit: {watch.Elapsed.TotalSeconds:F2} с.";
                if (missingSections > 0)
                    report += $"\nУ {missingSections} стержней не удалось заполнить стороны сечения. Проверьте параметры экземпляра семейства.";
                window.PublishBuild(report);
            }
            catch (OperationCanceledException)
            {
                window.SetStatus("Построение остановлено. Изменения в модели отменены.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                window.SetStatus("Ошибка построения: " + ex.Message);
            }
            finally
            {
                Finish(window, cancellation);
            }
        }

        private static void Cancel(CancellationTokenSource expected)
        {
            lock (RunLock)
                if (ReferenceEquals(_running, expected)) expected.Cancel();
        }

        private static void Finish(AspFractalWindow window, CancellationTokenSource cancellation)
        {
            lock (RunLock)
            {
                _running = null;
                _runningDocument = null;
                cancellation.Dispose();
            }
            window.SetFinished();
        }

        private static async Task RunAsync(Document document, AspFractalSession.DocumentScheme scheme, AspArchive archive,
            AspFractalSettings settings, int selectedBar, bool exclude, AspFractalWindow window, CancellationTokenSource cancellation)
        {
            var token = cancellation.Token;
            bool saved = false;
            var method = AspTrussMethods.Get(settings.Solver);
            bool budgeted = settings.TrussMode && method.SupportsBudget;
            var resultsToken = budgeted ? CancellationToken.None : token;
            try
            {
                var calculationWatch = Stopwatch.StartNew();
                var model = archive.CreateModel(settings);
                int excluded = exclude ? selectedBar : -1;
                window.SetStatus(exclude ? "МКЭ. Расчёт с исключённым стержнем…" : "МКЭ. Расчёт исходной схемы…");
                window.SetDetail(settings.TrussMode ? "Шарнирная пространственная ферма. Проверка матрицы жёсткости." :
                    "Пространственная линейно-упругая рама с жёсткими узлами.");

                AspTrussRun truss = null;
                FSolverResult baseline;
                if (settings.TrussMode)
                {
                    truss = method.Solve(model, settings, selectedBar, exclude, window.SetDetail, token);
                    baseline = truss.Baseline;
                }
                else
                {
                    var solver = new FCgSolver();
                    var lastUpdate = Stopwatch.StartNew();
                    baseline = solver.Solve(model, 1e-8, 20000, (iteration, residual) =>
                    {
                        if (lastUpdate.ElapsedMilliseconds < 700) return;
                        lastUpdate.Restart();
                        window.SetDetail($"Итерация {iteration}, относительная невязка {residual:E2}.");
                    }, settings.FailurePullDown ? -1 : excluded, token);
                    if (excluded >= 0 && settings.FailurePullDown)
                    {
                        if (baseline.Converged)
                        {
                            var loads = AspFailureLoads.FromFrame(model, excluded, baseline);
                            baseline = solver.Solve(model, 1e-8, 20000, null, excluded, token, loads);
                        }
                        else baseline.Message = "PullDown: исходная схема не дала усилий до отказа. " + baseline.Message;
                    }
                }

                var lost = baseline.RemovedNodes == null ? null : new HashSet<int>(baseline.RemovedNodes);
                var paths = baseline.Converged && !(budgeted && token.IsCancellationRequested)
                    ? FFractalAnalysis.FindLoadPaths(model, baseline.AxialForces, resultsToken, excluded, lost) : null;
                var cases = new List<AspResultCase>
                {
                    MakeCase(model, settings, baseline, excluded, paths)
                };
                IList<FBarFailureResult> scenarios = truss?.Scenarios ?? Array.Empty<FBarFailureResult>();
                if (truss == null && baseline.Converged && !exclude && !settings.IntactOnly)
                {
                    scenarios = FFractalAnalysis.CheckBarFailures(model, baseline, paths, settings.FailureScenarioCount, selectedBar,
                        (number, bar) => window.SetDetail($"Сценарий {number}. Проверяется стержень №{bar + 1}."), token, settings.FailurePullDown);
                }
                cases.AddRange(scenarios.Select(item => MakeCase(model, settings, item.Solution, item.BarIndex, null)));

                void AddService(FModel target, FSolverResult strength, List<AspResultCase> list)
                {
                    if (!settings.Separate || list[0].ExcludedBar >= 0) return;
                    list[0].Name = "Целая · прочность";
                    if (strength.Service == null) return;
                    var serviceCase = MakeCase(target, settings, strength.Service, -1, null);
                    serviceCase.Name = "Целая · эксплуатационный прогиб";
                    serviceCase.Service = true;
                    list.Insert(1, serviceCase);
                }
                AddService(model, baseline, cases);
                if (settings.Separate && truss != null)
                {
                    if (exclude && baseline.Converged)
                        truss.Summary += settings.PassMovement(baseline, true)
                            ? "\nВертикальное перемещение в пределах L/30." : "\nПревышен предел L/30.";
                    if (scenarios.Any(c => c.Solution.Converged))
                    {
                        var critical = scenarios.Where(c => c.Solution.Converged)
                            .OrderByDescending(c => c.Solution.MaxVerticalDisplacement).First();
                        truss.Summary += $"\nОтказ №{critical.BarIndex + 1}. Наибольшее |Uz| {critical.Solution.MaxVerticalDisplacement:F3} мм при пределе {settings.FailureSpanMm/30:F3} мм.";
                    }
                }
                int numberOfRun = archive.Calculations.Select(item => item.Number).DefaultIfEmpty().Max() + 1;
                var savedRuns = new List<AspCalculation>(archive.Calculations);
                if (truss?.Initial != null)
                {
                    var initial = truss.Initial;
                    var initialCases = new List<AspResultCase>
                    {
                        MakeCase(initial.Model, settings, initial.Baseline, -1,
                            FFractalAnalysis.FindLoadPaths(initial.Model, initial.Baseline.AxialForces, token))
                    };
                    initialCases.AddRange(initial.Scenarios.Select(item =>
                        MakeCase(initial.Model, settings, item.Solution, item.BarIndex, null)));
                    AddService(initial.Model, initial.Baseline, initialCases);
                    savedRuns.Add(new AspCalculation
                    {
                        Number = numberOfRun++, Settings = settings.ToText(), Nodes = initial.Model.Nodes.ToArray(),
                        Bars = initial.Model.Bars.ToArray(), Cases = initialCases.ToArray(),
                        Summary = initial.Summary + "\n" + BuildSummary(initial.Model, initialCases[0], initial.Scenarios, archive.Beams)
                    });
                }
                var run = new AspCalculation
                {
                    Number = numberOfRun,
                    Settings = settings.ToText(),
                    Nodes = model.Nodes.ToArray(),
                    Bars = model.Bars.ToArray(),
                    Cases = cases.ToArray(),
                    MassHistory = truss?.MassHistory ?? Array.Empty<AspMassPoint>(),
                    OptimizationSeconds = truss?.OptimizationSeconds,
                    Summary = (truss == null ? "" : truss.Summary + "\n") + BuildSummary(model, cases[0], scenarios, archive.Beams) +
                        $"\nМКЭ и сценарии: {calculationWatch.Elapsed.TotalSeconds:F2} с."
                };
                var updated = archive.Copy();
                savedRuns.Add(run);
                updated.Calculations = savedRuns.ToArray();
                updated.Validate();
                var saveWatch = Stopwatch.StartNew();
                resultsToken.ThrowIfCancellationRequested();
                window.SetStatus("Сохранение расчёта в JSON и проект Revit…");
                var payload = AspArchiveFiles.Pack(updated, out var packed);
                // Файл должен остаться доступным и при отказе Revit принять результат.
                try
                {
                    string path = AspArchiveFiles.AutoSave(AspArchiveFiles.AutoSaveDirectory, updated.SchemeId, run.Number, packed);
                    window.SetAutoSave(path, false);
                }
                catch (Exception error)
                {
                    window.SetAutoSave(error.Message, true);
                }
                await AspFractalSession.StoreCalculationAsync(document, scheme, updated, payload, resultsToken).ConfigureAwait(false);
                saved = true;
                window.PublishCalculation(scheme, run);

                string saveTime = $" Запись: {saveWatch.Elapsed.TotalSeconds:F2} с.";
                if (budgeted && (truss.Interrupted || !baseline.Converged || token.IsCancellationRequested))
                {
                    window.SetStatus(truss.Summary.Split('\n')[0].TrimEnd('\r') + " " + run.Title + " сохранён." + saveTime);
                    return;
                }
                if (!baseline.Converged)
                {
                    window.SetStatus(run.Title + " сохранён. " +
                        (IsNoVariant(baseline) ? "Допустимый вариант не найден." : "Равновесие не подтверждено.") + saveTime);
                    return;
                }
                int frames = settings.DisplayFrames;
                if (frames == 0)
                {
                    window.SetStatus(run.Title + " сохранён. Показ доступен на вкладке «Стержни»." + saveTime);
                    return;
                }

                var displayWatch = Stopwatch.StartNew();
                int skipped = 0;
                for (int frame = 1; frame <= frames; frame++)
                {
                    token.ThrowIfCancellationRequested();
                    var watch = Stopwatch.StartNew();
                    double fraction = (double)frame / frames;
                    skipped = await AspFractalSession.ApplyFrameAsync(document, scheme, run, cases[0],
                            fraction * cases[0].Scale, frame == frames, token).ConfigureAwait(false);
                    window.SetProgress(fraction);
                    window.SetStatus($"{run.Title}. Кадр {frame} из {frames}.");
                    var remaining = TimeSpan.FromSeconds(settings.IntervalSeconds) - watch.Elapsed;
                    if (remaining > TimeSpan.Zero && frame < frames)
                        await Task.Delay(remaining, token).ConfigureAwait(false);
                }
                string skippedText = skipped > 0 ? $" Балок без доступных точек: {skipped}." : "";
                window.SetStatus($"{run.Title} сохранён.{saveTime} Показ: {displayWatch.Elapsed.TotalSeconds:F2} с.{skippedText}");
            }
            catch (OperationCanceledException)
            {
                window.SetStatus(saved ? "Показ остановлен. Расчёт сохранён." : "Расчёт остановлен до записи в проект.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                window.SetStatus(saved ? "Расчёт сохранён. Ошибка показа: " + ex.Message : "Ошибка расчёта: " + ex.Message);
            }
            finally
            {
                Finish(window, cancellation);
            }
        }

        private static AspResultCase MakeCase(FModel model, AspFractalSettings settings, FSolverResult solution,
            int excludedBar, ISet<int> paths) =>
            new AspResultCase(excludedBar < 0 ? "Полная схема" :
                (settings.FailurePullDown ? "PullDown стержня №" : "Без стержня №") + (excludedBar + 1), solution, excludedBar, paths)
            {
                Scale = settings.AutoScale && solution.Converged && solution.MaxTranslation > 0
                    ? Math.Min(settings.MaxScale, 0.03 * model.GetSize() / solution.MaxTranslation) : 1.0
            };

        private static bool IsNoVariant(FSolverResult result)
        {
            if (result == null || result.Converged) return false;
            string message = result.Message ?? "";
            return message.IndexOf("Поиск не нашёл допустимого варианта", StringComparison.Ordinal) >= 0 ||
                   message.IndexOf("Допустимый вариант не найден", StringComparison.Ordinal) >= 0 ||
                   message.IndexOf("Достигнут лимит времени", StringComparison.Ordinal) >= 0;
        }

        private static string BuildSummary(FModel model, AspResultCase main, IList<FBarFailureResult> scenarios, AspBeamIdentity[] beams)
        {
            var baseline = main.Solution;
            if (IsNoVariant(baseline))
                return baseline.Message + "\n" +
                    "Ни один проверенный вариант не прошёл выбранные проверки (равновесие/устойчивость, перемещение, прочность, сценарии отказа).";
            var output = new StringBuilder(main.Name).AppendLine();
            if (baseline.Service?.Converged == true)
                output.AppendLine($"Целая схема, эксплуатация. |Uz| {baseline.Service.MaxVerticalDisplacement:F3} мм, нагрузка Z {baseline.Service.TotalAppliedLoadZ / 1000:F3} кН.");
            AppendPullDown(main.ExcludedBar, baseline);
            if (!baseline.Converged) return output.AppendLine("Равновесие не подтверждено.").Append(baseline.Message).ToString();
            output.AppendFormat("Масса сетки {0:F2} т, итераций {1}, невязка {2:E2}. Стержней в силовых путях {3}.",
                model.GetMassKg() / 1000, baseline.Iterations, baseline.Residual, main.Paths == null ? "не вычислено" : main.Paths.Count.ToString());
            output.AppendLine();
            output.AppendFormat("Макс. |Uz| {0:F2} мм, |U| {1:F2} мм (показ ×{2:F2}), |N| {3:F1} кН, |M| {4:F1} кН·м.",
                baseline.MaxVerticalDisplacement, baseline.MaxTranslation, main.Scale, baseline.MaxAxialForce / 1000,
                baseline.MaxBendingMoment / 1e6);
            output.AppendLine();
            output.AppendFormat("ΣFz {0:F3} кН, ΣRz {1:F3} кН, дисбаланс по Z {2:E2} Н.",
                baseline.TotalAppliedLoadZ / 1000, baseline.TotalReactionZ / 1000, baseline.VerticalEquilibriumError);
            if (baseline.RemovedNodes?.Length > 0) output.AppendLine().AppendLine(baseline.Message);
            if (scenarios.Count == 0) return output.ToString();

            var worst = scenarios.Where(item => item.Solution.Converged)
                .OrderByDescending(item => item.Solution.MaxTranslation).FirstOrDefault();
            int failed = scenarios.Count(item => !item.Solution.Converged);
            if (failed > 0) output.AppendLine().Append($"Нет подтверждённого равновесия в {failed} из {scenarios.Count} сценариев.");
            if (worst != null)
                output.AppendLine().Append($"Наибольшее |U| среди сошедшихся отказов {worst.Solution.MaxTranslation:F3} мм " +
                    $"при исключении стержня №{worst.BarIndex + 1}.");
            output.AppendLine().AppendLine("Сценарии одиночных отказов.");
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
                    if (result.RemovedNodes?.Length > 0) output.Append(" ").Append(result.Message);
                }
                else output.Append("Равновесие не подтверждено. ").Append(result.Message);
                output.AppendLine();
                AppendPullDown(scenario.BarIndex, result);
            }
            return output.ToString().TrimEnd();

            void AppendPullDown(int index, FSolverResult solution)
            {
                var loads = solution.PullDownLoads;
                if (loads == null) return;
                var bar = model.Bars[index];
                End(bar.NodeA, 0);
                End(bar.NodeB, 6);

                void End(int node, int offset)
                {
                    output.AppendFormat("PullDown, узел №{0}. F = ({1:F3}; {2:F3}; {3:F3}) кН.",
                        node + 1, loads[offset] / 1000, loads[offset + 1] / 1000, loads[offset + 2] / 1000);
                    if (loads[offset + 3] != 0 || loads[offset + 4] != 0 || loads[offset + 5] != 0)
                        output.AppendFormat(" M = ({0:F3}; {1:F3}; {2:F3}) кН·м.",
                            loads[offset + 3] / 1e6, loads[offset + 4] / 1e6, loads[offset + 5] / 1e6);
                    if (solution.RemovedNodes?.Contains(node) == true) output.Append(" Узел утрачен.");
                    output.AppendLine();
                }
            }
        }

        // Revit занимает основной UI-поток во время транзакции. Здесь доступны только
        // показ прогресса и сигнал отмены, без обращений к модели.
        private sealed class PlacementProgress : IDisposable
        {
            private readonly object _gate = new object();
            private readonly int _total;
            private readonly Action _cancel;
            private Dispatcher _dispatcher;
            private volatile bool _finished;
            private int _count;

            internal PlacementProgress(int total, Action cancel)
            {
                _total = total;
                _cancel = cancel;
                var thread = new Thread(Show) { IsBackground = true, Name = "Фрактальная схема: прогресс Revit" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }

            internal void Report(int count) => Volatile.Write(ref _count, count);

            private void Show()
            {
                try
                {
                    lock (_gate)
                    {
                        if (_finished) return;
                        _dispatcher = Dispatcher.CurrentDispatcher;
                    }

                    var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
                    var progress = new ProgressBar { Maximum = _total, Height = 12, Margin = new Thickness(0, 10, 0, 10) };
                    var stop = new Button { Content = "Стоп", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
                    var content = new StackPanel { Margin = new Thickness(14) };
                    content.Children.Add(text);
                    content.Children.Add(progress);
                    content.Children.Add(stop);
                    var dialog = new Window
                    {
                        Title = "Размещение стержней в Revit", SizeToContent = SizeToContent.Height,
                        Width = 345, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        ShowInTaskbar = false, Topmost = true, Content = content
                    };

                    void RequestStop()
                    {
                        if (!stop.IsEnabled) return;
                        stop.IsEnabled = false;
                        _cancel();
                        text.Text = "Остановка и откат транзакции…";
                    }

                    stop.Click += (sender, args) => RequestStop();
                    dialog.Closing += (sender, args) =>
                    {
                        if (_finished) return;
                        args.Cancel = true;
                        RequestStop();
                    };

                    var started = Stopwatch.StartNew();
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(125) };
                    timer.Tick += (sender, args) =>
                    {
                        if (_finished) return;
                        int count = Volatile.Read(ref _count);
                        progress.Value = count;
                        if (stop.IsEnabled)
                            text.Text = count == _total ? "Revit записывает схему…" : $"Размещено {count} из {_total}.";
                        if (!dialog.IsVisible && started.ElapsedMilliseconds >= 400) dialog.Show();
                    };
                    timer.Start();
                    Dispatcher.Run();
                    timer.Stop();
                    if (dialog.IsVisible) dialog.Close();
                }
                catch (Exception ex) { AppErrors.LogError(ex); }
            }

            public void Dispose()
            {
                lock (_gate)
                {
                    _finished = true;
                    _dispatcher?.BeginInvokeShutdown(DispatcherPriority.Normal);
                }
            }
        }
    }
}
