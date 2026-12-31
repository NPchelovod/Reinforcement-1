using System;
using System.Collections.Generic;

namespace Reinforcement
{
    // Чистые расчёты. Координаты и размеры в мм, угол в радианах.
    internal static class OvLayout
    {
        internal sealed class Footprint
        {
            internal double X, Y, Width, Length, Rotation;
            internal string Size => $"{Width:0.##} × {Length:0.##}";
        }

        internal static bool SameFloor(List<Footprint> first, List<Footprint> other)
        {
            if (first.Count != other.Count) return false;
            var remaining = new List<Footprint>(other);
            foreach (var a in first)
            {
                int i = remaining.FindIndex(b =>
                    Math.Abs(a.X - b.X) <= 5 && Math.Abs(a.Y - b.Y) <= 5
                    && Math.Abs(a.Width - b.Width) < 0.1 && Math.Abs(a.Length - b.Length) < 0.1
                    && Math.Abs(Math.Sin(a.Rotation - b.Rotation)) < 1e-6);
                if (i < 0) return false;
                remaining.RemoveAt(i);
            }
            return true;
        }

        // Координаты на бумаге от левого верхнего угла рабочей области.
        // Пробуем на копии, чтобы откат транзакции не занимал место на листе.
        internal struct Cursor
        {
            private double _x, _y, _height;

            internal bool TryFit(double width, double height, double areaWidth, double areaHeight,
                out double x, out double y)
            {
                const double gap = 8;
                x = _x;
                y = _y;
                if (width <= 0 || height <= 0 || width > areaWidth) return false;
                bool next = x + width > areaWidth;
                if (next) { x = 0; y += _height + gap; }
                if (y + height > areaHeight) return false;
                _x = x + width + gap;
                _y = y;
                _height = next ? height : Math.Max(_height, height);
                return true;
            }
        }
    }
}
