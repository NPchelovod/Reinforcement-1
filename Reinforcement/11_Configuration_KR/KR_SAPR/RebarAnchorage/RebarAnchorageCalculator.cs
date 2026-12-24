using System;
using System.Collections.Generic;

namespace Reinforcement
{
    internal enum RebarAnchorageMode
    {
        Anchorage,
        Lap
    }

    internal enum RebarSurfaceType
    {
        Smooth,
        ColdDeformed,
        HotRolled
    }

    internal enum RebarStressState
    {
        Tension,
        Compression
    }

    internal sealed class RebarAnchorageInput
    {
        public double RsMpa;
        public double RbtMpa;
        public double DiameterMm;
        public double Eta1;
        public double Eta2 = 1.0;
        public double Alpha;
        public double Kisp = 1.0;
        public RebarStressState StressState;
    }

    internal sealed class RebarAnchorageResult
    {
        public double BaseLengthMm;
        public double CalculatedLengthMm;
        public double ConstructiveMinimumMm;
        public double LengthMm;
        public bool ConstructiveMinimumApplied;
    }

    internal static class RebarAnchorageCalculator
    {
        /// <summary>Базовые значения α по СП: растянутая/сжатая, анкеровка/нахлёстка.</summary>
        public static double DefaultAlpha(RebarAnchorageMode mode, RebarStressState stress)
        {
            if (stress == RebarStressState.Tension)
                return mode == RebarAnchorageMode.Anchorage ? 1.0 : 1.2;
            return mode == RebarAnchorageMode.Anchorage ? 0.75 : 0.9;
        }

        public static double DefaultEta1(RebarSurfaceType surface)
        {
            switch (surface)
            {
                case RebarSurfaceType.Smooth: return 1.5;
                case RebarSurfaceType.ColdDeformed: return 2.0;
                default: return 2.5;
            }
        }

        public static RebarAnchorageResult Calculate(RebarAnchorageInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (input.RsMpa <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.RsMpa), "Rs должен быть больше нуля.");
            if (input.RbtMpa <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.RbtMpa), "Rbt должен быть больше нуля.");
            if (input.DiameterMm <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.DiameterMm), "Диаметр должен быть больше нуля.");
            if (input.Eta1 <= 0.0 || input.Eta2 <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Eta1), "Коэффициенты η1 и η2 должны быть больше нуля.");
            if (input.Alpha <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Alpha), "α должен быть больше нуля.");
            if (input.Kisp <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Kisp), "k_исп должен быть больше нуля.");

            double baseLength = input.RsMpa * input.DiameterMm /
                                (4.0 * input.Eta1 * input.Eta2 * input.RbtMpa);
            double calculated = input.Alpha * baseLength * input.Kisp;
            double constructive = input.StressState == RebarStressState.Tension
                ? Math.Max(0.3 * baseLength, 15.0 * input.DiameterMm)
                : Math.Max(0.7 * baseLength, 10.0 * input.DiameterMm);
            double length = Math.Max(calculated, constructive);

            return new RebarAnchorageResult
            {
                BaseLengthMm = baseLength,
                CalculatedLengthMm = calculated,
                ConstructiveMinimumMm = constructive,
                LengthMm = length,
                ConstructiveMinimumApplied = constructive > calculated + 1e-9
            };
        }
    }

    internal sealed class RebarAnchorageClass
    {
        public string Name;
        public double Value;
    }

    internal static class RebarAnchorageTables
    {
        public static readonly string[] Diameters =
        {
            "6", "8", "10", "12", "14", "16", "18", "20",
            "22", "25", "28", "32", "36", "40"
        };

        public static List<RebarAnchorageClass> CreateConcrete() => new List<RebarAnchorageClass>
        {
            new RebarAnchorageClass { Name = "B10", Value = 0.56 },
            new RebarAnchorageClass { Name = "B15", Value = 0.75 },
            new RebarAnchorageClass { Name = "B20", Value = 0.90 },
            new RebarAnchorageClass { Name = "B25", Value = 1.05 },
            new RebarAnchorageClass { Name = "B30", Value = 1.15 },
            new RebarAnchorageClass { Name = "B35", Value = 1.30 },
            new RebarAnchorageClass { Name = "B40", Value = 1.40 },
            new RebarAnchorageClass { Name = "B45", Value = 1.50 },
            new RebarAnchorageClass { Name = "B50", Value = 1.60 },
            new RebarAnchorageClass { Name = "B55", Value = 1.70 },
            new RebarAnchorageClass { Name = "B60", Value = 1.80 }
        };

        public static List<RebarAnchorageClass> CreateRebar() => new List<RebarAnchorageClass>
        {
            new RebarAnchorageClass { Name = "A240", Value = 215.0 },
            new RebarAnchorageClass { Name = "A300", Value = 270.0 },
            new RebarAnchorageClass { Name = "A400", Value = 355.0 },
            new RebarAnchorageClass { Name = "A500C", Value = 435.0 },
            new RebarAnchorageClass { Name = "B500", Value = 415.0 }
        };
    }
}
