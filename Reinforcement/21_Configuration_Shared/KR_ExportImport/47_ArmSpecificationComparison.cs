using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Reinforcement
{
    internal sealed class ArmSpecComparisonRow
    {
        internal ArmSpecComparisonSide Calculated { get; set; }
        internal ArmSpecComparisonSide Published { get; set; }
        internal EArmSpecGroup Group { get; set; }
        public string Construction { get; set; }
        public string GroupName => ArmSpecGroupNames.Get(Group);
        public string Position => ShowPair(Calculated?.Row.Position, Published?.Row.Position);
        public string Designation => ShowPair(Calculated?.Row.Designation, Published?.Row.Designation);
        public string CalculatedName => Calculated?.Row.Name;
        public string PublishedName => Published?.Row.Name;
        public string CalculatedQuantity => Calculated?.QuantityText;
        public string PublishedQuantity => Published?.QuantityText;
        public double? CalculatedUnitMass => Calculated?.UnitMass;
        public double? PublishedUnitMass => Published?.UnitMass;
        public double? CalculatedMass => Calculated?.Mass;
        public double? PublishedMass { get; internal set; }
        public string ScheduleName => Published?.Row.ScheduleName;
        public string Status { get; set; }
        public bool IsDifference { get; set; }
        public bool IsUnavailable { get; set; }

        private static string ShowPair(string calculated, string published)
        {
            if (string.IsNullOrWhiteSpace(calculated)) return published ?? string.Empty;
            if (string.IsNullOrWhiteSpace(published) || ArmSpecificationComparison.TextKey(calculated) ==
                ArmSpecificationComparison.TextKey(published)) return calculated;
            return $"{calculated} → {published}";
        }
    }

    internal sealed class ArmSpecComparisonSide
    {
        internal ArmSpecRow Row { get; }
        internal double Quantity { get; }
        internal double UnitMass { get; }
        internal double Mass { get; }
        internal double? PublishedTotalMass { get; }
        internal string PositionKey { get; }
        internal string DesignationKey { get; }
        internal string NameKey { get; }
        internal string UnitKey { get; }
        internal string QuantityText => string.Format(CultureInfo.CurrentCulture, "{0:0.###} {1}", Quantity, Row.Unit).TrimEnd();

        internal ArmSpecComparisonSide(ArmSpecRow row, double quantity, double unitMass, double mass,
            double? publishedTotalMass)
        {
            Row = row;
            Quantity = quantity;
            UnitMass = unitMass;
            Mass = mass;
            PublishedTotalMass = publishedTotalMass;
            PositionKey = ArmSpecificationComparison.TextKey(row.Position);
            DesignationKey = ArmSpecificationComparison.TextKey(row.Designation);
            NameKey = ArmSpecificationComparison.TextKey(row.Name);
            UnitKey = ArmSpecificationComparison.TextKey(row.Unit);
        }
    }

    internal static class ArmSpecificationComparison
    {
        internal static List<ArmSpecComparisonRow> BuildPairs(ArmSpecificationData data, List<string> marks,
            string section, ArmSpecSettings settings, ISet<string> excludedSchedules, List<string> warnings)
        {
            var calculated = ArmSpecificationBuilder.BuildSelection(data, marks, section, settings, false, warnings)
                .ToLookup(row => row.ConstructionMark, StringComparer.OrdinalIgnoreCase);
            var result = new List<ArmSpecComparisonRow>();
            foreach (string mark in marks)
            {
                data.PublishedRows.TryGetValue(mark, out var published);
                data.PublishedViews.TryGetValue(mark, out var indexed);
                var realRows = (published ?? Enumerable.Empty<ArmSpecRow>()).ToLookup(row => row.Group);
                var calculatedRows = calculated[mark].ToLookup(row => row.Group);
                var scheduleNames = (indexed ?? Enumerable.Empty<(EArmSpecGroup Group, long ViewId, string Name)>())
                    .Select(item => (item.Group, item.Name))
                    .Concat(realRows.SelectMany(group => group.Select(row => (row.Group, Name: row.ScheduleName))))
                    .ToLookup(item => item.Group, item => item.Name);
                var groups = calculatedRows.Select(group => group.Key).Concat(scheduleNames.Select(group => group.Key))
                    .Distinct().OrderBy(group => group).ToList();

                int previous = result.Count;
                foreach (EArmSpecGroup group in groups)
                {
                    var allNames = scheduleNames[group].Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var selectedNames = allNames.Where(name => excludedSchedules == null || !excludedSchedules.Contains(name))
                        .ToList();
                    if (allNames.Count > 0 && selectedNames.Count == 0) continue;
                    if (selectedNames.Count > 1)
                    {
                        result.Add(Unavailable(mark, group, "Выберите одну спецификацию группы"));
                        continue;
                    }

                    var actual = realRows[group].Where(row => excludedSchedules == null ||
                        !excludedSchedules.Contains(row.ScheduleName)).ToList();
                    if (actual.Count == 0)
                    {
                        result.Add(Unavailable(mark, group, allNames.Count == 0
                            ? "Нет спецификации группы" : "Нет прочитанных строк спецификации"));
                        continue;
                    }

                    CompareGroup(mark, group, calculatedRows[group], actual, result);
                }

                if (result.Count == previous)
                    result.Add(Unavailable(mark, EArmSpecGroup.None, "Нет выбранных спецификаций для сравнения"));
            }

            return result.OrderBy(row => row.Construction, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Group)
                .ThenBy(row => row.Position, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static ArmSpecComparisonRow Unavailable(string mark, EArmSpecGroup group, string message) =>
            new ArmSpecComparisonRow { Construction = mark, Group = group, Status = message, IsUnavailable = true };

        private static List<ArmSpecComparisonSide> Aggregate(IEnumerable<ArmSpecRow> rows, bool published)
        {
            return rows.GroupBy(row => (TextKey(row.Position), TextKey(row.Designation),
                    TextKey(row.Name), TextKey(row.Unit),
                    Mass: Round(published ? row.PublishedUnitMassKg ?? row.MassEdKg : row.MassEdKg, 2)))
                .Select(group =>
                {
                    double? publishedTotalMass = published && group.Any(row => row.PublishedTotalMassKg.HasValue)
                        ? Round(group.Sum(row => row.PublishedTotalMassKg.GetValueOrDefault()), 2)
                        : (double?)null;
                    return new ArmSpecComparisonSide(group.First(),
                        Round(group.Sum(row => published ? row.PublishedQuantity ?? row.Count : row.Count), 3),
                        group.Key.Mass,
                        Round(group.Sum(row => published
                            ? row.PublishedTotalMassKg ?? Round((row.PublishedQuantity ?? row.Count) * group.Key.Mass, 2)
                            : row.MassKg), 2),
                        publishedTotalMass);
                })
                .ToList();
        }

        private static void CompareGroup(string mark, EArmSpecGroup group, IEnumerable<ArmSpecRow> calculated,
            IEnumerable<ArmSpecRow> published, List<ArmSpecComparisonRow> result)
        {
            var left = Aggregate(calculated, false);
            var right = Aggregate(published, true);
            var used = new HashSet<ArmSpecComparisonSide>();

            void AddPair(ArmSpecComparisonSide calculation, ArmSpecComparisonSide actual)
            {
                result.Add(new ArmSpecComparisonRow
                {
                    Construction = mark,
                    Group = group,
                    Calculated = calculation,
                    Published = actual
                });
            }

            MatchUnique(left, right, used, row => (row.PositionKey, row.DesignationKey, row.NameKey, row.UnitKey, row.UnitMass), AddPair);
            MatchUnique(left, right, used, row => (row.PositionKey, row.DesignationKey, row.NameKey, row.UnitKey), AddPair);
            MatchUnique(left.Where(row => row.PositionKey.Length > 0), right.Where(row => row.PositionKey.Length > 0),
                used, row => row.PositionKey, AddPair);
            MatchUnique(left.Where(row => row.DesignationKey.Length > 0), right.Where(row => row.DesignationKey.Length > 0),
                used, row => row.DesignationKey, AddPair);
            MatchUnique(left.Where(row => row.NameKey.Length > 0), right.Where(row => row.NameKey.Length > 0),
                used, row => row.NameKey, AddPair);

            foreach (ArmSpecComparisonSide row in left.Where(row => !used.Contains(row))) AddPair(row, null);
            foreach (ArmSpecComparisonSide row in right.Where(row => !used.Contains(row))) AddPair(null, row);
        }

        private static void MatchUnique<TKey>(IEnumerable<ArmSpecComparisonSide> left, IEnumerable<ArmSpecComparisonSide> right,
            HashSet<ArmSpecComparisonSide> used, Func<ArmSpecComparisonSide, TKey> key,
            Action<ArmSpecComparisonSide, ArmSpecComparisonSide> add)
        {
            var actual = right.Where(row => !used.Contains(row)).ToLookup(key);
            foreach (var group in left.Where(row => !used.Contains(row)).GroupBy(key))
            {
                var candidates = actual[group.Key];
                if (group.Count() != 1 || candidates.Count() != 1) continue;

                var calculated = group.First();
                var published = candidates.First();
                used.Add(calculated);
                used.Add(published);
                add(calculated, published);
            }
        }

        internal static List<ArmSpecComparisonRow> Compare(IEnumerable<ArmSpecComparisonRow> pairs, bool onlyMass)
        {
            var rows = new List<ArmSpecComparisonRow>();
            foreach (ArmSpecComparisonRow pair in pairs)
            {
                if (pair.IsUnavailable)
                {
                    if (!onlyMass) rows.Add(pair);
                    continue;
                }

                double? publishedMass = onlyMass ? pair.Published?.PublishedTotalMass : pair.Published?.Mass;
                if (onlyMass && pair.CalculatedMass.GetValueOrDefault() == 0 && publishedMass.GetValueOrDefault() == 0)
                    continue;

                rows.Add(ComparePair(pair, publishedMass, onlyMass));
            }

            return rows;
        }

        private static ArmSpecComparisonRow ComparePair(ArmSpecComparisonRow pair, double? publishedMass, bool onlyMass)
        {
            var calculated = pair.Calculated;
            var published = pair.Published;
            var differences = new List<string>();
            if (onlyMass)
            {
                if (pair.CalculatedMass != publishedMass) differences.Add("общая масса");
            }
            else if (calculated == null) differences.Add("Только в Revit");
            else if (published == null) differences.Add("Только в расчёте");
            else
            {
                if (calculated.PositionKey != published.PositionKey) differences.Add("позиция");
                if (calculated.DesignationKey != published.DesignationKey) differences.Add("обозначение");
                if (calculated.NameKey != published.NameKey) differences.Add("наименование");
                if (calculated.UnitKey != published.UnitKey) differences.Add("единица");
                if (calculated.Quantity != published.Quantity) differences.Add("количество");
                if (calculated.UnitMass != published.UnitMass) differences.Add("масса ед.");
                if (calculated.Mass != published.Mass) differences.Add("общая масса");
            }

            return new ArmSpecComparisonRow
            {
                Construction = pair.Construction,
                Group = pair.Group,
                Calculated = calculated,
                Published = published,
                PublishedMass = publishedMass,
                IsDifference = differences.Count > 0,
                Status = differences.Count == 0 ? "Совпадает" : string.Join(", ", differences)
            };
        }

        internal static string TextKey(string value) => string.Join(" ",
            (value ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        private static double Round(double value, int decimals) =>
            Math.Round(value, decimals, MidpointRounding.AwayFromZero);
    }
}
