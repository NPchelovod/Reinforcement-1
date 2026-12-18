using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class RenameProjectViewsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (commandData.Application.ActiveUIDocument == null)
            {
                message = "Откройте проект Revit.";
                return Result.Cancelled;
            }

            try
            {
                var window = RevitModelessWindow.Show(commandData.Application, session => new RenameProjectViewsWindow(session));
                window.EnsureLoaded();
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = error.Message;
                return Result.Failed;
            }
        }
    }

    internal static class ProjectViewRenamer
    {
        internal static List<ViewRenameRow> Load(Document doc)
        {
            var sheetNumbersByView = GetSheetNumbers(doc);
            using (var collector = new FilteredElementCollector(doc))
            {
                return collector.OfClass(typeof(View)).Cast<View>()
                    .Where(IsProjectView)
                    .Select(view => new ViewRenameRow(view.Id.Value, view.Name,
                        sheetNumbersByView.TryGetValue(view.Id, out SortedSet<string> numbers)
                            ? string.Join(", ", numbers)
                            : string.Empty))
                    .ToList();
            }
        }

        private static bool IsProjectView(View view)
        {
            if (view == null || view.IsTemplate || view is ViewSheet) return false;
            switch (view.ViewType)
            {
                case ViewType.Undefined:
                case ViewType.ProjectBrowser:
                case ViewType.SystemBrowser:
                case ViewType.Internal:
                    return false;
            }
            return !(view is ViewSchedule schedule) ||
                (!schedule.IsTitleblockRevisionSchedule && !schedule.IsInternalKeynoteSchedule);
        }

        private static Dictionary<ElementId, SortedSet<string>> GetSheetNumbers(Document doc)
        {
            var byView = new Dictionary<ElementId, SortedSet<string>>();
            var sheets = new Dictionary<ElementId, string>();
            void Link(ElementId viewId, string number)
            {
                if (viewId == null || viewId == ElementId.InvalidElementId) return;
                if (!byView.TryGetValue(viewId, out SortedSet<string> numbers))
                {
                    numbers = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
                    byView.Add(viewId, numbers);
                }
                numbers.Add(number);
            }

            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (ViewSheet sheet in collector.OfClass(typeof(ViewSheet)))
                {
                    if (sheet.IsPlaceholder) continue;
                    sheets.Add(sheet.Id, sheet.SheetNumber);
                    foreach (ElementId viewId in sheet.GetAllPlacedViews())
                        Link(viewId, sheet.SheetNumber);
                }
            }
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (ScheduleSheetInstance instance in collector.OfClass(typeof(ScheduleSheetInstance)))
                {
                    if (!instance.IsTitleblockRevisionSchedule &&
                        sheets.TryGetValue(instance.OwnerViewId, out string number))
                        Link(instance.ScheduleId, number);
                }
            }
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (PanelScheduleSheetInstance instance in collector.OfClass(typeof(PanelScheduleSheetInstance)))
                {
                    if (sheets.TryGetValue(instance.OwnerViewId, out string number))
                        Link(instance.ScheduleId, number);
                }
            }
            return byView;
        }

        internal static void Apply(Document doc, IReadOnlyList<ViewRenameEdit> edits)
        {
            var views = new List<(View View, ViewRenameEdit Edit)>(edits.Count);
            foreach (ViewRenameEdit edit in edits)
            {
                var view = doc.GetElement(new ElementId(edit.Id)) as View;
                if (!IsProjectView(view))
                    throw new InvalidOperationException($"Вид «{edit.OldName}» недоступен. Обновите список.");
                if (!string.Equals(view.Name, edit.OldName, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Имя вида «{edit.OldName}» уже изменилось на «{view.Name}». Обновите список.");
                if (string.IsNullOrWhiteSpace(edit.NewName) || !NamingUtils.IsValidName(edit.NewName))
                    throw new InvalidOperationException($"Недопустимое имя для вида «{edit.OldName}»: «{edit.NewName}».");

                views.Add((view, edit));
            }

            // Освобождаем имена, на которые ссылаются другие строки, включая обмен и смену регистра.
            var requestedNames = new HashSet<string>(edits.Select(edit => edit.NewName), StringComparer.OrdinalIgnoreCase);
            using (var transaction = new Transaction(doc, "Переименовать виды"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал переименование.");

                try
                {
                    foreach (var entry in views)
                    {
                        if (requestedNames.Contains(entry.Edit.OldName))
                            SetName(entry.View, entry.Edit, "ENS BIM " + Guid.NewGuid().ToString("N"));
                    }

                    foreach (var entry in views)
                        SetName(entry.View, entry.Edit, entry.Edit.NewName);

                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не сохранил переименование видов.");
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw;
                }
            }
        }

        private static void SetName(View view, ViewRenameEdit edit, string name)
        {
            try
            {
                view.Name = name;
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"«{edit.OldName}» → «{edit.NewName}». {error.Message}", error);
            }
        }

        internal static string ReplaceText(string name, string find, string replacement)
        {
            if (string.IsNullOrEmpty(find)) return name;

            int start = 0;
            int match = name.IndexOf(find, StringComparison.OrdinalIgnoreCase);
            if (match < 0) return name;

            var result = new StringBuilder(name.Length);
            while (match >= 0)
            {
                result.Append(name, start, match - start);
                result.Append(replacement);
                start = match + find.Length;
                match = name.IndexOf(find, start, StringComparison.OrdinalIgnoreCase);
            }
            return result.Append(name, start, name.Length - start).ToString();
        }
    }

    internal readonly struct ViewRenameEdit
    {
        internal ViewRenameEdit(long id, string oldName, string newName)
        {
            Id = id;
            OldName = oldName;
            NewName = newName;
        }

        internal long Id { get; }
        internal string OldName { get; }
        internal string NewName { get; }
    }

    public sealed class ViewRenameRow : INotifyPropertyChanged
    {
        private string _newName = string.Empty;

        internal ViewRenameRow(long id, string oldName, string sheetNumbers)
        {
            Id = id;
            OldName = oldName;
            SheetNumbers = sheetNumbers;
        }

        internal long Id { get; }
        public string OldName { get; private set; }
        public string SheetNumbers { get; }
        public string NewName
        {
            get => _newName;
            set
            {
                value = value ?? string.Empty;
                if (_newName == value) return;
                _newName = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewName)));
            }
        }

        internal bool HasEdit => !string.IsNullOrWhiteSpace(NewName) &&
            !string.Equals(OldName, NewName.Trim(), StringComparison.Ordinal);

        internal void Accept(string name)
        {
            OldName = name;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OldName)));
            NewName = string.Empty;
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
