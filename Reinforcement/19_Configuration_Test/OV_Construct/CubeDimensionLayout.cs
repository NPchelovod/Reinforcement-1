using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Одна видимая ось за раз. Along — отступ от оси по нормали со знаком,
    // Across — координата вдоль оси. Все расстояния в миллиметрах модели.
    internal static class CubeDimensionLayout
    {
        internal const double MaxGap = 1500;
        internal const double SamePosition = 0.1;
        private const double MaxRowSpread = 100;

        internal sealed class Mark
        {
            internal long Id;
            internal string SystemType;
            internal double Along, Across, HalfAcross;
            internal bool Selected, Measured;
            internal long[] SharedIds;
            internal double? NearEdge, FarEdge;
            // Для существующих размеров известной длины координаты в системе оси.
            internal List<(double Min, double Max)> Coverage;
        }

        internal sealed class Chain
        {
            internal readonly List<Mark> Points = new List<Mark>();
            internal double Offset, FarEdge;
            internal int WitnessMm;
            internal bool OffsetPair, Compact;
        }

        internal static string SystemKey(string value)
        {
            string key = (value ?? "").Trim();
            return key.ToUpperInvariant();
        }

        internal static List<Chain> Build(List<Mark> marks, long gridId, int scale, bool shortAtGrid = false)
        {
            var result = new List<Chain>();
            // Отбор по системе предшествует даже объединению одинаковых координат.
            // Пустое значение — общая группа. Буквальный маркер неоднозначности изолируем.
            foreach (var system in marks.GroupBy(m => {
                string key = SystemKey(m.SystemType);
                return (key, key == "<ВАРИАНТЫ>" || key == "<VARIES>" ? m.Id : 0L);
            }).OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.Item2))
            {
                var ordered = system.OrderBy(m => m.Along).ThenBy(m => m.Across).ThenBy(m => m.Id).ToList();
                var rows = new List<Row>();
                for (int i = 0; i < ordered.Count;)
                {
                    int first = i++;
                    while (i < ordered.Count && ordered[i].Along - ordered[first].Along <= SamePosition) i++;
                    var column = ordered.GetRange(first, i - first);
                    var coverage = column.Where(m => m.Measured && m.Coverage != null)
                        .SelectMany(m => m.Coverage).ToList();
                    var pending = column.Where(m => m.Selected && !m.Measured && Math.Abs(m.Along) > SamePosition
                        && !coverage.Any(c => m.Across >= c.Min - SamePosition && m.Across <= c.Max + SamePosition))
                        .OrderBy(m => m.Across).ThenBy(m => m.Id).ToList();
                    for (int j = 0; j < pending.Count;)
                    {
                        int start = j++;
                        while (j < pending.Count && pending[j].Across - pending[start].Across <= MaxGap) j++;
                        var group = pending.GetRange(start, j - start);
                        // Линия размера расположена со стороны меньшего Across.
                        // Для режима «до элемента» берём дальний экземпляр.
                        var point = shortAtGrid ? group[group.Count - 1] : group[0];
                        point.SharedIds = group.Select(m => m.Id).ToArray();
                        // Все кубики с общей координатой должны попадать на выносную линию.
                        point.NearEdge = group.Min(m => m.Across - m.HalfAcross);
                        point.FarEdge = group.Max(m => m.Across + m.HalfAcross);
                        var row = rows.Where(r => r.Accepts(point, scale))
                            .OrderBy(r => Math.Abs(point.Across - r.Last.Across))
                            .ThenBy(r => point.Along - r.Last.Along).FirstOrDefault();
                        if (row == null) rows.Add(new Row(point));
                        else row.Append(point);
                    }
                }
                AddRows(result, rows, gridId, scale, shortAtGrid);
            }
            return result;
        }

        // После обычных рядов объединяем две одиночные привязки к одной оси.
        // Например, 1810 и 1835 превращаются в 1810 + 25. Центры не усредняем.
        private static void AddRows(List<Chain> result, List<Row> rows, long gridId, int scale, bool shortAtGrid)
        {
            var singles = rows.Where(r => r.Points.Count == 1 && r.Last.SharedIds.Length == 1)
                .Select(r => r.Last).OrderBy(m => m.Across).ThenBy(m => m.Id).ToList();
            var candidates = new List<(Mark A, Mark B, double Step)>();
            for (int i = 0; i < singles.Count; i++)
            for (int j = i + 1; j < singles.Count; j++)
            {
                var a = singles[i];
                var b = singles[j];
                double step = b.Across - a.Across;
                if (step > MaxGap + 1e-6) break;
                if (Math.Sign(a.Along) != Math.Sign(b.Along) || step <= a.HalfAcross + b.HalfAcross) continue;
                double delta = Math.Abs(b.Along - a.Along);
                // Две засечки должны различаться на бумаге. У длинного участка
                // оставляем место под основной текст и вынесенную малую величину.
                if (delta < 0.15 * scale - 1e-6 || Math.Min(Math.Abs(a.Along), Math.Abs(b.Along)) < 8 * scale) continue;
                if (delta > Math.Min(MaxRowSpread, Math.Min(scale, 0.2 * step)) + 1e-6) continue;
                candidates.Add((a,b,step));
            }

            var paired = new HashSet<long>();
            foreach (var pair in candidates.OrderBy(p => p.Step).ThenBy(p => Math.Abs(p.B.Along - p.A.Along)))
            {
                if (paired.Contains(pair.A.Id) || paired.Contains(pair.B.Id)) continue;
                var chain = MakeChain(new List<Mark> { pair.A, pair.B }, gridId, scale);
                chain.OffsetPair = true;
                chain.Compact = shortAtGrid;
                if (shortAtGrid) chain.Offset = pair.A.Across - pair.A.HalfAcross - 1.5 * scale;
                result.Add(chain);
                paired.Add(pair.A.Id);
                paired.Add(pair.B.Id);
            }
            foreach (var row in rows)
                if (!paired.Contains(row.Last.Id)) result.Add(MakeChain(row.Points, gridId, scale));
        }

        private sealed class Row
        {
            internal readonly List<Mark> Points = new List<Mark>();
            internal Mark Last => Points[Points.Count - 1];
            private double _low, _high, _narrowest;

            internal Row(Mark point)
            {
                _low = _high = point.Across;
                _narrowest = point.HalfAcross;
                Points.Add(point);
            }

            internal bool Accepts(Mark point, int scale)
            {
                double gap = point.Along - Last.Along;
                if (gap <= SamePosition || gap > MaxGap + 1e-6) return false;
                // До 1 мм на листе, до 100 мм в модели и не больше половины
                // меньшего поперечного размера. Контролируем весь ряд, не цепочку допусков.
                double limit = Math.Min(Math.Min(MaxRowSpread, scale), Math.Min(_narrowest, point.HalfAcross));
                double spread = Math.Max(_high,point.Across) - Math.Min(_low,point.Across);
                return spread <= limit + 1e-6 && Math.Abs(point.Across - Last.Across) <= gap * 0.2 + 1e-6;
            }

            internal void Append(Mark point)
            {
                _low = Math.Min(_low,point.Across);
                _high = Math.Max(_high,point.Across);
                _narrowest = Math.Min(_narrowest,point.HalfAcross);
                Points.Add(point);
            }
        }

        internal static Chain MakeChain(List<Mark> points, long gridId, int scale)
        {
            var chain = new Chain
            {
                Offset = points.Min(m => m.NearEdge ?? (m.Across - m.HalfAcross)) - 6 * scale,
                FarEdge = points.Max(m => m.FarEdge ?? (m.Across + m.HalfAcross))
            };
            chain.Points.AddRange(points);
            chain.Points.Add(new Mark { Id = gridId });
            chain.Points.Sort((a,b) => a.Along.CompareTo(b.Along));
            return chain;
        }

        // Ряды с общим интервалом разводим на 6 мм на бумаге.
        internal static void Separate(List<Chain> chains, int scale)
        {
            var placed = new List<Chain>();
            double step = 6.0 * scale;
            foreach (var chain in chains.OrderByDescending(c => c.Offset))
            {
                foreach (var other in placed.OrderByDescending(c => c.Offset))
                {
                    if (other.Points.Last().Along < chain.Points.First().Along ||
                        chain.Points.Last().Along < other.Points.First().Along) continue;
                    if (Math.Abs(other.Offset - chain.Offset) < step)
                        chain.Offset = other.Offset - step;
                }
                // Длину округляем вверх до 2 мм на бумаге, положение линии
                // сдвигаем на остаток. Конец проходит ровно до дальней грани.
                chain.WitnessMm = 2 * (int)Math.Ceiling((chain.FarEdge - chain.Offset) / (2 * scale) - 1e-7);
                if (!chain.Compact) chain.Offset = chain.FarEdge - chain.WitnessMm * scale;
                placed.Add(chain);
            }
        }
    }
}
