using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Point2 = System.Windows.Point;
using Bar = Reinforcement.SlabBarLayout.Bar;

namespace Reinforcement
{
    internal sealed class SlabBarPlacement
    {
        private readonly FamilyInstance _sample;
        private readonly XYZ _origin, _right, _up;
        internal readonly List<Bar> Existing;
        internal readonly double MinLength;

        private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        private static double Feet(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
        private Point2 Project(XYZ p) =>
            new Point2(Mm((p - _origin).DotProduct(_right)), Mm((p - _origin).DotProduct(_up)));
        private XYZ OnPlan(Point2 p) => _origin + _right * Feet(p.X) + _up * Feet(p.Y);
        private Bar ReadBar(Curve line) => new Bar(Project(line.GetEndPoint(0)), Project(line.GetEndPoint(1)));

        internal static bool IsSample(Element e) => e is FamilyInstance instance && instance.ViewSpecific &&
            e.Category?.BuiltInCategory == BuiltInCategory.OST_DetailComponents &&
            (instance.Location as LocationCurve)?.Curve is Line;

        internal static bool IsStapleSample(FamilyInstance sample)
        {
            string name = sample.Symbol.FamilyName;
            return name.IndexOf("Распределение по прямой_П", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("скоб", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sample.LookupParameter("ДлинаПшки") != null || sample.LookupParameter("ПэшкаДлина") != null;
        }

        internal Bar SampleBar => ReadBar(((LocationCurve)_sample.Location).Curve);

        internal double SampleStep
        {
            get
            {
                var cache = ParameterCache.For(_sample.Document);
                var step = cache.Find(_sample, "• Шаг") ?? cache.Find(_sample, "Шаг");
                return step?.StorageType == StorageType.Double && step.Definition.GetDataType() == SpecTypeId.Length
                    ? Mm(step.AsDouble()) : 0;
            }
        }

        internal SlabBarPlacement(FamilyInstance sample, ViewPlan plan)
        {
            _sample = sample;
            _origin = ((LocationCurve)sample.Location).Curve.GetEndPoint(0);
            _right = plan.RightDirection;
            _up = plan.UpDirection;
            Document doc = sample.Document;
            MinLength = Mm(doc.Application.ShortCurveTolerance);

            using (var collector = new FilteredElementCollector(doc, plan.Id))
            {
                var instances = collector.OfCategory(BuiltInCategory.OST_DetailComponents)
                    .WherePasses(new FamilyInstanceFilter(doc, sample.GetTypeId())).ToElements();
                if (!instances.Any(e => e.Id == sample.Id))
                    throw new InvalidOperationException("Выберите образец на текущем плане.");
                Existing = instances.Select(e => (e.Location as LocationCurve)?.Curve)
                    .OfType<Line>().Select(ReadBar).ToList();
            }
        }

        internal List<Point2> ReadOutline(Floor floor)
        {
            // Если верх разбит уклонами, ищем цельную грань снизу.
            var faces = HostObjectUtils.GetTopFaces(floor);
            if (faces.Count != 1) faces = HostObjectUtils.GetBottomFaces(floor);
            if (faces.Count != 1 || !(floor.GetGeometryObjectFromReference(faces[0]) is Face face))
                throw new InvalidOperationException("Нужна плита с одной цельной верхней или нижней гранью.");

            // Площадь определяем по проекции, чтобы круглое отверстие не мешало выбору внешней границы.
            var outer = face.GetEdgesAsCurveLoops().OrderByDescending(loop =>
                Math.Abs(SlabBarLayout.SignedArea(loop.SelectMany(c => c.Tessellate()).Select(Project).ToList())))
                .FirstOrDefault();
            if (outer == null || outer.Any(c => !(c is Line)))
                throw new InvalidOperationException("Для раскладки нужен внешний контур из прямых отрезков.");
            return SlabBarLayout.Corners(outer.Select(c => Project(c.GetEndPoint(0))));
        }

        internal Result Place(List<Bar> bars, bool staples)
        {
            Document doc = _sample.Document;
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName(staples ? "Армирование Скобы" : "Армирование Прямая")))
            {
                if (transaction.Start() != TransactionStatus.Started) return Result.Failed;
                var placed = new List<(FamilyInstance Instance, Bar Target)>();
                foreach (Bar bar in bars)
                {
                    Line target = Line.CreateBound(OnPlan(bar.A), OnPlan(bar.B));
                    XYZ shift = target.GetEndPoint(0) - _origin;
                    var copy = ElementTransformUtils.CopyElement(doc, _sample.Id, shift)
                        .Select(doc.GetElement).OfType<FamilyInstance>()
                        .Single(e => e.GetTypeId() == _sample.GetTypeId());
                    bool pinned = copy.Pinned;
                    if (pinned) copy.Pinned = false;
                    if (staples)
                    {
                        // Поворачиваем вместе с геометрией скоб. Шаг, размеры П-стержня
                        // и формулу количества оставляем у скопированного семейства.
                        XYZ from = ((Line)((LocationCurve)_sample.Location).Curve).Direction;
                        XYZ normal = _right.CrossProduct(_up).Normalize();
                        double angle = Math.Atan2(normal.DotProduct(from.CrossProduct(target.Direction)),
                            from.DotProduct(target.Direction));
                        if (Math.Abs(angle) > 1e-9)
                            ElementTransformUtils.RotateElement(doc, copy.Id,
                                Line.CreateUnbound(target.GetEndPoint(0), normal), angle);
                    }
                    ((LocationCurve)copy.Location).Curve = target;
                    if (!staples)
                    {
                        var length = copy.LookupParameter("ДлинаСтержня");
                        if (length != null && !length.IsReadOnly && length.StorageType == StorageType.Double &&
                            length.Definition.GetDataType() == SpecTypeId.Length)
                            length.Set(target.Length);
                    }
                    if (pinned) copy.Pinned = true;
                    placed.Add((copy, bar));
                }

                // Ограничения внутри семейства могут не позволить изменить длину.
                doc.Regenerate();
                if (placed.Any(p =>
                {
                    var actual = ReadBar(((LocationCurve)p.Instance.Location).Curve);
                    return !actual.Matches(p.Target) ||
                        (staples && (actual.B - actual.A) * (p.Target.B - p.Target.A) < 0);
                }))
                {
                    transaction.RollBack();
                    TaskDialog.Show(ReinforcementDrawingCommand.Title,
                        "Семейство не приняло длину или направление стороны. Размещение отменено.");
                    return Result.Cancelled;
                }
                return transaction.Commit() == TransactionStatus.Committed ? Result.Succeeded : Result.Failed;
            }
        }
    }
}
