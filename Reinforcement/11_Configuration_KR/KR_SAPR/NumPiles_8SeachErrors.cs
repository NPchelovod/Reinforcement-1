using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reinforcement
{
    internal sealed class PileChecks
    {
        internal bool Numbers, Symbols, Spacing, Alignment, Edge, Groups;
        internal string Names => string.Join(", ", new[] {
            Numbers ? "марки" : null, Symbols ? "УГО и срубка" : null, Spacing ? "шаг 3 × D" : null,
            Alignment ? "соосность" : null, Edge ? "край ростверка" : null, Groups ? "группы" : null
        }.Where(s => s != null));
    }

    internal sealed class PileRecord
    {
        public string Id { get; }
        public string Mark { get; }
        public string Type { get; }
        public string Ugo { get; }
        public double X { get; }
        public double Y { get; }
        public double Z { get; }
        public double? Edge { get; }
        public int Rank { get; }
        public string Severity => PileIssue.Level(Rank);
        public string Notes { get; }
        internal long ElementId { get; }

        internal PileRecord(PileData pile, RaftBoundary boundary, IEnumerable<PileIssue> issues)
        {
            ElementId = pile.IdValue;
            Id = ElementId.ToString(CultureInfo.InvariantCulture);
            Mark = pile.MarkPastString;
            Type = pile.TypePile;
            Ugo = PileAuditReport.UgoDisplay(pile.UgoName);
            X = pile.X;
            Y = pile.Y;
            Z = pile.Z;
            Edge = boundary?.Clearance(X, Y);
            Rank = issues.Select(i => i.Rank).DefaultIfEmpty(0).Max();
            Notes = string.Join(" • ", issues.Select(i => i.Check + " — " + i.Description).Distinct());
        }
    }

    internal sealed class PileAuditReport
    {
        private readonly List<AuditMark> marks;
        internal List<PileIssue> Issues { get; } = new List<PileIssue>();
        internal List<PileSummaryRow> Groups { get; }

        internal List<PileRecord> Piles { get; }
        internal string Project { get; }
        internal string Heading { get; set; }
        internal string Scope { get; }
        internal DateTime Created { get; } = DateTime.Now;
        internal RaftBoundary Boundary { get; }
        internal double Minimum { get; }

        internal PileAuditReport(List<PileData> piles, double minDistance, double neighborDistance, string cutoffParameter,
            PileChecks checks, RaftBoundary boundary, List<CoordElement> neighbors, string project)
        {
            Project = project;
            Boundary = boundary;
            Minimum = minDistance;
            Scope = checks.Names;
            marks = piles.Select(pile => new AuditMark(pile)).ToList();
            if (checks.Symbols)
            {
                foreach (var mark in marks)
                {
                    if (string.IsNullOrWhiteSpace(mark.Pile.UgoName))
                        Issues.Add(new PileIssue("Без УГО", "Обозначение сваи не заполнено.", new[] { mark }));
                    if (!string.IsNullOrWhiteSpace(cutoffParameter) && string.IsNullOrWhiteSpace(mark.Pile.Cutoff))
                        Issues.Add(new PileIssue("Срубка", $"Не заполнен параметр «{cutoffParameter}».", new[] { mark }));
                }
            }
            if (checks.Numbers) CheckNumbering();
            if (checks.Spacing || checks.Alignment) CheckGeometry(minDistance, neighborDistance, checks);
            if (checks.Spacing && neighbors != null) CheckOutsideSelection(neighbors, minDistance);
            if (checks.Edge && boundary != null)
            {
                foreach (var mark in marks)
                {
                    double d = boundary.Clearance(mark.Pile.X, mark.Pile.Y);
                    if (boundary.Accepts(d)) continue;
                    string note = d < 0 ? $"Ось вне ростверка или в отверстии на {-d:0.##} мм."
                        : $"До края {d:0.##} мм при минимуме {boundary.Setback:0.##} мм.";
                    Issues.Add(new PileIssue("Край ростверка", note, new[] { mark }, rank: 3,
                        deficit: boundary.Setback - d));
                }
            }
            Issues = Issues.OrderByDescending(i => i.Rank).ThenByDescending(i => i.Deficit).ThenBy(i => i.Check).ToList();
            Groups = checks.Groups ? MakeGroups() : new List<PileSummaryRow>();
            var byId = Issues.SelectMany(i => i.ElementIds.Select(id => (Id: id, Issue: i))).ToLookup(p => p.Id, p => p.Issue);
            Piles = piles.Select(p => new PileRecord(p, boundary, byId[p.IdValue])).OrderByDescending(p => p.Rank).ToList();
            marks.Clear(); // За пределы ExternalEvent возвращаются только значения.
        }

        private void CheckNumbering()
        {
            foreach (var group in marks.Where(mark => mark.Empty)
                .GroupBy(mark => (mark.Pile.TypePile, mark.Pile.UgoName)))
            {
                Issues.Add(new PileIssue("Без марки",
                    $"{group.Key.TypePile} · {UgoDisplay(group.Key.UgoName)} · {group.Count()} элементов", group));
            }

            var numbered = marks.Where(mark => !mark.Empty && mark.Number.HasValue);
            foreach (var series in numbered.GroupBy(mark => (mark.Prefix.ToUpperInvariant(), mark.Suffix.ToUpperInvariant())))
            {
                var numbers = series.GroupBy(mark => mark.Number.Value).OrderBy(group => group.Key).ToList();
                foreach (var duplicates in numbers.Where(group => group.Count() > 1))
                    Issues.Add(new PileIssue("Дубли номеров", "Один номер у нескольких элементов.", duplicates));

                for (int i = 1; i < numbers.Count; i++)
                {
                    int previous = numbers[i - 1].Key;
                    int current = numbers[i].Key;
                    if (current - previous <= 1) continue;
                    string range = FormatRange(previous + 1, current - 1, numbers[i].First());
                    Issues.Add(new PileIssue("Пропуски в наборе", $"В проверенном наборе отсутствуют {range}.",
                        numbers[i - 1].Concat(numbers[i])));
                }
            }

            var textMarks = marks.Where(mark => !mark.Empty && !mark.Number.HasValue)
                .GroupBy(mark => mark.Text, StringComparer.OrdinalIgnoreCase);
            foreach (var duplicates in textMarks.Where(group => group.Count() > 1))
                Issues.Add(new PileIssue("Дубли марок", "Одна текстовая марка у нескольких элементов.", duplicates));
        }

        private void CheckOutsideSelection(List<CoordElement> points, double minimum)
        {
            if (points.Count == marks.Count) return;
            foreach (var pair in PileNeighbors.Find(points, minimum))
            {
                if (pair.Left >= marks.Count || pair.Right < marks.Count) continue;
                double distance = Math.Sqrt(pair.SquaredDistance);
                if (distance >= minimum - PileLayout.Tolerance) continue;
                Issues.Add(new PileIssue("Вне выделения",
                    $"До соседней сваи {distance:0.##} мм при минимуме {minimum:0.##} мм.",
                    new[] { marks[pair.Left] }, points[pair.Right].IdValue, 3, minimum - distance));
            }
        }

        private void CheckGeometry(double minDistance, double neighborDistance, PileChecks checks)
        {
            if (minDistance <= 0) return;
            double minimum = Math.Max(0, minDistance - PileLayout.Tolerance);
            double search = Math.Max(neighborDistance + 1, minDistance + 49);
            var points = marks.Select(mark => mark.Pile).ToList();
            var nearby = new List<int>[points.Count];
            var axisX = new bool[points.Count];
            var axisY = new bool[points.Count];

            foreach (var pair in PileNeighbors.Find(points, search))
            {
                var left = points[pair.Left];
                var right = points[pair.Right];
                double dx = Math.Abs(left.X - right.X);
                double dy = Math.Abs(left.Y - right.Y);
                double distance = Math.Sqrt(pair.SquaredDistance);
                var linked = new[] { marks[pair.Left], marks[pair.Right] };
                if (checks.Spacing && distance < minimum)
                    Issues.Add(new PileIssue("Малая дистанция", $"{distance:0.##} мм при заданном минимуме {minDistance:0.##} мм.", linked, rank: 3, deficit: minDistance - distance));

                if (!checks.Alignment || distance < 1) continue;
                if (dx < 1) axisX[pair.Left] = axisX[pair.Right] = true;
                if (dy < 1) axisY[pair.Left] = axisY[pair.Right] = true;
                if ((dx < 1 || dy < 1) && distance > minDistance + 1 && distance < minDistance + 49)
                    Issues.Add(new PileIssue("Шаг по оси", $"Между соосными сваями {distance:0.##} мм.", linked, rank: 1));
                if (distance >= Math.Max(minDistance + 1, neighborDistance + 1)) continue;
                (nearby[pair.Left] ?? (nearby[pair.Left] = new List<int>())).Add(pair.Right);
                (nearby[pair.Right] ?? (nearby[pair.Right] = new List<int>())).Add(pair.Left);
            }

            for (int i = 0; i < points.Count; i++)
            {
                if (nearby[i] == null) continue;
                int neighbor = nearby[i].FindIndex(j =>
                    (!axisX[i] && axisX[j] && Offset(points[j].X - points[i].X)) ||
                    (!axisY[i] && axisY[j] && Offset(points[j].Y - points[i].Y)));
                if (neighbor >= 0)
                    Issues.Add(new PileIssue("Возможная несоосность", "Сверьте положение относительно соседней сваи.",
                        new[] { marks[i], marks[nearby[i][neighbor]] }, rank: 1));
            }
        }

        private static bool Offset(double distance) => Math.Abs(distance) >= 1 && Math.Abs(distance) < 250;

        private List<PileSummaryRow> MakeGroups() => marks
            .GroupBy(mark => (mark.Pile.TypeId, mark.Pile.TypePile, mark.Pile.UgoName, mark.Pile.Zs, mark.Pile.Cutoff))
            .OrderBy(group => group.Min(mark => mark.Number ?? int.MaxValue))
            .ThenBy(group => group.Key.TypePile).ThenBy(group => group.Key.UgoName).ThenBy(group => group.Key.Zs).ThenBy(group => group.Key.Cutoff)
            .Select(group => new PileSummaryRow(group.Key.TypePile, UgoDisplay(group.Key.UgoName), group.Key.Zs, group.Key.Cutoff,
                group.Count(), FormatPositions(group), group.Select(mark => mark.Pile.IdValue).ToArray()))
            .ToList();

        internal static string FormatPositions(IEnumerable<AuditMark> source)
        {
            var positions = new List<string>();
            var marks = source.ToList();
            foreach (var series in marks.Where(mark => !mark.Empty && mark.Number.HasValue)
                .GroupBy(mark => (mark.Prefix.ToUpperInvariant(), mark.Suffix.ToUpperInvariant())))
            {
                var sorted = series.Select(mark => mark.Number.Value).Distinct().OrderBy(number => number).ToList();
                int start = sorted[0], last = start;
                foreach (int number in sorted.Skip(1))
                {
                    if (number - last > 1)
                    {
                        positions.Add(FormatRange(start, last, series.First()));
                        start = number;
                    }
                    last = number;
                }
                positions.Add(FormatRange(start, last, series.First()));
            }
            positions.AddRange(marks.Where(mark => !mark.Empty && !mark.Number.HasValue).Select(mark => mark.Text).Distinct());
            if (marks.Any(mark => mark.Empty)) positions.Add("без марки");
            return string.Join(", ", positions);
        }

        private static string FormatRange(int start, int end, AuditMark pattern)
        {
            string format = pattern.DigitWidth > 0 ? "D" + pattern.DigitWidth : "D";
            string first = pattern.Prefix + start.ToString(format, CultureInfo.InvariantCulture) + pattern.Suffix;
            return start == end ? first : first + "–" + pattern.Prefix + end.ToString(format, CultureInfo.InvariantCulture) + pattern.Suffix;
        }

        internal static string UgoDisplay(string value) =>
            string.IsNullOrWhiteSpace(value) ? "пусто" : value.Substring(value.LastIndexOf(':') + 1).Trim();

        internal sealed class AuditMark
        {
            private static readonly Regex NumberPattern = new Regex(@"^(\D*)([0-9]+)(\D*)$", RegexOptions.CultureInvariant);
            internal PileData Pile { get; }
            internal string Text { get; }
            internal string Prefix { get; }
            internal string Suffix { get; }
            internal int? Number { get; }
            internal int DigitWidth { get; }
            internal bool Empty => string.IsNullOrWhiteSpace(Text) || Number == 0;

            internal AuditMark(PileData pile)
            {
                Pile = pile;
                Text = pile.MarkPastString;
                var match = NumberPattern.Match(Text);
                if (!match.Success || !int.TryParse(match.Groups[2].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number)) return;
                Number = number;
                if (match.Groups[2].Value[0] == '0') DigitWidth = match.Groups[2].Value.Length;
                Prefix = match.Groups[1].Value;
                Suffix = match.Groups[3].Value;
            }
        }
    }

    internal sealed class PileIssue
    {
        public int Rank { get; }
        public double Deficit { get; }
        public string Severity => Level(Rank);
        internal static string Level(int rank) => rank == 3 ? "Критично" : rank == 2 ? "Ошибка" :
            rank == 1 ? "Проверить" : "Без замечаний";
        public string Check { get; }
        public string Description { get; }
        public string Positions { get; }
        public string Ids => string.Join(", ", ElementIds);
        internal long[] ElementIds { get; }

        internal PileIssue(string check, string description, IEnumerable<PileAuditReport.AuditMark> source, long? neighborId = null,
            int rank = 2, double deficit = 0)
        {
            var marks = source.ToList();
            Rank = rank;
            Deficit = Math.Max(0, deficit);
            Check = check;
            Description = description;
            Positions = PileAuditReport.FormatPositions(marks);
            var ids = marks.Select(mark => mark.Pile.IdValue);
            if (neighborId.HasValue) ids = ids.Concat(new[] { neighborId.Value });
            ElementIds = ids.Distinct().ToArray();
        }
    }

    internal sealed class PileSummaryRow
    {
        public string Type { get; }
        public string Ugo { get; }
        public double Z { get; }
        public string Cutoff { get; }
        public int Count { get; }
        public string Positions { get; }
        internal long[] ElementIds { get; }

        internal PileSummaryRow(string type, string ugo, double z, string cutoff, int count, string positions, long[] elementIds)
        {
            Type = type;
            Ugo = ugo;
            Z = z;
            Cutoff = cutoff;
            Count = count;
            Positions = positions;
            ElementIds = elementIds;
        }
    }
}
