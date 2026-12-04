using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CalculateSteelConsumptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            var win = new SteelCalculationWindow();
            win.ShowDialog();
            return Result.Succeeded;
        }
    }
}