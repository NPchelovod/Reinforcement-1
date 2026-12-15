using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LiraSapr.Core
{
    /// <summary>
    /// Сопоставление уровней Revit типовым этажам.
    /// Типовой этаж — группа уровней с одинаковой геометрией (в пределах допуска).
    /// Имя слоя-рамки строится по той же схеме, что и в файле «Имя слоя типовых этажей.xlsx»:
    ///   STOREY(N-'3 этаж' L-9.350_12.500_15.650)
    ///   STOREY(N-'Кровля' L-43.100 H-1600)
    /// </summary>
    public static class SaprStoreyBuilder
    {
        public static List<SaprStorey> Build(SaprModel model, SaprSettings settings, Action<string> log)
        {
            if (log == null) log = delegate { };
            var storeys = new List<SaprStorey>();
            if (model == null) return storeys;

            double tolerance = settings == null ? 100.0 : Math.Max(1.0, settings.TypicalToleranceMm);

            var groups = new Dictionary<string, List<SaprLevelData>>(StringComparer.Ordinal);
            var order = new List<string>();
            int emptyLevels = 0;

            foreach (var level in model.Levels.OrderBy(l => l.ElevationM))
            {
                if (level.Elements.Count == 0)
                {
                    emptyLevels++;
                    continue;
                }

                string key = Signature(level, tolerance);
                List<SaprLevelData> list;
                if (!groups.TryGetValue(key, out list))
                {
                    list = new List<SaprLevelData>();
                    groups[key] = list;
                    order.Add(key);
                }
                list.Add(level);
            }

            foreach (string key in order)
            {
                var levels = groups[key].OrderBy(l => l.ElevationM).ToList();
                var first = levels[0];
                var storey = new SaprStorey
                {
                    Name = PrettifyName(first.LevelName),
                    Levels = levels
                };

                if (IsRoofName(storey.Name))
                {
                    double parapet = first.MaxWallHeightMm;
                    if (parapet > 1000 && parapet < 20000) storey.RoofParapetMm = parapet;
                    else if (storey.RoofParapetMm <= 1) storey.RoofParapetMm = 0;
                }

                storeys.Add(storey);
            }

            storeys.Sort((a, b) => a.FirstElevationM.CompareTo(b.FirstElevationM));

            log(string.Format("Уровней с геометрией: {0}, без геометрии: {1}. Типовых этажей: {2}.",
                model.Levels.Count - emptyLevels, emptyLevels, storeys.Count));
            for (int i = 0; i < storeys.Count; i++)
            {
                var s = storeys[i];
                log(string.Format("  {0}: {1} ур., стен {2}, проёмов {3}, плит {4}  ->  {5}",
                    s.Name, s.Levels.Count, s.WallCount, s.OpeningCount, s.SlabCount, s.LayerName));
            }

            return storeys;
        }

        /// <summary>Подпись геометрии уровня для поиска типовых этажей (координаты квантуются допуском).</summary>
        public static string Signature(SaprLevelData level, double tolerance)
        {
            var parts = new List<string>();
            if (level == null) return string.Empty;

            foreach (var element in level.Elements)
            {
                if (element == null) continue;
                foreach (var poly in element.Polylines)
                {
                    if (poly == null || poly.Points.Count < 3) continue;
                    var sb = new StringBuilder(poly.Points.Count * 18);
                    sb.Append((int)element.Kind).Append(':').Append(element.Layer).Append(':');
                    for (int i = 0; i < poly.Points.Count; i++)
                    {
                        sb.Append('(')
                          .Append(Fmt(poly.Points[i].X, tolerance)).Append(',')
                          .Append(Fmt(poly.Points[i].Y, tolerance)).Append(')');
                    }
                    parts.Add(sb.ToString());
                }
                foreach (var point in element.Points)
                {
                    parts.Add("P:" + element.Layer + ":" + Fmt(point.X, tolerance) + "," + Fmt(point.Y, tolerance));
                }
            }

            parts.Sort(StringComparer.Ordinal);
            return string.Join("|", parts);
        }

        private static string Fmt(double value, double tolerance)
        {
            double snapped = Geo2.Snap(value, tolerance);
            return snapped.ToString("0", CultureInfo.InvariantCulture);
        }

        /// <summary>Имя уровня Revit -> имя типового этажа для слоя STOREY(...).</summary>
        public static string PrettifyName(string levelName)
        {
            if (string.IsNullOrWhiteSpace(levelName)) return "этаж";
            string name = levelName.Trim();

            // «-1-ый этаж», «1 этаж», «Тип_1» — оставляем как есть,
            // только убираем то, что ломает имя слоя.
            return SaprLayers.SanitizeStoreyName(name);
        }

        public static bool IsRoofName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            return lower.Contains("кровл") || lower.Contains("roof");
        }
    }
}
