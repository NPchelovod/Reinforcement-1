using System;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LiraSapr.UI;

namespace LiraSapr.Commands
{
    [Transaction(TransactionMode.ReadOnly)]
    public class SaprCreateDwgCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var app = commandData.Application;
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument)
                {
                    TaskDialog.Show("Подложки САПФИР", "Откройте проект КР.");
                    return Result.Cancelled;
                }
                var window = new SaprExportWindow(doc);
                new WindowInteropHelper(window) { Owner = app.MainWindowHandle };
                window.ShowDialog();
                return window.Exported ? Result.Succeeded : Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
