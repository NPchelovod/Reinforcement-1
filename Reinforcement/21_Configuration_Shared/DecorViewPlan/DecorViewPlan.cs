using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class DecorViewPlan : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var app = commandData.Application;
            if (app.ActiveUIDocument == null || app.ActiveUIDocument.Document.IsFamilyDocument)
            {
                message = "Откройте проект Revit.";
                return Result.Failed;
            }
            RevitAPI.Initialize(commandData);
            RevitModelessWindow.Show(app, session => new DrawingWindow(session));
            return Result.Succeeded;
        }

        internal static DrawingReport Run(UIDocument ui, DrawingOptions options)
        {
            var doc = ui.Document;
            var report = new DrawingReport();
            if (doc.IsReadOnly) throw new InvalidOperationException("Проект доступен только для чтения.");
            if (options.Section)
            {
                if (ui.ActiveView.ViewType != ViewType.Section)
                    throw new InvalidOperationException("Откройте разрез стен.");
                string message = "";
                var result = DecorWallReinfViewSection.Run(doc, options.Prefix, ref message);
                report.Lines.Add(result == Result.Succeeded ? "Разрез оформлен." :
                    string.IsNullOrWhiteSpace(message) ? "Оформление разреза не выполнено." : message);
                return report;
            }

            if (!(ui.ActiveView is ViewPlan view) || view.GenLevel == null || view.IsTemplate)
                throw new InvalidOperationException("Откройте план этажа или план несущих конструкций.");
            if ((options.HasDimensions || options.TagCubes || options.TagWalls) && view.AreAnnotationCategoriesHidden)
                throw new InvalidOperationException("Включите видимость аннотаций на плане.");
            if (options.HasDimensions &&
                view.GetCategoryHidden(new ElementId(BuiltInCategory.OST_Dimensions)))
                throw new InvalidOperationException("Включите видимость аннотаций и размеров на плане.");
            using (var group = new TransactionGroup(doc, RevitAPI.GetTranzactionName("Оформление плана")))
            {
                group.Start();
                if (options.Prepare) RoundDistanceForOpeningsInSlabs.PreparePlan(doc, view, report);
                if (options.Grids || options.Walls || options.Openings || options.Symbols)
                    new PlanDimensions(view, report).Run(options);
                if (options.Cubes) CubeDimensionCommand.Run(doc, view, new HashSet<ElementId>(), report, options.FixSmallRotations, options.ShortAtGrid);
                if (options.TagWalls || options.TagCubes) new PlanTags(view, report).Run(options);
                if (group.Assimilate() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit отменил оформление плана.");
            }
            return report;
        }
    }

    internal sealed class DrawingOptions
    {
        internal bool Section, Prepare, Grids, Walls, Openings, Symbols, Cubes;
        internal string Prefix, Family;
        internal bool TagCubes, TagWalls, FixSmallRotations, ShortAtGrid = true;
        internal long WallType, CubeType;

        // Подложка и глубина вида могут показывать соседний этаж. На плане
        // принадлежность определяем по уровню привязки, без сравнения высот.
        internal static ElementId BindingLevel(Element item)
        {
            ElementId From(BuiltInParameter name)
            {
                var p = item.get_Parameter(name);
                var id = p?.StorageType == StorageType.ElementId && p.HasValue ? p.AsElementId() : null;
                return id != null && id.Value > 0 ? id : null;
            }
            if (item is Wall) return From(BuiltInParameter.WALL_BASE_CONSTRAINT) ?? item.LevelId;
            return From(BuiltInParameter.FAMILY_LEVEL_PARAM) ?? From(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)
                ?? item.LevelId;
        }

        internal static bool OnPlan(Element item, ViewPlan view)
        {
            var level = view?.GenLevel;
            return level != null && BindingLevel(item) == level.Id;
        }

        internal static bool IsWall(Wall wall, ViewPlan view, string prefix) =>
            Matches(wall.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(), prefix) && OnPlan(wall,view);

        internal bool HasDimensions => Grids || Walls || Openings || Symbols || Cubes;

        internal static bool Matches(string mark, string prefix) =>
            !string.IsNullOrWhiteSpace(prefix) && mark?.TrimStart().StartsWith(prefix.Trim(), StringComparison.OrdinalIgnoreCase) == true;
    }

    internal sealed class DrawingReport
    {
        internal readonly List<string> Lines = new List<string>();
        internal readonly SortedDictionary<long, List<string>> Failures = new SortedDictionary<long, List<string>>();
        internal string Summary => string.Join(Environment.NewLine, Lines) +
            (Failures.Count > 0 ? Environment.NewLine + "Элементов с замечаниями — " + Failures.Count + "." : "");
        internal string Details => string.Join(Environment.NewLine,
            Failures.Select(f => $"ID {f.Key}   {string.Join(" · ", f.Value)}"));

        internal Result Stop(string text)
        {
            Lines.Add(text);
            return Result.Cancelled;
        }

        internal void Fail(long id, string reason)
        {
            if (!Failures.TryGetValue(id, out var reasons)) Failures.Add(id, reasons = new List<string>());
            if (!reasons.Contains(reason)) reasons.Add(reason);
        }

        internal void Select(UIDocument ui)
        {
            var ids = Failures.Keys.Select(id => new ElementId(id)).Where(id => ui.Document.GetElement(id) != null).ToList();
            if (ids.Count > 0) ui.Selection.SetElementIds(ids);
        }
    }
}
