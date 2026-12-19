using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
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

    internal enum NameFragmentOccurrence
    {
        All,
        First,
        Last
    }

    internal static class ProjectViewRenamer
    {
        private const string ProjectSectionParameter = "ADSK_Штамп_Раздел проекта";
        private const string SheetAuthorParameter = "ADSK_Штамп_1 фамилия";

        internal static List<ViewRenameRow> Load(Document doc)
        {
            var placements = GetPlacements(doc);
            var rows = new List<ViewRenameRow>();
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (View view in collector.OfClass(typeof(View)).Cast<View>().Where(IsProjectView))
                {
                    long id = view.Id.Value;
                    string name = view.Name;
                    Parameter parameter = GetTextParameter(view, BuiltInParameter.VIEW_DESCRIPTION);
                    string title = parameter?.AsString() ?? string.Empty;
                    bool canEditTitle = parameter != null && !parameter.IsReadOnly;
                    if (placements.TryGetValue(view.Id, out var onSheets))
                        rows.AddRange(onSheets.Select(placement => new ViewRenameRow(id, name, placement, title, canEditTitle)));
                    else
                        rows.Add(new ViewRenameRow(id, name, null, title, canEditTitle));
                }
            }
            return rows;
        }

        internal static void Open(UIDocument uiDoc, long id, bool openSheet)
        {
            var view = uiDoc.Document.GetElement(new ElementId(id)) as View;
            if (openSheet ? !(view is ViewSheet sheet) || sheet.IsPlaceholder : !IsProjectView(view))
                throw new InvalidOperationException("Выбранный вид или лист недоступен. Обновите список.");
            if (uiDoc.ActiveView?.Id != view.Id)
                uiDoc.RequestViewChange(view);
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

        private static Dictionary<ElementId, List<ViewSheetPlacement>> GetPlacements(Document doc)
        {
            var byView = new Dictionary<ElementId, List<ViewSheetPlacement>>();
            var sheets = new Dictionary<ElementId, ViewSheetPlacement>();
            void Link(ElementId viewId, ViewSheetPlacement placement)
            {
                if (viewId == null || viewId == ElementId.InvalidElementId) return;
                if (!byView.TryGetValue(viewId, out var list))
                {
                    list = new List<ViewSheetPlacement>();
                    byView.Add(viewId, list);
                }
                if (placement.ViewportId.HasValue || !list.Contains(placement))
                    list.Add(placement);
            }

            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (ViewSheet sheet in collector.OfClass(typeof(ViewSheet)))
                {
                    if (sheet.IsPlaceholder) continue;
                    var sheetInfo = new ViewSheetPlacement(sheet.Id.Value, sheet.SheetNumber,
                        ParameterCache.ReadValueOrNull(sheet.LookupParameter(ProjectSectionParameter)),
                        ParameterCache.ReadValueOrNull(sheet.LookupParameter(SheetAuthorParameter)));
                    sheets.Add(sheet.Id, sheetInfo);
                    foreach (ElementId id in sheet.GetAllViewports())
                    {
                        if (!(doc.GetElement(id) is Viewport viewport)) continue;
                        Parameter number = GetTextParameter(viewport, BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                        Link(viewport.ViewId, new ViewSheetPlacement(sheetInfo.SheetId, sheetInfo.SheetNumber,
                            sheetInfo.ProjectSection, sheetInfo.SheetAuthor, id.Value, number?.AsString(),
                            number != null && !number.IsReadOnly));
                    }
                }
            }
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (ScheduleSheetInstance instance in collector.OfClass(typeof(ScheduleSheetInstance)))
                {
                    if (!instance.IsTitleblockRevisionSchedule &&
                        sheets.TryGetValue(instance.OwnerViewId, out var sheetInfo))
                        Link(instance.ScheduleId, sheetInfo);
                }
            }
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (PanelScheduleSheetInstance instance in collector.OfClass(typeof(PanelScheduleSheetInstance)))
                {
                    if (sheets.TryGetValue(instance.OwnerViewId, out var sheetInfo))
                        Link(instance.ScheduleId, sheetInfo);
                }
            }
            return byView;
        }

        internal static void Apply(Document doc, IReadOnlyList<ViewRenameEdit> edits, bool isRollback = false)
        {
            var names = new List<(View View, ViewRenameEdit Edit)>();
            var titles = new List<(Parameter Parameter, ViewRenameEdit Edit)>();
            foreach (var group in edits.Where(edit => edit.NewName != null || edit.NewSheetTitle != null)
                .GroupBy(edit => edit.Id))
            {
                var view = doc.GetElement(new ElementId(group.Key)) as View;
                if (!IsProjectView(view))
                    throw new InvalidOperationException($"Вид «{group.First().OldName}» недоступен. Обновите список.");

                ViewRenameEdit nameEdit = group.FirstOrDefault(edit => edit.NewName != null);
                if (nameEdit.NewName != null)
                {
                    if (group.Any(edit => edit.NewName != null && edit.NewName != nameEdit.NewName))
                        throw new InvalidOperationException($"Для вида «{view.Name}» указано несколько новых имён.");
                    if (!string.Equals(view.Name, nameEdit.OldName, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Имя вида «{nameEdit.OldName}» уже изменилось на «{view.Name}». Обновите список.");
                    if (!NamingUtils.IsValidName(nameEdit.NewName))
                        throw new InvalidOperationException($"Недопустимое имя для вида «{nameEdit.OldName}»: «{nameEdit.NewName}».");

                    names.Add((view, nameEdit));
                }

                ViewRenameEdit titleEdit = group.FirstOrDefault(edit => edit.NewSheetTitle != null);
                if (titleEdit.NewSheetTitle != null)
                {
                    if (group.Any(edit => edit.NewSheetTitle != null && edit.NewSheetTitle != titleEdit.NewSheetTitle))
                        throw new InvalidOperationException($"Для вида «{view.Name}» указано несколько новых заголовков.");
                    Parameter parameter = GetTextParameter(view, BuiltInParameter.VIEW_DESCRIPTION);
                    if (parameter == null || parameter.IsReadOnly ||
                        !string.Equals(parameter.AsString() ?? string.Empty, titleEdit.OldSheetTitle, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Заголовок на листе у вида «{view.Name}» изменился или недоступен. Обновите список.");

                    titles.Add((parameter, titleEdit));
                }
            }

            var numbers = PlanNumbers(doc, edits);
            var requestedNames = new HashSet<string>(names.Select(entry => entry.Edit.NewName), StringComparer.OrdinalIgnoreCase);
            using (var transaction = new Transaction(doc, isRollback ? "Откатить изменения видов" : "Изменить виды"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не начал изменение видов.");

                try
                {
                    foreach (var entry in names)
                    {
                        if (requestedNames.Contains(entry.Edit.OldName))
                            SetName(entry.View, entry.Edit, "ENS BIM " + Guid.NewGuid().ToString("N"));
                    }

                    foreach (var entry in numbers)
                    {
                        if (entry.Temporary != null)
                            SetNumber(entry.Parameter, entry.Edit, entry.Temporary);
                    }

                    foreach (var entry in names)
                        SetName(entry.View, entry.Edit, entry.Edit.NewName);

                    foreach (var entry in numbers)
                        SetNumber(entry.Parameter, entry.Edit, entry.Edit.NewDetailNumber);

                    foreach (var entry in titles)
                        SetSheetTitle(entry.Parameter, entry.Edit);

                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не сохранил изменения видов.");
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started)
                        transaction.RollBack();
                    throw;
                }
            }
        }

        private static List<(Parameter Parameter, ViewRenameEdit Edit, string Temporary)> PlanNumbers(
            Document doc, IReadOnlyList<ViewRenameEdit> edits)
        {
            var plan = new List<(Parameter Parameter, ViewRenameEdit Edit, string Temporary)>();
            foreach (var group in edits.Where(edit => edit.NewDetailNumber != null).GroupBy(edit => edit.SheetId))
            {
                var sheet = group.Key.HasValue ? doc.GetElement(new ElementId(group.Key.Value)) as ViewSheet : null;
                if (sheet == null || sheet.IsPlaceholder)
                    throw new InvalidOperationException("Лист для изменения номера недоступен. Обновите список.");

                var pending = group.ToDictionary(edit => new ElementId(edit.ViewportId.Value));
                var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var sheetEdits = new List<(Parameter Parameter, ViewRenameEdit Edit)>();
                foreach (ElementId id in sheet.GetAllViewports())
                {
                    if (!(doc.GetElement(id) is Viewport viewport)) continue;
                    Parameter parameter = GetTextParameter(viewport, BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
                    string current = parameter?.AsString() ?? string.Empty;
                    reserved.Add(current);
                    if (!pending.TryGetValue(id, out ViewRenameEdit edit))
                    {
                        occupied.Add(current);
                        continue;
                    }

                    if (parameter == null || parameter.IsReadOnly || viewport.ViewId.Value != edit.Id ||
                        !string.Equals(current, edit.OldDetailNumber, StringComparison.Ordinal))
                        throw new InvalidOperationException($"Номер вида «{edit.OldName}» на листе «{sheet.SheetNumber}» изменился или недоступен. Обновите список.");

                    sheetEdits.Add((parameter, edit));
                    pending.Remove(id);
                }

                if (pending.Count > 0)
                    throw new InvalidOperationException($"Изменилось размещение видов на листе «{sheet.SheetNumber}». Обновите список.");

                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in sheetEdits)
                {
                    string target = entry.Edit.NewDetailNumber;
                    if (occupied.Contains(target))
                        throw new InvalidOperationException($"На листе «{sheet.SheetNumber}» номер «{target}» занят видом без нового номера.");
                    if (!targets.Add(target))
                        throw new InvalidOperationException($"На листе «{sheet.SheetNumber}» номер «{target}» назначен нескольким видам.");
                }
                reserved.UnionWith(targets);

                // Освобождаем номера, которые должны перейти к другой строке или сменить регистр.
                int nextTemporary = 1;
                foreach (var entry in sheetEdits)
                {
                    string temporary = null;
                    if (targets.Contains(entry.Edit.OldDetailNumber))
                    {
                        do
                        {
                            temporary = "ENS" + (nextTemporary++).ToString(CultureInfo.InvariantCulture);
                        } while (!reserved.Add(temporary));
                    }
                    plan.Add((entry.Parameter, entry.Edit, temporary));
                }
            }
            return plan;
        }

        private static Parameter GetTextParameter(Element element, BuiltInParameter id)
        {
            Parameter parameter = element.get_Parameter(id);
            return parameter?.StorageType == StorageType.String ? parameter : null;
        }

        private static void SetSheetTitle(Parameter parameter, ViewRenameEdit edit)
        {
            try
            {
                if (!parameter.Set(edit.NewSheetTitle))
                    throw new InvalidOperationException("Revit отклонил заголовок.");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"Вид «{edit.OldName}», заголовок на листе «{edit.OldSheetTitle}» → «{edit.NewSheetTitle}». {error.Message}", error);
            }
        }

        private static void SetNumber(Parameter parameter, ViewRenameEdit edit, string number)
        {
            try
            {
                if (!parameter.Set(number))
                    throw new InvalidOperationException("Revit отклонил номер.");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"Вид «{edit.OldName}», лист «{edit.SheetNumber}», номер «{edit.OldDetailNumber}» → «{edit.NewDetailNumber}». {error.Message}", error);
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

        internal static string ReplaceNameFragment(string name, string find, string replacement,
            bool discardStart, bool discardEnd, NameFragmentOccurrence occurrence)
        {
            if (find.Length == 0) return name;

            int match = occurrence == NameFragmentOccurrence.Last
                ? name.LastIndexOf(find, StringComparison.OrdinalIgnoreCase)
                : name.IndexOf(find, StringComparison.OrdinalIgnoreCase);
            if (match < 0) return name;

            var result = new StringBuilder(name.Length);
            int start = discardStart ? match : 0;
            while (match >= 0)
            {
                result.Append(name, start, match - start).Append(replacement);
                if (discardEnd) return result.ToString();

                start = match + find.Length;
                if (occurrence != NameFragmentOccurrence.All) break;

                match = name.IndexOf(find, start, StringComparison.OrdinalIgnoreCase);
            }

            return result.Append(name, start, name.Length - start).ToString();
        }
    }

    internal sealed class ViewSheetPlacement
    {
        internal ViewSheetPlacement(long sheetId, string sheetNumber, string projectSection, string sheetAuthor,
            long? viewportId = null, string detailNumber = null, bool canEditNumber = false)
        {
            SheetId = sheetId;
            SheetNumber = sheetNumber;
            ProjectSection = projectSection;
            SheetAuthor = sheetAuthor;
            ViewportId = viewportId;
            DetailNumber = detailNumber;
            CanEditNumber = canEditNumber;
        }

        internal long SheetId { get; }
        internal string SheetNumber { get; }
        internal string ProjectSection { get; }
        internal string SheetAuthor { get; }
        internal long? ViewportId { get; }
        internal string DetailNumber { get; }
        internal bool CanEditNumber { get; }
    }

    internal readonly struct ViewRenameEdit
    {
        internal ViewRenameEdit(ViewRenameRow row)
        {
            Id = row.Id;
            SheetId = row.SheetId;
            SheetNumber = row.SheetNumber;
            ViewportId = row.ViewportId;
            OldName = row.OldName;
            NewName = row.HasNameEdit ? row.NewName.Trim() : null;
            OldDetailNumber = row.OldDetailNumber;
            NewDetailNumber = row.HasNumberEdit ? row.NewDetailNumber.Trim() : null;
            OldSheetTitle = row.OldSheetTitle;
            NewSheetTitle = row.HasTitleEdit ? row.NewSheetTitle.Trim() : null;
        }

        private ViewRenameEdit(ViewRenameEdit applied)
        {
            Id = applied.Id;
            SheetId = applied.SheetId;
            SheetNumber = applied.SheetNumber;
            ViewportId = applied.ViewportId;
            OldName = applied.NewName ?? applied.OldName;
            NewName = applied.NewName != null ? applied.OldName : null;
            OldDetailNumber = applied.NewDetailNumber ?? applied.OldDetailNumber;
            NewDetailNumber = applied.NewDetailNumber != null ? applied.OldDetailNumber : null;
            OldSheetTitle = applied.NewSheetTitle ?? applied.OldSheetTitle;
            NewSheetTitle = applied.NewSheetTitle != null ? applied.OldSheetTitle : null;
        }

        internal ViewRenameEdit Reverse() => new ViewRenameEdit(this);

        internal long Id { get; }
        internal long? SheetId { get; }
        internal string SheetNumber { get; }
        internal long? ViewportId { get; }
        internal string OldName { get; }
        internal string NewName { get; }
        internal string OldDetailNumber { get; }
        internal string NewDetailNumber { get; }
        internal string OldSheetTitle { get; }
        internal string NewSheetTitle { get; }
    }

    public sealed class ViewRenameRow : INotifyPropertyChanged
    {
        private string _newName;
        private string _newDetailNumber;
        private string _newSheetTitle;

        internal ViewRenameRow(long id, string oldName, ViewSheetPlacement placement, string sheetTitle, bool canEditTitle)
        {
            Id = id;
            OldName = oldName;
            SheetId = placement?.SheetId;
            SheetNumber = placement?.SheetNumber ?? string.Empty;
            ProjectSection = placement?.ProjectSection ?? string.Empty;
            SheetAuthor = placement?.SheetAuthor ?? string.Empty;
            ViewportId = placement?.ViewportId;
            OldDetailNumber = placement?.DetailNumber ?? string.Empty;
            CanEditNumber = placement?.CanEditNumber == true;
            _newName = OldName;
            _newDetailNumber = OldDetailNumber;
            OldSheetTitle = sheetTitle;
            _newSheetTitle = sheetTitle;
            CanEditTitle = canEditTitle;
        }

        internal long Id { get; }
        internal long? SheetId { get; }
        internal long? ViewportId { get; }
        internal (long Id, long? SheetId, long? ViewportId) Key => (Id, SheetId, ViewportId);
        public string OldName { get; private set; }
        public string SheetNumber { get; }
        public string ProjectSection { get; }
        public string SheetAuthor { get; }
        public string OldDetailNumber { get; private set; }
        public bool CanEditNumber { get; }
        public string OldSheetTitle { get; private set; }
        public bool CanEditTitle { get; }
        public int SearchDistance { get; internal set; }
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

        public string NewDetailNumber
        {
            get => _newDetailNumber;
            set
            {
                value = value ?? string.Empty;
                if (_newDetailNumber == value) return;
                _newDetailNumber = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewDetailNumber)));
            }
        }

        public string NewSheetTitle
        {
            get => _newSheetTitle;
            set
            {
                value = value ?? string.Empty;
                if (_newSheetTitle == value) return;
                _newSheetTitle = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewSheetTitle)));
            }
        }

        internal bool HasNameEdit => !string.IsNullOrWhiteSpace(NewName) &&
            !string.Equals(OldName.Trim(), NewName.Trim(), StringComparison.Ordinal);
        internal bool HasNumberEdit => CanEditNumber && !string.IsNullOrWhiteSpace(NewDetailNumber) &&
            !string.Equals(OldDetailNumber.Trim(), NewDetailNumber.Trim(), StringComparison.Ordinal);
        internal bool HasTitleEdit => CanEditTitle &&
            !string.Equals(OldSheetTitle.Trim(), NewSheetTitle.Trim(), StringComparison.Ordinal);
        internal bool HasEdit => HasNameEdit || HasNumberEdit || HasTitleEdit;
        internal bool HasDraft => OldName != NewName || OldDetailNumber != NewDetailNumber || OldSheetTitle != NewSheetTitle;

        internal void ResetDraft()
        {
            NewName = OldName;
            NewDetailNumber = OldDetailNumber;
            NewSheetTitle = OldSheetTitle;
        }

        internal void AcceptName(string name)
        {
            OldName = name;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OldName)));
            NewName = name;
        }

        internal void AcceptNumber(string number)
        {
            OldDetailNumber = number;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OldDetailNumber)));
            NewDetailNumber = number;
        }

        internal void AcceptTitle(string title)
        {
            OldSheetTitle = title;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OldSheetTitle)));
            NewSheetTitle = title;
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}

