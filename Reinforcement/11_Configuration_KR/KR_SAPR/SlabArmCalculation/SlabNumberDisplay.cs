using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class SlabLapSettings
    {
        public bool UseLap;
        public double RsMpa;
        public double RbtMpa;
        public RebarSurfaceType Surface;
        public double Percent;
    }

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
        private static readonly double[] StandardDiameters =
        {
            6.0, 8.0, 10.0, 12.0, 14.0, 16.0, 18.0, 20.0,
            22.0, 25.0, 28.0, 32.0, 36.0, 40.0
        };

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
                if (typeId != null) DeleteOldNotes(typeId);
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
            if (view.GetCategoryHidden(new ElementId(BuiltInCategory.OST_TextNotes)))
                throw new InvalidOperationException(
                    "В активном виде скрыта категория «Текстовые заметки» — числа по КЭ не будут видны. " +
                    "Включите категорию в видимости вида или снимите шаблон вида.");

            int created;
            using (var transaction = new Transaction(_document, "ЕС: числа по КЭ"))
            {
                transaction.Start();
                ElementId typeId = EnsureOwnTypeId();
                DeleteOldNotes(typeId);

                var options = new TextNoteOptions
                {
                    TypeId = typeId,
                    HorizontalAlignment = HorizontalTextAlignment.Center,
                    VerticalAlignment = VerticalTextAlignment.Middle
                };
                double zFeet = (topZmm + 2.0) * MmToFeet;
                var noteIds = new List<ElementId>();
                int count = Math.Min(mesh.Elements.Count, field.Values.Length);
                for (int e = 0; e < count; e++)
                {
                    if (!IsCheckerboardCell(mesh, e)) continue;
                    int[] nodes = mesh.Elements[e].Nodes;
                    if (nodes == null || nodes.Length < 4) continue;

                    double x = 0.0, y = 0.0;
                    for (int k = 0; k < 4; k++)
                    {
                        SlabFeNode node = mesh.Nodes[nodes[k]];
                        x += node.X;
                        y += node.Y;
                    }
                    x *= 0.25;
                    y *= 0.25;

                    string text = FormatFieldValue(field, e, lap);
                    if (string.IsNullOrEmpty(text)) continue;

                    TextNote note = TextNote.Create(_document, view.Id,
                        new XYZ(x * MmToFeet, y * MmToFeet, zFeet), 0.0, text, options);
                    if (note != null) noteIds.Add(note.Id);
                }

                if (noteIds.Count > 0)
                {
                    _document.Regenerate();
                    DetailElementOrderUtils.BringToFront(_document, view, noteIds);
                }
                created = noteIds.Count;
                transaction.Commit();
            }
            return created;
        }

        /// <summary>Числа ставим через один КЭ в шахматном порядке.</summary>
        internal static bool IsCheckerboardCell(SlabFeMesh mesh, int elementIndex)
        {
            if (mesh == null || mesh.DxMm <= 0.0 || mesh.DyMm <= 0.0) return true;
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
                if (lap != null && lap.UseLap && TryParseDiameter(label, out double discreteDiameter))
                    label += LapSuffix(discreteDiameter, lap);
                return label;
            }

            if (field.Reinforcement)
            {
                double areaPerBarMm2 = field.Key == "As200" ? value * 100.0 : value * 20.0;
                if (!TryChooseDiameter(areaPerBarMm2, out double diameter, out bool overflow))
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

        private static bool TryChooseDiameter(double areaMm2, out double diameter, out bool overflow)
        {
            diameter = 0.0;
            overflow = false;
            if (double.IsNaN(areaMm2) || double.IsInfinity(areaMm2)) return false;
            for (int i = 0; i < StandardDiameters.Length; i++)
            {
                double candidate = StandardDiameters[i];
                double area = Math.PI * candidate * candidate / 4.0;
                if (area + 1e-6 >= areaMm2)
                {
                    diameter = candidate;
                    return true;
                }
            }
            diameter = StandardDiameters[StandardDiameters.Length - 1];
            overflow = true;
            return true;
        }

        private static string LapSuffix(double diameter, SlabLapSettings lap)
        {
            if (lap == null || !lap.UseLap || diameter <= 0.0) return "";
            try
            {
                double length = RebarAnchorageCalculator.TensionLap(diameter,lap.RsMpa,lap.RbtMpa,lap.Surface,lap.Percent);
                return " / " + Math.Ceiling(length).ToString("0", CultureInfo.InvariantCulture);
            }
            catch (ArgumentException)
            {
                return " / ?";
            }
        }

        private static bool TryParseDiameter(string label, out double diameter)
        {
            diameter = 0.0;
            if (string.IsNullOrEmpty(label)) return false;
            int index = label.IndexOf("d", StringComparison.OrdinalIgnoreCase);
            if (index < 0 || index + 1 >= label.Length) return false;
            int end = index + 1;
            while (end < label.Length &&
                   (char.IsDigit(label[end]) || label[end] == '.' || label[end] == ','))
                end++;
            if (end == index + 1) return false;
            string value = label.Substring(index + 1, end - index - 1).Replace(',', '.');
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out diameter) &&
                   diameter > 0.0;
        }

        private ElementId FindOwnTypeId()
        {
            TextNoteType own = new FilteredElementCollector(_document)
                .OfClass(typeof(TextNoteType))
                .Cast<TextNoteType>()
                .FirstOrDefault(type => string.Equals(type.Name, OwnTextTypeName, StringComparison.OrdinalIgnoreCase));
            return own == null ? null : own.Id;
        }

        private ElementId EnsureOwnTypeId()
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

        private void DeleteOldNotes(ElementId typeId)
        {
            var notes = new FilteredElementCollector(_document)
                .OfClass(typeof(TextNote))
                .Cast<TextNote>()
                .Where(note => note.GetTypeId() == typeId)
                .ToList();
            foreach (TextNote note in notes)
            {
                try { _document.Delete(note.Id); }
                catch { }
            }
        }
    }
}
