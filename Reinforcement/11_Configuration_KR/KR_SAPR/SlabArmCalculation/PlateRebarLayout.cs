using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Reinforcement
{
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
                double need = required[i];
                int selected = typeCount;
                for (int t = 0; t < typeCount; t++)
                {
                    if (options[t].AreaMm2PerM + 1e-6 >= need)
                    {
                        selected = t;
                        break;
                    }
                }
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
}
