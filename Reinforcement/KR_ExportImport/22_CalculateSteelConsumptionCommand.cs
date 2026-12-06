using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    /// <summary>
    /// Команда «Расчёт расхода стали (ВРС)».
    /// <para>
    /// Открывает окно выбора спецификаций арматуры, считает
    /// <see cref="ECArmElement"/> по каждой строке и показывает
    /// <see cref="SteelReportWindow"/> с итоговым армированием.
    /// Оттуда же — выгрузка ВРС в Excel через 31_ExportToExcellBetter.
    /// </para>
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class CalculateSteelConsumptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);

                Document doc = null;
                if (commandData != null && commandData.Application != null
                    && commandData.Application.ActiveUIDocument != null)
                {
                    doc = commandData.Application.ActiveUIDocument.Document;
                }
                if (doc == null) doc = RevitAPI.Document;

                if (doc == null)
                {
                    message = "Нет открытого документа Revit.";
                    TaskDialog.Show("Расчёт расхода стали", message);
                    return Result.Failed;
                }

                RevitModelessWindow.Show(commandData.Application, session => new SteelCalculationWindow(session));

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                TaskDialog.Show("Расчёт расхода стали",
                    "Не удалось выполнить расчёт:\n" + ex.Message);
                return Result.Failed;
            }
        }
    }
}
