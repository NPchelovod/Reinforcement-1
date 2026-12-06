using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{


    [Transaction(TransactionMode.Manual)]
    public class ExportImport : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                RevitModelessWindow.Show(commandData.Application, session => new ExcelImportWindow(session));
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
