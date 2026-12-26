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

            double tolerance = settings == null ? 1.0 : Math.Max(1.0, settings.TypicalToleranceMm);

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

                string key = settings != null && !settings.CombineTypical
                    ? level.LevelId.ToString(CultureInfo.InvariantCulture)
                    : IsRoofName(level.LevelName) + ":" + Fmt(level.MaxWallHeightMm, tolerance) + ":" + Signature(level, tolerance);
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
            foreach (var levels in SplitByNameLength(groups[key]))
            {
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
        // Не теряем отметки, если одно имя STOREY не помещается в лимит DWG.
        internal static IEnumerable<List<SaprLevelData>> SplitByNameLength(List<SaprLevelData> levels, string name = null)
        {
            var batch = new List<SaprLevelData>();
            foreach (var level in levels)
            {
                if (batch.Count > 0 && SaprLayers.StoreyLayerName(name ?? batch[0].LevelName,
                    batch.Concat(new[] { level }).Select(x => x.ElevationM)).Length > 245)
                {
                    yield return batch;
                    batch = new List<SaprLevelData>();
                }
                batch.Add(level);
            }
            if (batch.Count > 0) yield return batch;
        }

        public static string Signature(SaprLevelData level, double tolerance)
        {
            var parts = new List<string>();
            if (level == null) return string.Empty;

            foreach (var element in level.Elements)
            {
                if (element == null) continue;
                foreach (var poly in element.Polylines)
                {
                    if (poly == null || !poly.IsValid) continue;
                    var vertices = poly.Points.Select(p => Fmt(p.X, tolerance) + "," + Fmt(p.Y, tolerance)).ToArray();
                    // Порядок обхода и начальная вершина контура не меняют план.
                    int n = vertices.Length;
                    int start = 0;
                    if (poly.Closed)
                        for (int i = 1; i < n; i++)
                            if (string.CompareOrdinal(vertices[i], vertices[start]) < 0) start = i;
                    string forward = string.Join(";", Enumerable.Range(0, n).Select(i => vertices[(start + i) % n]));
                    string reverse = string.Join(";", Enumerable.Range(0, n).Select(i =>
                        vertices[poly.Closed ? (start - i + n) % n : n - i - 1]));
                    parts.Add(element.Kind + ":" + element.Layer + ":" + poly.Closed + ":" +
                        (string.CompareOrdinal(forward, reverse) <= 0 ? forward : reverse));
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
