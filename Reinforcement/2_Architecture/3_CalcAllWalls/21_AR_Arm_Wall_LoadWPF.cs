using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;


namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class AR_Arm_Wall_LoadWPF : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {

           
            try
            {
                RevitAPI.Initialize(commandData);
                RevitModelessWindow.Show(commandData.Application,
                    session => new CalculateArmWalls(session.Document, session));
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
