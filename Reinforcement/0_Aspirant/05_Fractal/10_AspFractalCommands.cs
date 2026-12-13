using System;
using System.Collections.Generic;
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
                TaskDialog.Show("Фрактальная схема построена", Build(uiDocument, AspFractalSettings.Load()));
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        internal static string Build(UIDocument uiDocument, AspFractalSettings settings)
        {
            AspFractalSession.CheckIdle();
            RevitAPI.Initialize(uiDocument.Application);
            var floors = uiDocument.Selection.GetElementIds()
                .Where(id => uiDocument.Document.GetElement(id) is Floor).ToList();
            if (floors.Count > 1)
                throw new InvalidOperationException("Для построения выделите одну плиту.");

            var places = GetOpors.GetInitialPlaces();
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

            var built = FractalGridBuilder.Build(ToVectors(contour.OuterContourMm), ToVectors(place.OporsMm), settings);
            if (built.Supports == 0)
                throw new InvalidOperationException("В расчётной сетке не назначены опоры.");

            var report = new StringBuilder();
            report.AppendLine("Плита: " + contour.FloorName);
            report.AppendLine(built.Geometry == FractalGeometry.Flat
                ? $"Плоская двухпоясная решётка, строительная высота {built.StructuralDepthMm:F0} мм."
                : "Однослойный купол.");
            report.AppendFormat("Площадь в плане {0:F1} м². Треугольников {1}, глубина {2}.\n",
                built.AreaMm2 / 1e6, built.Triangles, built.MaxLevel);
            report.AppendFormat("Узлов {0}, стержней {1}, закреплённых узлов {2}. Масса {3:F2} т.\n",
                built.Model.Nodes.Count, built.Model.Bars.Count, built.Supports, built.Model.GetMassKg() / 1000);
            report.AppendFormat("Опорных точек от колонн: {0}, подобрано по контуру: {1}.\n",
                place.ColumnSupportCount, place.OporsMm.Count - place.ColumnSupportCount);
            report.AppendFormat("Максимальное смещение опорного узла в плане: {0:F1} мм.\n", built.MaxSupportOffsetMm);
            var coverage = settings.VariableLoadSector == 0 ? "вся плита" : $"сектор {settings.VariableLoadSector}";
            report.AppendFormat("Нагрузки: собственный вес {0:F2} кН, постоянная {1:F2} кН, временная {2:F2} кН ({3}, {4:F1} м²).\n",
                built.SelfWeightN / 1000, built.PermanentLoadN / 1000, built.VariableLoadN / 1000,
                coverage, built.VariableLoadedAreaMm2 / 1e6);
            report.AppendLine("Стержни по уровням: " + string.Join(", ",
                built.BarsByLevel.Select((count, level) => "L" + level + ": " + count)) + ".");
            foreach (string warning in built.Warnings.Take(4)) report.AppendLine(warning);

            string summary = report.ToString().TrimEnd();
            int missingSections = AspFractalSession.Replace(uiDocument.Document, built, settings, summary);
            if (missingSections > 0)
                summary += $"\nУ {missingSections} стержней не удалось заполнить стороны сечения. Проверьте параметры экземпляра семейства.";
            return summary;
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
