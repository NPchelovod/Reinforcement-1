using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Reinforcement
{
    // Видовые линии и подписи не затрагивают ни стены, ни связанную модель.
    internal static class SlabWallLoadDisplay
    {
        private const string TextName = "ЕС_Погонные нагрузки_1.8";
        private static readonly Guid MarkerId = new Guid("7a2625da-e154-44ab-ad25-ad80a2ce6153");
        internal static readonly (double limit, SlabRgb color, string label)[] Bands =
        {
            (0.25, new SlabRgb(31, 94, 204), "≤ 0,25"),
            (0.50, new SlabRgb(0, 159, 182), "0,25–0,50"),
            (0.75, new SlabRgb(31, 153, 78), "0,50–0,75"),
            (1.00, new SlabRgb(217, 161, 0), "0,75–1,00"),
            (1.50, new SlabRgb(235, 93, 14), "1,00–1,50"),
            (double.PositiveInfinity, new SlabRgb(202, 22, 60), "> 1,50")
        };

        private static Schema Marker()
        {
            var existing = Schema.Lookup(MarkerId);
            if (existing != null) return existing;
            using (var builder = new SchemaBuilder(MarkerId))
            {
                builder.SetSchemaName("ReinforcementWallLoadOnPlan");
                builder.SetReadAccessLevel(AccessLevel.Public);
                builder.SetWriteAccessLevel(AccessLevel.Public);
                builder.AddSimpleField("SourceWall", typeof(string));
                return builder.Finish();
            }
        }

        private static ICollection<ElementId> Owned(View view)
        {
            if (Schema.Lookup(MarkerId) == null) return new List<ElementId>();
            using (var filter = new ExtensibleStorageFilter(MarkerId))
            using (var collector = new FilteredElementCollector(view.Document))
                return collector.OwnedByView(view.Id).WherePasses(filter).ToElementIds();
        }

        internal static void BringToFront(View view)
        {
            SlabContourDisplay.BringVisibleDetailsToFront(view.Document, view, Owned(view));
        }

        internal static string Clear(View view)
        {
            var ids = Owned(view);
            if (ids.Count == 0) return "На виде «" + view.Name + "» нет схемы нагрузок.";
            using (var tx = new Transaction(view.Document, "ЕС: убрать нагрузки от стен"))
            {
                tx.Start();
                view.Document.Delete(ids);
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Не удалось удалить схему нагрузок.");
            }
            return "Схема нагрузок удалена с вида «" + view.Name + "».";
        }

        private static ElementId LabelType(Document doc)
        {
            var types = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
            var existing = types.FirstOrDefault(t => t.Name == TextName);
            if (existing != null) return existing.Id;
            var template = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)) as TextNoteType
                ?? types.FirstOrDefault();
            if (template == null) throw new InvalidOperationException("В проекте нет типа текста для погонных нагрузок.");
            var type = (TextNoteType)template.Duplicate(TextName);
            type.get_Parameter(BuiltInParameter.TEXT_SIZE).Set(1.8 / 304.8);
            type.get_Parameter(BuiltInParameter.TEXT_BACKGROUND).Set((int)TextElementBackground.TBGR_OPAQUE);
            type.get_Parameter(BuiltInParameter.TEXT_FONT)?.Set("Arial");
            type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.Set(1.0);
            type.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD)?.Set(1);
            type.get_Parameter(BuiltInParameter.TEXT_BOX_VISIBILITY)?.Set(0);
            type.get_Parameter(BuiltInParameter.LINE_COLOR)?.Set(0);
            return type.Id;
        }

        internal static string Show(View view, IList<SlabWallTrace> traces)
        {
            var plan = view as ViewPlan;
            if (plan == null || plan.IsTemplate || plan.GenLevel == null || !plan.AreGraphicsOverridesAllowed())
                throw new InvalidOperationException("Для показа нагрузок откройте план перекрытия.");
            if (plan.AreAnnotationCategoriesHidden || plan.GetCategoryHidden(new ElementId(BuiltInCategory.OST_TextNotes)) ||
                plan.GetCategoryHidden(new ElementId(BuiltInCategory.OST_Lines)))
                throw new InvalidOperationException("На плане скрыты линии или текстовые заметки. Проверьте видимость и шаблон вида.");

            Document doc = plan.Document;
            var existing = Owned(plan);
            var lines = new List<ElementId>();
            var notes = new List<ElementId>();
            var labels = new List<(double x, double y, double halfWidth, double halfHeight)>();
            var skipped = new HashSet<long>();
            int shown = 0;
            double z = plan.GenLevel.ProjectElevation;
            double tolerance = doc.Application.ShortCurveTolerance;
            using (var tx = new Transaction(doc, "ЕС: показать нагрузки от стен"))
            {
                tx.Start();
                if (existing.Count > 0) doc.Delete(existing);
                Schema marker = Marker();
                var type = LabelType(doc);
                foreach (var wall in traces.OrderByDescending(w => w.KnPerM))
                {
                    int before = lines.Count;
                    double value = Math.Round(wall.TonnesPerM, 3, MidpointRounding.AwayFromZero);
                    string text = (value == 0 ? "<0,001" : value.ToString("0.000", CultureInfo.GetCultureInfo("ru-RU"))) + " т/м";
                    var rgb = Bands.First(b => value <= b.limit).color;
                    using (var style = new OverrideGraphicSettings())
                    using (var tag = new Entity(marker))
                    {
                        tag.Set("SourceWall", wall.WallId.ToString(CultureInfo.InvariantCulture));
                        style.SetProjectionLineColor(new Color(rgb.R, rgb.G, rgb.B));
                        style.SetProjectionLineWeight(6);
                        style.SetProjectionLinePatternId(LinePatternElement.GetSolidPatternId());
                        foreach (var path in wall.Paths)
                        {
                            var points = path.Select(p => new XYZ(p.X / 304.8, p.Y / 304.8, z)).ToList();
                            double length = 0;
                            for (int i = 1; i < points.Count; i++)
                            {
                                var a = points[i - 1];
                                var b = points[i];
                                double span = a.DistanceTo(b);
                                if (span <= tolerance) { skipped.Add(wall.WallId); continue; }
                                var line = doc.Create.NewDetailCurve(plan, Line.CreateBound(a, b));
                                line.SetEntity(tag);
                                plan.SetElementOverrides(line.Id, style);
                                lines.Add(line.Id);
                                length += span;
                            }
                            if (length == 0) continue;
                            var note = Label(plan, points, length, tolerance, type, text, labels);
                            note.SetEntity(tag);
                            notes.Add(note.Id);
                        }
                    }
                    if (lines.Count > before) shown++;
                }
                if (lines.Count == 0) throw new InvalidOperationException("Нет участков длиннее минимальной линии Revit.");
                SlabContourDisplay.BringVisibleDetailsToFront(doc, plan, lines);
                SlabContourDisplay.BringVisibleDetailsToFront(doc, plan, notes);
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил схему нагрузок.");
            }
            string result = $"План «{plan.Name}» · стен {shown} из {traces.Count} · подписей {notes.Count}.";
            if (skipped.Count != 0) result += " Из-за минимальной длины Revit пропущены короткие участки стен ID " +
                string.Join(", ", skipped.Take(10)) + ".";
            return result;
        }

        // Одна подпись на непрерывный участок. Координаты занятых мест в мм на бумаге.
        private static TextNote Label(ViewPlan view, List<XYZ> path, double length, double tolerance, ElementId type,
            string text, List<(double x, double y, double halfWidth, double halfHeight)> occupied)
        {
            XYZ right = view.RightDirection, up = view.UpDirection;
            double paper = view.Scale / 304.8;
            XYZ chosen = null;
            double angle = 0;
            var box = (x: 0.0, y: 0.0, halfWidth: 0.0, halfHeight: 0.0);
            int best = int.MaxValue;
            foreach (double share in new[] { 0.5, 0.32, 0.68, 0.18, 0.82 })
            {
                double distance = share * length;
                for (int i = 1; i < path.Count; i++)
                {
                    XYZ edge = path[i] - path[i - 1];
                    double size = edge.GetLength();
                    if (size <= tolerance) continue;
                    if (distance > size) { distance -= size; continue; }
                    XYZ along = edge.Normalize();
                    XYZ anchor = path[i - 1] + along * distance;
                    double dx = along.DotProduct(right), dy = along.DotProduct(up);
                    if (dx < -1e-8 || (Math.Abs(dx) <= 1e-8 && dy < 0)) { dx = -dx; dy = -dy; }
                    double w = 6.4 * Math.Abs(dx) + 1.6 * Math.Abs(dy);
                    double h = 6.4 * Math.Abs(dy) + 1.6 * Math.Abs(dx);
                    foreach (double offset in new[] { 2.1, -2.1, 5.5, -5.5 })
                    {
                        XYZ point = anchor + (up * dx - right * dy) * (paper * offset);
                        double x = point.DotProduct(right) / paper, y = point.DotProduct(up) / paper;
                        int overlaps = occupied.Count(b => Math.Abs(x - b.x) < w + b.halfWidth &&
                            Math.Abs(y - b.y) < h + b.halfHeight);
                        if (overlaps >= best) continue;
                        chosen = point;
                        angle = Math.Atan2(dy, dx);
                        box = (x, y, w, h);
                        best = overlaps;
                        if (best == 0) break;
                    }
                    break;
                }
                if (best == 0) break;
            }
            occupied.Add(box);
            using (var options = new TextNoteOptions(type))
            {
                options.HorizontalAlignment = HorizontalTextAlignment.Center;
                options.VerticalAlignment = VerticalTextAlignment.Middle;
                options.Rotation = angle;
                options.KeepRotatedTextReadable = true;
                return TextNote.Create(view.Document, view.Id, chosen, text, options);
            }
        }
    }
}
