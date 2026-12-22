using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    internal sealed class AspExhaustiveTruss
    {
        private readonly FModel _model;
        private readonly AspFractalSettings _settings;
        private readonly Action<string> _status;
        private readonly int _workers;
        private readonly object _incumbentLock = new object();
        private readonly (double Area, double Inertia)[] _pipes;
        private readonly double[] _lengths;
        private readonly double[] _external;
        private readonly double _density;
        private readonly int _freeNodes;
        private readonly int[] _required;
        private readonly int _crossChoiceCount;
        private readonly int[] _availableOptional;
        private readonly int[][][] _choices;
        private readonly double[][] _choiceLengths;
        private readonly int[][] _choiceRelevant;
        private readonly int[] _maxRemainingRelevant;
        private readonly double[] _minRemainingLength;
        private readonly double _layoutLog;
        private readonly double _searchLogBound;
        private readonly int _planCount, _panelCount, _optionalCount;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private CancellationToken _token;
        private long _layouts, _candidates, _solves;
        private double _bestMass = double.PositiveInfinity;
        private double _fractalMass = double.PositiveInfinity;
        private long _lastUpdate;
        private FModel _bestModel;
        private AspTrussRun _best;

        private AspExhaustiveTruss(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token)
        {
            _model = model;
            _settings = settings;
            _status = status;
            _workers = settings.ExhaustiveWorkers == 0 ? Math.Min(4, Environment.ProcessorCount) :
                Math.Max(1, Math.Min(settings.ExhaustiveWorkers, Environment.ProcessorCount));
            _token = token;
            _pipes = settings.GetTrussPipes().Distinct().OrderBy(pipe => pipe.Area).ToArray();
            _density = settings.DensityKgM3 * 1e-9;
            _lengths = model.Bars.Select(b => (model.Nodes[b.NodeA].Position - model.Nodes[b.NodeB].Position).Length).ToArray();
            _external = model.GetLoadVector();
            AspTrussOptimization.ApplyWeight(model, settings, _external, -1);
            _freeNodes = model.Nodes.Count(node => !node.Fixed);

            var panels = settings.Geometry == FractalGeometry.Flat
                ? AspTrussOptimization.FindCrossedDiagonals(model) : Array.Empty<(int First, int Second)>();
            var plans = AspTrussOptimization.FindPlanCrossings(model);
            _planCount = plans.Length;
            _panelCount = panels.Length;
            var partner = new Dictionary<int, int>();
            foreach (var pair in panels)
            {
                if (model.Bars[pair.First].PlanCrossing != model.Bars[pair.Second].PlanCrossing)
                    throw new InvalidOperationException("Пара раскосов принадлежит разным направлениям в плане.");
                partner.Add(pair.First, pair.Second);
                partner.Add(pair.Second, pair.First);
            }
            var required = new List<int>();
            var choices = new List<int[][]>();
            foreach (var cell in plans)
            {
                token.ThrowIfCancellationRequested();
                var axes = new List<int[]>();
                foreach (var direction in cell.GroupBy(bar => Math.Sign(bar.PlanCrossing)))
                {
                    var bracePairs = direction.Where(bar => partner.TryGetValue(bar.Index, out int other) &&
                        bar.Index < other).Select(bar => bar.Index).ToArray();
                    if (bracePairs.Length > 1)
                        throw new InvalidOperationException("В одном направлении прямоугольной ячейки ожидается одна вертикальная панель.");
                    var bars = direction.Where(bar => !partner.ContainsKey(bar.Index)).Select(bar => bar.Index).ToArray();
                    if (bracePairs.Length == 0) axes.Add(bars);
                    else
                    {
                        axes.Add(bars.Concat(new[] { bracePairs[0] }).ToArray());
                        axes.Add(bars.Concat(new[] { partner[bracePairs[0]] }).ToArray());
                    }
                }
                if (axes.Count == 1) required.AddRange(axes[0]);
                else choices.Add(axes.ToArray());
            }

            foreach (var pair in panels)
                if (model.Bars[pair.First].PlanCrossing == 0)
                    choices.Add(new[] { new[] { pair.First }, new[] { pair.Second } });

            _crossChoiceCount = choices.Count;
            var availableOptional = new List<int>();
            int optional = 0;
            int dominatedOptional = 0;
            foreach (var bar in model.Bars.Where(b => !b.Disabled && b.PlanCrossing == 0 && !partner.ContainsKey(b.Index)))
            {
                token.ThrowIfCancellationRequested();
                if (settings.ExhaustiveRemoveOtherBars)
                {
                    optional++;
                    // Свободные степени не зависят от стержня между двумя закреплёнными узлами.
                    if (_freeNodes == 0 || !model.Nodes[bar.NodeA].Fixed || !model.Nodes[bar.NodeB].Fixed)
                    {
                        availableOptional.Add(bar.Index);
                        choices.Add(new[] { Array.Empty<int>(), new[] { bar.Index } });
                    }
                    else dominatedOptional++;
                }
                else required.Add(bar.Index);
            }
            _optionalCount = optional;
            _availableOptional = availableOptional.ToArray();
            _required = required.ToArray();
            // При отсутствии верхней границы сначала пробуем варианты с большим числом стержней.
            _choices = choices.Select(group => group.OrderByDescending(option => option.Length)
                .ThenBy(option => option.Sum(i => _lengths[i])).ToArray()).ToArray();
            _choiceLengths = _choices.Select(group => group.Select(option => option.Sum(i => _lengths[i])).ToArray()).ToArray();
            _choiceRelevant = _choices.Select(group => group.Select(option => option.Count(IsRelevant)).ToArray()).ToArray();
            _minRemainingLength = new double[_choices.Length + 1];
            _maxRemainingRelevant = new int[_choices.Length + 1];
            for (int i = _choices.Length - 1; i >= 0; i--)
            {
                _minRemainingLength[i] = _minRemainingLength[i + 1] + _choiceLengths[i].Min();
                _maxRemainingRelevant[i] = _maxRemainingRelevant[i + 1] + _choiceRelevant[i].Max();
            }

            _layoutLog = choices.Sum(group => Math.Log10(group.Length)) + dominatedOptional * Math.Log10(2);
            int maxActive = required.Count + dominatedOptional;
            foreach (var group in _choices) maxActive += group.Max(option => option.Length);
            int variables = settings.TrussPipeTypesPerLevel == 1
                ? model.Bars.Where(b => !b.Disabled).Select(b => b.Level).Distinct().Count()
                : maxActive;
            _searchLogBound = _layoutLog + variables * Math.Log10(_pipes.Length);
        }

        internal static AspTrussRun Run(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            var search = new AspExhaustiveTruss(model, settings, status, token);
            return search.Solve(token);
        }

        private AspTrussRun Solve(CancellationToken userToken)
        {
            var original = Copy(_model);
            bool complete = false;
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(userToken))
            {
                _token = budget.Token;
                if (_settings.ExhaustiveSeconds > 0)
                    budget.CancelAfter(TimeSpan.FromSeconds(_settings.ExhaustiveSeconds));
                try
                {
                    _status?.Invoke(Dimension());
                    if (_settings.ExhaustiveUseFractalSeed)
                    {
                        var warm = Copy(_model);
                        _status?.Invoke(Dimension() + "\nФрактальный подбор начального варианта.");
                        AspTrussOptimization.Run(warm, _settings, -1, false, null, _token, _settings.ExhaustiveRemoveOtherBars);
                        var active = warm.Bars.Where(bar => !bar.Disabled).ToArray();
                        if (UsesAllowedLayout(warm) && CanSurviveRemoval(active) &&
                            active.All(b => _pipes.Contains((b.A, b.Iy))) &&
                            CheckCandidate(warm, active))
                        {
                            _fractalMass = _bestMass;
                            _status?.Invoke(Dimension() + $"\nПроверенная масса фрактального варианта: {_fractalMass:F3} кг.");
                        }
                    }
                    Search();
                    complete = true;
                }
                catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
            }
            bool stopped = !complete && userToken.IsCancellationRequested;

            _model.Nodes.Clear();
            _model.Nodes.AddRange((_bestModel ?? original).Nodes);
            _model.Bars.Clear();
            _model.Bars.AddRange((_bestModel ?? original).Bars);

            string interrupt = stopped ? "Перебор остановлен пользователем." : "Достигнут лимит времени.";
            var summary = new StringBuilder()
                .AppendLine(complete
                    ? (_best == null ? "Полный перебор завершён. Допустимых вариантов в заданном пространстве нет."
                        : "Полный перебор завершён. Подтверждён минимум массы в заданном пространстве вариантов.")
                    : interrupt + (_best == null ? " Допустимый вариант пока не найден."
                        : " Сохранён лучший проверенный вариант. Оптимальность пока не подтверждена."))
                .AppendLine(Dimension())
                .AppendLine("Для допуска требуются целая схема и все одиночные отказы активных стержней. Вариант отклоняется после первого нарушения.")
                .AppendFormat("Посещено топологий: {0:N0}. Проверено наборов сечений: {1:N0}. Решений МКЭ при проверке: {2:N0}. Время: {3:F2} с.\n",
                    _layouts, _candidates, _solves, _watch.Elapsed.TotalSeconds);
            if (_settings.ExhaustiveUseFractalSeed)
                summary.AppendLine(double.IsPositiveInfinity(_fractalMass)
                    ? "Фрактальный подбор не дал начальной верхней границы, проверенной по всем одиночным отказам."
                    : $"Проверенная масса фрактального варианта: {_fractalMass:F3} кг.");
            if (_best != null)
                summary.AppendFormat("Масса лучшего варианта: {0:F3} кг. Стержней в итоговом варианте: {1}. Сценариев отказа: {2}.\n",
                    _bestMass, _bestModel.Bars.Count(b => !b.Disabled), _best.Scenarios.Count);

            var result = _best ?? new AspTrussRun
            {
                Baseline = new FSolverResult { Message = complete
                    ? "Перебор не нашёл допустимого варианта." : interrupt + " Допустимый вариант не найден." }
            };
            result.SearchCompleted = complete;
            result.Summary = summary.ToString();
            return result;
        }

        private string Dimension() =>
            $"Исходных стержней: {_model.Bars.Count}. Потоков разрешено: {_workers}. Крестов в плане: {_planCount}. Вертикальных пар: {_panelCount}. " +
            $"Стержней с разрешённым удалением вне этих групп: {_optionalCount}. Труб в ряду: {_pipes.Length}.\n" +
            $"Без отсечений топологий порядка 10^{_layoutLog:F2}. Верхняя оценка числа наборов сечений всех топологий: 10^{_searchLogBound:F2}.";

        private bool UsesAllowedLayout(FModel candidate)
        {
            if (_required.Any(i => candidate.Bars[i].Disabled)) return false;
            foreach (var group in _choices)
            {
                int kept = group.SelectMany(option => option).Distinct().Count(i => !candidate.Bars[i].Disabled);
                if (!group.Any(option => option.Length == kept && option.All(i => !candidate.Bars[i].Disabled)))
                    return false;
            }
            return true;
        }

        private void Search()
        {
            if (_workers == 1)
            {
                SearchLayouts(_model, 0, 0, 0, _pipes.Length);
                return;
            }
            int prefixDepth = 0;
            int prefixCount = 1;
            int target = _workers * 4;
            while (prefixDepth < _choices.Length && prefixCount < target)
                prefixCount *= _choices[prefixDepth++].Length;

            // У небольшой задачи может быть одна топология. Тогда делим первый диапазон сечений.
            int sectionParts = prefixDepth == _choices.Length
                ? Math.Min(_pipes.Length, (target + prefixCount - 1) / prefixCount) : 1;
            var options = new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = _token };
            Parallel.For(0, prefixCount * sectionParts, options, () => Copy(_model), (part, loop, local) =>
            {
                int range = part % sectionParts;
                SearchLayouts(local, prefixDepth, part / sectionParts, range * _pipes.Length / sectionParts,
                    (range + 1) * _pipes.Length / sectionParts);
                return local;
            }, local => { });
        }

        private void SearchLayouts(FModel working, int prefixDepth, int prefix, int firstPipe, int endPipe)
        {
            var cursor = Enumerable.Repeat(-1, _choices.Length).ToArray();
            if (_crossChoiceCount == 0 && !CanSurviveRemoval(Layout(working, cursor, 0, true))) return;

            var length = new double[_choices.Length + 1];
            var relevant = new int[_choices.Length + 1];
            length[0] = _required.Sum(i => _lengths[i]);
            relevant[0] = _required.Count(IsRelevant);
            for (int i = prefixDepth - 1; i >= 0; i--)
            {
                cursor[i] = prefix % _choices[i].Length;
                prefix /= _choices[i].Length;
            }
            for (int i = 0; i < prefixDepth; i++)
                if (!CanContinue(i)) return;

            if (prefixDepth == _choices.Length)
            {
                TryLayout(working, cursor, firstPipe, endPipe);
                return;
            }
            int depth = prefixDepth;
            while (depth >= prefixDepth)
            {
                _token.ThrowIfCancellationRequested();
                ReportProgress();
                if (++cursor[depth] >= _choices[depth].Length)
                {
                    cursor[depth--] = -1;
                    continue;
                }
                if (!CanContinue(depth)) continue;
                if (depth + 1 == _choices.Length) TryLayout(working, cursor, firstPipe, endPipe);
                else depth++;
            }

            bool CanContinue(int i)
            {
                int next = cursor[i];
                length[i + 1] = length[i] + _choiceLengths[i][next];
                if (AboveBest((_minRemainingLength[i + 1] + length[i + 1]) * _density * _pipes[0].Area)) return false;
                relevant[i + 1] = relevant[i] + _choiceRelevant[i][next];
                if (_freeNodes > 0 && relevant[i + 1] + _maxRemainingRelevant[i + 1] <= 3 * _freeNodes) return false;
                return i + 1 != _crossChoiceCount || i + 1 == _choices.Length ||
                    CanSurviveRemoval(Layout(working, cursor, _crossChoiceCount, true));
            }
        }

        private void TryLayout(FModel working, int[] cursor, int firstPipe, int endPipe)
        {
            Interlocked.Increment(ref _layouts);
            var active = Layout(working, cursor, cursor.Length, false);
            if (!CanSurviveRemoval(active)) return;
            foreach (var bar in working.Bars) bar.Disabled = true;
            foreach (var bar in active) bar.Disabled = false;
            SearchSections(working, active, firstPipe, endPipe);
        }

        private List<FBar> Layout(FModel working, int[] cursor, int count, bool includeAllOptional)
        {
            var active = new List<FBar>(_required.Select(i => working.Bars[i]));
            for (int i = 0; i < count; i++)
                foreach (int index in _choices[i][cursor[i]]) active.Add(working.Bars[index]);
            // Удаление прочих стержней не восполнит недостающие связи.
            if (includeAllOptional) active.AddRange(_availableOptional.Select(i => working.Bars[i]));
            return active;
        }

        private bool IsRelevant(int index)
        {
            var bar = _model.Bars[index];
            return !_model.Nodes[bar.NodeA].Fixed || !_model.Nodes[bar.NodeB].Fixed;
        }

        private bool CanSurviveRemoval(IReadOnlyList<FBar> active)
        {
            if (_freeNodes == 0) return active.Count >= 2;
            if (active.Count <= 3 * _freeNodes) return false;
            var incidence = new int[_model.Nodes.Count];
            var alongX = new int[incidence.Length];
            var alongY = new int[incidence.Length];
            var alongZ = new int[incidence.Length];
            int relevant = 0;
            foreach (var bar in active)
            {
                incidence[bar.NodeA]++;
                incidence[bar.NodeB]++;
                var a = _model.Nodes[bar.NodeA];
                var b = _model.Nodes[bar.NodeB];
                if (!a.Fixed || !b.Fixed) relevant++;
                if (a.X != b.X) { alongX[a.Index]++; alongX[b.Index]++; }
                if (a.Y != b.Y) { alongY[a.Index]++; alongY[b.Index]++; }
                if (a.Z != b.Z) { alongZ[a.Index]++; alongZ[b.Index]++; }
            }
            return relevant > 3 * _freeNodes &&
                _model.Nodes.All(node => node.Fixed || (incidence[node.Index] >= 4 &&
                    alongX[node.Index] >= 2 && alongY[node.Index] >= 2 && alongZ[node.Index] >= 2));
        }

        private void SearchSections(FModel working, List<FBar> active, int firstPipe, int endPipe)
        {
            // Один тип на уровень задаётся одной переменной. При большем лимите размеры назначаются по стержням.
            var groups = (_settings.TrussPipeTypesPerLevel == 1
                ? active.GroupBy(bar => bar.Level).Select(group => group.ToArray())
                : active.Select(bar => new[] { bar }))
                .Select(bars => (Bars: bars, Length: bars.Sum(bar => _lengths[bar.Index])))
                .OrderByDescending(group => group.Length).ToArray();
            double minMassPerLength = _density * _pipes[0].Area;
            var minRemaining = new double[groups.Length + 1];
            for (int i = groups.Length - 1; i >= 0; i--)
                minRemaining[i] = minRemaining[i + 1] + groups[i].Length * minMassPerLength;

            int levelCount = groups.Max(group => group.Bars[0].Level) + 1;
            var uses = new int[levelCount, _pipes.Length];
            var distinct = new int[levelCount];
            var assignment = Enumerable.Repeat(-1, groups.Length).ToArray();
            var next = new int[groups.Length];
            next[0] = firstPipe;
            var subtotal = new double[groups.Length + 1];
            int depth = 0;
            while (depth >= 0)
            {
                _token.ThrowIfCancellationRequested();
                ReportProgress();
                int level = groups[depth].Bars[0].Level;
                int previous = assignment[depth];
                if (previous >= 0 && --uses[level, previous] == 0) distinct[level]--;
                assignment[depth] = -1;

                int pipeLimit = depth == 0 ? endPipe : _pipes.Length;
                while (next[depth] < pipeLimit)
                {
                    int pipe = next[depth]++;
                    double mass = subtotal[depth] + groups[depth].Length * _density * _pipes[pipe].Area;
                    if (AboveBest(mass + minRemaining[depth + 1])) break;
                    if (uses[level, pipe] == 0 && distinct[level] == _settings.TrussPipeTypesPerLevel) continue;
                    if (uses[level, pipe]++ == 0) distinct[level]++;
                    assignment[depth] = pipe;
                    subtotal[depth + 1] = mass;
                    break;
                }

                if (assignment[depth] < 0)
                {
                    next[depth--] = 0;
                    continue;
                }
                if (depth + 1 < groups.Length)
                {
                    depth++;
                    continue;
                }
                for (int i = 0; i < groups.Length; i++)
                    foreach (var bar in groups[i].Bars)
                        AspTrussOptimization.SetPipe(bar, _settings, _pipes[assignment[i]]);
                CheckCandidate(working, active);
            }
        }

        private bool CheckCandidate(FModel model, IReadOnlyList<FBar> active)
        {
            double mass = model.GetMassKg();
            if (mass >= Volatile.Read(ref _bestMass)) return false;
            Interlocked.Increment(ref _candidates);
            AspTrussOptimization.RestoreLoads(model, _settings, _external);
            var baseline = CheckCase(-1, null);
            if (!Acceptable(baseline, -1)) return false;

            var cases = new List<FBarFailureResult>(active.Count);
            foreach (var bar in active.OrderByDescending(bar => Math.Abs(baseline.AxialForces[bar.Index])).ThenBy(bar => bar.Index))
            {
                var failed = CheckCase(bar.Index, baseline);
                if (!Acceptable(failed, bar.Index)) return false;
                cases.Add(new FBarFailureResult(bar.Index, failed));
            }
            lock (_incumbentLock)
            {
                if (mass >= _bestMass) return false;
                _bestModel = Copy(model);
                _best = new AspTrussRun { Baseline = baseline, Scenarios = cases.OrderBy(item => item.BarIndex).ToArray() };
                Volatile.Write(ref _bestMass, mass);
            }
            return true;

            FSolverResult CheckCase(int excluded, FSolverResult reference)
            {
                Interlocked.Increment(ref _solves);
                ReportProgress();
                return AspTrussSolver.Solve(model, excluded, reference, false, _token);
            }

            bool Acceptable(FSolverResult result, int excluded)
            {
                if (!result.Converged || result.RemovedNodes.Length != 0 ||
                    !(result.MaxTranslation <= _settings.TrussDisplacementMm)) return false;
                foreach (var bar in active)
                {
                    if (bar.Index == excluded) continue;
                    double n = result.AxialForces[bar.Index];
                    double axial = _settings.TrussResistanceMPa * bar.A;
                    double euler = Math.PI * Math.PI * _settings.E_MPa * Math.Min(bar.Iy, bar.Iz) /
                        (_settings.TrussBucklingReserve * _lengths[bar.Index] * _lengths[bar.Index]);
                    if (!AspFractalSettings.IsFinite(n) || n > axial || -n > Math.Min(axial, euler)) return false;
                }
                return true;
            }
        }

        private bool AboveBest(double bound)
        {
            double best = Volatile.Read(ref _bestMass);
            return bound > best + Math.Max(1e-8, best * 1e-12);
        }

        private void ReportProgress()
        {
            if (_status == null) return;
            long now = _watch.ElapsedMilliseconds;
            long last = Interlocked.Read(ref _lastUpdate);
            if (now - last < 700 || Interlocked.CompareExchange(ref _lastUpdate, now, last) != last) return;
            double mass = Volatile.Read(ref _bestMass);
            string best = double.IsPositiveInfinity(mass) ? "" : $" Лучшая масса {mass:F3} кг.";
            string duration = _settings.ExhaustiveSeconds == 0 ? $"{now / 1000.0:F1} с" :
                $"{now / 1000.0:F1} / {_settings.ExhaustiveSeconds} с";
            _status(Dimension() + $"\nПеребор, {duration}. Топологий {Interlocked.Read(ref _layouts):N0}, " +
                $"наборов сечений {Interlocked.Read(ref _candidates):N0}, МКЭ {Interlocked.Read(ref _solves):N0}.{best}");
        }

        private static FModel Copy(FModel model)
        {
            var copy = new FModel();
            copy.Nodes.AddRange(model.Nodes.Select(node => node.Copy()));
            copy.Bars.AddRange(model.Bars.Select(bar => bar.Copy()));
            return copy;
        }
    }
}

