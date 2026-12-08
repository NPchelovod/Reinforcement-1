using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI.Selection;
using Reinforcement;
using System;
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
                        return;      // Esc — не ошибка
                    }
                    catch (Exception ex)
                    {
                        AppErrors.LogError(ex);
                        return;
                    }

                    if (selectedCubes == null || selectedCubes.Count == 0)
                    {
                        TaskDialog.Show("Кубики не выбраны",
                            $"Ни один выбранный элемент не соответствует семейству " +
                            $"«{RoundOpeningsSettings.FamilyNamePart}».\n" +
                            "Проверьте имя семейства на вкладке «Изменить тип» " +
                            "или измените его в окне настроек команды.");

                        return;
                    }
                }
            }
            catch (Exception ex)
            {
               AppErrors.LogError(ex);
                return;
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
                int rotatedCount = 0;

                foreach (Element element in selectedCubes)
                {
                    if (element is FamilyInstance cube && cube.Location is LocationPoint location)
                    {
                        XYZ currentPosition = location.Point;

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
                        // ===== Ориентация кубика =====
                        // Требование: длина — по вертикали плана (ось Y), ширина — по горизонтали (ось X).
                        // FacingOrientation — это локальная ось Y (длина), поэтому цель — +Y.
                        // Поворот можно отключить галочкой «Поворачивать кубики».
                        XYZ facing = cube.FacingOrientation;
                        double angle = 0;
                        if (RoundOpeningsSettings.RotateCubes)
                        {
                            if (facing.IsAlmostEqualTo(XYZ.BasisX)) angle = Math.PI / 2;        // +X → +Y
                            else if (facing.IsAlmostEqualTo(-XYZ.BasisX)) angle = -Math.PI / 2; // -X → +Y
                            else if (facing.IsAlmostEqualTo(-XYZ.BasisY)) angle = Math.PI;      // -Y → +Y
                        }

                        bool swapSizes = Math.Abs(Math.Abs(angle) - Math.PI / 2) < 1e-9;

                        var pW = cube.LookupParameter(RoundOpeningsSettings.WidthParamName);
                        var pL = cube.LookupParameter(RoundOpeningsSettings.LengthParamName);
                        if (pW != null && pL != null && !pW.IsReadOnly && !pL.IsReadOnly)
                        {
                            double wNow = pW.AsDouble();
                            double lNow = pL.AsDouble();

                            // После поворота на 90° ширина встанет по X, длина — по Y.
                            // Чтобы габариты по X/Y остались прежними, значения длины и ширины
                            // меняем местами: ширина (X) берёт прежнюю длину, длина (Y) — прежнюю ширину.
                            double targetWidth = swapSizes ? lNow : wNow;
                            double targetLength = swapSizes ? wNow : lNow;

                            double wNew = ApplySize(targetWidth, minWidthFeet,
                                RoundOpeningsSettings.SkipIfSmallerThanMin, widthAllowed, widthStepSnapper);
                            double lNew = ApplySize(targetLength, minLengthFeet,
                                RoundOpeningsSettings.SkipIfSmallerThanMin, lengthAllowed, lengthStepSnapper);

                            // Если ApplySize вернул -1 (skip) — оставляем размер как был
                            if (wNew >= 0 && lNew >= 0)
                            {
                                if (Math.Abs(wNew - wNow) > 1e-9) pW.Set(wNew);
                                if (Math.Abs(lNew - lNow) > 1e-9) pL.Set(lNew);
                            }
                        }

                        if (Math.Abs(angle) > 1e-9)
                        {
                            // Ось — через ЦЕЛЕВУЮ позицию: MoveElement ещё не применился,
                            // location.Point вернёт старую точку, и поворот уведёт кубик с целевой позиции.
                            Line axis = Line.CreateUnbound(newPosition, XYZ.BasisZ);
                            ElementTransformUtils.RotateElement(doc, cube.Id, axis, angle);
                            rotatedCount++;
                        }

                    }
                }

                trans.Commit();

                // Результаты
                if (movedCount > 0 || rotatedCount > 0)
                {
                    var summary = new List<string>();
                    if (movedCount > 0) summary.Add($"Перемещено: {movedCount}");
                    if (rotatedCount > 0) summary.Add($"Повёрнуто: {rotatedCount}");

                    TaskDialog.Show("Готово",
                        string.Join(". ", summary) + "\n" + string.Join("\n", results));
                }
                else
                {
                    TaskDialog.Show("Информация", "Выбранные элементы не требуют перемещения или поворота");
                }
            }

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

