using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    internal enum SearchViewsAction
    {
        Select,
        FindAndOpen,
        FindAll
    }

    internal sealed class SearchViewsRequest
    {
        internal IReadOnlyList<long> Ids { get; set; }
        internal bool SelectParents { get; set; }
        internal SearchViewsAction Action { get; set; }
    }

    internal static class ElementViewNavigation
    {
        internal static Element GetOutermostFamily(Element element)
        {
            while (element is FamilyInstance family && family.SuperComponent is Element parent)
                element = parent;

            return element;
        }

        internal static bool CanOpen(View view) =>
            view != null && !view.IsTemplate && view.ViewType != ViewType.Internal;

        internal static bool IsVisibleOnView(Element element, View view)
        {
            Category category = element.Category;
            return !element.IsHidden(view)
                && (category == null || !view.GetCategoryHidden(category.Id))
                && (!view.IsTemporaryHideIsolateActive()
                    || view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, element.Id));
        }

        internal static ICollection<ElementId> FindVisibleModelIds(
            Document doc, View view, ICollection<ElementId> ids)
        {
            if (ids.Count == 0 || !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                return Array.Empty<ElementId>();

            ICollection<ElementId> candidates;
            using (var collector = new FilteredElementCollector(doc, ids))
            using (var filter = new VisibleInViewFilter(doc, view.Id))
                candidates = collector.WherePasses(filter).ToElementIds();

            if (candidates.Count == 0) return candidates;

            using (var collector = new FilteredElementCollector(doc, view.Id))
            using (var filter = new ElementIdSetFilter(candidates))
                return collector.WherePasses(filter).ToElementIds();
        }

        internal static string Navigate(UIDocument uiDoc, SearchViewsRequest request,
            out Dictionary<long, string> rowViews)
        {
            Document doc = uiDoc.Document;
            rowViews = request.Action == SearchViewsAction.Select ? null : new Dictionary<long, string>();

            var targets = new Dictionary<ElementId, Element>();
            var rowTargets = new Dictionary<long, ElementId>();
            foreach (long value in request.Ids)
            {
                var element = doc.GetElement(new ElementId(value));
                if (element == null)
                {
                    if (rowViews != null) rowViews[value] = "Удалён из проекта";
                    continue;
                }

                Element target = request.SelectParents ? GetOutermostFamily(element) : element;
                targets[target.Id] = target;
                rowTargets[value] = target.Id;
            }

            int missing = request.Ids.Count - rowTargets.Count;
            string missingText = missing > 0 ? $" · удалённых элементов {missing}" : string.Empty;
            if (targets.Count == 0) return "Выбранные элементы больше не доступны в проекте.";

            if (request.Action == SearchViewsAction.Select)
            {
                uiDoc.Selection.SetElementIds(targets.Keys.ToList());
                return $"В проекте выделено {targets.Count}{missingText}.";
            }

            var found = FindViews(uiDoc, targets);
            View destination = request.Action == SearchViewsAction.FindAndOpen
                ? request.Ids.Where(rowTargets.ContainsKey)
                    .Select(id => rowTargets[id])
                    .Where(found.ContainsKey)
                    .Select(id => found[id])
                    .FirstOrDefault()
                : null;
            if (destination != null && IsModelView(destination) && destination.Id != uiDoc.ActiveView.Id)
            {
                // На открываемом виде могут быть видны элементы, для которых ранее нашли другой вид.
                var otherIds = targets.Values.Where(element => element.OwnerViewId == ElementId.InvalidElementId &&
                    (!found.TryGetValue(element.Id, out View view) || view.Id != destination.Id))
                    .Select(element => element.Id).ToList();
                foreach (ElementId id in FindVisibleModelIds(doc, destination, otherIds))
                {
                    if (IsVisibleOnView(targets[id], destination))
                        found[id] = destination;
                }
            }

            foreach (var entry in rowTargets)
                rowViews[entry.Key] = found.TryGetValue(entry.Value, out View view) ? view.Name : "Вид не найден";

            int rowsFound = rowTargets.Values.Count(found.ContainsKey);
            if (request.Action == SearchViewsAction.FindAll)
                return $"Виды найдены для {rowsFound} из {request.Ids.Count} строк{missingText}.";

            if (destination == null) return $"Для выбранных элементов вид не найден{missingText}.";

            if (uiDoc.ActiveView.Id != destination.Id)
                uiDoc.ActiveView = destination;

            var selection = found.Where(pair => pair.Value.Id == destination.Id).Select(pair => pair.Key).ToList();
            uiDoc.Selection.SetElementIds(selection);

            return $"Виды найдены для {rowsFound} из {request.Ids.Count} строк · " +
                   $"открыт вид «{destination.Name}» · выделено {selection.Count}{missingText}.";
        }

        private static Dictionary<ElementId, View> FindViews(UIDocument uiDoc, Dictionary<ElementId, Element> targets)
        {
            Document doc = uiDoc.Document;
            var found = new Dictionary<ElementId, View>();
            var owners = new Dictionary<ElementId, View>();
            var model = new Dictionary<ElementId, Element>();
            foreach (Element element in targets.Values)
            {
                ElementId ownerId = element.OwnerViewId;
                if (ownerId == ElementId.InvalidElementId)
                {
                    model.Add(element.Id, element);
                    continue;
                }

                if (!owners.TryGetValue(ownerId, out View owner))
                {
                    owner = doc.GetElement(ownerId) as View;
                    owners.Add(ownerId, owner);
                }

                if (CanOpen(owner) && IsVisibleOnView(element, owner))
                    found.Add(element.Id, owner);
            }

            if (model.Count == 0) return found;

            View active = uiDoc.ActiveView;
            FindOnModelView(doc, active, model, found);
            if (model.Count == 0) return found;

            var openViews = new HashSet<ElementId>(uiDoc.GetOpenUIViews().Select(view => view.ViewId));
            using (var collector = new FilteredElementCollector(doc))
            {
                var views = collector.OfClass(typeof(View)).Cast<View>()
                    .Where(view => view.Id != active.Id && IsModelView(view))
                    .OrderByDescending(view => openViews.Contains(view.Id))
                    .ThenBy(view => view.Id.Value);
                foreach (View view in views)
                {
                    FindOnModelView(doc, view, model, found);
                    if (model.Count == 0) break;
                }
            }

            return found;
        }

        private static bool IsModelView(View view) =>
            CanOpen(view) && (view is ViewPlan || view is ViewSection || view is View3D);

        private static void FindOnModelView(
            Document doc, View view, Dictionary<ElementId, Element> pending, Dictionary<ElementId, View> found)
        {
            if (!IsModelView(view)) return;

            foreach (ElementId id in FindVisibleModelIds(doc, view, pending.Keys.ToList()))
            {
                if (!IsVisibleOnView(pending[id], view)) continue;

                found.Add(id, view);
                pending.Remove(id);
            }
        }
    }
}
