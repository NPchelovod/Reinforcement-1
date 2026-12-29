using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    internal sealed class RaftSelection : ISelectionFilter
    {
        public bool AllowElement(Element element) => element is Floor;
        public bool AllowReference(Reference reference, XYZ position) => false;

        internal static RaftBoundary Read(Document document, string uniqueId, double setback)
        {
            var floor = string.IsNullOrEmpty(uniqueId) ? null : document.GetElement(uniqueId) as Floor;
            if (floor == null)
                throw new InvalidOperationException("На вкладке «Оптимум» выберите плиту ростверка в текущем проекте.");

            var references = HostObjectUtils.GetBottomFaces(floor);
            if (references.Count != 1 || !(floor.GetGeometryObjectFromReference(references[0]) is PlanarFace face)
                || face.FaceNormal.Z > -0.999999)
                throw new InvalidOperationException("Нужен ростверк с одной горизонтальной нижней гранью.");

            var loops = new List<double[][]>();
            bool curved = false;
            const double sag = 0.05; // мм, верхняя граница отклонения хорды от дуги
            foreach (var loop in face.GetEdgesAsCurveLoops())
            {
                var vertices = new List<double[]>();
                foreach (Curve edge in loop)
                {
                    int count = 1;
                    if (edge is Arc arc)
                    {
                        curved = true;
                        double radius = Mm(arc.Radius);
                        double angle = 2 * Math.Acos(1 - Math.Min(0.5, sag / radius));
                        count = (int)Math.Ceiling(arc.Length / arc.Radius / angle);
                    }
                    else if (!(edge is Line))
                        throw new InvalidOperationException("Для ростверка поддерживаются прямые и дуги окружности.");
                    for (int i = 0; i < count; i++)
                    {
                        XYZ point = edge.Evaluate((double)i / count, true);
                        vertices.Add(new[] { Mm(point.X), Mm(point.Y) });
                    }
                }
                if (vertices.Count < 3) throw new InvalidOperationException("Не удалось прочитать контур ростверка.");
                loops.Add(vertices.ToArray());
            }
            if (loops.Count == 0) throw new InvalidOperationException("У плиты нет замкнутого контура.");
            return new RaftBoundary(loops.ToArray(), setback, curved ? sag : 0, floor.Id.Value);
        }

        private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, NumPiles.units);
    }

    // Все петли подошвы в общей системе XY, в мм. Порядок и ориентация петель не важны.
    internal sealed class RaftBoundary
    {
        internal readonly double[][][] Loops;
        internal readonly double Setback;
        internal readonly long Id;
        private readonly double required;

        internal RaftBoundary(double[][][] loops, double setback, double margin = 0, long id = 0)
        {
            Loops = loops;
            Setback = setback;
            Id = id;
            required = setback + margin;
        }

        internal bool Accepts(double x, double y) => Accepts(Clearance(x, y));
        internal bool Accepts(double clearance) => clearance >= required - PileLayout.Tolerance;
        internal double Clearance(double x, double y) => Measure(x, y, out _, out _);

        // Положительное расстояние внутри материала, отрицательное в отверстиях и снаружи.
        private double Measure(double x, double y, out double nx, out double ny)
        {
            bool inside = false;
            double best = double.PositiveInfinity;
            nx = ny = 0;
            foreach (var loop in Loops)
            {
                var a = loop[loop.Length - 1];
                foreach (var b in loop)
                {
                    double dx = b[0] - a[0], dy = b[1] - a[1];
                    double len2 = dx * dx + dy * dy;
                    if (len2 < 1e-16) { a = b; continue; }
                    if ((a[1] > y) != (b[1] > y) && x < a[0] + dx * (y - a[1]) / dy) inside = !inside;
                    double t = Math.Max(0, Math.Min(1, ((x - a[0]) * dx + (y - a[1]) * dy) / len2));
                    double vx = x - (a[0] + t * dx), vy = y - (a[1] + t * dy);
                    double d2 = vx * vx + vy * vy;
                    if (d2 < best)
                    {
                        best = d2;
                        double length = Math.Sqrt(d2 < 1e-16 ? len2 : d2);
                        nx = (d2 < 1e-16 ? -dy : vx) / length;
                        ny = (d2 < 1e-16 ? dx : vy) / length;
                    }
                    a = b;
                }
            }
            if (!inside) { nx = -nx; ny = -ny; }
            return (inside ? 1 : -1) * Math.Sqrt(best);
        }

        // Дополнительная привязка сетки у края. Повторяем для углов и узких мест.
        internal (double X, double Y) Inset(double x, double y, double step)
        {
            for (int pass = 0; pass < 12; pass++)
            {
                double clearance = Measure(x, y, out double nx, out double ny);
                if (Accepts(clearance)) break;
                if (Math.Abs(clearance) < 1e-8 && Clearance(x + nx * 0.01, y + ny * 0.01) < 0)
                {
                    nx = -nx;
                    ny = -ny;
                }
                double shift = required - clearance;
                x = SnapInward(x + nx * shift, nx, step);
                y = SnapInward(y + ny * shift, ny, step);
            }
            return (x, y);
        }

        private static double SnapInward(double value, double direction, double step)
        {
            if (step <= 0) return value;
            double q = value / step;
            return step * (Math.Abs(direction) < 1e-9 ? Math.Round(q)
                : direction > 0 ? Math.Ceiling(q - 1e-10) : Math.Floor(q + 1e-10));
        }
    }
}
