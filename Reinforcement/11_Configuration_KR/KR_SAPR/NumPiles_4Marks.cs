using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private void PlanPileNumbers()
        {
            if ((long)Settings.MarkStart + AllPiles.Count - 1 > int.MaxValue)
                throw new InvalidOperationException("Начальный номер слишком велик для выбранного количества свай.");

            bool byUgo = SortRules.Contains(SortCodeEnum.SortUGO);
            bool byComment = SortRules.Contains(SortCodeEnum.SortNumComment);
            bool byAdskGroup = SortRules.Contains(SortCodeEnum.SortADSKGroup);
            bool byType = SortRules.Contains(SortCodeEnum.SortTypePile);
            bool byZ = SortRules.Contains(SortCodeEnum.SortZ);
            bool down = SortRules.Contains(SortCodeEnum.SortUpToDown);
            bool xFirst = SortRules.Contains(SortCodeEnum.SortXthenY);
            bool center = SortRules.Contains(SortCodeEnum.SortOnCenterCust);

            var groups = AllPiles.GroupBy(pile => (
                byUgo ? pile.UgoName : "",
                byComment ? pile.Commentary : "",
                byAdskGroup ? pile.AdskGroup : "",
                byType ? pile.TypeId.Value : 0L,
                byZ ? pile.Zs : 0d))
                .Select(group => new NumberingBlock(group.ToList(), center, xFirst, down))
                .ToList();

            int next = Settings.MarkStart;
            PileData previous = null;
            var navigation = new List<List<PileVisit>>();
            foreach (var group in OrderBlocks(groups))
            {
                var blocks = Settings.GroupPiles
                    ? MakeClusters(group.Piles, center, xFirst, down)
                    : group.Piles.Select(pile => new NumberingBlock(new[] { pile }, false, xFirst, down));
                var ordered = OrderBlocks(blocks).ToList();
                foreach (var cohort in ClusterCohorts(ordered))
                {
                    var rowOrder = OrderClusterRows(cohort, xFirst, down);
                    if (Settings.BoolNumPileIandex)
                    {
                        // Короткий маршрут сохраняет приоритет размера куста из кода сортировки.
                        navigation.Add(rowOrder.Select(block =>
                            new PileVisit(OrderPilesInCluster(block, xFirst, down, null, true))).ToList());
                        continue;
                    }
                    foreach (var block in rowOrder)
                    {
                        var piles = OrderPilesInCluster(block, xFirst, down, previous, false);
                        foreach (var pile in piles) AssignNumber(pile, ref next);
                        previous = piles[piles.Count - 1];
                    }
                }
            }

            for (int i = 0; i < navigation.Count; i++)
            {
                var route = OptimizeRoute(navigation[i], previous);
                if (i + 1 < navigation.Count) TuneRouteExit(route, navigation[i + 1], previous);
                navigation[i] = route;
                previous = route[route.Count - 1].Exit;
            }
            foreach (var visit in OrientGroups(navigation))
                foreach (var pile in visit.OrderedPiles()) AssignNumber(pile, ref next);
        }

        private void AssignNumber(PileData pile, ref int number)
        {
            pile.MarkNewString = Settings.MarkPrefix + number.ToString(CultureInfo.InvariantCulture) + Settings.MarkPostfix;
            if (number < int.MaxValue) number++;
        }

        private IEnumerable<IReadOnlyList<NumberingBlock>> ClusterCohorts(IReadOnlyList<NumberingBlock> blocks)
        {
            int countRule = Array.IndexOf(SortRules, SortCodeEnum.SortCountPiles);
            int positionRule = Array.FindIndex(SortRules, rule =>
                rule == SortCodeEnum.SortYthenX || rule == SortCodeEnum.SortXthenY);
            if (countRule >= 0 && (positionRule < 0 || countRule < positionRule))
            {
                foreach (var group in blocks.GroupBy(block => block.Piles.Count).OrderByDescending(group => group.Key))
                    yield return group.ToList();
            }
            else
            {
                yield return blocks;
            }
        }

        private IEnumerable<NumberingBlock> OrderClusterRows(IReadOnlyList<NumberingBlock> blocks, bool xFirst, bool down)
        {
            if (!Settings.AlternateRows || blocks.Count < 2) return blocks;
            return WalkRows(blocks, block => PileData.RoundToStep(xFirst ? block.X : block.Y, Settings.SectorStepPile),
                block => xFirst ? block.Y : block.X, block => block.First.IdValue, !xFirst && down, xFirst && down, null);
        }

        private IReadOnlyList<PileData> OrderPilesInCluster(NumberingBlock block, bool xFirst, bool down,
            PileData previous, bool optimize)
        {
            if (block.Piles.Count == 1) return block.Piles;
            double? approach = previous == null ? (double?)null : xFirst ? previous.Y : previous.X;
            var ordered = Settings.AlternateRows
                ? WalkRows(block.Piles, pile => xFirst ? pile.RowX : pile.RowY,
                    pile => xFirst ? pile.Y : pile.X, pile => pile.IdValue, !xFirst && down, xFirst && down, approach)
                : OrderRows(block.Piles, xFirst, down);
            var rows = ordered.ToList();
            return optimize && rows.Count > 2
                ? OptimizeRoute(rows.Select(pile => new PileVisit(new[] { pile })).ToList(), null)
                    .Select(visit => visit.Entry).ToList()
                : rows;
        }

        private static IEnumerable<T> WalkRows<T>(IEnumerable<T> items, Func<T, double> rowKey,
            Func<T, double> along, Func<T, long> id, bool reverseRows, bool reverseAlong, double? approach)
        {
            foreach (var row in items.GroupBy(rowKey).OrderBy(group => reverseRows ? -group.Key : group.Key))
            {
                if (approach.HasValue)
                {
                    double low = row.Min(along);
                    double high = row.Max(along);
                    if (low != high) reverseAlong = Math.Abs(high - approach.Value) < Math.Abs(low - approach.Value);
                    approach = null;
                }
                foreach (T item in row.OrderBy(value => reverseAlong ? -along(value) : along(value)).ThenBy(id))
                    yield return item;
                reverseAlong = !reverseAlong;
            }
        }

        private IEnumerable<NumberingBlock> MakeClusters(IReadOnlyList<PileData> piles, bool center,
            bool xFirst, bool down)
        {
            var components = new DisjointSetUnion(piles.Count);
            int limit = Settings.PredelGroup == 0 ? int.MaxValue : Settings.PredelGroup;
            if (limit > 1)
            {
                foreach (var pair in PileNeighbors.Find(piles, Settings.SectorStep)
                    .OrderBy(pair => pair.SquaredDistance).ThenBy(pair => pair.Left).ThenBy(pair => pair.Right))
                    components.Join(pair.Left, pair.Right, limit);
            }
            return piles.Select((pile, index) => (Pile: pile, Root: components.Find(index)))
                .GroupBy(item => item.Root)
                .Select(group => new NumberingBlock(group.Select(item => item.Pile).ToList(), center, xFirst, down));
        }

        private IEnumerable<NumberingBlock> OrderBlocks(IEnumerable<NumberingBlock> blocks)
        {
            IOrderedEnumerable<NumberingBlock> ordered = null;
            bool down = SortRules.Contains(SortCodeEnum.SortUpToDown);
            foreach (var rule in SortRules)
            {
                switch (rule)
                {
                    case SortCodeEnum.SortUGO:
                        ordered = AddOrder(blocks, ordered, b => b.First.UgoNumber);
                        ordered = AddOrder(blocks, ordered, b => b.First.UgoName);
                        break;
                    case SortCodeEnum.SortNumComment:
                        ordered = AddOrder(blocks, ordered, b => b.First.CommentaryNum);
                        ordered = AddOrder(blocks, ordered, b => b.First.Commentary);
                        break;
                    case SortCodeEnum.SortADSKGroup:
                        ordered = AddOrder(blocks, ordered, b => b.First.AdskGroupNumber);
                        ordered = AddOrder(blocks, ordered, b => b.First.AdskGroup);
                        break;
                    case SortCodeEnum.SortCountPiles:
                        ordered = AddOrder(blocks, ordered, b => -b.Piles.Count);
                        break;
                    case SortCodeEnum.SortTypePile:
                        ordered = AddOrder(blocks, ordered, b => b.First.TypePile);
                        break;
                    case SortCodeEnum.SortYthenX:
                        ordered = AddOrder(blocks, ordered, b => down ? -b.Y : b.Y);
                        ordered = AddOrder(blocks, ordered, b => b.X);
                        break;
                    case SortCodeEnum.SortXthenY:
                        ordered = AddOrder(blocks, ordered, b => b.X);
                        ordered = AddOrder(blocks, ordered, b => down ? -b.Y : b.Y);
                        break;
                    case SortCodeEnum.SortZ:
                        ordered = AddOrder(blocks, ordered, b => b.First.Zs);
                        break;
                }
            }
            return AddOrder(blocks, ordered, b => down ? -b.Y : b.Y).ThenBy(b => b.X).ThenBy(b => b.First.IdValue);
        }

        internal static IOrderedEnumerable<T> AddOrder<T, TKey>(IEnumerable<T> source,
            IOrderedEnumerable<T> previous, Func<T, TKey> key) =>
            previous == null ? source.OrderBy(key) : previous.ThenBy(key);

        private static IOrderedEnumerable<PileData> OrderRows(IEnumerable<PileData> piles, bool xFirst, bool down)
        {
            return (xFirst
                ? piles.OrderBy(pile => pile.RowX).ThenBy(pile => down ? -pile.Y : pile.Y).ThenBy(pile => pile.X)
                : piles.OrderBy(pile => down ? -pile.RowY : pile.RowY).ThenBy(pile => pile.X).ThenBy(pile => down ? -pile.Y : pile.Y))
                .ThenBy(pile => pile.IdValue);
        }

        private static void TuneRouteExit(List<PileVisit> route, List<PileVisit> nextGroup, PileData previous)
        {
            int first = previous == null ? 1 : 0;
            if (route.Count <= first) return;

            var approaches = new PileData[nextGroup.Count * 2];
            for (int i = 0; i < nextGroup.Count; i++)
            {
                approaches[i * 2] = nextGroup[i].Entry;
                approaches[i * 2 + 1] = nextGroup[i].Exit;
            }
            var choices = new PileRouteIndex(approaches);
            PileData end = route[route.Count - 1].Exit;
            double currentJump = Distance(end, approaches[choices.FindNearest(end)]);
            double bestGain = 0.001;
            int best = -1;

            // Разворот хвоста меняет лишь один внутренний переход и выход из группы.
            for (int i = first; i < route.Count; i++)
            {
                PileData start = route[i].Entry;
                double jump = Distance(start, approaches[choices.FindNearest(start)]);
                if (jump >= currentJump) continue;
                PileData before = i == 0 ? previous : route[i - 1].Exit;
                double gain = Distance(before, start) + currentJump - Distance(before, end) - jump;
                if (gain <= bestGain) continue;
                bestGain = gain;
                best = i;
            }
            if (best >= 0) ReverseVisits(route, best, route.Count - 1);
        }

        private static IEnumerable<PileVisit> OrientGroups(IReadOnlyList<List<PileVisit>> groups)
        {
            if (groups.Count == 0) yield break;
            var joins = new double[groups.Count, 2, 2];
            double forward = 0;
            double backward = double.PositiveInfinity;

            // Сначала ограничиваем самый длинный переход между группами.
            for (int i = 1; i < groups.Count; i++)
            {
                var previousStart = groups[i - 1][0].Entry;
                var previousEnd = groups[i - 1][groups[i - 1].Count - 1].Exit;
                var start = groups[i][0].Entry;
                var end = groups[i][groups[i].Count - 1].Exit;
                joins[i, 0, 0] = Distance(previousEnd, start);
                joins[i, 1, 0] = Distance(previousStart, start);
                joins[i, 0, 1] = Distance(previousEnd, end);
                joins[i, 1, 1] = Distance(previousStart, end);
                double nextForward = Math.Min(Math.Max(forward, joins[i, 0, 0]), Math.Max(backward, joins[i, 1, 0]));
                backward = Math.Min(Math.Max(forward, joins[i, 0, 1]), Math.Max(backward, joins[i, 1, 1]));
                forward = nextForward;
            }

            // В пределах найденного ограничения выбираем самый короткий суммарный переход.
            double limit = Math.Min(forward, backward);
            var previousDirection = new bool[groups.Count, 2];
            forward = 0;
            backward = double.PositiveInfinity;
            for (int i = 1; i < groups.Count; i++)
            {
                double ff = ContinueRoute(forward, joins[i, 0, 0], limit);
                double bf = ContinueRoute(backward, joins[i, 1, 0], limit);
                double fb = ContinueRoute(forward, joins[i, 0, 1], limit);
                double bb = ContinueRoute(backward, joins[i, 1, 1], limit);
                previousDirection[i, 0] = bf < ff;
                previousDirection[i, 1] = bb < fb;
                forward = Math.Min(ff, bf);
                backward = Math.Min(fb, bb);
            }
            var reverse = new bool[groups.Count];
            reverse[groups.Count - 1] = backward < forward;
            for (int i = groups.Count - 1; i > 0; i--)
                reverse[i - 1] = previousDirection[i, reverse[i] ? 1 : 0];

            for (int i = 0; i < groups.Count; i++)
            {
                if (reverse[i])
                {
                    for (int j = groups[i].Count - 1; j >= 0; j--)
                        yield return groups[i][j].Flip();
                }
                else
                {
                    foreach (var visit in groups[i]) yield return visit;
                }
            }
        }

        private static double ContinueRoute(double length, double step, double limit) =>
            step <= limit ? length + step : double.PositiveInfinity;

        private static List<PileVisit> OptimizeRoute(List<PileVisit> rows, PileData previous)
        {
            if (rows.Count == 0) return rows;
            if (rows.Count == 1)
            {
                var visit = rows[0];
                return Distance(previous, visit.Exit) < Distance(previous, visit.Entry)
                    ? new List<PileVisit> { visit.Flip() } : rows;
            }
            var entries = new PileData[rows.Count * 2];
            for (int i = 0; i < rows.Count; i++)
            {
                entries[i * 2] = rows[i].Entry;
                entries[i * 2 + 1] = rows[i].Exit;
            }

            var index = new PileRouteIndex(entries);
            var route = new List<PileVisit>(rows.Count);
            PileData exit = previous;
            while (route.Count < rows.Count)
            {
                int entry = exit == null ? 0 : index.FindNearest(exit);
                int block = entry / 2;
                var visit = entry % 2 == 0 ? rows[block] : rows[block].Flip();
                index.Remove(block * 2);
                index.Remove(block * 2 + 1);
                route.Add(visit);
                exit = visit.Exit;
            }

            ImproveTransitions(route, previous);
            return TransitionLength(route, previous) <= TransitionLength(rows, previous) ? route : rows;
        }

        private static void ImproveTransitions(List<PileVisit> visits, PileData previous)
        {
            const int passes = 2;
            const int window = 18;
            int first = previous == null ? 1 : 0;
            for (int pass = 0; pass < passes; pass++)
            {
                bool improved = false;
                for (int from = first; from < visits.Count; from++)
                {
                    var before = from == 0 ? previous : visits[from - 1].Exit;
                    var start = visits[from];
                    int last = Math.Min(visits.Count - 1, from + window);
                    double best = 0.001;
                    int bestEnd = -1;
                    for (int to = from; to <= last; to++)
                    {
                        var end = visits[to];
                        var after = to + 1 < visits.Count ? visits[to + 1].Entry : null;
                        double gain = Distance(before, start.Entry) + Distance(end.Exit, after)
                            - Distance(before, end.Exit) - Distance(start.Entry, after);
                        if (gain <= best) continue;
                        best = gain;
                        bestEnd = to;
                    }
                    if (bestEnd < 0) continue;
                    ReverseVisits(visits, from, bestEnd);
                    improved = true;
                }
                if (!improved) break;
            }
        }

        private static void ReverseVisits(List<PileVisit> visits, int from, int to)
        {
            visits.Reverse(from, to - from + 1);
            for (int i = from; i <= to; i++) visits[i] = visits[i].Flip();
        }

        private static double TransitionLength(IEnumerable<PileVisit> visits, PileData previous)
        {
            double length = 0;
            foreach (var visit in visits)
            {
                length += Distance(previous, visit.Entry);
                previous = visit.Exit;
            }
            return length;
        }

        private static double Distance(PileData a, PileData b) =>
            a == null || b == null ? 0 : Math.Sqrt(DistanceSquared(a, b));

        private static double DistanceSquared(PileData a, PileData b)
        {
            double dx = a.X - b.X;
            double dy = a.Y - b.Y;
            return dx * dx + dy * dy;
        }

        private readonly struct PileVisit
        {
            private readonly IReadOnlyList<PileData> piles;
            private readonly bool reversed;
            internal PileData Entry => reversed ? piles[piles.Count - 1] : piles[0];
            internal PileData Exit => reversed ? piles[0] : piles[piles.Count - 1];

            internal PileVisit(IReadOnlyList<PileData> piles, bool reversed = false)
            {
                this.piles = piles;
                this.reversed = reversed;
            }

            internal PileVisit Flip() => new PileVisit(piles, !reversed);
            internal IEnumerable<PileData> OrderedPiles() => reversed ? piles.Reverse() : piles;
        }

        // В дереве хранятся оба входа в куст. После выбора куста оба входа исключаются.
        private sealed class PileRouteIndex
        {
            private readonly PileData[] points;
            private readonly Node[] byIndex;
            private readonly Node root;
            private readonly IComparer<int> byX;
            private readonly IComparer<int> byY;

            internal PileRouteIndex(PileData[] points)
            {
                this.points = points;
                byIndex = new Node[points.Length];
                byX = Comparer<int>.Create((a, b) => Compare(points[a].X, points[b].X, a, b));
                byY = Comparer<int>.Create((a, b) => Compare(points[a].Y, points[b].Y, a, b));
                var order = Enumerable.Range(0, points.Length).ToArray();
                root = Build(order, 0, order.Length, true, null);
            }

            private Node Build(int[] order, int start, int length, bool splitX, Node parent)
            {
                if (length == 0) return null;
                if (length > 1) Array.Sort(order, start, length, splitX ? byX : byY);
                int middle = start + length / 2;
                var node = byIndex[order[middle]] = new Node(order[middle], points[order[middle]], parent);
                node.Left = Build(order, start, middle - start, !splitX, node);
                node.Right = Build(order, middle + 1, start + length - middle - 1, !splitX, node);
                node.IncludeBounds(node.Left);
                node.IncludeBounds(node.Right);
                node.UpdateFirstActive();
                return node;
            }

            private static int Compare(double first, double second, int a, int b)
            {
                int comparison = first.CompareTo(second);
                return comparison != 0 ? comparison : a.CompareTo(b);
            }

            internal int FindNearest(PileData target)
            {
                int nearest = int.MaxValue;
                double distance = double.PositiveInfinity;
                Search(root, target, ref nearest, ref distance);
                if (nearest == int.MaxValue) throw new InvalidOperationException("Не удалось продолжить маршрут нумерации.");
                return nearest;
            }

            private void Search(Node node, PileData target, ref int nearest, ref double distance)
            {
                if (node == null || node.FirstActive == int.MaxValue) return;
                double lowerBound = node.LowerBound(target);
                if (lowerBound > distance || lowerBound == distance && node.FirstActive >= nearest) return;

                if (node.Active)
                {
                    double current = DistanceSquared(points[node.Index], target);
                    if (current < distance || current == distance && node.Index < nearest)
                    {
                        nearest = node.Index;
                        distance = current;
                    }
                }
                var left = node.Left;
                var right = node.Right;
                if (left != null && right != null && right.LowerBound(target) < left.LowerBound(target))
                    (left, right) = (right, left);
                Search(left, target, ref nearest, ref distance);
                Search(right, target, ref nearest, ref distance);
            }

            internal void Remove(int entry)
            {
                var node = byIndex[entry];
                node.Active = false;
                while (node != null)
                {
                    node.UpdateFirstActive();
                    node = node.Parent;
                }
            }

            private sealed class Node
            {
                internal readonly int Index;
                internal readonly Node Parent;
                internal Node Left;
                internal Node Right;
                internal bool Active = true;
                internal int FirstActive;
                private double minX, maxX, minY, maxY;

                internal Node(int index, PileData point, Node parent)
                {
                    Index = index;
                    Parent = parent;
                    minX = maxX = point.X;
                    minY = maxY = point.Y;
                }

                internal void IncludeBounds(Node child)
                {
                    if (child == null) return;
                    minX = Math.Min(minX, child.minX);
                    maxX = Math.Max(maxX, child.maxX);
                    minY = Math.Min(minY, child.minY);
                    maxY = Math.Max(maxY, child.maxY);
                }

                internal void UpdateFirstActive() => FirstActive = Math.Min(Active ? Index : int.MaxValue,
                    Math.Min(Left?.FirstActive ?? int.MaxValue, Right?.FirstActive ?? int.MaxValue));

                internal double LowerBound(PileData target)
                {
                    double dx = Math.Max(0, Math.Max(minX - target.X, target.X - maxX));
                    double dy = Math.Max(0, Math.Max(minY - target.Y, target.Y - maxY));
                    return dx * dx + dy * dy;
                }
            }
        }

        private sealed class NumberingBlock
        {
            internal IReadOnlyList<PileData> Piles { get; }
            internal PileData First { get; }
            internal double X { get; }
            internal double Y { get; }

            internal NumberingBlock(IReadOnlyList<PileData> piles, bool center, bool xFirst, bool down)
            {
                Piles = piles;
                First = OrderRows(piles, xFirst, down).First();
                X = center ? piles.Average(pile => pile.X) : First.X;
                Y = center ? piles.Average(pile => pile.Y) : First.Y;
            }
        }
    }
}
