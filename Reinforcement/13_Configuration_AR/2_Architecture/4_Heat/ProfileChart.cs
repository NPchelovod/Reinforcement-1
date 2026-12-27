using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Reinforcement.Heat
{
    public sealed class ProfileChart : FrameworkElement
    {
        private Section _section;
        private List<Layer> _layers;
        private double? _mouse;
        internal Action<string> Describe;
        private const int Left = 46, Top = 24;
        private double PlotWidth => ActualWidth - Left - 27;
        private double X(double mm) => Left + PlotWidth * mm / _section.Thickness;

        internal void Display(Section section, List<Layer> layers)
        {
            _section = section;
            _layers = layers;
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            _mouse = e.GetPosition(this).X;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            _mouse = null;
            InvalidateVisual();
        }

        private void Label(DrawingContext dc, string label, double x, double y, double anchor = .5)
        {
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, Brushes.DarkSlateGray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(ft, new Point(x - ft.Width * anchor, y));
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (_section == null || PlotWidth <= 0) return;
            var points = _section.Profile;
            double hi = 5 * Math.Ceiling((points.Max(p => Math.Max(p.Temperature, p.Dew)) + 1) / 5);
            double lo = 5 * Math.Floor((points.Min(p => Math.Min(p.Temperature, p.Dew)) - 1) / 5);
            double bottom = ActualHeight - 25;
            Func<double, double> y = t => Top + (hi - t) * (bottom - Top) / (hi - lo);
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(191, 207, 217)), .8);
            var heat = new Pen(new SolidColorBrush(Color.FromRgb(202, 73, 31)), 2.6);
            var dew = new Pen(Brushes.Teal, 2) { DashStyle = DashStyles.Dash };
            var risk = new SolidColorBrush(Color.FromArgb(73, 230, 60, 77));
            double left = Left, lastTick = Left;
            Label(dc, "°C", 9, 0, 0);
            Label(dc, "0", Left, bottom + 4);
            for (int i = 0; i < _layers.Count; i++)
            {
                var end = _section.Ends[i];
                double right = X(end.X);
                byte shade = (byte)(i % 2 == 0 ? 237 : 219);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(shade, (byte)(shade + 9), (byte)(shade + 14))),
                    grid, new Rect(left, Top, Math.Max(0, right - left), bottom - Top));
                if (right - left > 22) Label(dc, (i + 1).ToString(), (left + right) / 2, 2);
                if (right - lastTick > 65 && X(_section.Thickness) - right > 80)
                {
                    Label(dc, end.X.ToString("0.#"), right, bottom + 4);
                    lastTick = right;
                }
                left = right;
            }
            Label(dc, _section.Thickness.ToString("0.#") + " мм", left + 15, bottom + 4, 1);
            double step = Math.Max(5, 5 * Math.Ceiling((hi - lo) / 30));
            for (double t = Math.Ceiling(lo / step) * step; t <= hi; t += step)
            {
                dc.DrawLine(t == 0 ? new Pen(Brushes.SlateGray, 1) : grid, new Point(Left, y(t)), new Point(left, y(t)));
                Label(dc, t.ToString("0"), Left - 7, y(t) - 8, 1);
            }
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                path.BeginFigure(new Point(Left, y(points[0].Dew)), false, false);
                double prev = Left;
                foreach (var p in points)
                {
                    double x = X(p.X);
                    if (p.RH > 100.000001)
                        dc.DrawRectangle(risk, null, new Rect(prev, Top, Math.Max(0, x - prev), bottom - Top));
                    path.LineTo(new Point(x, y(p.Dew)), true, false);
                    prev = x;
                }
            }
            dc.DrawGeometry(null, dew, curve);
            Point start = new Point(Left, y(_section.Surface));
            foreach (var p in _section.Ends)
            {
                var finish = new Point(X(p.X), y(p.Temperature));
                dc.DrawLine(heat, start, finish);
                dc.DrawEllipse(heat.Brush, null, finish, 3, 3);
                start = finish;
            }
            if (!_mouse.HasValue)
            {
                Describe?.Invoke("Наведите на разрез для чтения значений. Слева — помещение. Номера соответствуют строкам выше.");
                return;
            }
            double mm = Math.Max(0, Math.Min(1, (_mouse.Value - Left) / PlotWidth)) * _section.Thickness;
            var nearest = points.Aggregate((a, b) => Math.Abs(a.X - mm) <= Math.Abs(b.X - mm) ? a : b);
            double marker = X(nearest.X);
            dc.DrawLine(new Pen(Brushes.DarkSlateGray, 1), new Point(marker, Top), new Point(marker, bottom));
            dc.DrawEllipse(Brushes.White, heat, new Point(marker, y(nearest.Temperature)), 4, 4);
            Describe?.Invoke($"{nearest.Layer + 1} · {_layers[nearest.Layer].Name}     {nearest.X:0.#} мм     t = {nearest.Temperature:0.0} °C     Точка росы {nearest.Dew:0.0} °C     φ расч. {nearest.RH:0.#} %");
        }
    }
}
