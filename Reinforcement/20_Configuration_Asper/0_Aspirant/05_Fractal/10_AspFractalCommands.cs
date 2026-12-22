using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    [Transaction(TransactionMode.Manual)]
    public class AspFractalBuildCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument == null) return Result.Cancelled;

            try
            {
                RevitAPI.Initialize(commandData);
                var window = AspFractalWindow.Open(commandData.Application);
                window.StartBuild(uiDocument, window.ReadSettings());
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        internal static FractalInput ReadInput(UIDocument uiDocument, AspFractalSettings settings)
        {
            var watch = Stopwatch.StartNew();
            var floors = uiDocument.Selection.GetElementIds()
                .Where(id => uiDocument.Document.GetElement(id) is Floor).ToList();
            if (floors.Count > 1)
                throw new InvalidOperationException("Для построения выделите одну плиту.");

            var places = GetOpors.GetInitialPlaces(uiDocument.Document, uiDocument.ActiveView,
                floors.Count == 1 ? floors[0] : null, settings.TrussMode, settings.TrussSupportToleranceMm);
            if (places == null || places.Count == 0)
                throw new InvalidOperationException("На активном виде не найдены плиты с опорными точками.");
            var place = floors.Count == 1
                ? places.FirstOrDefault(item => item.FloorContourData.FloorId.Equals(floors[0]))
                : places.Count == 1 ? places[0] : null;
            if (place == null)
                throw new InvalidOperationException(floors.Count == 1
                    ? "Для выбранной плиты на активном виде не удалось получить контур и опоры."
                    : "Выделите одну подходящую плиту на активном виде.");

            var contour = place.FloorContourData;
            if (contour.InnerLoopsMm != null && contour.InnerLoopsMm.Count > 0)
                throw new InvalidOperationException("Для построения выберите плиту без внутренних проёмов.");

            return new FractalInput
            {
                FloorName = contour.FloorName,
                Contour = ToVectors(contour.OuterContourMm),
                Supports = ToVectors(place.OporsMm),
                ColumnSupports = place.ColumnSupportCount,
                ReadTime = watch.Elapsed
            };
        }

        internal static AspArchive Prepare(FractalInput input, AspFractalSettings settings, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            var built = FractalGridBuilder.Build(input.Contour, input.Supports, settings, token);
            if (built.Supports == 0)
                throw new InvalidOperationException("В расчётной сетке не назначены опоры. Проверьте положение и видимость колонн.");

            var report = new StringBuilder();
            report.AppendLine("Плита: " + input.FloorName);
            if (settings.TrussMode) report.AppendLine("Шарнирные узлы. Опоры от колонн закрепляют только X, Y, Z.");
            report.AppendLine(built.Geometry == FractalGeometry.Flat
                ? $"Плоская двухпоясная решётка, строительная высота {built.StructuralDepthMm:F0} мм. " +
                    (settings.BuildDownward ? "Построение вниз, опоры в верхнем поясе." : "Построение вверх, опоры в нижнем поясе.")
                : "Однослойный купол.");
            report.AppendFormat("Площадь в плане {0:F1} м². {1} {2}, глубина {3}.\n", built.AreaMm2 / 1e6,
                built.RectangularCells > 0 ? "Прямоугольных ячеек" : "Треугольников",
                built.RectangularCells > 0 ? built.RectangularCells : built.Triangles, built.MaxLevel);
            report.AppendFormat("Узлов {0}, стержней {1}, закреплённых узлов {2}. Масса {3:F2} т.\n",
                built.Model.Nodes.Count, built.Model.Bars.Count, built.Supports, built.Model.GetMassKg() / 1000);
            if (settings.TrussMode) report.AppendFormat("Допуск распознавания опор: {0:F1} мм.\n", settings.TrussSupportToleranceMm);
            report.AppendFormat("Опорных точек от колонн: {0}, подобрано по контуру: {1}.\n",
                input.ColumnSupports, input.Supports.Count - input.ColumnSupports);
            if (settings.TrussMode && built.Supports < input.ColumnSupports)
                report.AppendLine("Некоторые точки опирания совпали после проекции на контур и закрепляют общий узел.");
            report.AppendFormat("Максимальное смещение опорного узла в плане: {0:F1} мм.\n", built.MaxSupportOffsetMm);
            var coverage = settings.VariableLoadSector == 0 ? "вся плита" : $"сектор {settings.VariableLoadSector}";
            report.AppendFormat("Нагрузки: собственный вес {0:F2} кН, постоянная {1:F2} кН, временная {2:F2} кН ({3}, {4:F1} м²).\n",
                built.SelfWeightN / 1000, built.PermanentLoadN / 1000, built.VariableLoadN / 1000,
                coverage, built.VariableLoadedAreaMm2 / 1e6);
            report.AppendLine("Стержни по уровням: " + string.Join(", ",
                built.BarsByLevel.Select((count, level) => "L" + level + ": " + count)) + ".");
            foreach (string warning in built.Warnings.Take(4)) report.AppendLine(warning);

            report.AppendFormat("Контур и опоры: {0:F3} с. Генерация КЭ-сетки: {1:F3} с.",
                input.ReadTime.TotalSeconds, watch.Elapsed.TotalSeconds);
            token.ThrowIfCancellationRequested();
            return AspArchive.Create(built, settings, report.ToString());
        }

        internal sealed class FractalInput
        {
            internal string FloorName;
            internal List<FVec3> Contour;
            internal List<FVec3> Supports;
            internal int ColumnSupports;
            internal TimeSpan ReadTime;
        }

        private static List<FVec3> ToVectors(IEnumerable<XYZ> points) =>
            points?.Select(point => new FVec3(point.X, point.Y, point.Z)).ToList();
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalSolveCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument == null) return Result.Cancelled;
            try
            {
                RevitAPI.Initialize(commandData);
                var window = AspFractalWindow.Open(commandData.Application);
                window.StartCalculation(uiDocument, window.ReadSettings());
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalStopCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            AspFractalRunner.Stop(commandData.Application.ActiveUIDocument?.Document)
                ? Result.Succeeded : Result.Cancelled;
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalResetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null) return Result.Cancelled;
            try
            {
                int skipped = AspFractalSession.ResetGeometry(doc);
                if (skipped > 0)
                    TaskDialog.Show("Фрактальная схема", $"Балок без доступных точек размещения: {skipped}.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                AspFractalWindow.Open(commandData.Application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
