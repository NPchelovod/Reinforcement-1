using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Reinforcement.OV_Panel;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class OV_Panel_GetPipes : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                RevitModelessWindow.Show(commandData.Application, session => new OV_AERO_WPF());
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = "Не удалось открыть окно аэродинамического расчёта. " + error.Message;
                return Result.Failed;
            }
        }
    }
}
