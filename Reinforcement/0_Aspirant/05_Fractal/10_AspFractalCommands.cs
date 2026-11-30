using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    /// <summary>
    /// Перекрытие → пространственная фрактальная решётка.
    /// Берёт плиту и опоры с активного вида, строит вложенную схему с уменьшением
    /// жёсткости по уровням и создаёт по её стержням адаптивные балки.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class AspFractalBuildCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            var doc = RevitAPI.Document;
            var settings = AspFractalSettings.Load();

            List<PlaceData> places;
            try
            {
                places = GetOpors.GetInitialPlaces();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Фрактальная схема", "Ошибка сбора плит и опор: " + ex.Message);
                return Result.Failed;
            }

            if (places == null || places.Count == 0)
            {
                TaskDialog.Show("Фрактальная схема",
                    "На активном виде не найдены плиты перекрытия с опорами.\n\n" +
                    "Откройте план с плитой и колоннами (или точками опор) и повторите.");
                return Result.Cancelled;
            }

            var place = places[0];
            FractalBuildResult built;
            try
            {
                built = FractalGridBuilder.Build(place.FloorContourData.OuterContourMm,
                                                 place.OporsMm, settings);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Фрактальная схема", "Не удалось построить схему: " + ex.Message);
                return Result.Failed;
            }

            if (built.Model.Bars.Count == 0)
            {
                TaskDialog.Show("Фрактальная схема", "Схема построена, но стержней нет.");
                return Result.Cancelled;
            }

            var bindings = new List<FBeamBinding>();
            try
            {
                AspFractalSession.DeleteBeams(doc);
                AspFractalSession.Model = built.Model;
                AspFractalSession.BuildResult = built;
                AspFractalSession.Document = doc;
                AspFractalSession.U = null;
                AspFractalSession.Factor = 0;
                AspFractalSession.LastError = null;
                AspFractalSession.ApplyFailures = 0;

                bindings = AspFractalSession.CreateBeams(doc, built.Model);
                AspFractalSession.Bindings.Clear();
                AspFractalSession.Bindings.AddRange(bindings);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Фрактальная схема", "Ошибка создания балок: " + ex.Message);
                return Result.Failed;
            }

            var sb = new StringBuilder();
            sb.AppendLine("Плита: " + (place.FloorContourData.FloorName ?? "?"));
            sb.AppendLine(string.Format("Площадь: {0:F1} м²; треугольников: {1}; глубина: {2}.",
                built.AreaMm2 / 1e6, built.Triangles, built.MaxLevel));
            sb.AppendLine(string.Format("Узлов: {0}; стержней: {1}; опор: {2}.",
                built.Model.Nodes.Count, built.Model.Bars.Count, built.Supports));
            sb.AppendLine("Стержней по уровням: " + LevelsToString(built.BarsByLevel));
            sb.AppendLine(string.Format("Масса схемы: {0:F2} т.", built.Model.GetMassKg() / 1000.0));
            sb.AppendLine(string.Format("Создано адаптивных балок: {0}.", bindings.Count));
            if (bindings.Count < built.Model.Bars.Count)
                sb.AppendLine("Часть балок не создана — смотрите журнал ошибок.");
            if (built.Warnings.Count > 0)
            {
                sb.AppendLine();
                int count = Math.Min(4, built.Warnings.Count);
                for (int i = 0; i < count; i++) sb.AppendLine("• " + built.Warnings[i]);
            }
            sb.AppendLine();
            sb.AppendLine("Дальше — кнопка «Расчёт».");

            TaskDialog.Show("Фрактальная схема построена", sb.ToString());
            return Result.Succeeded;
        }

        private static string LevelsToString(int[] barsByLevel)
        {
            if (barsByLevel == null) return "—";
            var sb = new StringBuilder();
            for (int i = 0; i < barsByLevel.Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append("L" + i + ": " + barsByLevel[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>Расчёт фрактальной схемы матрицей жёсткости с пошаговым деформированием.</summary>
    [Transaction(TransactionMode.Manual)]
    public class AspFractalSolveCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);

            if (!AspFractalSession.HasModel)
            {
                TaskDialog.Show("Фрактальная схема",
                    "Схема ещё не построена. Нажмите «Фрактал».");
                return Result.Cancelled;
            }

            try
            {
                if (AspFractalSession.Cancellation != null) AspFractalSession.Cancellation.Cancel();
                AspFractalSession.CloseWindow();

                var settings = AspFractalSettings.Load();
                var model = AspFractalSession.Model;

                var window = new AspFractalWindow(Stop);
                window.SetStatus("Подготовка расчёта…");
                window.SetDetail(string.Format("Стержней: {0}; узлов: {1}.",
                    model.Bars.Count, model.Nodes.Count));
                AspFractalSession.Window = window;

                try
                {
                    var helper = new WindowInteropHelper(window);
                    helper.Owner = RevitAPI.UiApplication.MainWindowHandle;
                }
                catch
                {
                }

                window.Show();
                AspFractalRunner.Start(model, settings);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                TaskDialog.Show("Фрактальная схема", "Ошибка запуска расчёта: " + ex.Message);
                return Result.Failed;
            }
        }

        private static void Stop()
        {
            if (AspFractalSession.Cancellation != null) AspFractalSession.Cancellation.Cancel();
        }
    }

    /// <summary>Остановить расчёт.</summary>
    [Transaction(TransactionMode.Manual)]
    public class AspFractalStopCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (AspFractalSession.Cancellation != null) AspFractalSession.Cancellation.Cancel();
            if (AspFractalSession.Window != null) AspFractalSession.Window.SetStatus("Остановка…");
            return Result.Succeeded;
        }
    }

    /// <summary>Вернуть балки в исходное положение.</summary>
    [Transaction(TransactionMode.Manual)]
    public class AspFractalResetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            try
            {
                if (AspFractalSession.Cancellation != null) AspFractalSession.Cancellation.Cancel();
                var doc = RevitAPI.Document;

                if (AspFractalSession.Model == null)
                {
                    TaskDialog.Show("Фрактальная схема", "Схема ещё не построена.");
                    return Result.Cancelled;
                }

                if (AspFractalSession.U == null)
                    AspFractalSession.U = new double[AspFractalSession.Model.DofCount];

                AspFractalSession.Apply(doc, 0.0);
                AspFractalSession.Factor = 0;
                AspFractalSession.U = null;
                AspFractalSession.CloseWindow();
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

    /// <summary>Открыть файл параметров фрактальной схемы.</summary>
    [Transaction(TransactionMode.Manual)]
    public class AspFractalSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var settings = AspFractalSettings.Load();
            settings.Save();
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
