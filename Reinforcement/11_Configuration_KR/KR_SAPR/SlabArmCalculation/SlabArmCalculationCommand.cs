using System;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class SlabArmCalculationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication application = commandData == null ? null : commandData.Application;
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null || uiDocument.Document == null)
                {
                    message = "Откройте проект Revit перед запуском расчёта.";
                    return Result.Failed;
                }

                ElementId selectedFloorId = null;
                foreach (ElementId id in uiDocument.Selection.GetElementIds())
                {
                    if (uiDocument.Document.GetElement(id) is Floor)
                    {
                        selectedFloorId = id;
                        break;
                    }
                }

                RevitModelessWindow.Show(application,
                    session => new SlabArmCalculationWindow(session, selectedFloorId));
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
