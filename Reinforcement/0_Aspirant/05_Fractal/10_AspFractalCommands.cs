using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows.Interop;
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
            var uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null) return Result.Cancelled;
            if (AspFractalRunner.IsRunning)
            {
                TaskDialog.Show("Фрактальная схема", "Остановите расчёт и дождитесь его завершения.");
                return Result.Cancelled;
            }

            RevitAPI.Initialize(commandData);
            try
            {
                var places = GetOpors.GetInitialPlaces();
                if (places == null || places.Count == 0)
                {
                    TaskDialog.Show("Фрактальная схема", "На активном виде не найдены плиты с опорными точками.");
                    return Result.Cancelled;
                }

                var selected = uidoc.Selection.GetElementIds();
                var picked = places.Where(place => selected.Contains(place.FloorContourData.FloorId)).ToList();
                var placeData = picked.Count == 1 ? picked[0] : places.Count == 1 ? places[0] : null;
                if (placeData == null)
                {
                    TaskDialog.Show("Фрактальная схема", "Выберите одну плиту на активном виде и запустите «Фрактал».");
                    return Result.Cancelled;
                }

                var contour = placeData.FloorContourData;
                if (contour.InnerLoopsMm != null && contour.InnerLoopsMm.Count > 0)
                {
                    TaskDialog.Show("Фрактальная схема", "Для построения выберите плиту без внутренних проёмов.");
                    return Result.Cancelled;
                }
                var built = FractalGridBuilder.Build(ToVectors(contour.OuterContourMm),
                    ToVectors(placeData.OporsMm), AspFractalSettings.Load());
                if (built.Supports == 0)
                {
                    TaskDialog.Show("Фрактальная схема", "В расчётной сетке не назначены опоры.");
                    return Result.Cancelled;
                }

                AspFractalSession.Replace(uidoc.Document, built.Model);
                AspFractalSession.CloseWindow();

                var report = new StringBuilder();
                report.AppendLine("Плита: " + contour.FloorName);
                report.AppendFormat("Площадь в плане {0:F1} м². Треугольников {1}, глубина {2}.\n",
                    built.AreaMm2 / 1e6, built.Triangles, built.MaxLevel);
                report.AppendFormat("Узлов {0}, стержней {1}, опор {2}. Масса {3:F2} т.\n",
                    built.Model.Nodes.Count, built.Model.Bars.Count, built.Supports,
                    built.Model.GetMassKg() / 1000.0);
                report.AppendLine("Стержни по уровням: " + string.Join(", ",
                    built.BarsByLevel.Select((count, level) => "L" + level + ": " + count)) + ".");
                foreach (string warning in built.Warnings.Take(4)) report.AppendLine(warning);

                TaskDialog.Show("Фрактальная схема построена", report.ToString());
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static List<FVec3> ToVectors(IEnumerable<XYZ> points)
        {
            return points?.Select(point => new FVec3(point.X, point.Y, point.Z)).ToList();
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalSolveCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var uidoc = commandData.Application.ActiveUIDocument;
            var doc = uidoc?.Document;
            var scheme = AspFractalSession.GetScheme(doc);
            if (scheme == null)
            {
                TaskDialog.Show("Фрактальная схема", "Постройте схему в активном документе кнопкой «Фрактал».");
                return Result.Cancelled;
            }
            if (AspFractalRunner.IsRunning)
            {
                TaskDialog.Show("Фрактальная схема", "Расчёт уже выполняется.");
                return Result.Cancelled;
            }

            RevitAPI.Initialize(commandData);
            var selected = uidoc.Selection.GetElementIds();
            var picked = scheme.Bindings.Where(binding => selected.Contains(binding.BeamId)).ToList();
            if (picked.Count > 1)
            {
                TaskDialog.Show("Фрактальная схема", "Для ручного сценария выберите один стержень решётки.");
                return Result.Cancelled;
            }

            try
            {
                AspFractalSession.CloseWindow();
                var model = scheme.Model;
                var settings = AspFractalSettings.Load();
                var beamIds = new long[model.Bars.Count];
                foreach (var binding in scheme.Bindings)
                    beamIds[binding.BarIndex] = binding.BeamId.Value;

                var window = new AspFractalWindow(AspFractalRunner.Stop);
                window.SetStatus("Подготовка расчёта…");
                window.SetDetail(string.Format("Стержней {0}, узлов {1}.", model.Bars.Count, model.Nodes.Count));
                new WindowInteropHelper(window).Owner = commandData.Application.MainWindowHandle;
                AspFractalSession.Window = window;
                window.Show();
                AspFractalRunner.Start(doc, model, settings, picked.Count == 1 ? picked[0].BarIndex : -1,
                    beamIds, window);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AspFractalSession.CloseWindow();
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalStopCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!AspFractalRunner.IsRunning) return Result.Cancelled;
            AspFractalRunner.Stop();
            AspFractalSession.Window?.SetStatus("Остановка…");
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class AspFractalResetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var doc = commandData.Application.ActiveUIDocument?.Document;
            if (AspFractalSession.GetScheme(doc) == null)
            {
                TaskDialog.Show("Фрактальная схема", "В активном документе нет расчётной схемы.");
                return Result.Cancelled;
            }
            if (AspFractalRunner.IsRunning)
            {
                TaskDialog.Show("Фрактальная схема", "Остановите расчёт и дождитесь его завершения.");
                return Result.Cancelled;
            }

            try
            {
                int skipped = AspFractalSession.ResetGeometry(doc);
                AspFractalSession.CloseWindow();
                if (skipped > 0)
                    TaskDialog.Show("Фрактальная схема", "Нет точек размещения у балок: " + skipped + ".");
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
            AspFractalSettings.Load();
            try
            {
                Process.Start(new ProcessStartInfo("notepad.exe",
                    "\"" + AspFractalSettings.SettingsPath + "\"") { UseShellExecute = true });
            }
            catch
            {
                TaskDialog.Show("Фрактальная схема", "Файл настроек:\n" + AspFractalSettings.SettingsPath);
            }
            return Result.Succeeded;
        }
    }
}
