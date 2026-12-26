using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>Видовые заливки и текст. Вызывается внутри транзакции изополей или размещения шкалы.</summary>
    internal static class SlabViewLegend
    {
        private const string Prefix = "ЕС_ШкалаКЭ_";
        private const double MmToFeet = 1.0 / 304.8;

        // Расширяем только свободную прямоугольную рамку на создаваемой копии.
        private static void FitLegendOnCopy(View view, XYZ lowerLeft, XYZ upperRight)
        {
            var scope = view.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.AsElementId();
            if (scope != null && scope != ElementId.InvalidElementId) return;
            using (var shape = view.GetCropRegionShapeManager())
                if (shape.ShapeSet || shape.Split) return;

            BoundingBoxXYZ box = view.CropBox;
            Transform inverse = box.Transform.Inverse;
            XYZ min = inverse.OfPoint(lowerLeft);
            XYZ max = inverse.OfPoint(upperRight);
            if (min.X >= box.Min.X && max.X <= box.Max.X && max.Y <= box.Max.Y) return;
            box.Min = new XYZ(Math.Min(min.X, box.Min.X), box.Min.Y, box.Min.Z);
            box.Max = new XYZ(Math.Max(max.X, box.Max.X), Math.Max(max.Y, box.Max.Y), box.Max.Z);
            view.CropBox = box;
        }

        internal static bool Delete(View view)
        {
            Document document = view.Document;
            bool hadRegions = SlabContourDisplay.DeleteRegions(view, Prefix);
            var types = new HashSet<ElementId>(new FilteredElementCollector(document)
                .OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .Where(type => type.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                .Select(type => type.Id));
            var notes = new FilteredElementCollector(document).OwnedByView(view.Id)
                .OfClass(typeof(TextNote)).Where(note => types.Contains(note.GetTypeId()))
                .Select(note => note.Id).ToList();
            if (notes.Count > 0) document.Delete(notes);
            return hadRegions || notes.Count > 0;
        }

        internal static void Draw(View view, SlabFeMesh mesh, SlabField field, double topZmm, bool fitCrop = false)
        {
            if (!(view is ViewPlan))
                throw new InvalidOperationException("Для размещения шкалы откройте план с изополями.");
            Document document = view.Document;
            var bands = SlabLegend.BuildBands(field);
            bool custom = bands.Any(band => band.Layout != null);
            bool area = bands.Any(band => band.Diameter != null);

            // Границы проекции в осях плана, включая повёрнутые виды и составные плиты.
            XYZ right = view.RightDirection;
            XYZ up = view.UpDirection;
            double left = double.MaxValue, rightEdge = double.MinValue, top = double.MinValue;
            foreach (SlabFeNode node in mesh.Nodes)
            {
                double x = node.X * right.X + node.Y * right.Y;
                double y = node.X * up.X + node.Y * up.Y;
                left = Math.Min(left, x);
                rightEdge = Math.Max(rightEdge, x);
                top = Math.Max(top, y);
            }
            var origin = (right * ((left + rightEdge) / 2) + up * top + XYZ.BasisZ * topZmm) * MmToFeet;
            double paper = view.Scale * MmToFeet;
            XYZ Point(double x, double y) => origin + (right * x + up * y) * paper;

            double width = Math.Max(72, 16 * bands.Length);
            double step = width / bands.Length;
            double middle = custom ? 19 : 15;
            if (fitCrop && view.CropBoxActive)
                FitLegendOnCopy(view, Point(-width / 2 - 3, 0), Point(width / 2 + 3, middle + 15));
            var typeIds = SlabContourDisplay.RegionTypes(document, field.Colors(), Prefix);
            ElementId style = SlabContourDisplay.GetInvisibleLineStyle(document);
            var regions = new List<ElementId>();
            for (int i = 0; i < bands.Length; i++)
            {
                double x = i * step - width / 2;
                SlabContourDisplay.AddRegion(view, regions, typeIds[i], style,
                    Point(x, middle - 3), Point(x + step, middle - 3),
                    Point(x + step, middle + 3), Point(x, middle + 3));
            }
            SlabContourDisplay.BringVisibleDetailsToFront(document, view, regions);

            var notes = new List<ElementId>();
            var textTypes = new FilteredElementCollector(document)
                .OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
            var template = document.GetElement(document.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType))
                as TextNoteType ?? textTypes.FirstOrDefault();
            if (template == null) throw new InvalidOperationException("В проекте нет типа текста для шкалы.");

            ElementId body = TextType("Подпись", 2);
            ElementId heading = TextType("Заголовок", 2.5, bold: true);
            ElementId light = bands.Any(b => b.LightText) ? TextType("Проценты", 2, white: true) : body;
            string title = field.Title;
            if (field.Reinforcement)
                title = "As · " + title + (field.WithLap ? " · с нахлёсткой" : " · без нахлёстки");
            Note(0, middle + 11, title, heading);
            for (int i = 0; i < bands.Length; i++)
            {
                var band = bands[i];
                double x = (i + 0.5) * step - width / 2;
                Note(x, middle + 6, band.Upper, body);
                Note(x, middle, band.Share, band.LightText ? light : body);
                Note(x, middle - 6, band.Diameter, body);
                Note(x, middle - 10, band.Layout, body);
            }

            string caption = area ? "Ø при шаге 200 мм" : $"Диапазон {field.ScaleMin:0.##} … {field.ScaleMax:0.##} {field.Unit}";
            if (field.BandAreasMm2 != null) caption += $"   ·   100% = {field.BandAreasMm2.Sum() / 1e6:0.###} м²";
            if (bands.Any(b => b.Diameter == "!")) caption += "   ·   ! — превышен сортамент";
            Note(0, 4, caption, body);
            SlabContourDisplay.BringVisibleDetailsToFront(document, view, notes);

            ElementId TextType(string suffix, double height, bool bold = false, bool white = false)
            {
                string name = Prefix + suffix;
                var existing = textTypes.FirstOrDefault(t => t.Name == name);
                if (existing != null) return existing.Id;
                var type = (TextNoteType)template.Duplicate(name);
                type.get_Parameter(BuiltInParameter.TEXT_SIZE).Set(height * MmToFeet);
                type.get_Parameter(BuiltInParameter.TEXT_BACKGROUND).Set((int)TextElementBackground.TBGR_TRANSPARENT);
                type.get_Parameter(BuiltInParameter.TEXT_FONT)?.Set("Arial");
                type.get_Parameter(BuiltInParameter.TEXT_WIDTH_SCALE)?.Set(1.0);
                type.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD)?.Set(bold ? 1 : 0);
                type.get_Parameter(BuiltInParameter.TEXT_BOX_VISIBILITY)?.Set(0);
                type.get_Parameter(BuiltInParameter.LINE_COLOR)?.Set(white ? 0xFDFDFD : 0);
                return type.Id;
            }

            void Note(double x, double y, string text, ElementId typeId)
            {
                if (string.IsNullOrEmpty(text)) return;
                var options = new TextNoteOptions(typeId)
                {
                    HorizontalAlignment = HorizontalTextAlignment.Center,
                    VerticalAlignment = VerticalTextAlignment.Middle
                };
                notes.Add(TextNote.Create(document, view.Id, Point(x, y), text, options).Id);
            }
        }
    }
}
