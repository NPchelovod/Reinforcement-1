using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement.Aspirant
{
    internal sealed class AspViewColors
    {
        private const int ForceSteps = 12;
        private static readonly Color Neutral = new Color(164, 173, 184);
        private static readonly Color Compression = new Color(30, 92, 174);
        private static readonly Color Tension = new Color(187, 40, 38);
        private static readonly Color Excluded = new Color(68, 73, 83);
        private static readonly Color[] SectionAnchors =
        {
            new Color(196, 67, 38), new Color(160, 132, 30), new Color(27, 135, 68),
            new Color(0, 130, 151), new Color(43, 87, 180), new Color(143, 66, 158)
        };

        internal readonly Color[] Bars;
        internal readonly List<(Color Color, string Label)> Legend = new List<(Color, string)>();

        private AspViewColors(int barCount) { Bars = new Color[barCount]; }

        internal static AspViewColors ByForce(AspResultCase scenario, FBar[] bars)
        {
            int barCount = bars.Length;
            if (scenario?.Solution?.Converged != true || scenario.Solution.AxialForces?.Length != barCount)
                throw new InvalidOperationException("Выберите расчётный сценарий со сходящимся решением.");

            double[] forces = scenario.Solution.AxialForces;
            int excluded = scenario.ExcludedBar;
            var lost = scenario.Solution.RemovedNodes == null ? null : new HashSet<int>(scenario.Solution.RemovedNodes);
            double peak = 0;
            for (int i = 0; i < forces.Length; i++)
                if (i != excluded) peak = Math.Max(peak, Math.Abs(forces[i]));

            var colors = new AspViewColors(barCount);
            var scale = new Color[2 * ForceSteps + 1];
            scale[ForceSteps] = Neutral;
            for (int step = 1; step <= ForceSteps; step++)
            {
                double fraction = (double)step / ForceSteps;
                scale[ForceSteps - step] = Blend(Neutral, Compression, fraction);
                scale[ForceSteps + step] = Blend(Neutral, Tension, fraction);
            }
            for (int i = 0; i < barCount; i++)
            {
                if (!AspTrussSolver.IsActive(bars[i], excluded, lost))
                {
                    colors.Bars[i] = Excluded;
                    continue;
                }
                int step = peak == 0 ? 0 : (int)Math.Round(ForceSteps * (forces[i] / peak));
                colors.Bars[i] = scale[ForceSteps + step];
            }

            if (peak > 0) colors.Legend.Add((Compression, $"Сжатие −{peak / 1000:G4} кН"));
            colors.Legend.Add((Neutral, "N ≈ 0"));
            if (peak > 0) colors.Legend.Add((Tension, $"Растяжение +{peak / 1000:G4} кН"));
            if (excluded >= 0 || lost?.Count > 0 || bars.Any(b => b.Disabled))
                colors.Legend.Add((Excluded, "Исключённые стержни"));
            return colors;
        }

        internal static AspViewColors BySection(FBar[] bars, AspFractalSettings settings)
        {
            var sections = bars.Select(settings.DisplayPipe).ToArray();
            var unique = sections.Where((pipe, i) => !bars[i].Disabled).Distinct()
                .OrderBy(pipe => pipe.Diameter).ThenBy(pipe => pipe.Wall).ToArray();
            var palette = new Dictionary<(double Diameter, double Wall), Color>(unique.Length);
            var colors = new AspViewColors(bars.Length);
            for (int i = 0; i < unique.Length; i++)
            {
                var pipe = unique[i];
                Color color = SectionColor(i);
                palette.Add(pipe, color);
                colors.Legend.Add((color, AspBarRow.PipeName(pipe.Diameter, pipe.Wall) + " мм"));
            }
            for (int i = 0; i < sections.Length; i++) colors.Bars[i] = bars[i].Disabled ? Excluded : palette[sections[i]];
            if (bars.Any(b => b.Disabled)) colors.Legend.Add((Excluded, "Удалённые при подборе"));
            return colors;
        }

        private static Color Blend(Color from, Color to, double fraction) => new Color(
            (byte)Math.Round(from.Red + (to.Red - from.Red) * fraction),
            (byte)Math.Round(from.Green + (to.Green - from.Green) * fraction),
            (byte)Math.Round(from.Blue + (to.Blue - from.Blue) * fraction));

        private static Color SectionColor(int index)
        {
            // Разносим соседние сечения по цветовому кругу.
            double phase = (3.8 + index * 3.7082039325) % SectionAnchors.Length;
            int segment = (int)phase;
            return Blend(SectionAnchors[segment], SectionAnchors[(segment + 1) % SectionAnchors.Length], phase - segment);
        }
    }
}
