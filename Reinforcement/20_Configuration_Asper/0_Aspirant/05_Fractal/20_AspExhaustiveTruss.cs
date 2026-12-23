using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement.Aspirant
{
    internal static class AspExhaustiveTruss
    {
        internal static AspTrussRun Run(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token)
            => AspDiscreteTrussSearch.Run(model, settings, status, token);
    }

    internal sealed partial class AspDiscreteTrussSearch
    {
        private readonly FModel _model;
        private readonly AspFractalSettings _settings;
        private readonly Action<string> _status;
        private readonly int _workers;
        private readonly AspSolverKind _searchKind;
        private bool IsExhaustive => _searchKind == AspSolverKind.Exhaustive;
        private bool UsesFractalStart => _settings.ExhaustiveUseFractalSeed;
        private string SearchName => AspTrussMethods.Get(_searchKind).Name;
        private readonly object _incumbentLock = new object();
        private readonly (double Area, double Inertia)[] _pipes;
        private readonly double[] _lengths;
        private readonly double[] _external;
        private readonly double _density;
        private readonly int _freeNodes;
        private readonly bool _preserveOnFailure;
        private readonly int[] _required;
        private readonly int _crossChoiceCount;
        private readonly int[] _availableOptional;
        private readonly int[][][] _choices;
        private readonly int[][][] _supportReductions;
        private readonly int[] _availableSupports;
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
        private readonly List<AspMassPoint> _massHistory = new List<AspMassPoint>();

        private AspDiscreteTrussSearch(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token,
            AspSolverKind searchKind)
        {
            _model = model;
            _settings = settings;
            _status = status;
            _searchKind = searchKind;
            _workers = settings.ExhaustiveWorkers == 0 ? Math.Min(4, Environment.ProcessorCount) :
                Math.Max(1, Math.Min(settings.ExhaustiveWorkers, Environment.ProcessorCount));
            _token = token;
            _pipes = settings.GetTrussPipes().Distinct().OrderBy(pipe => pipe.Area).ToArray();
            _density = settings.DensityKgM3 * 1e-9;
            _lengths = model.Bars.Select(b => (model.Nodes[b.NodeA].Position - model.Nodes[b.NodeB].Position).Length).ToArray();
            _external = model.GetLoadVector();
            AspTrussOptimization.ApplyWeight(model, settings, _external, -1);
            _freeNodes = model.Nodes.Count(node => !node.Fixed);
            _preserveOnFailure = !settings.IntactOnly && !settings.AllowLocalLoss;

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
                    if (AspTrussOptimization.IsPerimeterFrameBar(model, bar))
                    {
                        required.Add(bar.Index);
                        continue;
                    }
                    optional++;
                    // При ограничении доли потери собственный вес между опорами входит в знаменатель.
                    bool countsForLoss = !settings.IntactOnly && settings.AllowLocalLoss && settings.IncludeSelfWeight;
                    if (countsForLoss || _freeNodes == 0 || !model.Nodes[bar.NodeA].Fixed || !model.Nodes[bar.NodeB].Fixed)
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
            _availableSupports = new int[4 * model.Nodes.Count];
            _supportReductions = BuildSupportBounds();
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
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.Exhaustive).Solve(token);
        }

        internal static AspTrussRun RunNeighborhood(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.Neighborhood).Solve(token);
        }

        internal static AspTrussRun RunContinuous(FModel model, AspFractalSettings settings, Action<string> status, CancellationToken token)
        {
            settings.ValidateTruss();
            return new AspDiscreteTrussSearch(model, settings, status, token, AspSolverKind.Continuous).Solve(token);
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
                    var start = UsesFractalStart ? PrepareFractalStart() : null;
                    if (_searchKind == AspSolverKind.Continuous) SearchContinuous(start);
                    else
                    {
                        var guide = DiscreteGuide(start);
                        ProbeLayouts(guide);
                        if (IsExhaustive) Search();
                        else SearchNeighborhood(guide);
                    }
                    complete = true;
                }
                catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
            }
            bool stopped = !complete && userToken.IsCancellationRequested;

            _model.Nodes.Clear();
            _model.Nodes.AddRange((_bestModel ?? original).Nodes);
            _model.Bars.Clear();
            _model.Bars.AddRange((_bestModel ?? original).Bars);

            string interrupt = stopped ? (IsExhaustive ? "Перебор остановлен пользователем." : "Поиск остановлен пользователем.")
                : "Достигнут лимит времени.";
            var summary = new StringBuilder()
                .AppendLine(!IsExhaustive
                    ? (complete ? $"Метод «{SearchName}» завершён." : interrupt) +
                        (_best == null ? " Допустимый вариант не найден."
                            : " Сохранён лучший проверенный вариант. Глобальный минимум не подтверждён.")
                    : complete
                    ? (_best == null ? "Полный перебор завершён. Допустимых вариантов в заданном пространстве нет."
                        : "Полный перебор завершён. Подтверждён минимум массы в заданном пространстве вариантов.")
                    : interrupt + (_best == null ? " Допустимый вариант пока не найден."
                        : " Сохранён лучший проверенный вариант. Оптимальность пока не подтверждена."))
                .AppendLine(Dimension())
                .AppendLine(_settings.FailureCriterion)
                .AppendLine(_settings.TrussChecks)
                .AppendLine(_settings.IntactOnly ? "Сечения проверяются на целой схеме." :
                    "Каждый принятый вариант выдерживает все одиночные отказы в пределах заданного критерия.")
                .AppendFormat("{0}: {1:N0}. Проверено наборов сечений: {2:N0}. Решений МКЭ при проверке: {3:N0}. Время: {4:F2} с.\n",
                    IsExhaustive ? "Посещено топологий" : "Проб вариантов", _layouts, _candidates, _solves, _watch.Elapsed.TotalSeconds);
            if (!_settings.IntactOnly) summary.AppendLine(_settings.FailureLoading);
            if (UsesFractalStart && _settings.FractalStartKind == AspFractalStartKind.Hierarchy)
                summary.AppendLine("Фрактальное приближение: иерархия EA без удаления стержней и без подбора по каталогу.");
            else if (UsesFractalStart)
                summary.AppendLine(double.IsPositiveInfinity(_fractalMass)
                    ? "Готовый фрактальный вариант не дал верхней границы по выбранному критерию."
                    : $"Проверенная масса фрактального варианта: {_fractalMass:F3} кг.");
            if (_searchKind == AspSolverKind.Continuous)
            {
                summary.AppendFormat("Непрерывный этап: шагов L-BFGS {0}, оценок функции {1:N0}. Каталожные варианты проверяются отдельно.\n",
                    _continuousSteps, _continuousEvaluations);
                if (!double.IsPositiveInfinity(_roundedMass))
                    summary.AppendFormat("Лучший проверенный вариант после округления: {0:F3} кг.\n", _roundedMass);
            }
            if (_best != null)
                summary.AppendFormat("Масса лучшего варианта: {0:F3} кг. Стержней в итоговом варианте: {1}. Сценариев отказа: {2}. Макс. потеря узлов: {3}.\n",
                    _bestMass, _bestModel.Bars.Count(b => !b.Disabled), _best.Scenarios.Count,
                    _best.Scenarios.Select(s => s.Solution.RemovedNodes.Length).DefaultIfEmpty().Max());

            var result = _best ?? new AspTrussRun
            {
                Baseline = new FSolverResult { Message = complete
                    ? "Поиск не нашёл допустимого варианта." : interrupt + " Допустимый вариант не найден." }
            };
            result.SearchCompleted = complete && IsExhaustive;
            result.Interrupted = !complete;
            result.Summary = summary.ToString();
            result.OptimizationSeconds = _watch.Elapsed.TotalSeconds;
            result.MassHistory = _massHistory.ToArray();
            return result;
        }

        private string Dimension() =>
            $"Исходных стержней: {_model.Bars.Count}. Потоков разрешено: {_workers}. Крестов в плане: {_planCount}. Вертикальных пар: {_panelCount}. " +
            $"Стержней с разрешённым удалением вне этих групп: {_optionalCount}. Труб в ряду: {_pipes.Length}.\n" +
            (!IsExhaustive ? SearchName + "." :
                $"Без отсечений топологий порядка 10^{_layoutLog:F2}. Верхняя оценка числа наборов сечений всех топологий: 10^{_searchLogBound:F2}.");

        private sealed class FractalStart
        {
            internal readonly FModel Model;
            internal readonly int[] Choices;

            internal FractalStart(FModel model, int[] choices)
            {
                Model = model;
                Choices = choices;
            }
        }

        private FractalStart PrepareFractalStart()
        {
            var model = Copy(_model);
            if (_settings.FractalStartKind == AspFractalStartKind.Hierarchy)
            {
                _status?.Invoke(Dimension() + "\nФрактальное приближение: иерархия EA без удаления стержней.");
                AspTrussOptimization.ApplyHierarchySections(model, _settings);
                AspTrussOptimization.RestoreLoads(model, _settings, _external);
                var baseline = AspTrussSolver.Solve(model, -1, null, false, _token);
                var preferred = new int[_choices.Length];
                if (baseline.Converged)
                {
                    var envelope = new AspTrussEnvelope(model, baseline, Array.Empty<FBarFailureResult>(), _settings);
                    for (int i = 0; i < _crossChoiceCount; i++)
                    {
                        var group = _choices[i];
                        preferred[i] = Enumerable.Range(0, group.Length).OrderByDescending(option =>
                            group[option].Sum(index => envelope.Importance[index])).First();
                    }
                }
                return new FractalStart(model, preferred);
            }

            _status?.Invoke(Dimension() + "\nФрактальный подбор начального варианта.");
            AspTrussOptimization.Run(model, _settings, -1, false, null, _token, _settings.ExhaustiveRemoveOtherBars);
            var choices = MatchChoices(model);
            var active = model.Bars.Where(bar => !bar.Disabled).ToArray();
            if (choices != null && CanSurviveRemoval(active) && active.All(b => _pipes.Contains((b.A, b.Iy))) &&
                CheckCandidate(model, active))
            {
                _fractalMass = _bestMass;
                _status?.Invoke(Dimension() + $"\nПроверенная масса фрактального варианта: {_fractalMass:F3} кг.");
            }
            return new FractalStart(model, choices ?? new int[_choices.Length]);
        }

        private int[] MatchChoices(FModel candidate)
        {
            if (_required.Any(i => candidate.Bars[i].Disabled)) return null;
            var choices = new int[_choices.Length];
            for (int i = 0; i < choices.Length; i++)
            {
                var group = _choices[i];
                int kept = group.SelectMany(option => option).Distinct().Count(j => !candidate.Bars[j].Disabled);
                choices[i] = Array.FindIndex(group, option => option.Length == kept && option.All(j => !candidate.Bars[j].Disabled));
                if (choices[i] < 0) return null;
            }
            return choices;
        }

        private void ProbeLayouts(Design guide)
        {
            if (_crossChoiceCount <= 4 && guide == null) return;
            var stopwatch = Stopwatch.StartNew();
            double seconds = _settings.ExhaustiveSeconds == 0 ? 3 : Math.Min(3, _settings.ExhaustiveSeconds * 0.4);
            var working = Copy(_model);
            var cursor = new int[_choices.Length];
            var preferred = guide?.Layout ?? new int[_choices.Length];
            int[] trialPipes = new[] { 0, 10, 25, 45, 65, 80, 90, 97, 100 }
                .Select(percent => (_pipes.Length - 1) * percent / 100).Distinct().ToArray();
            var random = new Random(313);
            int attempts = _crossChoiceCount <= 4 ? 1 : 64;
            for (int attempt = 0; attempt < attempts && stopwatch.Elapsed.TotalSeconds < seconds; attempt++)
            {
                _token.ThrowIfCancellationRequested();
                Array.Copy(preferred, cursor, preferred.Length);
                // Обходим исходное сочетание, локальные замены и независимые ориентации.
                if (attempt > 0 && attempt <= 16)
                {
                    int i = (attempt - 1) * _crossChoiceCount / 16;
                    cursor[i] = (cursor[i] + 1) % _choices[i].Length;
                }
                if (!CompleteProbe(cursor, random, attempt > 16)) continue;
                var active = Layout(working, cursor, cursor.Length, false);
                if (!CanSurviveRemoval(active)) continue;
                Interlocked.Increment(ref _layouts);
                foreach (var bar in working.Bars) bar.Disabled = true;
                foreach (var bar in active) bar.Disabled = false;
                if (guide != null && RespectsPipeLimit(guide, active))
                {
                    foreach (var bar in active) AspTrussOptimization.SetPipe(bar, _settings, _pipes[guide.Pipes[bar.Index]]);
                    if (CheckCandidate(working, active)) continue;
                }
                foreach (int pipe in trialPipes)
                {
                    if (stopwatch.Elapsed.TotalSeconds >= seconds) break;
                    foreach (var bar in active) AspTrussOptimization.SetPipe(bar, _settings, _pipes[pipe]);
                    if (CheckCandidate(working, active)) break;
                }
            }
        }

        private bool CompleteProbe(int[] cursor, Random random, bool vary)
        {
            var supports = (int[])_availableSupports.Clone();
            for (int depth = 0; depth < cursor.Length; depth++)
            {
                int count = _choices[depth].Length;
                int first = vary && depth < _crossChoiceCount ? random.Next(count) : cursor[depth];
                bool accepted = false;
                for (int offset = 0; offset < count; offset++)
                {
                    int option = (first + offset) % count;
                    if (ApplySupportChoice(supports, depth, option))
                    {
                        cursor[depth] = option;
                        accepted = true;
                        break;
                    }
                    UndoSupportChoice(supports, depth, option);
                }
                if (!accepted) return false;
            }
            return true;
        }

        private int[][][] BuildSupportBounds()
        {
            foreach (int key in _required.SelectMany(SupportKeys)) _availableSupports[key]++;
            var reductions = new int[_choices.Length][][];
            for (int depth = 0; depth < _choices.Length; depth++)
            {
                _token.ThrowIfCancellationRequested();
                var contributions = _choices[depth].Select(option => option.SelectMany(SupportKeys)
                    .GroupBy(key => key).ToDictionary(group => group.Key, group => group.Count())).ToArray();
                var max = new Dictionary<int, int>();
                foreach (var contribution in contributions)
                    foreach (var item in contribution)
                    {
                        max.TryGetValue(item.Key, out int previous);
                        max[item.Key] = Math.Max(previous, item.Value);
                    }
                foreach (var item in max) _availableSupports[item.Key] += item.Value;
                reductions[depth] = contributions.Select(contribution =>
                    max.SelectMany(item =>
                    {
                        contribution.TryGetValue(item.Key, out int count);
                        return Enumerable.Repeat(item.Key, item.Value - count);
                    }).ToArray()).ToArray();
            }
            return reductions;
        }

        private IEnumerable<int> SupportKeys(int index)
        {
            var bar = _model.Bars[index];
            var a = _model.Nodes[bar.NodeA];
            var b = _model.Nodes[bar.NodeB];
            foreach (var node in new[] { a, b })
            {
                if (node.Fixed) continue;
                int key = 4 * node.Index;
                yield return key;
                if (a.X != b.X) yield return key + 1;
                if (a.Y != b.Y) yield return key + 2;
                if (a.Z != b.Z) yield return key + 3;
            }
        }

        private bool ApplySupportChoice(int[] available, int depth, int option)
        {
            int reserve = _preserveOnFailure ? 1 : 0;
            bool possible = true;
            foreach (int key in _supportReductions[depth][option])
            {
                int required = key % 4 == 0 ? 3 + reserve : 1 + reserve;
                if (--available[key] < required) possible = false;
            }
            return possible;
        }

        private void UndoSupportChoice(int[] available, int depth, int option)
        {
            foreach (int key in _supportReductions[depth][option]) available[key]++;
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
            var available = (int[])_availableSupports.Clone();
            var applied = new bool[_choices.Length];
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
                if (!CanContinue(i) || !ApplySupportChoice(available, i, cursor[i])) return;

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
                if (applied[depth])
                {
                    UndoSupportChoice(available, depth, cursor[depth]);
                    applied[depth] = false;
                }
                if (++cursor[depth] >= _choices[depth].Length)
                {
                    cursor[depth--] = -1;
                    continue;
                }
                if (!CanContinue(depth)) continue;
                if (!ApplySupportChoice(available, depth, cursor[depth]))
                {
                    UndoSupportChoice(available, depth, cursor[depth]);
                    continue;
                }
                applied[depth] = true;
                if (depth + 1 == _choices.Length) TryLayout(working, cursor, firstPipe, endPipe);
                else depth++;
            }

            bool CanContinue(int i)
            {
                int next = cursor[i];
                length[i + 1] = length[i] + _choiceLengths[i][next];
                if (AboveBest((_minRemainingLength[i + 1] + length[i + 1]) * _density * _pipes[0].Area)) return false;
                relevant[i + 1] = relevant[i] + _choiceRelevant[i][next];
                if (_freeNodes > 0 && relevant[i + 1] + _maxRemainingRelevant[i + 1] < 3 * _freeNodes + (_preserveOnFailure ? 1 : 0)) return false;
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
            if (_freeNodes == 0) return active.Count >= (_settings.IntactOnly ? 1 : 2);
            int reserve = _preserveOnFailure ? 1 : 0;
            if (active.Count < 3 * _freeNodes + reserve) return false;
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
            return relevant >= 3 * _freeNodes + reserve &&
                _model.Nodes.All(node => node.Fixed || (incidence[node.Index] >= 3 + reserve &&
                    alongX[node.Index] > reserve && alongY[node.Index] > reserve && alongZ[node.Index] > reserve));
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
            var result = VerifyCandidate(model, active);
            return result != null && PublishCandidate(model, result, mass);
        }

        private bool PublishCandidate(FModel model, AspTrussRun result, double mass)
        {
            lock (_incumbentLock)
            {
                if (mass >= _bestMass) return false;
                _bestModel = Copy(model);
                _best = result;
                AspMassPoint.Record(_massHistory, _watch.Elapsed.TotalSeconds, mass);
                Volatile.Write(ref _bestMass, mass);
            }
            return true;
        }

        private AspTrussRun VerifyCandidate(FModel model, IReadOnlyList<FBar> active)
        {
            Interlocked.Increment(ref _candidates);
            AspTrussOptimization.RestoreLoads(model, _settings, _external);
            var baseline = CheckCase(-1, null);
            if (!Acceptable(baseline, -1)) return null;

            var cases = new List<FBarFailureResult>(active.Count);
            var scenarios = _settings.IntactOnly ? Enumerable.Empty<FBar>() :
                active.OrderByDescending(bar => Math.Abs(baseline.AxialForces[bar.Index])).ThenBy(bar => bar.Index);
            foreach (var bar in scenarios)
            {
                var failed = CheckCase(bar.Index, baseline);
                if (!Acceptable(failed, bar.Index)) return null;
                cases.Add(new FBarFailureResult(bar.Index, failed));
            }
            return new AspTrussRun { Baseline = baseline, Scenarios = cases.OrderBy(item => item.BarIndex).ToArray() };

            FSolverResult CheckCase(int excluded, FSolverResult reference)
            {
                Interlocked.Increment(ref _solves);
                ReportProgress();
                return AspTrussSolver.Solve(model, excluded, reference, excluded >= 0 && _settings.AllowLocalLoss,
                    _token, _settings.MaxLostNodes, _settings.FailurePullDown);
            }

            bool Acceptable(FSolverResult result, int excluded)
            {
                if (!_settings.AcceptsLoss(model, result) || !(result.MaxTranslation <= _settings.TrussDisplacementMm)) return false;
                var lost = result.RemovedNodes.Length == 0 ? null : new HashSet<int>(result.RemovedNodes);
                foreach (var bar in active)
                {
                    if (!AspTrussSolver.IsActive(bar, excluded, lost)) continue;
                    var resistance = new AspTrussResistance(model, bar, _lengths[bar.Index], _settings);
                    if (!(resistance.Utilization(result.AxialForces[bar.Index]) <= 1)) return false;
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
            string method = IsExhaustive ? "Перебор" : SearchName;
            string attempts = IsExhaustive ? "топологий" : "проб вариантов";
            _status(Dimension() + $"\n{method}, {duration}. {attempts}: {Interlocked.Read(ref _layouts):N0}, " +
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

