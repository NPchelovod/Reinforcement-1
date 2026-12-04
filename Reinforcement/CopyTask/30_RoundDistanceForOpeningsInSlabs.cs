using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI.Selection;
using Reinforcement;
using System;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class RoundDistanceForOpeningsInSlabs : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;


            // ===== 1. Окно настроек =====
            var win = new RoundOpeningsSettingsWindow();
            if (win.ShowDialog() != true || !win.ContinueExecution) return Result.Cancelled;

            double roundingStepInFeet = UnitUtils.ConvertToInternalUnits(
                RoundOpeningsSettings.CoordinateStepMm,
                UnitTypeId.Millimeters);



            // Как в CreateCubesAtIntersections: один снаппер на ось на весь прогон.
            // tolerance = 40% шага — близкие значения сядут на уже принятое,
            // а не будут "прыгать" через границу шага из-за fp-шума.
            var xSnapper = new RoundingMemory(roundingStepInFeet, roundingStepInFeet * 0.4);
            var ySnapper = new RoundingMemory(roundingStepInFeet, roundingStepInFeet * 0.4);
            var zSnapper = new RoundingMemory(roundingStepInFeet, roundingStepInFeet * 0.4);

            // Получаем внутреннее начало координат
            XYZ internalOrigin = GetInternalOrigin(doc);

            // ПРЕДЛАГАЕМ ПОЛЬЗОВАТЕЛЮ ВЫБРАТЬ ЭЛЕМЕНТЫ
            IList<Element> selectedCubes=new List<Element>();  
            try
            {
                var filter = new FamilyInstanceSelectionFilter(RoundOpeningsSettings.FamilyNamePart);

                // Сначала пробуем текущее выделение
                var preSelected = uidoc.Selection.GetElementIds()
                    .Select(id => doc.GetElement(id))
                    .Where(el => el != null && filter.AllowElement(el))
                    .ToList();

                
                if (preSelected.Count > 0)
                {
                    selectedCubes = preSelected;      // уже выделено — не переспрашиваем
                }
                else
                {
                    try
                    {
                        TransparentNotificationWindow.ShowNotification("Выберите кубики в перекрытии", uidoc, 5);
                        selectedCubes = uidoc.Selection.PickElementsByRectangle(
                            filter,
                            $"Выберите элементы с семейством «{RoundOpeningsSettings.FamilyNamePart}»");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        return Result.Cancelled;      // Esc — не ошибка
                    }
                    catch (Exception ex)
                    {
                        AppErrors.LogError(ex);
                        return Result.Cancelled;
                    }

                    if (selectedCubes == null || selectedCubes.Count == 0)
                    {
                        TaskDialog.Show("Кубики не выбраны",
                            $"Ни один выбранный элемент не соответствует семейству " +
                            $"«{RoundOpeningsSettings.FamilyNamePart}».\n" +
                            "Проверьте имя семейства на вкладке «Изменить тип» " +
                            "или измените его в окне настроек команды.");

                        return Result.Cancelled;
                    }
                }
            }
            catch (Exception ex)
            {
               AppErrors.LogError(ex);
                return Result.Cancelled;
            }
            // Снапперы/память для ширины/длины — только если включено
            double cubeSizeStepFeet = UnitUtils.ConvertToInternalUnits(
                RoundOpeningsSettings.CubeSizeStepMm, UnitTypeId.Millimeters);
            double minWidthFeet = UnitUtils.ConvertToInternalUnits(
                RoundOpeningsSettings.MinWidthMm, UnitTypeId.Millimeters);
            double minLengthFeet = UnitUtils.ConvertToInternalUnits(
                RoundOpeningsSettings.MinLengthMm, UnitTypeId.Millimeters);

            RoundingMemory sizeStepSnapper = RoundOpeningsSettings.RoundCubeSizes
                ? new RoundingMemory(cubeSizeStepFeet, cubeSizeStepFeet * 0.4)
                : null;

            AllowedValueMemory widthAllowed = null, lengthAllowed = null;
            if (RoundOpeningsSettings.RoundCubeSizes && RoundOpeningsSettings.UseAllowedWidths
                && RoundOpeningsSettings.AllowedWidthsMm?.Count > 0)
            {
                widthAllowed = new AllowedValueMemory(RoundOpeningsSettings.AllowedWidthsMm
                    .Select(v => UnitUtils.ConvertToInternalUnits(v, UnitTypeId.Millimeters)));
            }
            if (RoundOpeningsSettings.RoundCubeSizes && RoundOpeningsSettings.UseAllowedLengths
                && RoundOpeningsSettings.AllowedLengthsMm?.Count > 0)
            {
                lengthAllowed = new AllowedValueMemory(RoundOpeningsSettings.AllowedLengthsMm
                    .Select(v => UnitUtils.ConvertToInternalUnits(v, UnitTypeId.Millimeters)));
            }

            RoundingMemory widthStepSnapper = widthAllowed == null ? sizeStepSnapper : null;
            RoundingMemory lengthStepSnapper = lengthAllowed == null ? sizeStepSnapper : null;


            using (Transaction trans = new Transaction(doc, "Округление позиций кубов"))
            {
                trans.Start();

                var results = new List<string>();
                int movedCount = 0;

                foreach (Element element in selectedCubes)
                {
                    if (element is FamilyInstance cube && cube.Location is LocationPoint location)
                    {
                        XYZ currentPosition = location.Point;                      

                        // Вычисляем смещение
                        XYZ offset = currentPosition - internalOrigin;

                        // Округляем компоненты
                        double roundedX = xSnapper.Snap(offset.X);
                        double roundedY = ySnapper.Snap(offset.Y);
                        double roundedZ = zSnapper.Snap(offset.Z);

                        // Новая позиция
                        XYZ newPosition = new XYZ(
                            internalOrigin.X + roundedX,
                            internalOrigin.Y + roundedY,
                            internalOrigin.Z + roundedZ
                        );

                        // Перемещаем при изменении позиции
                        if (!currentPosition.IsAlmostEqualTo(newPosition))
                        {
                            ElementTransformUtils.MoveElement(doc, cube.Id, newPosition - currentPosition);
                            movedCount++;

                            // Расчет расстояния для отчета
                            double distanceInMm = UnitUtils.ConvertFromInternalUnits(
                                newPosition.DistanceTo(internalOrigin),
                                UnitTypeId.Millimeters
                            );
                            results.Add($"ID {cube.Id}: {distanceInMm:0.00} мм");
                        }
                        // Поворачиваем элемент для Ведомости отверстий КР
                        if (cube.FacingOrientation.IsAlmostEqualTo(XYZ.BasisX) || cube.FacingOrientation.IsAlmostEqualTo(-XYZ.BasisX))
                        {
                            // Ось — через ЦЕЛЕВУЮ позицию: MoveElement ещё не применился,
                            // location.Point вернёт старую точку, и поворот уведёт кубик с целевой позиции.
                            Line axis = Line.CreateUnbound(newPosition, XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, cube.Id, axis, Math.PI / 2);

                            var pW = cube.LookupParameter(RoundOpeningsSettings.WidthParamName);
                            var pL = cube.LookupParameter(RoundOpeningsSettings.LengthParamName);
                            if (pW != null && pL != null && !pW.IsReadOnly && !pL.IsReadOnly)
                            {
                                double wNow = pW.AsDouble();
                                double lNow = pL.AsDouble();

                                double wNew = ApplySize(wNow, minWidthFeet,
                                    RoundOpeningsSettings.SkipIfSmallerThanMin, widthAllowed, widthStepSnapper);
                                double lNew = ApplySize(lNow, minLengthFeet,
                                    RoundOpeningsSettings.SkipIfSmallerThanMin, lengthAllowed, lengthStepSnapper);

                                // Если ApplySize вернул -1 (skip) — оставляем размер как был
                                if (wNew < 0 || lNew < 0)
                                {
                                    // Одно из измерений меньше минимума и включён SkipIfSmallerThanMin —
                                    // ничего не меняем у этого кубика
                                }
                                else
                                {
                                    if (Math.Abs(wNew - wNow) > 1e-9) pW.Set(wNew);
                                    if (Math.Abs(lNew - lNow) > 1e-9) pL.Set(lNew);
                                }
                            }
                        }

                        if (cube.FacingOrientation.IsAlmostEqualTo(-XYZ.BasisY))
                        {
                            Line axis = Line.CreateUnbound(newPosition, XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, cube.Id, axis, Math.PI);
                        }

                    }
                }

                trans.Commit();

                // Результаты
                if (movedCount > 0)
                    TaskDialog.Show("Успех", $"Перемещено {movedCount} объектов:\n" + string.Join("\n", results));
                else
                    TaskDialog.Show("Информация", "Выбранные элементы не требуют перемещения");
            }

            return Result.Succeeded;
        }

        private const double Tol = 1e-6;

        private static double ApplySize(double raw, double min, bool skipIfSmaller,
            AllowedValueMemory allowed, RoundingMemory step)
        {
            if (skipIfSmaller && raw < min) return -1;

            double target = Math.Max(raw, min);

            if (allowed != null && allowed.HasValues)
                return allowed.Snap(target, min);

            return step != null ? step.Snap(target) : target;
        }

        // Получение внутреннего начала координат
        private XYZ GetInternalOrigin(Document doc)
        {
            BasePoint basePoint = new FilteredElementCollector(doc)
                .OfClass(typeof(BasePoint))
                .Cast<BasePoint>()
                .FirstOrDefault(bp => !bp.IsShared);

            return basePoint?.Position ?? XYZ.Zero;
        }
    }

    // Класс фильтра для выбора элементов
    public class FamilyInstanceSelectionFilter : ISelectionFilter
    {
        private readonly string _familyNamePart;

        public FamilyInstanceSelectionFilter(string familyNamePart)
        {
            _familyNamePart = familyNamePart;
        }

        public bool AllowElement(Element elem)
        {
            // Разрешаем только экземпляры семейств с заданным именем
            if (elem is FamilyInstance fi)
            {
                return fi.Symbol?.Family?.Name.Contains(_familyNamePart) == true;
            }
            return false;
        }

        public bool AllowReference(Reference reference, XYZ position)
        {
            return false; // Работаем только с элементами, не с гранями
        }
    }
}

