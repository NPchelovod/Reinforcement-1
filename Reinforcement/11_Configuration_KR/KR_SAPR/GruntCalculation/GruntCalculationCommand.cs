using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class GruntCalculationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication application = commandData == null ? null : commandData.Application;
                if (application == null || application.ActiveUIDocument == null ||
                    application.ActiveUIDocument.Document == null)
                {
                    message = "Откройте проект Revit перед запуском обработки грунта.";
                    return Result.Failed;
                }

                RevitModelessWindow.Show(application, session => new GruntCalculationWindow(session));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                try { AppErrors.LogError(error); } catch { }
                message = error.Message;
                return Result.Failed;
            }
        }
    }
}
