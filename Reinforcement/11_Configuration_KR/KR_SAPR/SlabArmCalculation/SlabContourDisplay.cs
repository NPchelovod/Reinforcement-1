using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class SlabContourDisplay
    {
        private const double MmToFeet = 1.0 / 304.8;
        private readonly Document _document;
        private readonly List<ElementId> _regionIds = new List<ElementId>();
        private ElementId[] _typeIds;

        public SlabContourDisplay(Document document)
        {
            _document = document;
        }

        public void Clear()
        {
            if (_document == null || !_document.IsValidObject) return;
            using (var transaction = new Transaction(_document, "ЕС: очистка изополей плиты"))
            {
                transaction.Start();
                DeleteOldElements(_document);
                transaction.Commit();
            }
        }

        public void Show(SlabFeMesh mesh, double[] values, double scaleMin, double scaleMax,
            bool diverging, double topZmm, IList<SlabRgb> discreteColors = null)
        {
            if (_document == null || !_document.IsValidObject || mesh == null || values == null) return;
            if (scaleMax <= scaleMin) scaleMax = scaleMin + 1.0;
            View view = _document.ActiveView;
            if (view == null)
                throw new InvalidOperationException("Откройте план этажа для показа изополей плиты.");

            using (var transaction = new Transaction(_document, "ЕС: изополя расчёта плиты"))
            {
                transaction.Start();
                DeleteOldElements(_document);
                EnsureTypes(_document);
                bool useDiscrete = discreteColors != null && discreteColors.Count > 0;
                SlabRgb[] colors = useDiscrete
                    ? discreteColors.ToArray()
                    : SlabPalette.GetColors(diverging, 10);
                long solidFillId = FindSolidFillPatternId(_document);
                for (int i = 0; i < _typeIds.Length && i < colors.Length; i++)
                {
                    FilledRegionType type = _document.GetElement(_typeIds[i]) as FilledRegionType;
                    if (type == null) continue;
                    type.ForegroundPatternId = new ElementId(solidFillId);
                    type.BackgroundPatternId = new ElementId(solidFillId);
                    type.ForegroundPatternColor = new Color(colors[i].R, colors[i].G, colors[i].B);
                    type.BackgroundPatternColor = new Color(colors[i].R, colors[i].G, colors[i].B);
                    type.IsMasking = false;
                    type.LineWeight = 1;
                }

                double zFeet = (topZmm + 1.0) * MmToFeet;
                ElementId invisibleLineStyleId = GetInvisibleLineStyle(_document);
                double range = scaleMax - scaleMin;
                for (int e = 0; e < mesh.Elements.Count && e < values.Length; e++)
                {
                    int band;
                    if (useDiscrete)
                    {
                        band = (int)Math.Round(values[e]);
                        if (band < 0) band = 0;
                        if (band >= colors.Length) band = colors.Length - 1;
                    }
                    else
                    {
                        double t = (values[e] - scaleMin) / range;
                        if (t < 0.0) t = 0.0;
                        else if (t > 1.0) t = 1.0;
                        band = (int)Math.Floor(t * 10.0);
                        if (band < 0) band = 0;
                        if (band > 9) band = 9;
                    }
                    ElementId typeId = _typeIds[band];

                    int[] nodes = mesh.Elements[e].Nodes;
                    XYZ p0 = ToPoint(mesh.Nodes[nodes[0]], zFeet);
                    XYZ p1 = ToPoint(mesh.Nodes[nodes[1]], zFeet);
                    XYZ p2 = ToPoint(mesh.Nodes[nodes[2]], zFeet);
                    XYZ p3 = ToPoint(mesh.Nodes[nodes[3]], zFeet);
                    if (p0.DistanceTo(p1) < 0.001 || p1.DistanceTo(p2) < 0.001 ||
                        p2.DistanceTo(p3) < 0.001 || p3.DistanceTo(p0) < 0.001)
                        continue;

                    var loop = new CurveLoop();
                    loop.Append(Line.CreateBound(p0, p1));
                    loop.Append(Line.CreateBound(p1, p2));
                    loop.Append(Line.CreateBound(p2, p3));
                    loop.Append(Line.CreateBound(p3, p0));
                    // Заливка строится в текущем виде (плане этажа) как view-specific filled region.
                    // Перегрузка с SketchPlane предназначена для 3D-семейств и в проекте не подходит.
                    FilledRegion region = FilledRegion.Create(_document, typeId, view.Id,
                        new List<CurveLoop> { loop });
                    if (region == null) continue;
                    if (invisibleLineStyleId != ElementId.InvalidElementId)
                    {
                        try { region.SetLineStyleId(invisibleLineStyleId); } catch { }
                    }
                    _regionIds.Add(region.Id);
                }
                if (_regionIds.Count > 0)
                {
                    _document.Regenerate();
                    DetailElementOrderUtils.BringToFront(_document, view, _regionIds);
                }
                transaction.Commit();
            }
        }

        private static XYZ ToPoint(SlabFeNode node, double zFeet)
        {
            return new XYZ(node.X * MmToFeet, node.Y * MmToFeet, zFeet);
        }

        private static ElementId GetInvisibleLineStyle(Document document)
        {
            if (document == null) return ElementId.InvalidElementId;
            foreach (ElementId id in FilledRegion.GetValidLineStyleIdsForFilledRegion(document))
            {
                GraphicsStyle style = document.GetElement(id) as GraphicsStyle;
                if (style == null) continue;
                if (style.GraphicsStyleCategory != null &&
                    style.GraphicsStyleCategory.Id.Value == (long)BuiltInCategory.OST_InvisibleLines)
                    return id;
            }
            return ElementId.InvalidElementId;
        }

        private void DeleteOldElements(Document document)
        {
            foreach (ElementId id in _regionIds)
            {
                if (document.GetElement(id) != null)
                {
                    try { document.Delete(id); } catch { }
                }
            }
            _regionIds.Clear();

            // Убираем изополя, оставшиеся от предыдущего открытия окна или другой сессии плагина.
            var ourTypes = new HashSet<ElementId>();
            foreach (FilledRegionType type in new FilteredElementCollector(document)
                .OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>())
            {
                if (!string.IsNullOrEmpty(type.Name) &&
                    type.Name.StartsWith("ЕС_Изополе_", StringComparison.OrdinalIgnoreCase))
                    ourTypes.Add(type.Id);
            }
            if (ourTypes.Count > 0)
            {
                foreach (FilledRegion region in new FilteredElementCollector(document)
                    .OfClass(typeof(FilledRegion)).Cast<FilledRegion>())
                {
                    if (!ourTypes.Contains(region.GetTypeId())) continue;
                    try { document.Delete(region.Id); } catch { }
                }
            }
            foreach (SketchPlane plane in new FilteredElementCollector(document)
                .OfClass(typeof(SketchPlane)).Cast<SketchPlane>())
            {
                if (!string.Equals(plane.Name, "ЕС_Изополе_плита", StringComparison.OrdinalIgnoreCase)) continue;
                try { document.Delete(plane.Id); } catch { }
            }
        }

        private void EnsureTypes(Document document)
        {
            var types = new FilteredElementCollector(document)
                .OfClass(typeof(FilledRegionType))
                .Cast<FilledRegionType>()
                .ToList();
            FilledRegionType template = types.FirstOrDefault(t => !t.IsMasking) ?? types.FirstOrDefault();
            if (template == null)
                throw new InvalidOperationException("В документе не найден тип заполненной области для изополей.");

            long solidFillId = FindSolidFillPatternId(document);
            _typeIds = new ElementId[11];
            for (int i = 0; i < 11; i++)
            {
                string name = "ЕС_Изополе_" + (i + 1).ToString("00");
                FilledRegionType type = types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (type == null)
                {
                    type = template.Duplicate(name) as FilledRegionType;
                    if (type != null)
                    {
                        type.ForegroundPatternId = new ElementId(solidFillId);
                        type.BackgroundPatternId = new ElementId(solidFillId);
                        type.IsMasking = false;
                        type.LineWeight = 1;
                    }
                }
                if (type == null) throw new InvalidOperationException("Не удалось создать тип изополя: " + name);
                _typeIds[i] = type.Id;
            }
        }

        private static long FindSolidFillPatternId(Document document)
        {
            FillPatternElement pattern = new FilteredElementCollector(document)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(p => p.GetFillPattern() != null && p.GetFillPattern().IsSolidFill);
            if (pattern == null)
                throw new InvalidOperationException("В документе не найдена сплошная штриховка для изополей.");
            return pattern.Id.IntegerValue;
        }
    }
}
