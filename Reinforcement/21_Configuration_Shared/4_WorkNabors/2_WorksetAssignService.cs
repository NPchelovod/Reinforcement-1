using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Worksets
{
    internal static class WorksetAssignService
    {
        internal static WorksetPlan Preview(UIDocument uiDocument, WorksetAssignmentRequest request)
        {
            var doc = uiDocument.Document;
            CheckDocument(doc);
            var plan = new WorksetPlan(request);
            var existing = GetWorksets(doc);
            var targets = new Dictionary<string, WorksetPlanRow>(StringComparer.OrdinalIgnoreCase);
            var kinds = new Dictionary<string, ElementWorkNabor>(StringComparer.OrdinalIgnoreCase);
            var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in request.Rules.Select(rule => rule.WorksetName).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var row = new WorksetPlanRow { WorksetName = name };
                if (existing.ContainsKey(name))
                {
                    row.Status = "Существует";
                    available.Add(name);
                }
                else if (!WorksetTable.IsWorksetNameUnique(doc, name))
                {
                    row.Status = "Имя занято";
                }
                else if (request.CreateMissing)
                {
                    row.Status = "Будет создан";
                    available.Add(name);
                    plan.ToCreate.Add(name);
                }
                else
                {
                    row.Status = "Отсутствует";
                }

                targets.Add(name, row);
                kinds.Add(name, WorkNabor_Control.ClassifyWorkset(name));
                plan.Rows.Add(row);
            }

            if (targets.Count == 0) return plan;

            var types = new Dictionary<ElementId, ElementType>();
            foreach (var element in Elements(uiDocument, request.Scope))
            {
                if (element == null || element is ElementType || element.ViewSpecific) continue;

                var rule = request.Rules.FirstOrDefault(candidate => Matches(candidate, element, doc, types));
                if (rule == null)
                {
                    plan.Unmatched++;
                    continue;
                }

                var row = targets[rule.WorksetName];
                if (existing.TryGetValue(row.WorksetName, out var target) && target.Equals(element.WorksetId))
                {
                    row.AlreadyAssigned++;
                    continue;
                }

                if (!available.Contains(row.WorksetName) ||
                    !WorkNabor_Control.AllowsWorksetContent(element, kinds[row.WorksetName]) ||
                    IsProtectedDoor(element, existing) ||
                    !ElementId.InvalidElementId.Equals(element.GroupId) ||
                    GetWorksetParameter(element) == null ||
                    WorksharingUtils.GetCheckoutStatus(doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                {
                    row.Blocked++;
                    continue;
                }

                plan.Moves.Add(new WorksetMove
                {
                    Id = element.Id, UniqueId = element.UniqueId, Source = element.WorksetId, Target = row.WorksetName
                });
                row.MoveCount++;
            }

            plan.Moves.Sort((left, right) => left.Id.Value.CompareTo(right.Id.Value));
            return plan;
        }

        internal static (WorksetPlan NewPlan, string Message) Apply(UIDocument uiDocument, WorksetPlan confirmed)
        {
            var doc = uiDocument.Document;
            var current = Preview(uiDocument, confirmed.Request);
            if (!confirmed.SameChanges(current))
                return (current, "Модель или выбор изменились. Проверьте обновлённый план.");

            if (!current.HasChanges)
                return (current, "По этому плану изменений нет.");

            var worksets = GetWorksets(doc);
            using (var transaction = new Transaction(doc, "Применить профиль рабочих наборов"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать транзакцию Revit.");

                // Обрабатываем ошибки синхронно, чтобы отчёт отражал результат фиксации.
                var options = transaction.GetFailureHandlingOptions();
                options.SetForcedModalHandling(true);
                transaction.SetFailureHandlingOptions(options);

                try
                {
                    foreach (string name in current.ToCreate)
                        worksets.Add(name, Workset.Create(doc, name).Id);

                    foreach (var change in current.Moves)
                    {
                        var element = doc.GetElement(change.Id);
                        var parameter = GetWorksetParameter(element);
                        if (element == null || element.UniqueId != change.UniqueId ||
                            !element.WorksetId.Equals(change.Source) || parameter == null ||
                            !parameter.Set(worksets[change.Target].IntegerValue))
                            throw new InvalidOperationException($"Не удалось перенести элемент {change.Id.Value} в «{change.Target}».");
                    }

                    if (transaction.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit не зафиксировал изменения.");
                }
                catch
                {
                    if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                    throw;
                }
            }

            return (null, $"Перенесено элементов: {current.Moves.Count}. Создано рабочих наборов: {current.ToCreate.Count}.");
        }

        private static void CheckDocument(Document doc)
        {
            if (doc == null || doc.IsFamilyDocument || doc.IsLinked)
                throw new InvalidOperationException("Откройте проект Revit.");
            if (!doc.IsWorkshared)
                throw new InvalidOperationException("Для применения профилей включите совместную работу в Revit.");
            if (doc.IsReadOnly)
                throw new InvalidOperationException("Проект открыт только для чтения.");
        }

        private static Dictionary<string, WorksetId> GetWorksets(Document doc)
        {
            using (var collector = new FilteredWorksetCollector(doc))
                return collector.OfKind(WorksetKind.UserWorkset)
                    .ToDictionary(workset => workset.Name, workset => workset.Id, StringComparer.OrdinalIgnoreCase);
        }

        private static IEnumerable<Element> Elements(UIDocument uiDocument, WorksetScope scope)
        {
            var doc = uiDocument.Document;
            if (scope == WorksetScope.Selection)
            {
                var ids = uiDocument.Selection.GetElementIds();
                if (ids.Count == 0) throw new InvalidOperationException("Выделите элементы в модели и повторите предпросмотр.");
                foreach (var id in ids) yield return doc.GetElement(id);
                yield break;
            }

            var viewId = doc.ActiveView?.Id;
            if (scope == WorksetScope.ActiveView &&
                (viewId == null || !FilteredElementCollector.IsViewValidForElementIteration(doc, viewId)))
                throw new InvalidOperationException("Откройте вид модели или выберите другую область применения.");

            using (var collector = scope == WorksetScope.ActiveView
                ? new FilteredElementCollector(doc, viewId) : new FilteredElementCollector(doc))
                foreach (var element in collector.WhereElementIsNotElementType())
                    yield return element;
        }

        private static bool Matches(WorksetRule rule, Element element, Document doc,
            Dictionary<ElementId, ElementType> types)
        {
            switch (rule.Kind)
            {
                case WorksetRuleKind.RevitLink:
                    if (!(element is RevitLinkInstance)) return false;
                    break;
                case WorksetRuleKind.CadLink:
                    if (!(element is ImportInstance link) || !link.IsLinked) return false;
                    break;
                case WorksetRuleKind.CadImport:
                    if (!(element is ImportInstance import) || import.IsLinked) return false;
                    break;
                default:
                    if (element.Category == null || !rule.Categories.Contains(element.Category.BuiltInCategory)) return false;
                    break;
            }

            if (string.IsNullOrEmpty(rule.FamilyNameContains) && string.IsNullOrEmpty(rule.TypeNameContains) &&
                string.IsNullOrEmpty(rule.TypeNameExcludes) && string.IsNullOrEmpty(rule.LinkNameContains))
                return true;

            var typeId = element.GetTypeId();
            ElementType type = null;
            if (typeId != null && !ElementId.InvalidElementId.Equals(typeId) && !types.TryGetValue(typeId, out type))
            {
                type = doc.GetElement(typeId) as ElementType;
                types.Add(typeId, type);
            }

            return (string.IsNullOrEmpty(rule.FamilyNameContains) || Contains(type?.FamilyName, rule.FamilyNameContains)) &&
                   (string.IsNullOrEmpty(rule.TypeNameContains) || Contains(type?.Name, rule.TypeNameContains)) &&
                   (string.IsNullOrEmpty(rule.TypeNameExcludes) || !Contains(type?.Name, rule.TypeNameExcludes)) &&
                   (string.IsNullOrEmpty(rule.LinkNameContains) || Contains(type?.Name ?? element.Name, rule.LinkNameContains));
        }

        private static bool Contains(string name, string filter) =>
            name != null && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        private static Parameter GetWorksetParameter(Element element)
        {
            var parameter = element?.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            return parameter != null && !parameter.IsReadOnly && parameter.StorageType == StorageType.Integer
                ? parameter : null;
        }

        private static bool IsProtectedDoor(Element element, Dictionary<string, WorksetId> worksets) =>
            element.Category?.BuiltInCategory == BuiltInCategory.OST_Doors &&
            worksets.TryGetValue("АР_двери непечатные", out var id) && id.Equals(element.WorksetId);
    }
}
