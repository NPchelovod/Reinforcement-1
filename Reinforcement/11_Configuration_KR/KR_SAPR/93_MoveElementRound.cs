using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class RoundElementPositions : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication application = commandData.Application;
            UIDocument uiDoc = application.ActiveUIDocument;
            if (uiDoc == null)
            {
                message = "Откройте проект Revit.";
                return Result.Cancelled;
            }

            try
            {
                RevitModelessWindow.Show(application, session =>
                    new RoundElementPositionsWindow(session, uiDoc.Selection.GetElementIds()));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = error.Message;
                return Result.Failed;
            }
        }
    }

    internal static class ElementPositionRounder
    {
        private const double MoveTolerance = 1e-6;

        internal static (ElementId Id, string Name) PickAxis(UIDocument uiDoc, bool vertical)
        {
            string prompt = vertical
                ? "Укажите вертикальную ось для базы X"
                : "Укажите горизонтальную ось для базы Y";
            Reference reference = uiDoc.Selection.PickObject(ObjectType.Element, new AxisPickFilter(), prompt);
            Element element = uiDoc.Document.GetElement(reference.ElementId);
            ReadAxisCoordinate(element, vertical);
            return (element.Id, element.Name);
        }

        internal static string Apply(Document doc, IReadOnlyCollection<ElementId> selectedIds, double stepMm,
            bool roundZ, ElementId xAxisId, ElementId yAxisId)
        {
            if (double.IsNaN(stepMm) || double.IsInfinity(stepMm) || stepMm <= 0)
                throw new ArgumentOutOfRangeException(nameof(stepMm), "Шаг должен быть положительным числом.");

            double baseX = xAxisId == null ? 0 : ReadAxisCoordinate(doc.GetElement(xAxisId), true);
            double baseY = yAxisId == null ? 0 : ReadAxisCoordinate(doc.GetElement(yAxisId), false);
            double step = UnitUtils.ConvertToInternalUnits(stepMm, UnitTypeId.Millimeters);
            int moved = 0, unchanged = 0, pinned = 0, grouped = 0, noGeometry = 0, unavailable = 0, axes = 0;
            var errors = new List<string>();

            using (var transaction = new Transaction(doc, "Округлить координаты"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал округление координат.");

                foreach (ElementId id in selectedIds)
                {
                    if (id.Equals(xAxisId) || id.Equals(yAxisId))
                    {
                        axes++;
                        continue;
                    }

                    try
                    {
                        Element element = doc.GetElement(id);
                        if (element == null) { unavailable++; continue; }
                        if (element.Pinned) { pinned++; continue; }
                        if (element.GroupId != ElementId.InvalidElementId) { grouped++; continue; }

                        XYZ center = GetElementCenter(element);
                        if (center == null) { noGeometry++; continue; }

                        double dx = RoundOffset(center.X - baseX, step);
                        double dy = RoundOffset(center.Y - baseY, step);
                        double dz = roundZ ? RoundOffset(center.Z, step) : 0;
                        if (Math.Abs(dx) < MoveTolerance && Math.Abs(dy) < MoveTolerance && Math.Abs(dz) < MoveTolerance)
                        {
                            unchanged++;
                            continue;
                        }

                        ElementTransformUtils.MoveElement(doc, id, new XYZ(dx, dy, dz));
                        moved++;
                    }
                    catch (Exception error)
                    {
                        errors.Add($"ID {id.Value}: {error.Message}");
                    }
                }

                if (moved == 0)
                    transaction.RollBack();
                else if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил перемещения.");
            }

            var summary = new StringBuilder($"Шаг {stepMm:G} мм · Перемещено {moved} из {selectedIds.Count}");
            if (unchanged > 0) summary.AppendLine().Append($"Уже на шаге: {unchanged}");
            if (pinned > 0) summary.AppendLine().Append($"Закреплены: {pinned}");
            if (grouped > 0) summary.AppendLine().Append($"В группах: {grouped}");
            if (noGeometry > 0) summary.AppendLine().Append($"Без геометрии: {noGeometry}");
            if (unavailable > 0) summary.AppendLine().Append($"Недоступны: {unavailable}");
            if (axes > 0) summary.AppendLine().Append($"Опорные оси сохранены: {axes}");
            if (errors.Count > 0)
            {
                summary.AppendLine().Append($"Ошибки перемещения: {errors.Count}");
                foreach (string error in errors.Take(10)) summary.AppendLine().Append(error);
                if (errors.Count > 10) summary.AppendLine().Append("…");
            }
            return summary.ToString();
        }

        private static double ReadAxisCoordinate(Element element, bool vertical)
        {
            Curve curve = GetAxisCurve(element);
            if (!(curve is Line line) || !line.IsBound)
                throw new InvalidOperationException("Выберите прямую опорную ось. Проверьте, что она доступна в проекте.");

            XYZ first = line.GetEndPoint(0);
            XYZ second = line.GetEndPoint(1);
            double firstCoordinate = vertical ? first.X : first.Y;
            double secondCoordinate = vertical ? second.X : second.Y;
            double span = vertical ? Math.Abs(first.Y - second.Y) : Math.Abs(first.X - second.X);
            const double axisTolerance = 0.01;
            if (Math.Abs(firstCoordinate - secondCoordinate) > axisTolerance || span <= axisTolerance)
                throw new InvalidOperationException(vertical
                    ? "Для базы X нужна ось вдоль Y проекта."
                    : "Для базы Y нужна ось вдоль X проекта.");

            return (firstCoordinate + secondCoordinate) * 0.5;
        }

        private static Curve GetAxisCurve(Element element)
        {
            if (element is Grid grid) return grid.Curve;
            if (element is ReferencePlane plane)
                return Line.CreateBound(plane.BubbleEnd, plane.FreeEnd);
            return (element?.Location as LocationCurve)?.Curve;
        }

        private sealed class AxisPickFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => element is Grid || element is ReferencePlane ||
                (element?.Location is LocationCurve location && location.Curve is Line);
            public bool AllowReference(Reference reference, XYZ position) => false;
        }

        private static XYZ GetElementCenter(Element element)
        {
            BoundingBoxXYZ box = null;
            try { box = element.get_BoundingBox(null); }
            catch { /* У некоторых элементов доступна только Location. */ }
            if (box?.Min != null && box.Max != null)
                return (box.Min + box.Max) * 0.5;
            if (element.Location is LocationPoint point)
                return point.Point;
            if (element.Location is LocationCurve location && location.Curve != null)
                return location.Curve.Evaluate(0.5, true);
            return null;
        }

        internal static double RoundOffset(double coordinate, double step)
        {
            if (step <= MoveTolerance) return 0;
            // Вычитание координаты оси в футах может сместить точную половину шага по обе стороны границы.
            double ratio = Math.Round(coordinate / step, 9);
            return Math.Round(ratio, MidpointRounding.AwayFromZero) * step - coordinate;
        }
    }
}
