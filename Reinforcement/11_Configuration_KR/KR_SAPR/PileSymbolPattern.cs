using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Reinforcement
{
    internal sealed class PileSymbolPattern
    {
        internal static readonly PileSymbolPattern Skip = new PileSymbolPattern("Пропустить");

        // Catalog order follows the pile elevation table. X points right and Y points down.
        internal static readonly IReadOnlyList<PileSymbolPattern> All = new[]
        {
            new PileSymbolPattern("Сплошной квадрат", Box(-1, -1, 1, 1)),
            new PileSymbolPattern("Белая верхняя левая четверть", Polygon(-1, 0, 0, 0, 0, -1, 1, -1, 1, 1, -1, 1)),
            new PileSymbolPattern("Правая половина", Box(0, -1, 1, 1)),
            new PileSymbolPattern("Низ справа от диагонали", Polygon(-1, 1, 1, -1, 1, 1)),
            new PileSymbolPattern("Две четверти по диагонали", Box(-1, -1, 0, 0), Box(0, 0, 1, 1)),
            new PileSymbolPattern("Верхняя левая четверть", Box(-1, -1, 0, 0)),
            new PileSymbolPattern("Белый треугольник слева", Polygon(-1, -1, 1, -1, 1, 1, -1, 1, 0, 0)),
            new PileSymbolPattern("Чёрный треугольник слева", Polygon(-1, -1, 0, 0, -1, 1)),
            new PileSymbolPattern("Чёрный ромб", Polygon(0, -1, 1, 0, 0, 1, -1, 0)),
            new PileSymbolPattern("Белый ромб", Corners(false)),
            new PileSymbolPattern("Один треугольник сверху слева", Polygon(-1, -1, 0, -1, -1, 0)),
            new PileSymbolPattern("Два треугольника слева", Polygon(-1, -1, 0, -1, -1, 0), Polygon(-1, 0, 0, 1, -1, 1)),
            new PileSymbolPattern("Чёрный круг", Arc(0, 2 * Math.PI, 32, false)),
            new PileSymbolPattern("Белый круг", Corners(true)),
            new PileSymbolPattern("Два треугольника справа", Polygon(0, -1, 1, -1, 1, 0), Polygon(1, 0, 1, 1, 0, 1)),
            new PileSymbolPattern("Пустой квадрат"),
            new PileSymbolPattern("Чёрный треугольник справа", Polygon(1, -1, 1, 1, 0, 0))
        };

        public string Name { get; }
        public ImageSource Preview { get; }
        internal Point[][] Polygons { get; }

        private PileSymbolPattern(string name, params Point[][] polygons)
        {
            Name = name;
            Polygons = polygons;
            if (name == "Пропустить") return;

            var drawing = new DrawingGroup();
            using (DrawingContext context = drawing.Open())
            {
                context.DrawRectangle(Brushes.White, new Pen(Brushes.Black, 1), new Rect(0, 0, 24, 24));
                foreach (Point[] points in polygons)
                {
                    var geometry = new StreamGeometry();
                    using (StreamGeometryContext path = geometry.Open())
                    {
                        path.BeginFigure(PreviewPoint(points[0]), true, true);
                        path.PolyLineTo(points.Skip(1).Select(PreviewPoint).ToArray(), true, false);
                    }
                    context.DrawGeometry(Brushes.Black, null, geometry);
                }
            }
            var preview = new DrawingImage(drawing);
            preview.Freeze();
            Preview = preview;
        }

        private static Point PreviewPoint(Point point) => new Point(12 + 12 * point.X, 12 + 12 * point.Y);

        private static Point[] Box(double x1, double y1, double x2, double y2) =>
            Polygon(x1, y1, x2, y1, x2, y2, x1, y2);

        private static Point[] Polygon(params double[] coordinates) =>
            Enumerable.Range(0, coordinates.Length / 2)
                .Select(i => new Point(coordinates[2 * i], coordinates[2 * i + 1])).ToArray();

        private static Point[][] Corners(bool round)
        {
            return Enumerable.Range(0, 4).Select(i =>
            {
                double a = i * Math.PI / 2;
                double b = a + Math.PI / 2;
                Point corner = new Point(i == 0 || i == 3 ? 1 : -1, i < 2 ? 1 : -1);
                return new[] { corner }.Concat(Arc(a, b, round ? 8 : 1, true)).ToArray();
            }).ToArray();
        }

        private static Point[] Arc(double a, double b, int segments, bool includeEnd) =>
            Enumerable.Range(0, segments + (includeEnd ? 1 : 0)).Select(i =>
            {
                double angle = a + (b - a) * i / segments;
                return new Point(Math.Cos(angle), Math.Sin(angle));
            }).ToArray();
    }
}

