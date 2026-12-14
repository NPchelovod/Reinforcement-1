using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public enum ETypeWorkNabor
    {
        None = 0,
        Otdel,
        GeneralLevels,
        GeneralWorkNabor,
        Connections,
        SharedDepartments,
    }

    public struct ElementWorkNabor
    {
        public string Name;
        public EUserOtdel OtdelWorkNabor;
        public ETypeWorkNabor ETypeWorkNabor;
        internal HashSet<EUserOtdel> SharedDepartments;
    }

    /// <summary>Проверяет создание элементов в пользовательских рабочих наборах.</summary>
    public static class WorkNabor_Control
    {
        private enum Violation
        {
            None,
            ForeignDepartment,
            DefaultWorksetInForeignModel,
            OnlyLevelsAndGrids,
            OnlyLinks,
        }

        private sealed class PendingCheck
        {
            public Document Document { get; }
            public List<List<KeyValuePair<ElementId, string>>> Transactions { get; } =
                new List<List<KeyValuePair<ElementId, string>>>();

            public PendingCheck(Document document) => Document = document;
        }

        // Revit вызывает DocumentChanged и ExternalEvent в UI-потоке.
        private static readonly Dictionary<DocumentInfo, PendingCheck> Pending = new Dictionary<DocumentInfo, PendingCheck>();
        private static readonly HashSet<string> WarnedWorksets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static ExternalEvent _notificationEvent;
        private static bool _askOtdelRefused;

        public static void InitializeExternalEvent()
        {
            if (_notificationEvent == null)
                _notificationEvent = ExternalEvent.Create(new NotificationHandler());
        }

        public static void Shutdown()
        {
            var notificationEvent = _notificationEvent;
            _notificationEvent = null;
            Pending.Clear();
            ResetWarningMemory();
            notificationEvent?.Dispose();
        }

        /// <summary>Запоминает кандидатов после фиксации изменений. Окна открывает ExternalEvent.</summary>
        public static void ControlWorkNabor(Document doc, ICollection<ElementId> addedIds)
        {
            if (_notificationEvent == null || addedIds.Count == 0 || !CanCheck(doc)) return;

            var info = RevitAPIDoc.GetDocumentInfo(doc);
            if (info == null) return;

            string documentKey = GetDocumentKey(info);
            var userDepartment = App.EUserOtdel;
            var fileDepartment = GetFileDepartment(info.FileName ?? info.Title);
            bool askDepartment = UserOtdelInfo.IsUndefined(userDepartment) && !_askOtdelRefused;
            var table = doc.GetWorksetTable();
            var worksets = new Dictionary<WorksetId, ElementWorkNabor>();
            bool checkAll = PluginSettings.CheckAllAddedElements;
            List<KeyValuePair<ElementId, string>> candidates = null;

            foreach (ElementId id in addedIds)
            {
                var element = doc.GetElement(id);
                var workset = GetElementWorkset(table, worksets, element);
                if (workset.Name == null) continue;

                if (askDepartment ||
                    (!IsSuppressed(documentKey, workset.Name) &&
                     GetViolation(element, workset, userDepartment, fileDepartment) != Violation.None))
                {
                    if (candidates == null) candidates = new List<KeyValuePair<ElementId, string>>();
                    candidates.Add(new KeyValuePair<ElementId, string>(id, element.UniqueId));

                    // Если отдел ещё не выбран, проверим остальных после выбора в ExternalEvent.
                    if (!askDepartment) break;
                }

                if (!checkAll) break;
            }

            if (candidates == null) return;

            if (!Pending.TryGetValue(info, out var pending))
            {
                pending = new PendingCheck(doc);
                Pending.Add(info, pending);
            }

            pending.Transactions.Add(candidates);
            if (_notificationEvent.IsPending) return;

            var result = _notificationEvent.Raise();
            if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
                Pending.Clear();
        }

        /// <summary>Позволяет показать предупреждения заново после смены отдела.</summary>
        public static void ResetWarningMemory()
        {
            WarnedWorksets.Clear();
            _askOtdelRefused = false;
        }

        private sealed class NotificationHandler : IExternalEventHandler
        {
            public string GetName() => "Контроль рабочих наборов ЕС BIM";

            public void Execute(UIApplication app)
            {
                var requests = new List<KeyValuePair<DocumentInfo, PendingCheck>>(Pending);
                Pending.Clear();
                foreach (var request in requests)
                {
                    try { ShowPending(request.Key, request.Value); }
                    catch (Exception ex) { AppErrors.LogError(ex); }
                }
            }
        }

        private static void ShowPending(DocumentInfo info, PendingCheck request)
        {
            var doc = request.Document;
            if (!CanCheck(doc)) return;

            var fileDepartment = GetFileDepartment(info.FileName ?? info.Title);
            string documentKey = GetDocumentKey(info);
            var table = doc.GetWorksetTable();
            var worksets = new Dictionary<WorksetId, ElementWorkNabor>();
            var violations = new Dictionary<string, Violation>(StringComparer.OrdinalIgnoreCase);

            foreach (var transaction in request.Transactions)
            {
                foreach (var candidate in transaction)
                {
                    var element = doc.GetElement(candidate.Key);
                    // Откат, удаление и повторное использование ElementId не должны показывать окно.
                    if (element == null || element.UniqueId != candidate.Value) continue;

                    var workset = GetElementWorkset(table, worksets, element);
                    if (workset.Name == null) continue;

                    AskDepartmentIfNeeded();
                    if (IsSuppressed(documentKey, workset.Name)) continue;

                    var violation = GetViolation(element, workset, App.EUserOtdel, fileDepartment);
                    if (violation == Violation.None) continue;

                    violations[workset.Name] = violation;
                    break;
                }
            }

            if (violations.Count == 0) return;

            ShowWarning(doc.Title, App.EUserOtdel, violations);
            foreach (string name in violations.Keys)
                WarnedWorksets.Add(WarningKey(documentKey, name));
        }

        private static void AskDepartmentIfNeeded()
        {
            if (!UserOtdelInfo.IsUndefined(App.EUserOtdel) || _askOtdelRefused) return;

            if (InitialOtdelWindow.TryAsk(out var selected))
            {
                App.EUserOtdel = selected;
                PluginSettings.UserOtdel = selected;
                PluginSettings.Save();
            }
            else
            {
                _askOtdelRefused = true;
            }
        }

        private static bool IsSuppressed(string documentKey, string worksetName) =>
            !PluginSettings.AlwaysCheckWorksets && WarnedWorksets.Contains(WarningKey(documentKey, worksetName));

        private static bool CanCheck(Document doc) =>
            doc != null && doc.IsValidObject && doc.IsWorkshared && !doc.IsLinked;

        private static ElementWorkNabor GetElementWorkset(
            WorksetTable table, Dictionary<WorksetId, ElementWorkNabor> cache, Element element)
        {
            if (element == null || element is ElementType) return default;

            var id = element.WorksetId;
            if (id == null || id.Equals(WorksetId.InvalidWorksetId)) return default;

            if (!cache.TryGetValue(id, out var workset))
            {
                var current = table.GetWorkset(id);
                workset = current?.Kind == WorksetKind.UserWorkset ? ClassifyWorkset(current.Name) : default;
                cache.Add(id, workset);
            }

            return workset;
        }

        private static Violation GetViolation(
            Element element, ElementWorkNabor workset, EUserOtdel userDepartment, EUserOtdel fileDepartment)
        {
            // Назначение специальных наборов действует независимо от отдела модели и пользователя.
            switch (workset.ETypeWorkNabor)
            {
                case ETypeWorkNabor.Connections:
                    return IsRvtOrDwg(element) ? Violation.None : Violation.OnlyLinks;
                case ETypeWorkNabor.GeneralLevels:
                    return element is Level || element is Grid || element is MultiSegmentGrid
                        ? Violation.None : Violation.OnlyLevelsAndGrids;
            }

            if (UserOtdelInfo.IsUndefined(userDepartment) || userDepartment == fileDepartment)
                return Violation.None;

            switch (workset.ETypeWorkNabor)
            {
                case ETypeWorkNabor.Otdel:
                    return workset.OtdelWorkNabor == userDepartment ? Violation.None : Violation.ForeignDepartment;
                case ETypeWorkNabor.SharedDepartments:
                    return workset.SharedDepartments.Contains(userDepartment) ? Violation.None : Violation.ForeignDepartment;
                case ETypeWorkNabor.GeneralWorkNabor:
                    return fileDepartment == EUserOtdel.None ? Violation.None : Violation.DefaultWorksetInForeignModel;
                default:
                    return Violation.None;
            }
        }

        internal static bool AllowsWorksetContent(Element element, ElementWorkNabor workset) =>
            GetViolation(element, workset, EUserOtdel.None, EUserOtdel.None) == Violation.None;

        private static bool IsRvtOrDwg(Element element)
        {
            if (element is RevitLinkInstance) return true;
            if (!(element is ImportInstance) ||
                !(element.Document.GetElement(element.GetTypeId()) is CADLinkType type))
                return false;

            if (type.IsExternalFileReference())
            {
                using (var reference = type.GetExternalFileReference())
                {
                    var path = reference?.GetPath();
                    if (path != null)
                        return IsDwgName(ModelPathUtils.ConvertModelPathToUserVisiblePath(path));
                }
            }

            return IsDwgName(type.Name) || IsDwgName(element.Category?.Name);
        }

        private static bool IsDwgName(string name) =>
            name != null && name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase);

        private static void ShowWarning(
            string documentTitle, EUserOtdel userDepartment, Dictionary<string, Violation> violations)
        {
            string details = string.Join("\n", violations.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => $"«{pair.Key}» — {GetWarningText(pair.Value)}"));

            var dialog = new TaskDialog("Контроль рабочих наборов")
            {
                MainInstruction = "Проверьте рабочие наборы созданных элементов",
                MainContent =
                    $"Модель «{documentTitle}»\nВаш отдел — {UserOtdelInfo.GetName(userDepartment)}\n\n{details}\n\n" +
                    "При необходимости перенесите созданные элементы в подходящий рабочий набор.",
                CommonButtons = TaskDialogCommonButtons.Ok,
                DefaultButton = TaskDialogResult.Ok,

                // Только «Ок»: Esc и крестик не должны закрывать предупреждение.
                AllowCancellation = false,
            };

            dialog.Show();
        }

        private static string GetWarningText(Violation reason)
        {
            switch (reason)
            {
                case Violation.OnlyLinks:
                    return "сюда можно добавлять только связи RVT и файлы DWG.";
                case Violation.OnlyLevelsAndGrids:
                    return "сюда можно добавлять только уровни и оси.";
                case Violation.DefaultWorksetInForeignModel:
                    return "в модели другого отдела используйте рабочий набор своего отдела.";
                default:
                    return "рабочий набор другого отдела.";
            }
        }

        public static EUserOtdel GetOtdelFileName(Document doc)
        {
            var info = RevitAPIDoc.GetDocumentInfo(doc);
            return GetFileDepartment(info?.FileName ?? info?.Title);
        }

        internal static EUserOtdel GetFileDepartment(string fileName)
        {
            string firstWord = GetNameTokens(fileName).FirstOrDefault();
            return UserOtdelInfo.GetDepartmentByMark(firstWord);
        }

        public static ElementWorkNabor GetOtdelWorkNabor(Document doc) =>
            ClassifyWorkset(GetActiveWorksetNameSafe(doc));

        internal static ElementWorkNabor ClassifyWorkset(string name)
        {
            var result = new ElementWorkNabor { Name = name };
            if (string.IsNullOrEmpty(name)) return result;

            if (Contains(name, "связь") || Contains(name, "связи") || Contains(name, "связей"))
                result.ETypeWorkNabor = ETypeWorkNabor.Connections;
            else if (Contains(name, "уровни") && Contains(name, "сетки"))
                result.ETypeWorkNabor = ETypeWorkNabor.GeneralLevels;
            else if (Contains(name, "рабочий набор"))
                result.ETypeWorkNabor = ETypeWorkNabor.GeneralWorkNabor;
            else
            {
                foreach (var token in GetNameTokens(name))
                {
                    var department = UserOtdelInfo.GetDepartmentByMark(token);
                    if (department == EUserOtdel.None || department == result.OtdelWorkNabor) continue;

                    if (result.OtdelWorkNabor == EUserOtdel.None)
                    {
                        result.OtdelWorkNabor = department;
                        result.ETypeWorkNabor = ETypeWorkNabor.Otdel;
                    }
                    else
                    {
                        if (result.SharedDepartments == null)
                            result.SharedDepartments = new HashSet<EUserOtdel> { result.OtdelWorkNabor };

                        result.SharedDepartments.Add(department);
                        result.ETypeWorkNabor = ETypeWorkNabor.SharedDepartments;
                    }
                }

                if (result.ETypeWorkNabor == ETypeWorkNabor.SharedDepartments)
                    result.OtdelWorkNabor = EUserOtdel.None;
            }

            return result;
        }

        private static bool Contains(string value, string text) =>
            value.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        private static IEnumerable<string> GetNameTokens(string name)
        {
            if (string.IsNullOrEmpty(name)) yield break;

            int start = 0;
            while (start < name.Length)
            {
                if (!char.IsLetterOrDigit(name[start]))
                {
                    start++;
                    continue;
                }

                int end = start + 1;
                while (end < name.Length && char.IsLetterOrDigit(name[end])) end++;
                yield return name.Substring(start, end - start);
                start = end;
            }
        }

        public static string GetActiveWorksetNameSafe(Document doc)
        {
            try
            {
                if (!CanCheck(doc)) return null;
                var table = doc.GetWorksetTable();
                return table.GetWorkset(table.GetActiveWorksetId())?.Name;
            }
            catch
            {
                return null;
            }
        }

        private static string GetDocumentKey(DocumentInfo info)
        {
            if (!string.IsNullOrEmpty(info.FullPath)) return "p:" + info.FullPath;
            return string.IsNullOrEmpty(info.CreationGuid) ? info.Key : "g:" + info.CreationGuid;
        }

        private static string WarningKey(string documentKey, string worksetName) =>
            documentKey + "\u0001" + worksetName;
    }
}
