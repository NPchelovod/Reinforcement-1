using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reinforcement.Heat
{
    internal sealed class FlowView : FrameworkElement
    {
        private static readonly Color[] Palette =
        {
            Color.FromRgb(42, 65, 146), Color.FromRgb(23, 149, 199), Color.FromRgb(78, 201, 179),
            Color.FromRgb(255, 220, 116), Color.FromRgb(235, 116, 57), Color.FromRgb(165, 35, 68)
        };
        private readonly FlowField field;
        private readonly bool hive;
        private readonly HeatProject settings;
        private readonly double low, high;
        private readonly BitmapSource image;
        private Rect plot;

        internal FlowView(FlowField f, bool bees, HeatProject settings, Action<string> inspect)
        {
            field = f;
            hive = bees;
            this.settings = settings;
            Height = 366;
            low = f.T.Min();
            high = Math.Max(low + .1, f.T.Max());
            var pixels = new byte[f.T.Length * 4];
            for (int i = 0; i < f.T.Length; i++)
            {
                double t = (f.T[i] - low) / (high - low) * (Palette.Length - 1);
                int k = Math.Min(Palette.Length - 2, (int)t);
                Color a = Palette[k], b = Palette[k + 1];
                int j = 4 * ((f.Rows - 1 - i / f.Columns) * f.Columns + i % f.Columns);
                pixels[j] = (byte)(a.B + (b.B - a.B) * (t - k));
                pixels[j + 1] = (byte)(a.G + (b.G - a.G) * (t - k));
                pixels[j + 2] = (byte)(a.R + (b.R - a.R) * (t - k));
                pixels[j + 3] = 255;
            }
            image = BitmapSource.Create(f.Columns, f.Rows, 96, 96, PixelFormats.Bgra32, null, pixels, f.Columns * 4);
            image.Freeze();
            MouseMove += (s, e) =>
            {
                var p = e.GetPosition(this);
                if (!hive)
                {
                    var band = AtSurface(p);
                    if (band != null)
                    {
                        inspect($"{band.Location}    поверхность {band.Temperature:0.00} °C    роса {f.Dew:0.00} °C    Δ {band.Temperature - f.Dew:+0.00;-0.00;0} °C    φ расч. {band.RH:0.#} %");
                        return;
                    }
                }
                if (!plot.Contains(p)) return;
                int x = Math.Min(f.Columns - 1, (int)((p.X - plot.X) / plot.Width * f.Columns));
                int z = Math.Min(f.Rows - 1, (int)((plot.Bottom - p.Y) / plot.Height * f.Rows));
                int i = z * f.Columns + x;
                inspect($"X {(x + .5) * f.Width / f.Columns:0.000} м    Z {(z + .5) * f.Height / f.Rows:0.000} м    " +
                    $"{f.T[i]:0.00} °C    → {1000 * f.U[i]:+0.00;-0.00;0}    ↑ {1000 * f.V[i]:+0.00;-0.00;0} мм/с");
            };
        }

        private static SolidColorBrush Paint(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private void DrawSection(DrawingContext dc, double front, double rear)
        {
            double l = plot.Left, r = plot.Right, t = plot.Top, b = plot.Bottom, h = plot.Height;
            var edge = new Pen(Paint(hive ? "#86603D" : "#536C7B"), .9);
            var wood = Paint("#ECC391");
            var fibre = Paint("#FFE8A4");
            var concrete = Paint("#CBD6DD");
            var grain = new Pen(Paint("#BE8B57"), .8);
            var hatch = new Pen(Paint("#98ACB8"), .9);
            void Layer(double x, double y, double w, double height, Brush fill)
            {
                if (height <= 0 || w <= 0) return;
                var rect = new Rect(x, y, w, height);
                dc.DrawRectangle(fill, edge, rect);
                dc.PushClip(new RectangleGeometry(rect));
                if (fill == fibre)
                {
                    var zig = new Pen(Paint("#CA993A"), 1.1);
                    for (double j = y; j < rect.Bottom; j += 13)
                    {
                        dc.DrawLine(zig, new Point(x, j), new Point(x + w, j + 6.5));
                        dc.DrawLine(zig, new Point(x + w, j + 6.5), new Point(x, j + 13));
                    }
                }
                else if (fill == wood)
                {
                    bool horizontal = w > height;
                    for (double j = 3; j < (horizontal ? height : w); j += 4)
                        for (double i = 0; i < (horizontal ? w : height); i += 37)
                        {
                            double off = Math.Sin(j + i) * 1.4;
                            dc.DrawLine(grain, horizontal ? new Point(x + i, y + j) : new Point(x + j, y + i),
                                horizontal ? new Point(x + i + 30, y + j + off) : new Point(x + j + off, y + i + 30));
                        }
                }
                else for (double i = x - height; i < rect.Right; i += 9)
                    dc.DrawLine(hatch, new Point(i, y + height), new Point(i + height, y));
                dc.Pop();
            }
            if (hive)
            {
                double a = plot.Width * 40 / 450, c = plot.Width * 15 / 450;
                double left = l - a - front, right = r + c + rear;
                Layer(left - 6, t - 12, right - left + 12, 12, wood);
                Layer(left, b, right - left, 12, wood);
                Layer(r, t, c, h, wood);
                Layer(r + c, t, rear, h, fibre);
                // Летки по центру фасада, ячейки по глубине идут от стенки к плоскости симметрии.
                bool Crosses(int width) => width > (5 - settings.HiveSlice) * 75;
                double bottom = Crosses(settings.LowerEntrance) ? b - 15 * h / 350 : b;
                double top = b - 312.5 * h / 350;
                void Face(double y, double end)
                {
                    Layer(l - a, y, a, end - y, wood);
                    Layer(left, y, front, end - y, fibre);
                }
                if (Crosses(settings.UpperEntrance))
                {
                    Face(t, top - 6 * h / 350);
                    Face(top + 6 * h / 350, bottom);
                }
                else Face(t, bottom);
                if (bottom < b) Layer(left - 15, b, 15, 6, wood);
                if (settings.OpenFloor)
                    for (double i = l + 7; i < r; i += 10)
                        dc.DrawLine(new Pen(Brushes.White, 3), new Point(i, b), new Point(i, b + 12));
                return;
            }

            double leftEdge = l - (field.RightWindow && !field.LeftWindow ? 16 : 42);
            double rightEdge = r + (field.RightWindow ? 42 : 16);
            Layer(leftEdge, t - 12, rightEdge - leftEdge, 12, concrete);
            Layer(leftEdge, b, rightEdge - leftEdge, 12, concrete);
            void Side(double x, bool exterior, bool window, bool right)
            {
                // Локальная ось направлена внутрь комнаты с обеих сторон.
                dc.PushTransform(new MatrixTransform(right ? -1 : 1, 0, 0, 1, x, 0));
                void Wall(double y, double end)
                {
                    if (exterior) Layer(-42, y, 15, end - y, fibre);
                    double width = exterior ? 27 : 16;
                    Layer(-width, y, width, end - y, concrete);
                }
                if (window)
                {
                    double top = b - h * field.Head / field.Height, sill = b - h * field.Sill / field.Height;
                    Wall(t, top);
                    Wall(sill, b);
                    double frame = Math.Min(8, (sill - top) * .2);
                    dc.DrawRectangle(Paint("#D9F5FF"), new Pen(Paint("#297C9F"), 1.4), new Rect(-28, top, 14, sill - top));
                    dc.DrawLine(new Pen(Paint("#72BFD6"), 1.5), new Point(-21, top), new Point(-21, sill));
                    foreach (double y in new[] { top, sill - frame })
                        dc.DrawRectangle(Brushes.WhiteSmoke, edge, new Rect(-34, y, 26, frame));
                    dc.DrawRectangle(Brushes.WhiteSmoke, edge, new Rect(-39, sill, 46, 3));
                }
                else Wall(t, b);
                dc.Pop();
            }
            Side(l, field.LeftWindow || !field.RightWindow, field.LeftWindow, false);
            Side(r, field.RightWindow, field.RightWindow, true);
            if (settings.FloorHeating)
            {
                var pipe = Paint(field.FloorPower > 0 ? "#DB5423" : "#818F96");
                dc.DrawLine(new Pen(pipe, 2), new Point(l, b + 6), new Point(r, b + 6));
                for (double x = l + 7; x < r - 3; x += 15)
                    dc.DrawEllipse(Brushes.WhiteSmoke, new Pen(pipe, 2), new Point(x, b + 6), 3, 3);
            }

            double dx = plot.Width / field.Columns, dz = h / field.Rows;
            var casing = new Pen(Paint("#7C3D29"), 1);
            var metal = new LinearGradientBrush(Paint("#FFF9DC").Color, Paint("#E89B65").Color, 0);
            // Отдельный корпус для каждой непрерывной группы ячеек над полом.
            for (int x = 0; x < field.Columns; x++)
            {
                if (!field.Source[field.Columns + x]) continue;
                int first = x;
                while (x + 1 < field.Columns && field.Source[field.Columns + x + 1]) x++;
                double width = (x - first + 1) * dx, x0 = l + first * dx, y0 = b - 5 * dz;
                int count = Math.Max(2, (int)(width / 6));
                for (int i = 0; i < count; i++)
                    dc.DrawRoundedRectangle(metal, casing, new Rect(x0 + width * i / count, y0, width / count - .6, 4 * dz), 2, 2);
                foreach (double y in new[] { y0 + .4 * dz, y0 + 3.6 * dz })
                    dc.DrawLine(casing, new Point(x0, y), new Point(x0 + width, y));
            }
        }

        private static readonly Brush Wet = Paint("#C41142"), Frost = Paint("#6927BF"), Damp = Paint("#E89100");

        private Point SurfacePoint(SurfaceStrip s, double distance)
        {
            if (s.Edge == SectionEdge.Floor || s.Edge == SectionEdge.Ceiling)
                return new Point(plot.Left + plot.Width * distance / field.Width,
                    s.Edge == SectionEdge.Floor ? plot.Bottom : plot.Top);
            double offset = s.Kind == SurfaceKind.Glazing ? 14 : 0;
            return new Point(s.Edge == SectionEdge.Left ? plot.Left - offset : plot.Right + offset,
                plot.Bottom - plot.Height * distance / field.Height);
        }

        private SurfaceStrip AtSurface(Point p)
        {
            SurfaceStrip best = null;
            double tolerance = 11;
            foreach (var s in field.Surfaces)
            {
                if (s.Edge == SectionEdge.Hidden) continue;
                var rect = new Rect(SurfacePoint(s, s.From), SurfacePoint(s, s.To));
                double dx = Math.Max(0, Math.Max(rect.Left - p.X, p.X - rect.Right));
                double dy = Math.Max(0, Math.Max(rect.Top - p.Y, p.Y - rect.Bottom));
                double distance = Math.Sqrt(dx * dx + dy * dy);
                if (distance >= tolerance) continue;
                best = s;
                tolerance = distance;
            }
            return best;
        }

        private void DrawMoisture(DrawingContext dc)
        {
            var white = new Pen(Brushes.White, 8);
            var wet = new Pen(Wet, 5);
            var frost = new Pen(Frost, 5);
            var damp = new Pen(Damp, 4);
            foreach (var s in field.Surfaces)
            {
                if (s.Edge == SectionEdge.Hidden || s.RH < 80) continue;
                var from = SurfacePoint(s, s.From);
                var to = SurfacePoint(s, s.To);
                var pen = s.RH < 100 ? damp : s.Temperature < 0 ? frost : wet;
                dc.DrawLine(white, from, to);
                dc.DrawLine(pen, from, to);
                if (s == field.Coldest)
                    dc.DrawEllipse(pen.Brush, new Pen(Brushes.White, 2), SurfacePoint(s, (s.From + s.To) / 2), 5, 5);
            }
        }

        private void Isotherms(DrawingContext dc)
        {
            // Линейная интерполяция между центрами расчётных ячеек.
            int nx = field.Columns, nz = field.Rows;
            double dx = plot.Width / nx, dz = plot.Height / nz;
            var pen = new Pen(Paint("#4DFFFFFF"), .85);
            Point At(int i) => new Point(plot.Left + (i % nx + .5) * dx, plot.Bottom - (i / nx + .5) * dz);
            for (int k = 1; k < 12; k++)
            {
                double v = low + (high - low) * k / 12;
                void Triangle(int i, int j, int m)
                {
                    bool a = field.T[i] >= v, b = field.T[j] >= v, c = field.T[m] >= v;
                    if (a == b && b == c) return;
                    Point Cut(int u, int w) => At(u) + (At(w) - At(u)) * ((v - field.T[u]) / (field.T[w] - field.T[u]));
                    dc.DrawLine(pen, a != b ? Cut(i, j) : Cut(i, m), b != c ? Cut(j, m) : Cut(i, m));
                }
                for (int z = 1; z < nz; z++)
                for (int x = 1; x < nx; x++)
                {
                    int i = z * nx + x;
                    Triangle(i, i - 1, i - nx - 1);
                    Triangle(i, i - nx, i - nx - 1);
                }
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 440) return;
            var f = field;
            double total = settings.FrontInsulation + settings.BackInsulation;
            double margin = hive ? 1 + (55 + total) / 450 : 1;
            double ratio = f.Width / f.Height;
            double w = Math.Min((ActualWidth - (hive ? 210 : 265)) / margin, 286 * ratio);
            double height = hive ? 286 : w / ratio;
            double front = hive ? w * settings.FrontInsulation / 450 : 0;
            double rear = hive ? w * settings.BackInsulation / 450 : 0;
            double x0 = (ActualWidth - w * margin - 159) / 2 + (hive ? front + w * 40 / 450 : 0);
            plot = new Rect(x0, 36 + (286 - height) / 2, w, height);
            dc.DrawImage(image, plot);
            Isotherms(dc);
            void Label(string text, double x, double y)
            {
                var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 13, Brushes.DarkSlateGray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(label, new Point(x, y));
            }
            if (hive)
            {
                Label($"Перед · {settings.FrontInsulation:0.#} мм", x0 - front - w * 40 / 450, 1);
                Label($"Задняя · {settings.BackInsulation:0.#} мм", plot.Right + rear - 100, 1);
            }
            else if (w >= 220)
            {
                Label(f.LeftWindow || !f.RightWindow ? "Наружная стена" : "Внутренняя стена", x0 - 42, plot.Top - 35);
                Label(f.RightWindow ? "Наружная стена" : "Внутренняя стена", plot.Right - 80, plot.Top - 35);
            }
            double dx = w / f.Columns, dy = plot.Height / f.Rows;
            var outline = new Pen(Brushes.White, 1.6) { DashStyle = DashStyles.Dash };
            var shadow = new Pen(new SolidColorBrush(Color.FromArgb(122, 0, 31, 53)), 3);
            var arrow = new Pen(Brushes.White, 1.3);
            int stride = hive ? 1 : 2;
            double max = f.U.Select((u, i) => Math.Sqrt(u * u + f.V[i] * f.V[i])).Max();
            for (int i = 0; i < f.T.Length; i++)
            {
                int x = i % f.Columns, z = i / f.Columns;
                double l = plot.Left + x * dx, b = plot.Bottom - z * dy;
                if (!hive && f.Source[i]) continue;
                if (f.Source[i])
                {
                    if (x == 0 || !f.Source[i - 1]) dc.DrawLine(outline, new Point(l, b), new Point(l, b - dy));
                    if (z == 0 || !f.Source[i - f.Columns]) dc.DrawLine(outline, new Point(l, b), new Point(l + dx, b));
                    if (x == f.Columns - 1 || !f.Source[i + 1]) dc.DrawLine(outline, new Point(l + dx, b), new Point(l + dx, b - dy));
                    if (z == f.Rows - 1 || !f.Source[i + f.Columns]) dc.DrawLine(outline, new Point(l, b - dy), new Point(l + dx, b - dy));
                }
                if (x % stride != 0 || z % stride != 0) continue;
                var v = new Vector(f.U[i], -f.V[i]);
                double speed = v.Length;
                if (speed < 1e-8) continue;
                v.Normalize();
                double len = Math.Min(dx, dy) * stride * (.32 + .53 * Math.Sqrt(speed / max));
                Point center = new Point(l + dx / 2, b - dy / 2);
                Point tip = center + v * (len / 2);
                var side = new Vector(-v.Y, v.X);
                void Draw(Pen pen)
                {
                    dc.DrawLine(pen, tip, tip - v * len);
                    dc.DrawLine(pen, tip, tip - v * (len * .32) + side * (len * .23));
                    dc.DrawLine(pen, tip, tip - v * (len * .32) - side * (len * .23));
                }
                Draw(shadow);
                Draw(arrow);
            }
            DrawSection(dc, front, rear);
            if (!hive) DrawMoisture(dc);
            double legend = plot.Right + rear + (hive ? 42 : 54);
            Label("Температура", legend, 18);
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            for (int i = 0; i < Palette.Length; i++)
            {
                double k = (double)i / (Palette.Length - 1);
                gradient.GradientStops.Add(new GradientStop(Palette[i], k));
                Label($"{low + k * (high - low):0.0} °C", legend + 26, 233 - 190 * k);
            }
            dc.DrawRectangle(gradient, null, new Rect(legend, 52, 15, 190));
            if (hive)
            {
                Label("Пунктир · клуб", legend, 262);
                Label("Зигзаг · утепление", legend, 285);
                Label("Линии · изотермы", legend, 307);
            }
            else
            {
                void Key(Brush brush, string label, double y)
                {
                    dc.DrawLine(new Pen(brush, 5), new Point(legend, y + 9), new Point(legend + 15, y + 9));
                    Label(label, legend + 23, y);
                }
                Label("Поверхности", legend, 258);
                Key(Damp, "φ ≥ 80 %", 280);
                Key(Wet, "Конденсат", 302);
                Key(Frost, "Иней", 324);
            }
            if (hive) Label("Дно   ·   450 × 350 мм", x0, 340);
            else
            {
                string floor = settings.FloorHeating ? $"   ·   Тёплый пол {field.FloorPower:0.#} Вт" : "";
                Label($"X {f.Width:0.##} м   ·   Z {f.Height:0.##} м{floor}", Math.Min(x0, ActualWidth - 300), plot.Bottom + 16);
            }
        }
    }
}
