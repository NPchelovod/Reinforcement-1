using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.CopySelectedSchedules
{
    [Transaction(TransactionMode.Manual)]
    public class CommandCopySelectedSchedules : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return ShowEditor(commandData.Application, copy: true);
        }

        internal static Result ShowEditor(UIApplication application, bool copy)
        {
            UIDocument uiDocument = application.ActiveUIDocument;
            if (uiDocument == null)
                return Result.Cancelled;

            Document document = uiDocument.Document;
            ICollection<ElementId> selection = uiDocument.Selection.GetElementIds();
            var sourceIds = selection.Select(id => document.GetElement(id))
                .Select(element => element is ViewSchedule ? element.Id : (element as ScheduleSheetInstance)?.ScheduleId)
                .Where(id => id != null)
                .Distinct()
                .ToList();
            if (selection.Count == 0 && uiDocument.ActiveView is ViewSchedule activeSchedule)
                sourceIds.Add(activeSchedule.Id);

            var schedules = sourceIds.Select(id => document.GetElement(id)).OfType<ViewSchedule>()
                .Where(schedule => !schedule.IsTemplate && !schedule.IsTitleblockRevisionSchedule &&
                    !schedule.IsInternalKeynoteSchedule && (!copy || schedule.CanViewBeDuplicated(ViewDuplicateOption.Duplicate)))
                .OrderBy(schedule => schedule.Name)
                .ToList();
            if (schedules.Count == 0)
            {
                TaskDialog.Show("ЕС BIM", "Выделите спецификации в диспетчере проекта или на листе либо откройте нужную спецификацию.");
                return Result.Cancelled;
            }

            var viewModel = new ViewModelCopySelectedSchedules(document, schedules, copy);
            var window = new ViewCopySelectedSchedules(viewModel);
            new WindowInteropHelper(window) { Owner = application.MainWindowHandle };
            return window.ShowDialog() == true ? Result.Succeeded : Result.Cancelled;
        }
    }
}
