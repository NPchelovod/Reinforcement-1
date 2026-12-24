using System;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class RebarAnchorageCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                UIApplication application = commandData == null ? null : commandData.Application;
                var window = new RebarAnchorageWindow();
                if (application != null)
                    new WindowInteropHelper(window).Owner = application.MainWindowHandle;
                window.ShowDialog();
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
