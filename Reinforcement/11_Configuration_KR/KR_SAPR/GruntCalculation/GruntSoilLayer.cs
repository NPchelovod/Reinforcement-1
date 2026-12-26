using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Reinforcement
{
    public sealed class SoilLayer
    {
        public int LayerNumber { get; set; }
        public double OtmTop { get; set; }
        public double Density { get; set; }
        public double? Saturated { get; set; }
        public double Elasticity { get; set; }
        public double? Reload { get; set; }

        public SoilLayer(int number, double density, double elasticity, double top)
        {
            LayerNumber = number;
            Density = density;
            Elasticity = elasticity;
            OtmTop = top;
        }

        public SoilLayer Copy() => (SoilLayer)MemberwiseClone();
    }

    public sealed class DataLayer
    {
        public int NumLayer { get; set; }
        public double ZRelative { get; set; }
        public double ZAbs { get; set; }
        public double Thickness { get; set; }
        public double Density { get; set; }
        public double Mpa { get; set; }
        public double Reload { get; set; }
        public double A { get; set; }
        public double Total { get; set; }
        public double Pore { get; set; }
        public double Effective => Total - Pore;
        public double Applied { get; set; }
        public double Excavated { get; set; }
        public double Initial => Effective - Excavated;
        public double PrimaryMm { get; set; }
        public double SecondaryMm { get; set; }
        public string Color { get; set; }
        public double Intensity => Increment/Thickness;
        public double Increment => PrimaryMm + SecondaryMm;
        public double SettlementMm { get; set; }
    }

    internal static class GroundInput
    {
        internal static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        internal static double Number(string input, string name, bool positive = false)
        {
            if (!double.TryParse((input ?? "").Trim().Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double v) || !Finite(v) || (positive && v <= 0))
                throw new ArgumentException(name + (positive ? " — нужно положительное число." : " — проверьте число."));
            return v;
        }

        internal static int Count(string input, string name)
        {
            double n = Number(input,name,true);
            if (n != Math.Truncate(n) || n > int.MaxValue)
                throw new ArgumentException(name + " — нужно целое число.");
            return (int)n;
        }

        internal static double? Optional(string input, string name, bool positive = false)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            return Number(input,name,positive);
        }

        internal static List<SoilLayer> Profile(IEnumerable<SoilLayer> source, double earth)
        {
            var layers = source.Select(x => x.Copy()).OrderByDescending(x => x.OtmTop).ToList();
            if (layers.Count == 0 || Math.Abs(layers[0].OtmTop-earth) > 1e-6)
                throw new ArgumentException("Кровля верхнего слоя должна совпадать с отметкой земли.");
            for (int i = 0; i < layers.Count; i++)
            {
                SoilLayer layer = layers[i];
                layer.LayerNumber = i+1;
                if (!Finite(layer.OtmTop) || (i > 0 && layers[i-1].OtmTop-layer.OtmTop < 0.000001))
                    throw new ArgumentException("У слоёв должны быть разные отметки кровли.");
                if (new[] { layer.Density, layer.Elasticity, layer.Reload ?? 1, layer.Saturated ?? 1 }
                        .Any(v => !Finite(v) || v <= 0) || layer.Saturated <= 1 || layer.Saturated < layer.Density)
                    throw new ArgumentException("Слой " + (i+1) + ". Нужны положительные ρ, E, Eₑ. Для ρнас требуется значение выше 1 и не ниже ρ.");
            }
            return layers;
        }
    }
}
