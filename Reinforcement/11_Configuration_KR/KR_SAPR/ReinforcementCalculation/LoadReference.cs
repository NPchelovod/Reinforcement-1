using System;

namespace Reinforcement
{
    /// <summary>Справочный сбор вертикальных нагрузок. Давление в кПа, сила на единицу длины в кН/м.</summary>
    internal static class LoadReference
    {
        public static double Surface(double kgfPerM2) =>
            PlatePressure.ToKpa(kgfPerM2 / 1000, true);

        public static double Layer(double thicknessMm, double densityKgPerM3) =>
            Surface(thicknessMm / 1000 * densityKgPerM3);

        public static double PartitionLine(double thicknessMm, double densityKgPerM3, double heightM) =>
            Layer(thicknessMm, densityKgPerM3) * heightM;

        public static double Spread(double lineKnPerM, double lengthM, double areaM2)
        {
            if (!(areaM2 > 0)) throw new ArgumentOutOfRangeException(nameof(areaM2));
            return lineKnPerM * lengthM / areaM2;
        }

        public static double SolverWeight(double thicknessMm) => 25.0 * thicknessMm / 1000.0;
    }
}
