using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Worksets
{
    [Transaction(TransactionMode.Manual)]
    public class CmdWorksetManager : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var application = commandData.Application;
                var document = application.ActiveUIDocument?.Document;
                if (document == null || document.IsFamilyDocument)
                {
                    message = "Откройте проект Revit.";
                    return Result.Failed;
                }

                RevitModelessWindow.Show(application, session => new WorksetManagerWindow(session));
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
