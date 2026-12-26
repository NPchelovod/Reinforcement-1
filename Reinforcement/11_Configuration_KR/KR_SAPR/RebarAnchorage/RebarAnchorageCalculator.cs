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
        public RebarAnchorageMode Mode;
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

        public static double Eta2(double diameter)
        {
            if (diameter > 0 && diameter <= 32) return 1;
            if (diameter == 36 || diameter == 40) return 0.9;
            throw new ArgumentOutOfRangeException(nameof(diameter), "Для η₂ нужен Ø до 32, 36 или 40 мм.");
        }

        public static double LapAlpha(RebarSurfaceType surface, RebarStressState state, double percent, double standard)
        {
            if (!(percent > 0 && percent <= 100))
                throw new ArgumentOutOfRangeException(nameof(percent), "Доля стыков должна быть больше 0 и не больше 100%.");
            double threshold = surface == RebarSurfaceType.Smooth ? 25 : 50;
            double end = state == RebarStressState.Tension ? 2.0 : 1.2;
            double t = Math.Max(0, (percent-threshold)/(100-threshold));
            return (1-t)*standard + t*end;
        }

        public static double TensionLap(double diameter, double rs, double rbt, RebarSurfaceType surface, double percent)
        {
            var stress = RebarStressState.Tension;
            return Calculate(new RebarAnchorageInput
            {
                Mode = RebarAnchorageMode.Lap, StressState = stress, DiameterMm = diameter,
                RsMpa = rs, RbtMpa = rbt, Eta1 = DefaultEta1(surface), Eta2 = Eta2(diameter),
                Alpha = LapAlpha(surface, stress, percent, DefaultAlpha(RebarAnchorageMode.Lap, stress))
            }).LengthMm;
        }

        public static RebarAnchorageResult Calculate(RebarAnchorageInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            foreach (double value in new[] { input.RsMpa, input.RbtMpa, input.DiameterMm, input.Eta1,
                input.Eta2, input.Alpha, input.Kisp })
                if (double.IsInfinity(value) || double.IsNaN(value))
                    throw new ArgumentException("Требуется конечное число.");
            if (input.Kisp > 1) throw new ArgumentException("Коэффициент использования превышает 1.");
            if (input.Mode == RebarAnchorageMode.Lap && input.DiameterMm > 40)
                throw new ArgumentException("Для нахлёстки без сварки диаметр не должен превышать 40 мм.");
            if (input.RsMpa <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.RsMpa), "Rs должен быть больше нуля.");
            if (input.RbtMpa <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.RbtMpa), "Rbt должен быть больше нуля.");
            if (input.DiameterMm <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.DiameterMm), "Диаметр должен быть больше нуля.");
            if (input.Eta1 <= 0.0 || input.Eta2 <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Eta1), "Коэффициенты η1 и η2 должны быть больше нуля.");
            if (input.Alpha <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Alpha), "α должен быть больше нуля.");
            if (input.Kisp <= 0.0) throw new ArgumentOutOfRangeException(nameof(input.Kisp), "k_исп должен быть больше нуля.");

            double baseLength = input.RsMpa * input.DiameterMm /
                                (4.0 * input.Eta1 * input.Eta2 * input.RbtMpa);
            double calculated = input.Alpha * baseLength * input.Kisp;
            // СП 63.13330.2018, 10.3.25 и 10.3.30, ненапрягаемые стержни.
            double constructive = input.Mode == RebarAnchorageMode.Lap
                ? Math.Max(250, Math.Max(20*input.DiameterMm, 0.4*input.Alpha*baseLength))
                : Math.Max(200, Math.Max(15*input.DiameterMm, 0.3*baseLength));
            if (double.IsNaN(calculated) || double.IsInfinity(calculated))
                throw new ArgumentException("Проверьте величины сопротивлений и коэффициенты.");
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
            new RebarAnchorageClass { Name = "A240", Value = 210.0 },
            new RebarAnchorageClass { Name = "A300", Value = 270.0 },
            new RebarAnchorageClass { Name = "A400", Value = 340.0 },
            new RebarAnchorageClass { Name = "A500C", Value = 435.0 },
            new RebarAnchorageClass { Name = "B500", Value = 415.0 }
        };
    }
}
