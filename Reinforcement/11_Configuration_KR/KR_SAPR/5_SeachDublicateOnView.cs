using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class SeachDublicateOnView : RevitCommandBase
    {
        protected override Result ExecuteCore(UIDocument uiDoc)
        {
            var window = RevitModelessWindow.Show(uiDoc.Application, session => new DuplicateGeometryWindow(session));
            window.Search();
            return Result.Succeeded;
        }
    }

    // Окно хранит только снимок отчёта. При переходе заново проверяем вид и элементы.
    internal sealed class GeometryDuplicateReport
    {
        internal sealed class Row
        {
            public long Id { get; set; }
            public string Family { get; set; }
            public string Ost { get; set; }
            public string Type { get; set; }
            public string Center { get; set; }
            public int Dependents { get; set; }
            public bool HasDimension { get; set; }
            public string Dimension => HasDimension ? "есть" : "нет";
            public string Role { get; set; }
            internal int Score => Dependents + (HasDimension ? 1000 : 0);
            internal string UniqueId { get; set; }
        }

        internal sealed class Group
        {
            public int Number { get; set; }
            public string Category { get; set; }
            public List<Row> Rows { get; set; }
            public string Caption => $"№ {Number}   ·   {Category}";
            public string Family => Rows[0].Family;
            public string Ost => Rows[0].Ost;
            public string Label => Rows.Any(r => r.Family != Family) ? Family + " и другие" : Family;
            internal bool Matches(string text) => text.Length == 0 ||
                Caption.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                Ost.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                Rows.Any(r => r.Family.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    r.Id.ToString().Contains(text) ||
                    r.Type.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal string ViewId { get; private set; }
        internal string ViewName { get; private set; }
        internal int Checked { get; private set; }
        internal double Step { get; private set; }
        internal List<Group> Groups { get; } = new List<Group>();

        internal static GeometryDuplicateReport Scan(UIDocument uiDoc, double step)
        {
            var doc = uiDoc.Document;
            var view = uiDoc.ActiveView;
            if (view == null || !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                throw new InvalidOperationException("Откройте вид с элементами модели и повторите поиск.");

            var report = new GeometryDuplicateReport { ViewId = view.UniqueId, ViewName = view.Name, Step = step };
            var cells = new Dictionary<(long X, long Y, long Z, long Category), List<ElementId>>();
            long Cell(double feet) => checked((long)Math.Round(feet * 304.8 / step, MidpointRounding.AwayFromZero));
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (var element in collector.WhereElementIsNotElementType())
            {
                if (element.Category?.CategoryType != CategoryType.Model) continue;
                var center = GetElementCenter(element, view);
                if (center == null) continue;
                var key = (Cell(center.X), Cell(center.Y), Cell(center.Z), element.Category.Id.Value);
                if (!cells.TryGetValue(key, out var ids)) cells.Add(key, ids = new List<ElementId>());
                ids.Add(element.Id);
                report.Checked++;
            }

            var groups = cells.Values.Where(ids => ids.Count > 1).OrderByDescending(ids => ids.Count).ToList();
            if (groups.Count == 0) return report;

            var dimensioned = new HashSet<ElementId>();
            using (var dimensions = new FilteredElementCollector(doc))
            foreach (Dimension dimension in dimensions.OfClass(typeof(Dimension)).WhereElementIsNotElementType())
            {
                try
                {
                    var references = dimension.References;
                    if (references == null) continue;
                    foreach (Reference reference in references)
                        if (reference != null) dimensioned.Add(reference.ElementId);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { /* Некоторые ссылки недоступны. */ }
            }

            foreach (var ids in groups)
            {
                var rows = new List<Row>();
                foreach (var id in ids)
                {
                    var element = doc.GetElement(id);
                    var type = doc.GetElement(element.GetTypeId()) as ElementType;
                    var center = GetElementCenter(element, view);
                    var row = new Row
                    {
                        Id = id.Value, UniqueId = element.UniqueId,
                        Family = type?.FamilyName ?? element.Category.Name,
                        Ost = element.Category.BuiltInCategory.ToString(),
                        Type = type?.Name ?? element.Name ?? "Без типа",
                        Center = center == null ? "—" :
                            $"X {center.X * 304.8:0.##}    Y {center.Y * 304.8:0.##}    Z {center.Z * 304.8:0.##} мм",
                        HasDimension = dimensioned.Contains(id),
                        Role = "Дубль"
                    };
                    try { row.Dependents = element.GetDependentElements(null)?.Count ?? 0; }
                    catch (Autodesk.Revit.Exceptions.ApplicationException) { }
                    rows.Add(row);
                }

                // Сохраняем правило прежней команды для массового выделения.
                rows = rows.OrderBy(row => row.Score).ToList();
                rows[0].Role = "Базовый";
                report.Groups.Add(new Group { Number = report.Groups.Count + 1,
                    Category = doc.GetElement(ids[0]).Category.Name, Rows = rows });
            }
            return report;
        }

        internal string Select(UIDocument uiDoc, List<Row> rows, bool zoom)
        {
            var doc = uiDoc.Document;
            var view = doc.GetElement(ViewId) as View;
            if (!ElementViewNavigation.CanOpen(view))
                return "Исходный вид недоступен. Повторите поиск на активном виде.";
            var ids = rows.Select(row => doc.GetElement(row.UniqueId)).Where(e => e != null)
                .Select(e => e.Id).ToList();
            var visible = ElementViewNavigation.FindVisibleModelIds(doc, view, ids);
            if (visible.Count == 0) return "Элементы удалены или скрыты. Обновите отчёт.";
            if (uiDoc.ActiveView.Id != view.Id) uiDoc.ActiveView = view;
            uiDoc.Selection.SetElementIds(visible);
            if (zoom) uiDoc.ShowElements(visible);
            return $"Выделено на виде «{view.Name}» — {visible.Count} из {rows.Count}." +
                (visible.Count < rows.Count ? " Часть элементов недоступна. Обновите отчёт." : "");
        }

        internal GeometryDuplicateReport Delete(UIDocument uiDoc, Group group, List<Row> remove)
        {
            if (remove.Count == 0 || remove.Distinct().Count() != remove.Count ||
                remove.Count >= group.Rows.Count || remove.Any(r => !group.Rows.Contains(r)))
                throw new InvalidOperationException("Оставьте хотя бы один элемент в группе.");
            if (uiDoc.ActiveView?.UniqueId != ViewId)
                throw new InvalidOperationException("Откройте вид отчёта перед удалением или выполните новый поиск.");

            // За время работы в немодальном окне состав группы мог измениться.
            var current = Scan(uiDoc, Step);
            var members = group.Rows.ToDictionary(row => row.UniqueId);
            var match = current.Groups.FirstOrDefault(g => g.Rows.Count == members.Count &&
                g.Rows.All(r => members.TryGetValue(r.UniqueId, out var old) &&
                    old.Id == r.Id && old.Center == r.Center && old.Family == r.Family &&
                    old.Type == r.Type && old.Ost == r.Ost && old.HasDimension == r.HasDimension &&
                    old.Dependents == r.Dependents));
            if (match == null)
                throw new InvalidOperationException("Состав или свойства группы изменились. Обновите отчёт.");

            var doc = uiDoc.Document;
            var ids = new HashSet<ElementId>(remove.Select(row => new ElementId(row.Id)));
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName("Удаление дублей геометрии")))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать удаление.");
                var deleted = new HashSet<ElementId>(doc.Delete(ids));
                if (!ids.IsSubsetOf(deleted) || group.Rows.Except(remove).Any(r => doc.GetElement(r.UniqueId) == null))
                {
                    transaction.RollBack();
                    throw new InvalidOperationException("Невозможно сохранить выбранные экземпляры. Удаление отменено.");
                }
                deleted.ExceptWith(ids);
                if (deleted.Count != 0)
                {
                    transaction.RollBack();
                    throw new InvalidOperationException($"Удаление затрагивает другие элементы ({deleted.Count}). " +
                        "Операция отменена. Проверьте зависимости в Revit.");
                }
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил удаление.");
            }
            return Scan(uiDoc, Step);
        }

        private static XYZ GetElementCenter(Element el, Autodesk.Revit.DB.View view)
        {
            try
            {
                Location loc = el.Location;
                if (loc is LocationPoint lp) return lp.Point;
                if (loc is LocationCurve lc && lc.Curve != null)
                    return lc.Curve.Evaluate(0.5, true);

                BoundingBoxXYZ bb = el.get_BoundingBox(view);
                if (bb != null) return (bb.Min + bb.Max) * 0.5;
            }
            catch { }
            return null;
        }
    }
}
