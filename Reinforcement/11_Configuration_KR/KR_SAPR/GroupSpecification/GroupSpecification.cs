using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Reinforcement.CopySelectedSchedules;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class GroupSpecification : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return CommandCopySelectedSchedules.ShowEditor(commandData.Application, copy: false);
        }
    }
}
