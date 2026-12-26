using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Числовые подписи в центрах конечных элементов.
    /// Для полей армирования выводится диаметр стержня при шаге 200 мм,
    /// а при включённой нахлёстке — диаметр / длина нахлёстки.
    /// </summary>
    internal sealed class SlabNumberDisplay
    {
        private const double MmToFeet = 1.0 / 304.8;
        private const string PreferredTextTypeName = "ADSK_Основной текст_2.5";
        private const string OwnTextTypeName = "ЕС_Изополе_числа";
        private readonly Document _document;

        public SlabNumberDisplay(Document document)
        {
            _document = document;
        }

        public void Clear()
        {
            if (_document == null || !_document.IsValidObject) return;
            using (var transaction = new Transaction(_document, "ЕС: очистка чисел по КЭ"))
            {
                transaction.Start();
                ElementId typeId = FindOwnTypeId();
                if (typeId != null) DeleteOldNotes(_document.ActiveView, typeId);
                transaction.Commit();
            }
        }

        /// <summary>Размещает числа в центрах КЭ в шахматном порядке. Возвращает число созданных подписей.</summary>
        public int Show(SlabFeMesh mesh, SlabField field, double topZmm, SlabLapSettings lap = null)
        {
            if (_document == null || !_document.IsValidObject || mesh == null || field == null) return 0;
            if (field.Values == null || field.Values.Length == 0) return 0;
            View view = _document.ActiveView;
            if (view == null)
                throw new InvalidOperationException("Откройте план этажа для показа чисел по КЭ.");
            using (var transaction = new Transaction(_document, "ЕС: числа по КЭ"))
            {
                transaction.Start();
                ElementId typeId = EnsureOwnTypeId();
                DeleteOldNotes(view, typeId);
                int created = Draw(view, mesh, field, topZmm, lap, typeId);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил числовые подписи на виде.");
                return created;
            }
        }

        internal int Draw(View view, SlabFeMesh mesh, SlabField field, double topZmm, SlabLapSettings lap,
            ElementId typeId)
        {
            if (view.AreAnnotationCategoriesHidden || view.GetCategoryHidden(new ElementId(BuiltInCategory.OST_TextNotes)))
                throw new InvalidOperationException(
                    $"На виде «{view.Name}» скрыты текстовые заметки. Проверьте видимость аннотаций и шаблон вида.");

            var options = new TextNoteOptions
            {
                TypeId = typeId,
                HorizontalAlignment = HorizontalTextAlignment.Center,
                VerticalAlignment = VerticalTextAlignment.Middle
            };
            double zFeet = (topZmm + 2.0) * MmToFeet;
            var noteIds = new List<ElementId>();
            foreach (int e in LabelCells(mesh, field))
            {
                SlabPoint center = PlateSection.Center(mesh, e);
                string text = FormatFieldValue(field, e, lap);
                if (string.IsNullOrEmpty(text)) continue;

                TextNote note = TextNote.Create(_document, view.Id,
                    new XYZ(center.X * MmToFeet, center.Y * MmToFeet, zFeet), text, options);
                if (note != null) noteIds.Add(note.Id);
            }

            SlabContourDisplay.BringVisibleDetailsToFront(_document, view, noteIds);
            return noteIds.Count;
        }

        /// <summary>Для армирования выбираем половину шахматной сетки, содержащую пик.</summary>
        internal static IEnumerable<int> LabelCells(SlabFeMesh mesh, SlabField field)
        {
            int count = Math.Min(mesh.Elements.Count, field.Values.Length);
            if (count == 0) yield break;

            bool reinforcement = field.Reinforcement || field.Key?.StartsWith("Delta", StringComparison.Ordinal) == true;
            int anchor = reinforcement ? PlateSection.Peak(field.Values) : 0;
            bool even = !reinforcement || anchor >= count || IsCheckerboardCell(mesh, anchor);
            for (int e = 0; e < count; e++)
            {
                int[] nodes = mesh.Elements[e].Nodes;
                if (nodes != null && nodes.Length >= 4 && IsCheckerboardCell(mesh, e) == even)
                    yield return e;
            }
        }

        private static bool IsCheckerboardCell(SlabFeMesh mesh, int elementIndex)
        {
            if (mesh.DxMm <= 0.0 || mesh.DyMm <= 0.0) return true;
            int[] nodes = mesh.Elements[elementIndex].Nodes;
            if (nodes == null || nodes.Length < 4) return false;
            SlabFeNode node = mesh.Nodes[nodes[0]];
            int i = node.I >= 0 ? node.I : (int)Math.Round((node.X - mesh.MinX) / mesh.DxMm);
            int j = node.J >= 0 ? node.J : (int)Math.Round((node.Y - mesh.MinY) / mesh.DyMm);
            return ((i + j) & 1) == 0;
        }

        internal static string FormatFieldValue(SlabField field, int elementIndex, SlabLapSettings lap = null)
        {
            if (field == null || field.Values == null ||
                elementIndex < 0 || elementIndex >= field.Values.Length)
                return "";

            double value = field.Values[elementIndex];
            if (field.Discrete)
            {
                int band = (int)Math.Round(value);
                if (band < 0) band = 0;
                string label = null;
                if (field.DiscreteShortLabels != null && band < field.DiscreteShortLabels.Count)
                    label = field.DiscreteShortLabels[band];
                else if (field.DiscreteLabels != null && band < field.DiscreteLabels.Count)
                    label = field.DiscreteLabels[band];
                else
                    return "!";
                if (lap != null && lap.UseLap && field.RebarOptions != null && band < field.RebarOptions.Count)
                    label += LapSuffix(field.RebarOptions[band].DiameterMm, lap);
                return label;
            }

            if (field.Reinforcement)
            {
                double areaPerBarMm2 = field.Key == "As200" ? value * 100.0 : value * 20.0;
                if (!PlateRebarLayout.TryChooseDiameter(areaPerBarMm2, out double diameter, out bool overflow))
                    return "?";
                string label = overflow
                    ? "40+"
                    : diameter.ToString("0", CultureInfo.InvariantCulture);
                if (!overflow && lap != null && lap.UseLap && lap.RsMpa > 0.0 && lap.RbtMpa > 0.0)
                    label += LapSuffix(diameter, lap);
                return label;
            }

            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static string LapSuffix(double diameter, SlabLapSettings lap)
        {
            if (lap == null || !lap.UseLap || diameter <= 0.0) return "";
            try
            {
                return " / " + lap.LengthMm(diameter).ToString("0", CultureInfo.InvariantCulture);
            }
            catch (ArgumentException)
            {
                return " / ?";
            }
        }

        private ElementId FindOwnTypeId()
        {
            TextNoteType own = new FilteredElementCollector(_document)
                .OfClass(typeof(TextNoteType))
                .Cast<TextNoteType>()
                .FirstOrDefault(type => string.Equals(type.Name, OwnTextTypeName, StringComparison.OrdinalIgnoreCase));
            return own == null ? null : own.Id;
        }

        internal ElementId EnsureOwnTypeId()
        {
            ElementId ownId = FindOwnTypeId();
            if (ownId != null) return ownId;

            var types = new FilteredElementCollector(_document)
                .OfClass(typeof(TextNoteType))
                .Cast<TextNoteType>()
                .ToList();
            TextNoteType template = types.FirstOrDefault(type =>
                    string.Equals(type.Name, PreferredTextTypeName, StringComparison.OrdinalIgnoreCase))
                ?? types.FirstOrDefault(type =>
                    !string.IsNullOrEmpty(type.Name) &&
                    type.Name.IndexOf(PreferredTextTypeName, StringComparison.OrdinalIgnoreCase) >= 0)
                ?? types.FirstOrDefault(type =>
                    !string.IsNullOrEmpty(type.Name) &&
                    type.Name.IndexOf("Основной текст", StringComparison.OrdinalIgnoreCase) >= 0);
            if (template == null)
            {
                ElementId defaultId = _document.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                template = _document.GetElement(defaultId) as TextNoteType;
            }
            if (template == null)
                throw new InvalidOperationException("В документе не найден тип текста для чисел по КЭ.");

            var ownType = template.Duplicate(OwnTextTypeName) as TextNoteType;
            if (ownType == null)
                throw new InvalidOperationException("Не удалось создать тип текста «" + OwnTextTypeName + "».");
            return ownType.Id;
        }

        private void DeleteOldNotes(View view, ElementId typeId)
        {
            var notes = new FilteredElementCollector(_document)
                .OwnedByView(view.Id)
                .OfClass(typeof(TextNote))
                .Cast<TextNote>()
                .Where(note => note.GetTypeId() == typeId)
                .ToList();
            if (notes.Count > 0) _document.Delete(notes.Select(note => note.Id).ToList());
        }
    }
}
