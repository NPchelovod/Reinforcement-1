using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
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
        private const string ProjectSectionParameter = "ADSK_Штамп_Раздел проекта";

        internal static List<ViewRenameRow> Load(Document doc)
        {
            var placements = GetPlacements(doc);
            var rows = new List<ViewRenameRow>();
            using (var collector = new FilteredElementCollector(doc))
            {
                foreach (View view in collector.OfClass(typeof(View)).Cast<View>().Where(IsProjectView))
                {
                    string name = view.Name;
                    if (placements.TryGetValue(view.Id, out var onSheets))
                        rows.AddRange(onSheets.Select(placement => new ViewRenameRow(view.Id.Value, name, placement)));
                    else
                        rows.Add(new ViewRenameRow(view.Id.Value, name, null));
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
                        ParameterCache.ReadValueOrNull(sheet.LookupParameter(ProjectSectionParameter)));
                    sheets.Add(sheet.Id, sheetInfo);
                    foreach (ElementId id in sheet.GetAllViewports())
                    {
                        if (!(doc.GetElement(id) is Viewport viewport)) continue;
                        Parameter number = GetDetailNumber(viewport);
                        Link(viewport.ViewId, new ViewSheetPlacement(sheetInfo.SheetId, sheetInfo.SheetNumber,
                            sheetInfo.ProjectSection, id.Value, number?.AsString(), number != null && !number.IsReadOnly));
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

        internal static void Apply(Document doc, IReadOnlyList<ViewRenameEdit> edits)
        {
            var names = new List<(View View, ViewRenameEdit Edit)>();
            foreach (var group in edits.Where(edit => edit.NewName != null).GroupBy(edit => edit.Id))
            {
                ViewRenameEdit edit = group.First();
                if (group.Any(entry => !string.Equals(entry.NewName, edit.NewName, StringComparison.Ordinal)))
                    throw new InvalidOperationException($"Для вида «{edit.OldName}» указано несколько новых имён. Оставьте одно имя во всех его строках.");

                var view = doc.GetElement(new ElementId(edit.Id)) as View;
                if (!IsProjectView(view))
                    throw new InvalidOperationException($"Вид «{edit.OldName}» недоступен. Обновите список.");
                if (!string.Equals(view.Name, edit.OldName, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Имя вида «{edit.OldName}» уже изменилось на «{view.Name}». Обновите список.");
                if (!NamingUtils.IsValidName(edit.NewName))
                    throw new InvalidOperationException($"Недопустимое имя для вида «{edit.OldName}»: «{edit.NewName}».");

                names.Add((view, edit));
            }

            var numbers = PlanNumbers(doc, edits);
            var requestedNames = new HashSet<string>(names.Select(entry => entry.Edit.NewName), StringComparer.OrdinalIgnoreCase);
            using (var transaction = new Transaction(doc, "Переименовать и перенумеровать виды"))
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
                    Parameter parameter = GetDetailNumber(viewport);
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

        private static Parameter GetDetailNumber(Viewport viewport)
        {
            Parameter parameter = viewport.get_Parameter(BuiltInParameter.VIEWPORT_DETAIL_NUMBER);
            return parameter?.StorageType == StorageType.String ? parameter : null;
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

        internal static bool MatchesName(string name, string find) =>
            string.Equals(name, find, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class ViewSheetPlacement
    {
        internal ViewSheetPlacement(long sheetId, string sheetNumber, string projectSection,
            long? viewportId = null, string detailNumber = null, bool canEditNumber = false)
        {
            SheetId = sheetId;
            SheetNumber = sheetNumber;
            ProjectSection = projectSection;
            ViewportId = viewportId;
            DetailNumber = detailNumber;
            CanEditNumber = canEditNumber;
        }

        internal long SheetId { get; }
        internal string SheetNumber { get; }
        internal string ProjectSection { get; }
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
        }

        internal long Id { get; }
        internal long? SheetId { get; }
        internal string SheetNumber { get; }
        internal long? ViewportId { get; }
        internal string OldName { get; }
        internal string NewName { get; }
        internal string OldDetailNumber { get; }
        internal string NewDetailNumber { get; }
    }

    public sealed class ViewRenameRow : INotifyPropertyChanged
    {
        private string _newName;
        private string _newDetailNumber;

        internal ViewRenameRow(long id, string oldName, ViewSheetPlacement placement)
        {
            Id = id;
            OldName = oldName;
            SheetId = placement?.SheetId;
            SheetNumber = placement?.SheetNumber ?? string.Empty;
            ProjectSection = placement?.ProjectSection ?? string.Empty;
            ViewportId = placement?.ViewportId;
            OldDetailNumber = placement?.DetailNumber ?? string.Empty;
            CanEditNumber = placement?.CanEditNumber == true;
            _newName = OldName;
            _newDetailNumber = OldDetailNumber;
        }

        internal long Id { get; }
        internal long? SheetId { get; }
        internal long? ViewportId { get; }
        internal (long Id, long? SheetId, long? ViewportId) Key => (Id, SheetId, ViewportId);
        public string OldName { get; private set; }
        public string SheetNumber { get; }
        public string ProjectSection { get; }
        public string OldDetailNumber { get; private set; }
        public bool CanEditNumber { get; }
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

        internal bool HasNameEdit => !string.IsNullOrWhiteSpace(NewName) &&
            !string.Equals(OldName.Trim(), NewName.Trim(), StringComparison.Ordinal);
        internal bool HasNumberEdit => CanEditNumber && !string.IsNullOrWhiteSpace(NewDetailNumber) &&
            !string.Equals(OldDetailNumber.Trim(), NewDetailNumber.Trim(), StringComparison.Ordinal);
        internal bool HasEdit => HasNameEdit || HasNumberEdit;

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

        public event PropertyChangedEventHandler PropertyChanged;
    }
}

