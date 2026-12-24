using System;

namespace Reinforcement
{
    internal sealed class GruntBuildingWeightResult
    {
        public double Volume;
        public double Total;
        public double Self;
        public double Partitions;
        public double Other;
        public bool OutOfCalibrationRange;
    }

    /// <summary>
    /// Эмпирические формулы массы здания по объёму V = A*B*H.
    /// Коэффициенты получены методом наименьших квадратов по 17 домам из
    /// «Расчёт Сжимаемой Толщи_090226.xlsx».
    /// </summary>
    internal static class GruntBuildingWeight
    {
        internal const double MinCalibrationVolume = 13994.645;
        internal const double MaxCalibrationVolume = 62503.434;

        internal static GruntBuildingWeightResult Calculate(double a, double b, double h)
        {
            if (double.IsNaN(a) || double.IsNaN(b) || double.IsNaN(h) ||
                double.IsInfinity(a) || double.IsInfinity(b) || double.IsInfinity(h))
                throw new ArgumentException("Некорректные размеры здания.");
            if (a <= 0.0 || b <= 0.0 || h <= 0.0)
                throw new ArgumentException("Размеры здания должны быть положительными.");

            double volume = a * b * h;

            // Итог и собственный вес — старые формулы, которые совпали с МНК-подгонкой.
            double total = Math.Max(40.0, 0.7199 * volume - 504.73);
            double self = Math.Max(0.0, 0.3856 * volume - 244.05);
            double partitions = Math.Max(0.0, 0.1848 * volume - 943.99);

            // «Другие веса» считаем остатком, чтобы сумма компонентов совпадала с итогом.
            double other = Math.Max(0.0, total - self - partitions);

            return new GruntBuildingWeightResult
            {
                Volume = volume,
                Total = total,
                Self = self,
                Partitions = partitions,
                Other = other,
                OutOfCalibrationRange = volume < MinCalibrationVolume || volume > MaxCalibrationVolume
            };
        }
    }
}
