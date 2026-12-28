using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reinforcement
{
    internal sealed class SlabLapSettings
    {
        public bool UseLap;
        public double RsMpa;
        public double RbtMpa;
        public RebarSurfaceType Surface;
        public double Percent;

        public double LengthMm(double diameter) =>
            Math.Ceiling(RebarAnchorageCalculator.TensionLap(diameter, RsMpa, RbtMpa, Surface, Percent));
    }

    internal sealed class PlateRebarOption
    {
        public double SpacingMm;
        public double DiameterMm;
        public double AreaMm2PerM;
        public string Label = "";
    }

    internal static class PlateRebarLayout
    {
        private const int MaxTypes = 10;
        private static readonly double[] StandardDiameters =
        {
            6.0, 8.0, 10.0, 12.0, 14.0, 16.0, 18.0, 20.0,
            22.0, 25.0, 28.0, 32.0, 36.0, 40.0
        };

        internal static bool TryChooseDiameter(double areaMm2, out double diameter, out bool overflow)
        {
            diameter = 0.0;
            overflow = false;
            if (double.IsNaN(areaMm2) || double.IsInfinity(areaMm2)) return false;
            for (int i = 0; i < StandardDiameters.Length; i++)
            {
                double candidate = StandardDiameters[i];
                double area = Math.PI * candidate * candidate / 4.0;
                if (area + 1e-6 >= areaMm2)
                {
                    diameter = candidate;
                    return true;
                }
            }
            diameter = StandardDiameters[StandardDiameters.Length - 1];
            overflow = true;
            return true;
        }

        public static SlabField DisplayField(SlabArmResult result, string key, SlabLapSettings lap, string layout)
        {
            bool envelope = key == "As200";
            if (!envelope && !PlateSection.Keys.Contains(key))
                return SlabFieldFactory.Create(result, key);

            bool withLap = lap != null && lap.UseLap;

            var layers = envelope ? PlateSection.Keys : new[] { key };
            // В огибающей подбор и продление выполняются до объединения направлений и граней.
            var options = layout == null ? StandardOptions(result, layers) : Parse(layout);
            SlabField field = CreateDiscreteField(result, key, options);
            field.Title = SlabFieldFactory.Create(result, key).Title;
            if (withLap)
            {
                field.WithLap = true;
                PlateLapZones.Extend(result, field, layers, lap);
            }
            field.BandAreasMm2 = MeasureAreas(result.Mesh, field);
            return field;
        }

        // Измеряем готовую раскладку после объединения зон. Центр КЭ определяет
        // только подпись, поэтому разделённые ячейки учитываем по частям.
        private static double[] MeasureAreas(SlabFeMesh mesh, SlabField field)
        {
            var areas = new double[field.DiscreteColors.Count];
            for (int e = 0; e < mesh.Elements.Count; e++)
            {
                if (field.SplitCells != null && field.SplitCells.TryGetValue(e, out var parts))
                {
                    foreach (PlatePatch part in parts)
                        areas[part.Band] += part.AreaMm2;
                }
                else
                    areas[field.Band(e)] += Math.Abs(mesh.Area(e));
            }
            return areas;
        }

        private static List<PlateRebarOption> StandardOptions(SlabArmResult result, string[] layers)
        {
            var used = new SortedSet<double>();
            foreach (string layer in layers)
            foreach (double area in GetRequiredArea(result, layer))
            {
                if (TryChooseDiameter(area / 5, out double diameter, out _)) used.Add(diameter);
            }
            if (used.Count == 0) used.Add(StandardDiameters.Last());
            return used.Select(d => new PlateRebarOption
            {
                DiameterMm = d, SpacingMm = 200, AreaMm2PerM = 5 * Math.PI * d * d / 4,
                Label = d.ToString("0", CultureInfo.InvariantCulture)
            }).ToList();
        }

        internal static int SelectBand(double area, IList<PlateRebarOption> options)
        {
            for (int i = 0; i < options.Count; i++)
                if (options[i].AreaMm2PerM + 1e-6 >= area) return i;
            return options.Count;
        }

        private static readonly Regex TokenPattern = new Regex(
            @"^\s*s\s*(\d+(?:[.,]\d+)?)\s*d\s*(\d+(?:[.,]\d+)?)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Разбирает строку вида "s100d20, s200d12, s200d20".
        /// Возвращает типы, отсортированные по площади армирования по возрастанию.
        /// </summary>
        public static List<PlateRebarOption> Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new FormatException("Задайте строку армирования, например: s100d20, s200d12, s200d20.");
            string[] tokens = text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var options = new List<PlateRebarOption>();
            foreach (string raw in tokens)
            {
                string token = raw.Trim();
                if (token.Length == 0) continue;
                Match match = TokenPattern.Match(token);
                if (!match.Success)
                    throw new FormatException("Не удалось разобрать «" + token + "». Ожидается запись вида s100d20.");
                double spacing = ParseNumber(match.Groups[1].Value);
                double diameter = ParseNumber(match.Groups[2].Value);
                if (spacing <= 0.0 || diameter <= 0.0)
                    throw new FormatException("Шаг и диаметр должны быть больше нуля: «" + token + "».");
                var option = new PlateRebarOption
                {
                    SpacingMm = spacing,
                    DiameterMm = diameter,
                    AreaMm2PerM = Math.PI * diameter * diameter * 0.25 * 1000.0 / spacing,
                    Label = "s" + spacing.ToString("0.##", CultureInfo.InvariantCulture) +
                            "d" + diameter.ToString("0.##", CultureInfo.InvariantCulture)
                };
                options.Add(option);
            }
            if (options.Count == 0)
                throw new FormatException("В строке армирования не найдено ни одного типа.");
            if (options.Count > MaxTypes)
                throw new FormatException("Поддерживается не более " + MaxTypes + " типов армирования в строке.");
            return options
                .OrderBy(o => o.AreaMm2PerM)
                .ThenBy(o => o.DiameterMm)
                .ThenBy(o => o.SpacingMm)
                .ToList();
        }

        /// <summary>
        /// Строит дискретное поле: каждому КЭ назначается минимальный тип из строки,
        /// площадь которого не меньше требуемой. Если не хватает максимального — специальный индекс.
        /// </summary>
        public static SlabField CreateDiscreteField(SlabArmResult result, string key, IList<PlateRebarOption> options)
        {
            double[] required = GetRequiredArea(result, key);
            if (required == null) return null;
            if (options == null || options.Count == 0)
                throw new FormatException("Список типов армирования пуст.");

            int count = required.Length;
            int typeCount = options.Count;
            var field = new SlabField
            {
                Key = key,
                Title = "Мозаика армирования",
                Unit = "см²/м",
                Values = new double[count],
                Discrete = true,
                RebarOptions = options,
                Diverging = false,
                Reinforcement = true,
                ScaleMin = 0.0,
                ScaleMax = typeCount,
                DiscreteColors = new List<SlabRgb>(),
                DiscreteLabels = new List<string>(),
                DiscreteShortLabels = new List<string>()
            };

            bool insufficient = false;
            for (int i = 0; i < count; i++)
            {
                int selected = SelectBand(required[i], options);
                if (selected == typeCount) insufficient = true;
                field.Values[i] = selected;
            }

            SlabRgb[] colors = SlabPalette.GetColors(false, typeCount);
            for (int i = 0; i < typeCount; i++)
            {
                field.DiscreteColors.Add(colors[i]);
                field.DiscreteLabels.Add(options[i].Label + " — " +
                    (options[i].AreaMm2PerM / 100.0).ToString("0.00", CultureInfo.InvariantCulture) + " см²/м");
                field.DiscreteShortLabels.Add(options[i].Label);
            }
            if (insufficient)
            {
                field.DiscreteColors.Add(new SlabRgb(70, 40, 40));
                field.DiscreteLabels.Add("Требуется больше максимального типа");
                field.DiscreteShortLabels.Add("!");
            }
            field.Min = 0.0;
            field.Max = typeCount;
            return field;
        }

        private static double[] GetRequiredArea(SlabArmResult result, string key)
        {
            if (result == null || string.IsNullOrEmpty(key)) return null;
            switch (key)
            {
                case "AsXBottom": return result.AsXBottom;
                case "AsXTop": return result.AsXTop;
                case "AsYBottom": return result.AsYBottom;
                case "AsYTop": return result.AsYTop;
                case "As200": return GetEnvelopeArea(result);
                default: return null;
            }
        }

        private static double[] GetEnvelopeArea(SlabArmResult result)
        {
            int count = result.ElementCount;
            double[] envelope = new double[count];
            for (int i = 0; i < count; i++)
            {
                double max = 0.0;
                if (result.AsXBottom != null && i < result.AsXBottom.Length) max = Math.Max(max, result.AsXBottom[i]);
                if (result.AsYBottom != null && i < result.AsYBottom.Length) max = Math.Max(max, result.AsYBottom[i]);
                if (result.AsXTop != null && i < result.AsXTop.Length) max = Math.Max(max, result.AsXTop[i]);
                if (result.AsYTop != null && i < result.AsYTop.Length) max = Math.Max(max, result.AsYTop[i]);
                envelope[i] = max;
            }
            return envelope;
        }

        private static double ParseNumber(string text)
        {
            string normalized = (text ?? "").Trim().Replace(',', '.');
            return double.Parse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }

    // Координаты частей ячейки заданы на исходном четырёхугольнике Q4.
    internal sealed class PlatePatch
    {
        public int Band;
        public SlabPoint[] Corners;
        public double DisplayValue;

        public double AreaMm2 => 0.5 * Math.Abs(
            (Corners[2].X - Corners[0].X) * (Corners[3].Y - Corners[1].Y) -
            (Corners[2].Y - Corners[0].Y) * (Corners[3].X - Corners[1].X));

        public static IEnumerable<PlatePatch> ForCell(SlabFeMesh mesh, SlabField field, int e, int band)
        {
            if (field.SplitCells != null && field.SplitCells.TryGetValue(e, out var parts))
                return parts;

            var corners = mesh.Elements[e].Nodes.Select(i => new SlabPoint(mesh.Nodes[i].X, mesh.Nodes[i].Y));
            return new[] { new PlatePatch { Band = band, Corners = corners.ToArray() } };
        }
    }

    internal static class PlateLapZones
    {
        private struct Extension
        {
            public bool AlongX;
            public bool FromLow;
            public double Fraction;
            public int Band;

            public bool Covers(double u, double v)
            {
                double position = AlongX ? u : v;
                return (FromLow ? position : 1 - position) <= Fraction;
            }
        }

        public static void Extend(SlabArmResult result, SlabField field, string[] layers, SlabLapSettings lap)
        {
            var mesh = result.Mesh;
            var options = field.RebarOptions;
            var edges = new Dictionary<(int, int), int>();
            for (int e = 0; e < mesh.Elements.Count; e++)
            {
                int[] n = mesh.Elements[e].Nodes;
                for (int side = 0; side < 4; side++)
                    edges.Add((n[side], n[(side + 1) % 4]), e);
            }

            var extensions = new Dictionary<int, List<Extension>>();
            foreach (string layer in layers)
            {
                int layerIndex = Array.IndexOf(PlateSection.Keys, layer);
                bool alongX = layer == "AsXBottom" || layer == "AsXTop";
                int forward = alongX ? 1 : 2;
                int backward = alongX ? 3 : 0;
                int[] bands = result.Areas(layerIndex).Select(a => PlateRebarLayout.SelectBand(a, options)).ToArray();

                // Источники только из исходной сетки. Удлинённые участки повторно не продлеваем.
                foreach (int e in Enumerable.Range(0, bands.Length).OrderByDescending(i => bands[i]))
                {
                    int band = bands[e];
                    if (band == 0 || band >= options.Count) continue;
                    ExtendEnd(e, band, forward);
                    ExtendEnd(e, band, backward);
                }

                void ExtendEnd(int source, int band, int side)
                {
                    int current = source;
                    double remaining = 0;
                    while (true)
                    {
                        int[] n = mesh.Elements[current].Nodes;
                        // Только общее ребро. На границе и у проёмов соседней ячейки нет.
                        if (!edges.TryGetValue((n[(side + 1) % 4], n[side]), out int next) || bands[next] >= band)
                            break;
                        if (current == source)
                            remaining = lap.LengthMm(options[band].DiameterMm);

                        double span = CellSpan(mesh, next, alongX);
                        if (span <= 0) throw new InvalidOperationException("Некорректный размер КЭ для нахлёстки.");
                        if (!extensions.TryGetValue(next, out var list))
                            extensions.Add(next, list = new List<Extension>());
                        list.Add(new Extension
                        {
                            Band = band, AlongX = alongX, FromLow = side == forward,
                            Fraction = Math.Min(1, remaining / span)
                        });
                        remaining -= span;
                        if (remaining <= 1e-6) break;
                        current = next;
                    }
                }
            }

            field.SplitCells = new Dictionary<int, List<PlatePatch>>();
            foreach (var pair in extensions)
                ApplyCell(mesh, field, pair.Key, pair.Value);
        }

        // Расстояние между серединами противоположных рёбер по рассматриваемой оси.
        private static double CellSpan(SlabFeMesh mesh, int e, bool alongX)
        {
            int[] n = mesh.Elements[e].Nodes;
            var a = mesh.Nodes[n[0]];
            var b = mesh.Nodes[n[1]];
            var c = mesh.Nodes[n[2]];
            var d = mesh.Nodes[n[3]];
            return alongX ? (b.X - a.X + c.X - d.X) / 2 : (d.Y - a.Y + c.Y - b.Y) / 2;
        }

        private static void ApplyCell(SlabFeMesh mesh, SlabField field, int e, List<Extension> extensions)
        {
            int original = (int)field.Values[e];
            int BandAt(double u, double v)
            {
                int band = original;
                foreach (var extension in extensions)
                    if (extension.Band > band && extension.Covers(u, v)) band = extension.Band;
                return band;
            }

            // Подпись относится к центру КЭ. Цвет может смениться внутри него.
            field.Values[e] = BandAt(0.5, 0.5);
            var xs = new SortedSet<double> { 0, 1 };
            var ys = new SortedSet<double> { 0, 1 };
            foreach (var extension in extensions)
            {
                if (extension.Band <= original || extension.Fraction >= 1) continue;
                var cuts = extension.AlongX ? xs : ys;
                cuts.Add(extension.FromLow ? extension.Fraction : 1 - extension.Fraction);
            }
            if (xs.Count == 2 && ys.Count == 2) return;

            int[] n = mesh.Elements[e].Nodes;
            var a = mesh.Nodes[n[0]];
            var b = mesh.Nodes[n[1]];
            var c = mesh.Nodes[n[2]];
            var d = mesh.Nodes[n[3]];
            SlabPoint Point(double u, double v)
            {
                return new SlabPoint(
                    (1-v)*((1-u)*a.X + u*b.X) + v*((1-u)*d.X + u*c.X),
                    (1-v)*((1-u)*a.Y + u*b.Y) + v*((1-u)*d.Y + u*c.Y));
            }

            var patches = new List<PlatePatch>();
            double[] x = xs.ToArray(), y = ys.ToArray();
            for (int j = 1; j < y.Length; j++)
            for (int i = 1; i < x.Length; i++)
            {
                double left = x[i-1], right = x[i], bottom = y[j-1], top = y[j];
                patches.Add(new PlatePatch
                {
                    Band = BandAt((left + right)/2, (bottom + top)/2),
                    Corners = new[] { Point(left, bottom), Point(right, bottom), Point(right, top), Point(left, top) }
                });
            }
            if (patches.Any(p => p.Band != patches[0].Band)) field.SplitCells.Add(e, patches);
        }
    }
}
