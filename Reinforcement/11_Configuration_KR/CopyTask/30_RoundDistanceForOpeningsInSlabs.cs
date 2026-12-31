using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI.Selection;
using Reinforcement;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class RoundDistanceForOpeningsInSlabs : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            UIApplication app = commandData == null ? null : commandData.Application;
            Document doc = app == null || app.ActiveUIDocument == null
                ? null
                : app.ActiveUIDocument.Document;
            if (doc == null)
            {
                message = "Нет активного документа Revit.";
                return Result.Failed;
            }

            // Окно настроек немодальное: Revit остаётся доступным. Обработка
            // запускается кнопкой «Продолжить» через ExternalEvent.
            RoundOpeningsSession.Get(app, doc).OpenWindow(app.MainWindowHandle);
            return Result.Succeeded;
        }

        /// <summary>
        /// Обработка кубиков. Вызывается только из ExternalEvent — то есть в контексте Revit,
        /// после того как пользователь нажал «Продолжить» в немодальном окне.
        /// </summary>
        internal static void RunProcessing(UIApplication app, Document doc)
        {
            UIDocument uidoc = app == null ? null : app.ActiveUIDocument;
            if (uidoc == null || doc == null || !doc.Equals(uidoc.Document))
            {
                TaskDialog.Show("Округление отверстий",
                    "Активна другая модель. Откройте ту же модель и повторите команду.");
                return;
            }

            // ===== Что обрабатываем: семейство и область поиска =====
            string familyFilter;
            IList<Element> preselected = null;

            if (RoundOpeningsSettings.TakeFamilyFromSelection)
            {
                familyFilter = TryGetFamilyFromSelection(uidoc, doc);

                // Ничего не выделено и ищем «из выделенного» — просим показать рамкой
                // и берём семейство уже у выбранных элементов.
                if (string.IsNullOrEmpty(familyFilter)
                    && RoundOpeningsSettings.Scope == RoundOpeningsScope.Selection)
                {
                    try
                    {
                        TransparentNotificationWindow.ShowNotification(
                            "Выберите кубики в перекрытии", uidoc, 5);

                        var picked = uidoc.Selection.PickElementsByRectangle(
                            new FamilyInstanceSelectionFilter(string.Empty),
                            "Выберите кубики — семейство возьмём у выбранного элемента");

                        if (picked == null || picked.Count == 0) return;

                        familyFilter = picked.OfType<FamilyInstance>()
                            .Select(fi => fi.Symbol?.Family?.Name)
                            .FirstOrDefault(name => !string.IsNullOrEmpty(name));

                        if (string.IsNullOrEmpty(familyFilter))
                        {
                            TaskDialog.Show("Кубики не выбраны",
                                "Среди выбранных элементов нет экземпляров семейств — " +
                                "взять имя семейства негде.");
                            return;
                        }

                        var pickedFilter = new FamilyInstanceSelectionFilter(familyFilter);
                        preselected = picked.Where(el => pickedFilter.AllowElement(el)).ToList();
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        return;      // Esc — не ошибка
                    }
                    catch (Exception ex)
                    {
                        AppErrors.LogError(ex);
                        TaskDialog.Show("Округление отверстий",
                            "Не удалось выбрать кубики рамкой:\n" + ex.Message);
                        return;
                    }
                }

                if (string.IsNullOrEmpty(familyFilter))
                {
                    TaskDialog.Show("Округление отверстий",
                        "Не удалось взять семейство из выделенного.\n\n" +
                        "Выделите кубик (или снимите галочку «Семейство взять из выделенного» " +
                        "и укажите имя семейства в окне настроек).");
                    return;
                }
            }
            else
            {
                familyFilter = (RoundOpeningsSettings.FamilyNamePart ?? string.Empty).Trim();
                if (familyFilter.Length == 0)
                {
                    TaskDialog.Show("Округление отверстий",
                        "Не задано имя семейства кубика.\n\n" +
                        "Укажите его в окне настроек или включите «Семейство взять из выделенного».");
                    return;
                }
            }

            IList<Element> selectedCubes;
            try
            {
                selectedCubes = CollectCubes(uidoc, doc, familyFilter, preselected);
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return;      // Esc — не ошибка
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Округление отверстий",
                    "Не удалось получить кубики:\n" + ex.Message);
                return;
            }

            if (selectedCubes == null || selectedCubes.Count == 0)
            {
                TaskDialog.Show("Кубики не найдены",
                    $"Кубики семейства «{familyFilter}» {ScopeLabel()} не найдены.\n\n" +
                    "Проверьте имя семейства и галочки «Где искать кубики» в окне настроек.");
                return;
            }

            Process(doc, selectedCubes, null);
        }

        // В режиме оформления область всегда ограничена видимыми кубиками плана.
        // Настройки отдельной команды и выбор пользователя не перезаписываются.
        internal static void PreparePlan(Document doc, ViewPlan plan, DrawingReport report)
        {
            var cubes = new List<Element>();
            foreach (FamilyInstance cube in new FilteredElementCollector(doc, plan.Id)
                .OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_GenericModel))
            {
                if (!CubeDimensionCommand.IsCube(cube) || !DrawingOptions.OnPlan(cube, plan)) continue;
                if (cube.Pinned || cube.GroupId != ElementId.InvalidElementId)
                    report.Fail(cube.Id.Value, "подготовка пропущена — закреплён или входит в группу");
                else cubes.Add(cube);
            }
            if (cubes.Count == 0)
            {
                report.Lines.Add("Подготовка — нет доступных кубиков на плане.");
                return;
            }
            Process(doc, cubes, report);
        }

        private static void Process(Document doc, IList<Element> selectedCubes, DrawingReport drawing)
        {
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

                var report = new List<CubeChangeRow>();
                int movedCount = 0;
                int rotatedCount = 0;
                int sizedCount = 0;
                int mirroredCount = 0;
                int unchangedCount = 0;

                foreach (Element element in selectedCubes)
                {
                    var row = new CubeChangeRow { Id = element.Id.Value };

                    var cube = element as FamilyInstance;
                    if (cube != null)
                    {
                        row.Family = cube.Symbol?.Family?.Name;
                        row.Type = cube.Symbol?.Name;
                    }

                    var location = cube?.Location as LocationPoint;
                    if (cube == null || location == null)
                    {
                        row.Action = "пропущен";
                        row.Note = "не точечный экземпляр семейства";
                        report.Add(row);
                        continue;
                    }

                    XYZ currentPosition = location.Point;
                    row.XBeforeMm = ToMm(currentPosition.X);
                    row.YBeforeMm = ToMm(currentPosition.Y);
                    row.ZBeforeMm = ToMm(currentPosition.Z);

                    // Округление координат можно отключить: тогда кубик остаётся на месте,
                    // но по-прежнему доворачивается и (при повороте на 90°) меняет местами
                    // длину и ширину, чтобы габариты по X/Y не изменились.
                    XYZ newPosition = currentPosition;
                    if (RoundOpeningsSettings.RoundCoordinates)
                    {
                        // Вычисляем смещение
                        XYZ offset = currentPosition - internalOrigin;

                        // Округляем компоненты
                        double roundedX = xSnapper.Snap(offset.X);
                        double roundedY = ySnapper.Snap(offset.Y);
                        double roundedZ = zSnapper.Snap(offset.Z);

                        // Новая позиция
                        newPosition = new XYZ(
                            internalOrigin.X + roundedX,
                            internalOrigin.Y + roundedY,
                            internalOrigin.Z + roundedZ
                        );
                    }

                    bool moved = !currentPosition.IsAlmostEqualTo(newPosition);

                    // Перемещаем при изменении позиции
                    if (moved)
                    {
                        ElementTransformUtils.MoveElement(doc, cube.Id, newPosition - currentPosition);
                        movedCount++;
                    }

                    row.XAfterMm = ToMm(newPosition.X);
                    row.YAfterMm = ToMm(newPosition.Y);
                    row.ZAfterMm = ToMm(newPosition.Z);
                    row.DistanceMm = ToMm(newPosition.DistanceTo(currentPosition));

                    // ===== Ориентация кубика =====
                    // Цель: длина — вдоль Y, ширина — вдоль X, кубик не вверх ногами
                    // и не зеркальный. «Перевёрнутый» кубик (local Z смотрит вниз)
                    // поднимаем поворотом на 180° вокруг горизонтальной оси Y.
                    // Зеркальные экземпляры (FacingFlipped/HandFlipped) отражаем
                    // обратно штатными flipFacing()/flipHand().
                    bool uprightFixed = false;
                    bool mirroredFixed = false;
                    if (RoundOpeningsSettings.RotateCubes)
                    {
                        Transform transform = cube.GetTransform();
                        bool upsideDown = transform.BasisZ.Z < -0.5
                                          && Math.Abs(transform.BasisY.Z) < 0.5;

                        if (upsideDown)
                        {
                            Line uprightAxis = Line.CreateUnbound(newPosition, XYZ.BasisY);
                            ElementTransformUtils.RotateElement(doc, cube.Id, uprightAxis, Math.PI);

                            // Обновляем геометрию, чтобы FacingOrientation ниже был уже
                            // с учётом подъёма (иначе доворот в плане посчитается по старому).
                            doc.Regenerate();
                            uprightFixed = true;
                        }

                        // Зеркальный кубик поворотом не исправить: снимаем отражение.
                        try
                        {
                            if (cube.FacingFlipped && cube.CanFlipFacing)
                                mirroredFixed = cube.flipFacing() || mirroredFixed;

                            if (cube.HandFlipped && cube.CanFlipHand)
                                mirroredFixed = cube.flipHand() || mirroredFixed;
                        }
                        catch (Exception ex)
                        {
                            AppErrors.LogError(ex);
                            row.Note = "не удалось снять зеркальность";
                        }

                        // Если флаги не помогли (или их нет, а экземпляр зеркальный),
                        // отражаем элемент через вертикальную плоскость. Это сохраняет Id.
                        // FamilyInstance.Mirrored — отдельный признак: у зеркальных кубиков
                        // FacingFlipped/HandFlipped могут быть false, а Mirrored — true.
                        if (!mirroredFixed
                            && (cube.Mirrored || cube.FacingFlipped || cube.HandFlipped
                                || cube.GetTransform().Determinant < 0)
                            && ElementTransformUtils.CanMirrorElement(doc, cube.Id))
                        {
                            try
                            {
                                Plane mirrorPlane = Plane.CreateByNormalAndOrigin(XYZ.BasisX, newPosition);
                                ElementTransformUtils.MirrorElements(doc, new[] { cube.Id }, mirrorPlane, false);
                                mirroredFixed = true;
                            }
                            catch (Exception ex)
                            {
                                AppErrors.LogError(ex);
                                row.Note = "не удалось отразить кубик";
                            }
                        }

                        if (mirroredFixed) doc.Regenerate();
                    }

                    XYZ facing = cube.FacingOrientation;
                    double angle = 0;
                    if (RoundOpeningsSettings.RotateCubes && Math.Abs(facing.Z) < 0.5)
                    {
                        // Угол считаем через Atan2, а не сравнением компонент: у кубиков
                        // бывает перекос в сотые доли градуса (например, Facing=(0.000312,-1,0)),
                        // из-за которого IsAlmostEqualTo/жёсткий допуск не срабатывают.
                        double raw = Math.Atan2(facing.X, facing.Y);
                        double abs = Math.Abs(raw);
                        const double snap = 0.035; // ~2°: считаем осью X/Y

                        bool nearAxis = abs <= snap
                            || Math.Abs(abs - Math.PI / 2) <= snap
                            || Math.Abs(abs - Math.PI) <= snap;

                        // Поворачиваем на точный угол — это уберёт и накопленный перекос.
                        if (nearAxis) angle = raw;
                    }

                    bool swapSizes = Math.Abs(Math.Abs(angle) - Math.PI / 2) <= 0.035;
                    bool sized = false;

                    var pW = cube.LookupParameter(RoundOpeningsSettings.WidthParamName);
                    var pL = cube.LookupParameter(RoundOpeningsSettings.LengthParamName);
                    bool canResize = pW != null && pL != null && !pW.IsReadOnly && !pL.IsReadOnly &&
                        pW.StorageType == StorageType.Double && pL.StorageType == StorageType.Double;
                    if (canResize)
                    {
                        double wNow = pW.AsDouble();
                        double lNow = pL.AsDouble();
                        row.WidthBeforeMm = ToMm(wNow);
                        row.LengthBeforeMm = ToMm(lNow);
                        row.WidthAfterMm = row.WidthBeforeMm;
                        row.LengthAfterMm = row.LengthBeforeMm;

                        // После поворота на 90° ширина встанет по X, длина — по Y.
                        // Чтобы габариты по X/Y остались прежними, значения длины и ширины
                        // меняем местами: ширина (X) берёт прежнюю длину, длина (Y) — прежнюю ширину.
                        double targetWidth = swapSizes ? lNow : wNow;
                        double targetLength = swapSizes ? wNow : lNow;

                        double wNew = !RoundOpeningsSettings.RoundCubeSizes ? targetWidth : ApplySize(targetWidth, minWidthFeet,
                            RoundOpeningsSettings.SkipIfSmallerThanMin, widthAllowed, widthStepSnapper);
                        double lNew = !RoundOpeningsSettings.RoundCubeSizes ? targetLength : ApplySize(targetLength, minLengthFeet,
                            RoundOpeningsSettings.SkipIfSmallerThanMin, lengthAllowed, lengthStepSnapper);

                        // Если ApplySize вернул -1 (skip) — оставляем размер как был
                        if (wNew >= 0 && lNew >= 0)
                        {
                            bool sizeChanged = false;

                            if (Math.Abs(wNew - wNow) > 1e-9)
                            {
                                pW.Set(wNew);
                                row.WidthAfterMm = ToMm(wNew);
                                sizeChanged = true;
                            }
                            if (Math.Abs(lNew - lNow) > 1e-9)
                            {
                                pL.Set(lNew);
                                row.LengthAfterMm = ToMm(lNew);
                                sizeChanged = true;
                            }

                            if (sizeChanged) sizedCount++;
                            sized = sizeChanged;
                        }
                    }

                    // Поворот на четверть оборота допустим только с перестановкой габаритов.
                    if (swapSizes && (!canResize || (!sized && Math.Abs(pW.AsDouble() - pL.AsDouble()) > 1e-9)))
                    {
                        angle = 0;
                        row.Note = "не удалось поменять местами ширину и длину";
                        drawing?.Fail(row.Id, row.Note);
                    }
                    bool rotated = uprightFixed || Math.Abs(angle) > 1e-9;
                    if (Math.Abs(angle) > 1e-9)
                    {
                        // Ось — через ЦЕЛЕВУЮ позицию: MoveElement ещё не применился,
                        // location.Point вернёт старую точку, и поворот уведёт кубик с целевой позиции.
                        Line axis = Line.CreateUnbound(newPosition, XYZ.BasisZ);
                        ElementTransformUtils.RotateElement(doc, cube.Id, axis, angle);
                        row.AngleDeg = angle * 180.0 / Math.PI;
                    }

                    if (mirroredFixed)
                    {
                        mirroredCount++;
                        row.Note = string.IsNullOrEmpty(row.Note)
                            ? "зеркальный → отражён"
                            : row.Note + "; зеркальный → отражён";
                    }

                    if (rotated)
                    {
                        rotatedCount++;
                        if (uprightFixed)
                            row.Note = string.IsNullOrEmpty(row.Note)
                                ? "перевёрнут → поднят"
                                : row.Note + "; перевёрнут → поднят";
                    }

                    row.Action = BuildAction(moved, rotated, sized, mirroredFixed);
                    if (row.WidthBeforeMm == null && row.LengthBeforeMm == null)
                        row.Note = string.IsNullOrEmpty(row.Note)
                            ? "нет параметров ширины/длины"
                            : row.Note + "; нет параметров ширины/длины";

                    // Кубик, который не перемещали, не поворачивали, не отражали
                    // и не меняли по размерам, в отчёт не попадает.
                    if (!moved && !rotated && !sized && !mirroredFixed)
                    {
                        if ((row.Note ?? "").Contains("не удалось")) drawing?.Fail(row.Id, row.Note);
                        unchangedCount++;
                        continue;
                    }

                    report.Add(row);
                }

                if (trans.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил подготовку кубиков.");

                // ===== Итог + выгрузка отчёта (Id кубиков и что с ними сделано) =====
                var summaryParts = new List<string> { $"Кубиков в отчёте: {report.Count}" };
                if (movedCount > 0) summaryParts.Add($"перемещено: {movedCount}");
                if (rotatedCount > 0) summaryParts.Add($"повёрнуто: {rotatedCount}");
                if (sizedCount > 0) summaryParts.Add($"изменены размеры: {sizedCount}");
                if (mirroredCount > 0) summaryParts.Add($"отражено: {mirroredCount}");
                if (unchangedCount > 0) summaryParts.Add($"без изменений: {unchangedCount}");

                string summary = string.Join(". ", summaryParts) + ".";
                if (drawing == null) ShowResultDialog(summary, report, unchangedCount);
                else
                {
                    drawing.Lines.Add("Подготовка. " + summary);
                    foreach (var item in report.Where(r => r.Action == "пропущен" || (r.Note ?? "").Contains("не удалось")))
                        drawing.Fail(item.Id, item.Note);
                }
            }

        }

        private const double Tol = 1e-6;

        // ===================================================================
        //  Где искать кубики / откуда брать семейство
        // ===================================================================

        /// <summary>Человекочитаемое название выбранной области поиска.</summary>
        private static string ScopeLabel()
        {
            switch (RoundOpeningsSettings.Scope)
            {
                case RoundOpeningsScope.CurrentView: return "на активном виде";
                case RoundOpeningsScope.WholeProject: return "во всём проекте";
                default: return "в выделении";
            }
        }

        /// <summary>
        /// Собирает кубики по выбранной области (выделенное / активный вид / весь проект)
        /// и фильтрует их по имени семейства.
        /// </summary>
        private static IList<Element> CollectCubes(UIDocument uidoc, Document doc,
            string familyFilter, IList<Element> preselected)
        {
            switch (RoundOpeningsSettings.Scope)
            {
                case RoundOpeningsScope.CurrentView:
                    return CollectCubesInActiveView(doc, familyFilter);
                case RoundOpeningsScope.WholeProject:
                    return CollectCubesInProject(doc, familyFilter);
                default:
                    return CollectCubesFromSelection(uidoc, doc, familyFilter, preselected);
            }
        }

        /// <summary>
        /// Кубики из выделения. Если ничего подходящего не выделено — просим показать рамкой.
        /// </summary>
        private static IList<Element> CollectCubesFromSelection(UIDocument uidoc, Document doc,
            string familyFilter, IList<Element> preselected)
        {
            var filter = new FamilyInstanceSelectionFilter(familyFilter);

            var selected = preselected ?? GetSelectedCubes(uidoc, doc, familyFilter);
            if (selected.Count > 0)
                return selected.Where(el => filter.AllowElement(el)).ToList();

            TransparentNotificationWindow.ShowNotification("Выберите кубики в перекрытии", uidoc, 5);
            var picked = uidoc.Selection.PickElementsByRectangle(
                filter, $"Выберите элементы с семейством «{familyFilter}»");

            return picked == null
                ? new List<Element>()
                : picked.Where(el => filter.AllowElement(el)).ToList();
        }

        /// <summary>Элементы текущего выделения, подходящие под фильтр семейства.</summary>
        private static List<Element> GetSelectedCubes(UIDocument uidoc, Document doc, string familyFilter)
        {
            var filter = new FamilyInstanceSelectionFilter(familyFilter);
            return uidoc.Selection.GetElementIds()
                .Select(id => doc.GetElement(id))
                .Where(el => el != null && filter.AllowElement(el))
                .ToList();
        }

        /// <summary>Кубики на активном виде. Для листов/спецификаций поиск не имеет смысла.</summary>
        private static IList<Element> CollectCubesInActiveView(Document doc, string familyFilter)
        {
            View view = doc.ActiveView;
            if (view == null || view is ViewSheet || view is ViewSchedule)
                throw new InvalidOperationException(
                    "Активный вид не подходит для поиска кубиков. Откройте план или 3D-вид.");

            var filter = new FamilyInstanceSelectionFilter(familyFilter);
            return new FilteredElementCollector(doc, view.Id)
                .WhereElementIsNotElementType()
                .Where(el => !(view is ViewPlan plan) || DrawingOptions.OnPlan(el, plan))
                .Where(el => filter.AllowElement(el))
                .ToList();
        }

        /// <summary>Кубики во всём проекте.</summary>
        private static IList<Element> CollectCubesInProject(Document doc, string familyFilter)
        {
            var filter = new FamilyInstanceSelectionFilter(familyFilter);
            return new FilteredElementCollector(doc)
                .OfClass(typeof(FamilyInstance))
                .Where(el => filter.AllowElement(el))
                .ToList();
        }

        /// <summary>
        /// Берёт имя семейства у выделенного экземпляра. Предпочитает экземпляр,
        /// у которого есть параметры длины/ширины (это кубик), а не случайный элемент.
        /// </summary>
        private static string TryGetFamilyFromSelection(UIDocument uidoc, Document doc)
        {
            var instances = uidoc.Selection.GetElementIds()
                .Select(id => doc.GetElement(id))
                .OfType<FamilyInstance>()
                .ToList();

            if (instances.Count == 0) return null;

            FamilyInstance cube = instances.FirstOrDefault(LooksLikeCube) ?? instances[0];
            return cube.Symbol?.Family?.Name;
        }

        /// <summary>Похож ли экземпляр на кубик: есть оба настроенных параметра.</summary>
        private static bool LooksLikeCube(FamilyInstance instance)
        {
            if (instance == null) return false;
            return instance.LookupParameter(RoundOpeningsSettings.LengthParamName) != null
                && instance.LookupParameter(RoundOpeningsSettings.WidthParamName) != null;
        }

        // ===================================================================
        //  Отчёт: id кубиков и что с ними сделано (+ выгрузка в CSV)
        // ===================================================================

        private static double ToMm(double internalLength)
            => UnitUtils.ConvertFromInternalUnits(internalLength, UnitTypeId.Millimeters);

        private static string BuildAction(bool moved, bool rotated, bool sized, bool mirrored)
        {
            var parts = new List<string>();
            if (moved) parts.Add("перемещён");
            if (rotated) parts.Add("повёрнут");
            if (sized) parts.Add("изменены размеры");
            if (mirrored) parts.Add("отражён");
            return parts.Count == 0 ? "без изменений" : string.Join("; ", parts);
        }

        /// <summary>
        /// Итоговое окно: сводка + команда «Сохранить отчёт в CSV…».
        /// </summary>
        private static void ShowResultDialog(string summary, List<CubeChangeRow> report, int unchangedCount = 0)
        {
            var td = new TaskDialog("Округление отверстий — готово");
            td.MainInstruction = summary;

            if (report.Count == 0)
            {
                td.MainContent = unchangedCount > 0
                    ? "Все кубики уже соответствуют настройкам — изменений нет."
                    : "Кубики не обрабатывались.";
            }
            else
            {
                var preview = new StringBuilder();
                preview.AppendLine("Id кубиков и что с ними сделано:");
                foreach (CubeChangeRow row in report.Take(12))
                {
                    preview.Append($"ID {row.Id}: {row.Action}");
                    if (!string.IsNullOrEmpty(row.Note)) preview.Append(" (").Append(row.Note).Append(')');
                    preview.AppendLine();
                }
                if (report.Count > 12)
                    preview.AppendLine($"… ещё {report.Count - 12}. Полный список — в CSV.");

                td.MainContent = preview.ToString();

                td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                    "Сохранить отчёт в CSV…",
                    $"{report.Count} строк: Id, семейство, тип, действия, координаты, размеры");
            }

            td.CommonButtons = TaskDialogCommonButtons.Close;
            TaskDialogResult result = td.Show();

            if (result == TaskDialogResult.CommandLink1)
                SaveReportCsv(report);
        }

        /// <summary>
        /// CSV: разделитель «;» и UTF-8 с BOM — так Excel сразу покажет колонки и кириллицу.
        /// </summary>
        private static void SaveReportCsv(IList<CubeChangeRow> report)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV для Excel (*.csv)|*.csv|Все файлы (*.*)|*.*",
                FileName = "round_openings_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv",
                Title = "Сохранить отчёт по кубикам"
            };

            if (dlg.ShowDialog() != true) return;

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(";", new[]
                {
                    "Id", "Семейство", "Тип", "Что сделано",
                    "Смещение, мм",
                    "X до, мм", "Y до, мм", "Z до, мм",
                    "X после, мм", "Y после, мм", "Z после, мм",
                    "Угол поворота, °",
                    "Ширина до, мм", "Ширина после, мм",
                    "Длина до, мм", "Длина после, мм",
                    "Примечание"
                }));

                foreach (CubeChangeRow row in report)
                {
                    sb.AppendLine(string.Join(";", new[]
                    {
                        row.Id.ToString(CultureInfo.InvariantCulture),
                        CsvText(row.Family),
                        CsvText(row.Type),
                        CsvText(row.Action),
                        NumOrEmpty(row.DistanceMm),
                        NumOrEmpty(row.XBeforeMm), NumOrEmpty(row.YBeforeMm), NumOrEmpty(row.ZBeforeMm),
                        NumOrEmpty(row.XAfterMm), NumOrEmpty(row.YAfterMm), NumOrEmpty(row.ZAfterMm),
                        NumOrEmpty(row.AngleDeg),
                        NumOrEmpty(row.WidthBeforeMm), NumOrEmpty(row.WidthAfterMm),
                        NumOrEmpty(row.LengthBeforeMm), NumOrEmpty(row.LengthAfterMm),
                        CsvText(row.Note)
                    }));
                }

                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                TaskDialog.Show("Экспорт CSV", "Сохранено:\n" + dlg.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Экспорт CSV", "Не удалось сохранить файл:\n" + ex.Message);
            }
        }

        private static string CsvText(string value)
            => "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

        private static string NumOrEmpty(double? value)
            => value.HasValue ? value.Value.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty;

        /// <summary>Одна строка отчёта: что сделали с кубиком.</summary>
        private sealed class CubeChangeRow
        {
            public long Id;
            public string Family;
            public string Type;
            public string Action;
            public string Note;

            public double? DistanceMm;
            public double? XBeforeMm, YBeforeMm, ZBeforeMm;
            public double? XAfterMm, YAfterMm, ZAfterMm;
            public double? AngleDeg;
            public double? WidthBeforeMm, WidthAfterMm;
            public double? LengthBeforeMm, LengthAfterMm;
        }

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
        private static XYZ GetInternalOrigin(Document doc)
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

    // ===================================================================
    //  Немодальное окно настроек + запуск обработки через ExternalEvent
    // ===================================================================
    internal sealed class RoundOpeningsSession
    {
        private static readonly List<RoundOpeningsSession> Sessions = new List<RoundOpeningsSession>();

        public Document Document { get; }
        public UIApplication UiApp { get; }
        public RoundOpeningsHandler Handler { get; private set; }
        public ExternalEvent ExternalEvent { get; private set; }
        public RoundOpeningsSettingsWindow Window { get; private set; }

        private RoundOpeningsSession(UIApplication app, Document doc)
        {
            UiApp = app;
            Document = doc;
        }

        public static RoundOpeningsSession Get(UIApplication app, Document doc)
        {
            // Убираем сессии закрытых документов вместе с их ExternalEvent.
            foreach (RoundOpeningsSession dead in Sessions
                         .Where(s => s.Document == null || !s.Document.IsValidObject)
                         .ToList())
            {
                Sessions.Remove(dead);
                dead.Release();
            }

            RoundOpeningsSession session = Sessions.FirstOrDefault(s => s.Document.Equals(doc));
            if (session == null)
            {
                session = new RoundOpeningsSession(app, doc);
                Sessions.Add(session);
            }
            return session;
        }

        private void Release()
        {
            try { if (Window != null) Window.Close(); }
            catch { }
            Window = null;

            try { if (ExternalEvent != null) ExternalEvent.Dispose(); }
            catch { }
            ExternalEvent = null;
            Handler = null;
        }

        public void OpenWindow(IntPtr owner)
        {
            if (Window != null)
            {
                if (Window.WindowState == WindowState.Minimized)
                    Window.WindowState = WindowState.Normal;
                Window.Activate();
                return;
            }

            // ExternalEvent живёт столько же, сколько сессия документа: окно можно
            // закрывать/открывать повторно, обработка остаётся доступной.
            if (Handler == null)
            {
                Handler = new RoundOpeningsHandler(this);
                ExternalEvent = ExternalEvent.Create(Handler);
            }

            Window = new RoundOpeningsSettingsWindow();
            Window.ContinueRequested += RunProcessing;
            Window.Closed += (s, e) => Window = null;
            new WindowInteropHelper(Window).Owner = owner;
            Window.Show();
        }

        /// <summary>Кнопка «Продолжить»: ставим задачу и будим Revit.</summary>
        public void RunProcessing()
        {
            if (Handler == null || ExternalEvent == null) return;

            Handler.Pending = true;
            ExternalEvent.Raise();
        }
    }

    internal sealed class RoundOpeningsHandler : IExternalEventHandler
    {
        private readonly RoundOpeningsSession _session;

        public bool Pending;

        public RoundOpeningsHandler(RoundOpeningsSession session)
        {
            _session = session;
        }

        public void Execute(UIApplication app)
        {
            if (!Pending) return;
            Pending = false;

            try
            {
                RoundDistanceForOpeningsInSlabs.RunProcessing(_session.UiApp, _session.Document);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Округление отверстий",
                    "Ошибка обработки:\n" + ex.Message);
            }
        }

        public string GetName()
        {
            return "Округление отверстий в перекрытиях";
        }
    }
}

