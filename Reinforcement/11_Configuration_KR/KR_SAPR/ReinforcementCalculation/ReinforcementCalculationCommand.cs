using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ReinforcementCalculationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication application = commandData == null ? null : commandData.Application;
                UIDocument uiDocument = application == null ? null : application.ActiveUIDocument;
                if (uiDocument == null || uiDocument.Document == null || uiDocument.Document.IsFamilyDocument)
                {
                    message = "Откройте проект Revit перед запуском расчёта.";
                    return Result.Failed;
                }

                ElementId floorId = null;
                ElementId wallId = null;
                Floor selectedFloor = null;
                foreach (ElementId id in uiDocument.Selection.GetElementIds())
                {
                    Element element = uiDocument.Document.GetElement(id);
                    if (element is Wall && wallId == null)
                    {
                        wallId = id;
                    }
                    if (element is Floor floor && floorId == null)
                    {
                        floorId = id;
                        selectedFloor = floor;
                    }
                }

                int initialTab = 0;
                if (wallId != null)
                {
                    initialTab = 1;
                }
                else if (selectedFloor != null)
                {
                    string typeName = (SlabRevitGeometry.GetTypeName(selectedFloor) ?? "").ToLowerInvariant();
                    if (selectedFloor.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralFoundation ||
                        typeName.Contains("ростверк") ||
                        typeName.Contains("фунд") || typeName.Contains("фпм"))
                        initialTab = 2;
                }

                RevitModelessWindow.Show(application,
                    session => new ReinforcementCalculationWindow(session, floorId, wallId, initialTab));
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
