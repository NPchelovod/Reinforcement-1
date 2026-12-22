using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CopyTaskFromElectric : IExternalCommand
    {
        internal const string ViewNameFilter = "40_ЭЛ";
        private const BuiltInCategory BoxCategory = BuiltInCategory.OST_ConduitFitting;
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        internal enum DuplicateBoxes
        {
            Skip,
            Replace,
            CopyAll
        }

        internal sealed class Options
        {
            internal ElementId LinkId;
            internal HashSet<string> Families;
            internal bool CopyBoxes;
            internal DuplicateBoxes Duplicates;
            internal bool VisibleOnly;
            internal double ToleranceMm;
            internal double RoundStepMm;
            internal HashSet<string> RoundDimensions;
            internal bool CopyViews;
            internal string ViewFilter = ViewNameFilter;
            internal bool CopyLines = true;
            internal bool CopyViewAppearance = true;
            internal bool SetDirectory = true;
            internal bool ReplaceViews;
        }

        internal sealed class LinkChoice
        {
            internal ElementId Id { get; set; }
            public string Label { get; set; }
            internal bool IsPreferred { get; set; }
        }

        internal sealed class FamilyChoice
        {
            public string Name { get; set; }
            public int Count { get; set; }
            public bool Selected { get; set; }
        }

        internal sealed class CopyReport
        {
            internal int BoxesCopied;
            internal int ExistingSkipped;
            internal int ExistingReplaced;
            internal int OutsideView;
            internal int Rounded;
            internal int ViewsCopied;
            internal readonly List<string> Warnings = new List<string>();

            public override string ToString() =>
                $"Скопировано коробок: {BoxesCopied} · пропущено совпадений: {ExistingSkipped} · заменено старых: {ExistingReplaced}\n"
                + $"Вне текущего вида: {OutsideView} · округлено размеров: {Rounded} · скопировано видов: {ViewsCopied}"
                + (Warnings.Count == 0 ? "" : "\n" + string.Join("\n", Warnings));
        }

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication application = commandData.Application;
            UIDocument uiDocument = application.ActiveUIDocument;
            if (uiDocument == null || uiDocument.Document.IsFamilyDocument) return Result.Cancelled;

            try
            {
                RevitModelessWindow.Show(application, session => new CopyTaskFromElectricWindow(session, ReadLinks(uiDocument)));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }

        internal static List<LinkChoice> ReadLinks(UIDocument uiDocument)
        {
            var selection = new HashSet<ElementId>(uiDocument.Selection.GetElementIds());
            return new FilteredElementCollector(uiDocument.Document).OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .Where(link => link.GetLinkDocument() != null)
                .Select(link => new LinkChoice
                {
                    Id = link.Id,
                    Label = $"{link.Name} [Id {link.Id.Value}]",
                    IsPreferred = selection.Contains(link.Id)
                })
                .OrderByDescending(link => link.IsPreferred)
                .ThenBy(link => link.Label, Names).ToList();
        }

        internal static List<FamilyChoice> ReadFamilies(Document document, ElementId linkId)
        {
            Document source = GetLink(document, linkId).GetLinkDocument();
            return Boxes(source).GroupBy(box => box.Symbol.FamilyName, Names)
                .OrderBy(group => group.Key, Names)
                .Select(group => new FamilyChoice
                {
                    Name = group.Key,
                    Count = group.Count(),
                    Selected = group.Key.StartsWith("Коробка ЭЛ_Л251", StringComparison.OrdinalIgnoreCase)
                        || group.Key.StartsWith("Коробка ЭЛ_КУ1301", StringComparison.OrdinalIgnoreCase)
                }).ToList();
        }

        internal static CopyReport Copy(UIDocument uiDocument, Options options)
        {
            Document target = uiDocument.Document;
            RevitLinkInstance link = GetLink(target, options.LinkId);
            Document source = link.GetLinkDocument();
            Transform transform = link.GetTotalTransform();
            View view = uiDocument.ActiveView;
            if (options.CopyBoxes && (!(view is View3D) || view.IsTemplate))
                throw new InvalidOperationException("Для копирования коробок откройте 3D-вид.");

            var sourceBoxes = options.CopyBoxes
                ? Boxes(source).Where(box => options.Families.Contains(box.Symbol.FamilyName)).ToList()
                : new List<FamilyInstance>();
            var sourceViews = options.CopyViews ? ReadViews(source, options.ViewFilter) : new List<View>();
            var report = new CopyReport();
            if (options.CopyBoxes && sourceBoxes.Count == 0)
                report.Warnings.Add("В связи не найдено экземпляров выбранных семейств.");
            if (options.CopyViews && sourceViews.Count == 0)
                report.Warnings.Add($"В связи не найдено поддерживаемых видов по строке «{options.ViewFilter}».");
            if (sourceBoxes.Count == 0 && sourceViews.Count == 0) return report;

            using (var transaction = new Transaction(target, "Копирование задания ЭЛ"))
            using (CopyPasteOptions paste = MakePasteOptions())
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать копирование задания ЭЛ.");
                if (sourceBoxes.Count != 0)
                    CopyBoxes(target, source, view, transform, sourceBoxes, options, paste, report);
                if (sourceViews.Count != 0)
                    CopyViews(target, sourceViews, transform, options, paste, report);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил копирование задания ЭЛ.");
            }
            return report;
        }

        private static RevitLinkInstance GetLink(Document document, ElementId linkId)
        {
            var link = document.GetElement(linkId) as RevitLinkInstance;
            if (link?.GetLinkDocument() == null)
                throw new InvalidOperationException("Выбранная связь недоступна. Обновите список связей.");
            return link;
        }

        private static IEnumerable<FamilyInstance> Boxes(Document document, View view = null)
        {
            using (var collector = view == null ? new FilteredElementCollector(document) : new FilteredElementCollector(document, view.Id))
            {
                return collector.OfCategory(BoxCategory).OfClass(typeof(FamilyInstance))
                    .Cast<FamilyInstance>().Where(box => box.Symbol != null).ToList();
            }
        }

        private static void CopyBoxes(Document target, Document source, View view, Transform transform,
            List<FamilyInstance> boxes, Options options, CopyPasteOptions paste, CopyReport report)
        {
            double tolerance = UnitUtils.ConvertToInternalUnits(options.ToleranceMm, UnitTypeId.Millimeters);
            ExistingBoxes existing = options.Duplicates == DuplicateBoxes.CopyAll ? null
                : new ExistingBoxes(Boxes(target, view).Where(box => options.Families.Contains(box.Symbol.FamilyName)), tolerance);
            var ids = new List<ElementId>(boxes.Count);
            foreach (FamilyInstance box in boxes)
            {
                if (options.Duplicates == DuplicateBoxes.Skip && box.Location is LocationPoint point
                    && existing.At(box.Symbol.FamilyName, transform.OfPoint(point.Point), transform.Multiply(box.GetTransform())).Any())
                {
                    report.ExistingSkipped++;
                    continue;
                }
                ids.Add(box.Id);
            }
            if (ids.Count == 0) return;

            ICollection<ElementId> copiedIds = ElementTransformUtils.CopyElements(source, ids, target, transform, paste);
            target.Regenerate();
            var copied = copiedIds.Select(id => target.GetElement(id)).OfType<FamilyInstance>()
                .Where(box => box.Category?.Id.Value == (long)BoxCategory && options.Families.Contains(box.Symbol?.FamilyName ?? ""))
                .ToList();
            if (copied.Count == 0)
                throw new InvalidOperationException("Revit не вернул скопированные экземпляры выбранных семейств.");

            if (options.VisibleOnly)
            {
                var visible = new HashSet<ElementId>(new FilteredElementCollector(target, view.Id)
                    .OfCategory(BoxCategory).WhereElementIsNotElementType().ToElementIds());
                List<ElementId> outside = copied.Where(box => !visible.Contains(box.Id)).Select(box => box.Id).ToList();
                if (outside.Count > 0)
                {
                    copied.RemoveAll(box => !visible.Contains(box.Id));
                    target.Delete(outside);
                    report.OutsideView = outside.Count;
                }
            }

            if (options.Duplicates == DuplicateBoxes.Replace)
            {
                var replaced = new HashSet<ElementId>();
                foreach (FamilyInstance box in copied)
                {
                    if (box.Location is LocationPoint point)
                        replaced.UnionWith(existing.At(box.Symbol.FamilyName, point.Point, box.GetTransform()));
                }
                if (replaced.Count > 0) target.Delete(replaced);
                report.ExistingReplaced = replaced.Count;
            }

            report.BoxesCopied = copied.Count;
            if (options.RoundStepMm > 0)
                RoundDimensions(copied, options, report);
        }

        private static void RoundDimensions(IEnumerable<FamilyInstance> copied, Options options, CopyReport report)
        {
            double step = UnitUtils.ConvertToInternalUnits(options.RoundStepMm, UnitTypeId.Millimeters);
            int skipped = 0;
            int available = 0;
            foreach (FamilyInstance box in copied)
            {
                foreach (Parameter parameter in box.Parameters)
                {
                    if (parameter.IsReadOnly || !parameter.HasValue || parameter.Id.Value <= 0 ||
                        parameter.StorageType != StorageType.Double || parameter.Definition.GetDataType() != SpecTypeId.Length)
                        continue;
                    string name = parameter.Definition.Name.TrimStart('◦', '•', '*', ' ').Trim();
                    if (name.StartsWith("ADSK_Размер_", StringComparison.OrdinalIgnoreCase))
                        name = name.Substring("ADSK_Размер_".Length);
                    else if (name.StartsWith("ADSK_", StringComparison.OrdinalIgnoreCase))
                        name = name.Substring("ADSK_".Length);
                    if (!options.RoundDimensions.Contains(name)) continue;
                    available++;

                    double value = parameter.AsDouble();
                    if (value <= 0) continue;
                    double rounded = Math.Ceiling(value / step - 1e-9) * step;
                    if (rounded - value <= 1e-8) continue;
                    try
                    {
                        if (parameter.Set(rounded)) report.Rounded++;
                        else skipped++;
                    }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { skipped++; }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { skipped++; }
                }
            }
            if (available == 0 && report.BoxesCopied > 0)
                report.Warnings.Add("У новых коробок не найдены доступные параметры выбранных размеров экземпляра.");
            if (skipped > 0) report.Warnings.Add($"Revit не позволил изменить размеров: {skipped}.");
        }

        private sealed class ExistingBoxes
        {
            private readonly double tolerance;
            private readonly ILookup<(long X, long Y, long Z), FamilyInstance> cells;

            internal ExistingBoxes(IEnumerable<FamilyInstance> boxes, double tolerance)
            {
                this.tolerance = tolerance;
                cells = boxes.Where(box => box.Location is LocationPoint)
                    .ToLookup(box => Cell(((LocationPoint)box.Location).Point));
            }

            internal IEnumerable<ElementId> At(string family, XYZ point, Transform orientation)
            {
                const double axisCosine = 0.999390827; // 2°
                var cell = Cell(point);
                for (long x = cell.X - 1; x <= cell.X + 1; x++)
                for (long y = cell.Y - 1; y <= cell.Y + 1; y++)
                for (long z = cell.Z - 1; z <= cell.Z + 1; z++)
                {
                    foreach (FamilyInstance box in cells[(x, y, z)])
                    {
                        if (Names.Equals(family, box.Symbol.FamilyName)
                            && ((LocationPoint)box.Location).Point.DistanceTo(point) <= tolerance)
                        {
                            Transform existing = box.GetTransform();
                            if (existing.BasisX.DotProduct(orientation.BasisX) >= axisCosine
                                && existing.BasisY.DotProduct(orientation.BasisY) >= axisCosine)
                                yield return box.Id;
                        }
                    }
                }
            }

            private (long X, long Y, long Z) Cell(XYZ point) =>
                ((long)Math.Floor(point.X / tolerance), (long)Math.Floor(point.Y / tolerance),
                    (long)Math.Floor(point.Z / tolerance));
        }

        private static List<View> ReadViews(Document source, string prefix) =>
            new FilteredElementCollector(source).OfClass(typeof(View)).Cast<View>()
                .Where(view => !view.IsTemplate && view.Name.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                .Where(view => view is ViewSection || view is ViewDrafting ||
                    view is ViewPlan && (view.ViewType == ViewType.FloorPlan || view.ViewType == ViewType.CeilingPlan
                        || view.ViewType == ViewType.EngineeringPlan))
                .OrderBy(view => view.Name, Names).ToList();

        public static bool CopyView(Document doc, Document linkedDoc, string prefix = ViewNameFilter)
        {
            var views = ReadViews(linkedDoc, prefix);
            if (views.Count == 0) return false;
            var report = new CopyReport();
            using (var transaction = new Transaction(doc, "Копирование видов ЭЛ"))
            using (CopyPasteOptions paste = MakePasteOptions())
            {
                if (transaction.Start() != TransactionStatus.Started) return false;
                CopyViews(doc, views, Transform.Identity, new Options(), paste, report);
                return transaction.Commit() == TransactionStatus.Committed && report.ViewsCopied > 0;
            }
        }

        private static void CopyViews(Document target, IEnumerable<View> views, Transform transform,
            Options options, CopyPasteOptions paste, CopyReport report)
        {
            var targetViews = new FilteredElementCollector(target).OfClass(typeof(View)).Cast<View>()
                .ToLookup(view => view.Name, Names);
            var usedNames = new HashSet<string>(targetViews.Select(group => group.Key), Names);

            foreach (View source in views)
            {
                using (var edit = new SubTransaction(target))
                {
                    try
                    {
                        if (edit.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Не удалось начать копирование вида.");
                        View old = targetViews[source.Name].FirstOrDefault(view => !view.IsTemplate && view.ViewType == source.ViewType);
                        bool rename = options.ReplaceViews && old != null;
                        if (rename && old.Id == target.ActiveView.Id)
                            throw new InvalidOperationException("Переключитесь на другой вид перед заменой активного вида.");

                        View result = CreateView(target, source, transform, paste);
                        if (options.CopyViewAppearance && !(source is ViewSection))
                        {
                            try
                            {
                                result.Scale = source.Scale;
                                result.DisplayStyle = source.DisplayStyle;
                            }
                            catch (Autodesk.Revit.Exceptions.ArgumentException)
                            {
                                report.Warnings.Add($"«{source.Name}»: не удалось перенести масштаб или стиль отображения.");
                            }
                            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                            {
                                report.Warnings.Add($"«{source.Name}»: не удалось перенести масштаб или стиль отображения.");
                            }
                        }
                        if (options.CopyLines)
                        {
                            var lines = new FilteredElementCollector(source.Document).OwnedByView(source.Id)
                                .OfClass(typeof(CurveElement)).ToElementIds();
                            if (lines.Count > 0)
                                ElementTransformUtils.CopyElements(source, lines, result, Transform.Identity, paste);
                        }
                        if (options.SetDirectory) SetViewDirectory(result);
                        if (rename) target.Delete(old.Id);

                        string name = source.Name;
                        if (!rename && (result is ViewPlan || result is ViewDrafting || !Names.Equals(result.Name, source.Name)))
                        {
                            for (int suffix = 2; usedNames.Contains(name); suffix++) name = $"{source.Name} ({suffix})";
                        }
                        if (!Names.Equals(result.Name, name)) result.Name = name;
                        if (edit.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit не сохранил вид.");
                        usedNames.Add(result.Name);
                        report.ViewsCopied++;
                    }
                    catch (Exception error)
                    {
                        if (edit.GetStatus() == TransactionStatus.Started) edit.RollBack();
                        AppErrors.LogError(error);
                        report.Warnings.Add($"«{source.Name}»: {error.Message}");
                    }
                }
            }
        }

        private static View CreateView(Document target, View source, Transform transform, CopyPasteOptions paste)
        {
            if (source is ViewSection)
            {
                var copied = ElementTransformUtils.CopyElements(source.Document, new[] { source.Id },
                    target, Transform.Identity, paste).Select(id => target.GetElement(id)).OfType<View>().FirstOrDefault();
                return copied ?? throw new InvalidOperationException("Revit не вернул скопированный разрез.");
            }

            View result;
            if (source is ViewPlan plan)
            {
                Level sourceLevel = plan.GenLevel ?? throw new InvalidOperationException("У плана связи нет уровня.");
                double elevation = transform.OfPoint(new XYZ(0, 0, sourceLevel.ProjectElevation)).Z;
                double tolerance = UnitUtils.ConvertToInternalUnits(500, UnitTypeId.Millimeters);
                Level level = new FilteredElementCollector(target).OfClass(typeof(Level)).Cast<Level>()
                    .Where(item => Math.Abs(item.ProjectElevation - elevation) <= tolerance)
                    .OrderBy(item => Math.Abs(item.ProjectElevation - elevation)).FirstOrDefault();
                if (level == null) level = Level.Create(target, elevation);

                ViewFamily family = plan.ViewType == ViewType.CeilingPlan ? ViewFamily.CeilingPlan
                    : plan.ViewType == ViewType.EngineeringPlan ? ViewFamily.StructuralPlan : ViewFamily.FloorPlan;
                result = ViewPlan.Create(target, ViewTypeId(target, family), level.Id);
            }
            else
            {
                result = ViewDrafting.Create(target, ViewTypeId(target, ViewFamily.Drafting));
            }

            return result;
        }

        private static ElementId ViewTypeId(Document document, ViewFamily family) =>
            new FilteredElementCollector(document).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(type => type.ViewFamily == family)?.Id
                ?? throw new InvalidOperationException($"В проекте нет типа вида {family}.");

        private static void SetViewDirectory(View view)
        {
            Parameter parameter = view.get_Parameter(new Guid("f3ce110c-806b-4581-82fa-17fe5fd900b2"))
                ?? view.LookupParameter("Директория") ?? view.LookupParameter("Directory")
                ?? view.LookupParameter("Project Directory");
            if (parameter != null && !parameter.IsReadOnly && parameter.StorageType == StorageType.String)
                parameter.Set("Задание ЭЛ");
        }

        private static CopyPasteOptions MakePasteOptions()
        {
            var options = new CopyPasteOptions();
            options.SetDuplicateTypeNamesHandler(new DuplicateTypeHandler());
            return options;
        }

        public class SelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => element is RevitLinkInstance;
            public bool AllowReference(Reference reference, XYZ point) => false;
        }

        public class DuplicateTypeHandler : IDuplicateTypeNamesHandler
        {
            public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) =>
                DuplicateTypeAction.UseDestinationTypes;
        }
    }
}
