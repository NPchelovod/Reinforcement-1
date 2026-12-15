using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Interop;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class CreateExcelModelCommand : RevitCommandBase
    {
        private const string CommandTitle = "Тело из Excel";

        protected override Result ExecuteCore(UIDocument uiDocument)
        {
            Document document = uiDocument.Document;
            if (document.IsFamilyDocument || document.IsReadOnly || !DirectShape.IsSupportedDocument(document))
            {
                TaskDialog.Show(CommandTitle, "Откройте проект Revit с правом редактирования.");
                return Result.Cancelled;
            }

            var categories = document.Settings.Categories.Cast<Category>()
                .Where(category => category.CategoryType == CategoryType.Model && category.Parent == null &&
                    DirectShape.IsValidCategoryId(category.Id, document))
                .OrderBy(category => GetCategoryOrder(category.Id))
                .ThenBy(category => category.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (categories.Count == 0)
            {
                TaskDialog.Show(CommandTitle, "В этом проекте нет доступной категории для импортированной геометрии.");
                return Result.Cancelled;
            }

            var window = new ExcelModelWindow(categories);
            new WindowInteropHelper(window).Owner = uiDocument.Application.MainWindowHandle;
            if (window.ShowDialog() != true) return Result.Cancelled;

            Solid solid;
            try
            {
                solid = CreateSolid(window.Points, window.HeightMm, document.Application.ShortCurveTolerance);
            }
            catch (InvalidDataException error)
            {
                TaskDialog.Show(CommandTitle, error.Message);
                return Result.Cancelled;
            }

            ElementId id;
            using (var transaction = new Transaction(document, "Построить тело из Excel"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать создание тела в Revit.");

                var shape = DirectShape.CreateElement(document, window.CategoryId);
                shape.ApplicationId = typeof(CreateExcelModelCommand).FullName;
                shape.ApplicationDataId = Guid.NewGuid().ToString("N");
                shape.SetName(window.ModelName);
                shape.SetShape(new GeometryObject[] { solid });
                id = shape.Id;
                if (transaction.Commit() != TransactionStatus.Committed)
                    return Result.Cancelled;
            }

            uiDocument.Selection.SetElementIds(new[] { id });
            return Result.Succeeded;
        }

        private static int GetCategoryOrder(ElementId id)
        {
            switch ((BuiltInCategory)id.Value)
            {
                case BuiltInCategory.OST_GenericModel: return 0;
                case BuiltInCategory.OST_StructuralFoundation: return 1;
                case BuiltInCategory.OST_Furniture: return 2;
                default: return 3;
            }
        }

        private static Solid CreateSolid(IReadOnlyList<ExcelContourPoint> contour, double heightMm, double minLength)
        {
            double height = ToInternalUnits(heightMm);
            if (Math.Abs(height) <= minLength)
                throw new InvalidDataException("Высота выдавливания слишком мала для Revit.");

            double elevation = ToInternalUnits(contour[0].Z);
            var vertices = new XYZ[contour.Count];
            for (int i = 0; i < contour.Count; i++)
            {
                var point = contour[i];
                var vertex = new XYZ(ToInternalUnits(point.X), ToInternalUnits(point.Y), elevation);
                if (!XYZ.IsWithinLengthLimits(vertex) ||
                    !XYZ.IsWithinLengthLimits(vertex + height * XYZ.BasisZ))
                {
                    throw new InvalidDataException(
                        $"Строка {point.Row}: координаты основания или верха тела выходят за пределы Revit.");
                }

                vertices[i] = vertex;
            }

            using (var loop = new CurveLoop())
            {
                for (int i = 0; i < vertices.Length; i++)
                {
                    int next = (i + 1) % vertices.Length;
                    if (vertices[i].DistanceTo(vertices[next]) <= minLength)
                    {
                        throw new InvalidDataException(
                            $"Строки {contour[i].Row} и {contour[next].Row}: соседние вершины совпадают или расположены слишком близко.");
                    }

                    loop.Append(Line.CreateBound(vertices[i], vertices[next]));
                }

                var direction = height > 0 ? XYZ.BasisZ : -XYZ.BasisZ;
                try
                {
                    return GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, direction,
                        Math.Abs(height));
                }
                catch (Exception error) when (error is Autodesk.Revit.Exceptions.ArgumentException ||
                                              error is Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    throw new InvalidDataException(
                        "Revit не смог построить тело. Проверьте, что точки идут по периметру одного контура, рёбра не пересекаются и контур имеет площадь.",
                        error);
                }
            }
        }

        private static double ToInternalUnits(double millimeters) =>
            UnitUtils.ConvertToInternalUnits(millimeters, UnitTypeId.Millimeters);
    }
}
