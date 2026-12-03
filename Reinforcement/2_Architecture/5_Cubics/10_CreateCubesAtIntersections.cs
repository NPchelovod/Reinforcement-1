using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CreateCubesAtIntersections : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            // 1. Получаем выделенные элементы
            ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
            if (selectedIds.Count == 0)
            {
                message = "Не выделено ни одного элемента.";
                return Result.Cancelled;
            }

            // 2. Фильтруем по категории OST_VerticalCirculation и имени типа "ВШ_..."
            List<Element> verticalElements = new List<Element>();
            foreach (ElementId id in selectedIds)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                if (el.Category?.Id.IntegerValue != (int)BuiltInCategory.OST_VerticalCirculation)
                    continue;

                // Проверка имени типа (можно убрать, если не требуется)
                ElementType elType = doc.GetElement(el.GetTypeId()) as ElementType;
                if (elType == null || !elType.Name.StartsWith("ВШ_"))
                    continue;

                verticalElements.Add(el);
            }

            if (verticalElements.Count == 0)
            {
                message = "Среди выделенных элементов нет семейств категории OST_VerticalCirculation с именем типа, начинающимся на 'ВШ_'.";
                return Result.Cancelled;
            }

            // 3. Находим типоразмер кубика в проекте
            FamilySymbol cubeSymbol = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericModel)
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs => fs.Family.Name == "Кубик_Перекрытие_Прямоугольный"
                                      && fs.Name == "Кубик Перекрытие_Прямоугольный");

            if (cubeSymbol == null)
            {
                message = "В проекте не найден типоразмер 'Кубик Перекрытие_Прямоугольный' семейства 'Кубик_Перекрытие_Прямоугольный'. Загрузите семейство.";
                return Result.Cancelled;
            }

            using (Transaction tx = new Transaction(doc, "Создание кубиков по пересечениям ВШ и перекрытий"))
            {
                tx.Start();

                // Активируем символ, если ещё не активен (обязательно перед NewFamilyInstance)
                if (!cubeSymbol.IsActive)
                    cubeSymbol.Activate();

                int createdCount = 0;

                foreach (Element verticalEl in verticalElements)
                {
                    // 4. Ищем перекрытия, пересекающиеся с текущим элементом ВШ
                    ElementIntersectsElementFilter intersectionFilter =
                        new ElementIntersectsElementFilter(verticalEl);

                    FilteredElementCollector collector = new FilteredElementCollector(doc)
                        .OfClass(typeof(Floor)) // или typeof(Wall) / OfCategory(OST_Floors) — в зависимости от того, что считать перекрытием
                        .WherePasses(intersectionFilter);

                    List<Element> intersectingFloors = collector.ToList();

                    foreach (Element floor in intersectingFloors)
                    {
                        // 5. Получаем Solid обоих элементов
                        Solid solidVertical = GetSolid(verticalEl);
                        Solid solidFloor = GetSolid(floor);

                        if (solidVertical == null || solidFloor == null)
                            continue;

                        // 6. Выполняем булеву операцию пересечения
                        Solid intersectionSolid = null;
                        try
                        {
                            intersectionSolid = BooleanOperationsUtils.ExecuteBooleanOperation(
                                solidVertical, solidFloor, BooleanOperationsType.Intersect);
                        }
                        catch (Exception ex)
                        {
                            // Булева операция может не удаться из-за геометрических неточностей
                            // Можно пропустить это пересечение или записать в лог
                            continue;
                        }

                        if (intersectionSolid == null || intersectionSolid.Volume <= 0)
                            continue;

                        // 7. Вычисляем точку вставки — центроид объёма пересечения
                        XYZ centroid = intersectionSolid.ComputeCentroid();

                        // 8. Создаём экземпляр кубика
                        FamilyInstance cubeInstance = doc.Create.NewFamilyInstance(
                            centroid,
                            cubeSymbol,
                            StructuralType.NonStructural);

                        // 9. Заполняем параметры созданного экземпляра
                        BoundingBoxXYZ bbox = intersectionSolid.GetBoundingBox();
                        double length = bbox.Max.X - bbox.Min.X;
                        double width = bbox.Max.Y - bbox.Min.Y;
                        double thickness = bbox.Max.Z - bbox.Min.Z;

                        SetParameter(cubeInstance, "Длина", length);
                        SetParameter(cubeInstance, "Ширина", width);
                        SetParameter(cubeInstance, "Толщина плиты", thickness);

                        createdCount++;
                    }
                }

                tx.Commit();

                TaskDialog.Show("Готово", $"Создано кубиков: {createdCount}");
            }

            return Result.Succeeded;
        }

        /// <summary>
        /// Возвращает первый непустой Solid из геометрии элемента.
        /// </summary>
        private Solid GetSolid(Element element)
        {
            Options options = new Options();
            options.ComputeReferences = false;

            GeometryElement geometry = element.get_Geometry(options);
            if (geometry == null) return null;

            foreach (GeometryObject geoObj in geometry)
            {
                if (geoObj is Solid solid && solid.Volume > 0)
                    return solid;
            }

            return null;
        }

        /// <summary>
        /// Устанавливает значение параметра экземпляра по имени, если параметр существует.
        /// </summary>
        private void SetParameter(Element instance, string paramName, double value)
        {
            Parameter param = instance.LookupParameter(paramName);
            if (param != null && !param.IsReadOnly)
            {
                param.Set(value);
            }
        }
    }
}