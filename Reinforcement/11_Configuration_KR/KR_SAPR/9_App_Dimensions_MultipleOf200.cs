using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class App_Dimensions_MultipleOf200 : IExternalCommand
    {
        private const long Step1 = 200; // шаг кратности в мм
        private const long Min1 = 200; // строго больше этого

        public Result Execute(ExternalCommandData commandData,
                              ref string message,
                              ElementSet elements)
        {
            return Exec( commandData,
                              ref message,
                              elements, Step1, Min1);
        }
        public static Result Exec(ExternalCommandData commandData,
                              ref string message,
                              ElementSet elements, double Step, long Min, bool customStep = false)
        { 
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "Откройте проект.";
                return Result.Failed;
            }

            Document doc = uidoc.Document;
            View view = doc.ActiveView;

            // Пробуем взять выделение
            ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();

            List<Dimension> dimensions = new List<Dimension>();

            if (selectedIds != null && selectedIds.Count > 0)
            {
                // Пользователь что-то выделил — работаем только с выделенными размерами
                dimensions = selectedIds
                    .Select(id => doc.GetElement(id))
                    .OfType<Dimension>()
                    .Where(d => d.DimensionShape == DimensionShape.Linear)
                    .ToList();

               
            }
            if (dimensions.Count == 0 && (!customStep || selectedIds.Count == 0))
            {
                // Ничего не выделено — берём все размеры активного вида
                dimensions = new FilteredElementCollector(doc, view.Id)
                    .OfClass(typeof(Dimension))
                    .Cast<Dimension>()
                    .Where(d => d.DimensionShape == DimensionShape.Linear)
                    .ToList();

               
            }

            if (dimensions.Count == 0)
            {
                TaskDialog.Show("ЕС BIM", selectedIds.Count > 0 && customStep
                    ? "В выделении нет линейных размеров."
                    : "На виде нет линейных размеров.");
                return Result.Cancelled;
            }

            int changed = 0;

            using (Transaction t = new Transaction(doc, "Префикс кратных размеров"))
            {
                t.Start();

                foreach (Dimension dim in dimensions)
                {
                    if (dim.NumberOfSegments == 0)
                    {
                        // Обычный односегментный размер
                        string prefix = GetPrefix(dim.Value, dim.Prefix, Step, Min, customStep);
                        if (prefix != null)
                        {
                            dim.Prefix = prefix;
                            changed++;
                        }
                    }
                    else
                    {
                        // Цепочка размеров — обрабатываем каждый сегмент
                        foreach (DimensionSegment seg in dim.Segments)
                        {
                            string prefix = GetPrefix(seg.Value, seg.Prefix, Step, Min, customStep);
                            if (prefix != null)
                            {
                                seg.Prefix = prefix;
                                changed++;
                            }
                        }
                    }
                }

                if (changed == 0)
                    t.RollBack();
                else if (t.Commit() != TransactionStatus.Committed)
                    return Result.Failed;
            }

            TaskDialog.Show("ЕС BIM", $"Изменено сегментов: {changed}");
            return Result.Succeeded;
        }

        private static string GetPrefix(double? value, string current, double step, long minimum, bool customStep)
        {
            current = current ?? string.Empty;
            if (customStep && current.Length > 0 &&
                !Regex.IsMatch(current, @"^[0-9]+([.,][0-9]+)?([Ee][+-]?[0-9]+)?x[0-9]+=$"))
                return null;

            string prefix = string.Empty;
            if (value.HasValue)
            {
                double mm = UnitUtils.ConvertFromInternalUnits(value.Value, UnitTypeId.Millimeters);
                if (!customStep)
                    mm = Math.Round(mm);

                double count = Math.Round(mm / step);
                double tolerance = customStep ? Math.Min(0.001, step * 0.00001) : 0;
                if (mm > minimum && count >= 2 && count < long.MaxValue && Math.Abs(mm - step * count) <= tolerance)
                    prefix = step.ToString("G", CultureInfo.CurrentCulture) + "x" + (long)count + "=";
            }
            return prefix == current ? null : prefix;
        }
    }
}
