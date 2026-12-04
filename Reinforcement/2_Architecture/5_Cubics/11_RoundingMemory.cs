using System.Collections.Generic;
using System;
using System.Linq;

namespace Reinforcement
{
    /// <summary>
    /// Один класс на все случаи (размеры и координаты). Хранит принятые значения, при совпадении в пределах допуска — возвращает уже принятое, иначе — округляет и запоминает.
    /// </summary>
    public class RoundingMemory
    {
        private readonly List<double> _remembered = new List<double>();
        private readonly double _step;
        private readonly double _tol;

        public RoundingMemory(double step, double tolerance)
        {
            _step = step;
            _tol = tolerance;
        }

        public double Snap(double value)
        {
            // 1) Сначала ищем «своё» среди уже принятых — приоритет существующим
            double best = double.NaN;
            double bestDist = double.MaxValue;
            foreach (var r in _remembered)
            {
                double d = Math.Abs(r - value);
                if (d <= _tol && d < bestDist) { best = r; bestDist = d; }
            }
            if (!double.IsNaN(best)) return best;

            // 2) Иначе — округляем с защитой от fp
            if (_step <= 1e-12) { _remembered.Add(value); return value; }
            double ratio = value / _step;
            // -1e-6 съедает fp-шум (≈5 нм на шаг 5 мм), но не «съедает» реальные 0.001
            double roundedRatio = Math.Round(ratio, MidpointRounding.AwayFromZero);
            double snapped = roundedRatio * _step;

            _remembered.Add(snapped);
            return snapped;
        }
    }

    public class AllowedValueMemory
    {
        private readonly List<double> _allowed;
        private readonly HashSet<double> _used = new HashSet<double>();

        public AllowedValueMemory(IEnumerable<double> allowed)
        {
            _allowed = (allowed ?? Enumerable.Empty<double>())
                .Where(v => v > 0)
                .Distinct()
                .OrderBy(v => v)
                .ToList();
        }

        public bool HasValues => _allowed.Count > 0;

        /// <summary>
        /// Округляет value до ближайшего разрешённого значения.
        /// Если результат ниже minAllowed — берётся ближайшее разрешённое >= minAllowed.
        /// При равенстве расстояний приоритет — уже использованному значению (память).
        /// </summary>
        public double Snap(double value, double minAllowed = 0)
        {
            if (_allowed.Count == 0) return value;

            double target = Math.Max(value, minAllowed);

            double best = _allowed[0];
            double bestDist = Math.Abs(best - target);

            foreach (var v in _allowed)
            {
                double d = Math.Abs(v - target);
                if (d < bestDist - 1e-9)
                {
                    best = v;
                    bestDist = d;
                }
                else if (Math.Abs(d - bestDist) <= 1e-9 && _used.Contains(v) && !_used.Contains(best))
                {
                    best = v;
                }
            }

            // Не уйти ниже минимума
            if (best < minAllowed - 1e-9)
            {
                var above = _allowed.FirstOrDefault(v => v >= minAllowed - 1e-9);
                if (above > 0) best = above;
            }

            _used.Add(best);
            return best;
        }
    }
}