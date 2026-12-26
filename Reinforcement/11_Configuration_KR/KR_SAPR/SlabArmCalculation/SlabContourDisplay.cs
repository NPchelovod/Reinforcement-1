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

                // Соседние КЭ одной полосы объединяем в строке в один прямоугольник.
                // На больших сетках это уменьшает число FilledRegion.
                int elementCount = Math.Min(mesh.Elements.Count, values.Length);
                int[] bands = new int[elementCount];
                var regular = new bool[elementCount];
                var cells = new Dictionary<long, int>(elementCount);
                int maxI = -1, maxJ = -1;
                for (int e = 0; e < elementCount; e++)
                {
                    int band = GetBand(values[e], useDiscrete, scaleMin, range, colors.Length);
                    if (band >= _typeIds.Length) band = _typeIds.Length - 1;
                    bands[e] = band;

                    int[] nodes = mesh.Elements[e].Nodes;
                    if (nodes == null || nodes.Length < 4) continue;
                    regular[e] = !Array.Exists(nodes, index => mesh.Nodes[index].Moved);
                    SlabFeNode node = mesh.Nodes[nodes[0]];
                    int i = node.I >= 0 ? node.I : (int)Math.Round((node.X - mesh.MinX) / mesh.DxMm);
                    int j = node.J >= 0 ? node.J : (int)Math.Round((node.Y - mesh.MinY) / mesh.DyMm);
                    if (i < 0) i = 0;
                    if (j < 0) j = 0;
                    cells[CellKey(i, j)] = e;
                    if (i > maxI) maxI = i;
                    if (j > maxJ) maxJ = j;
                }

                for (int j = 0; j <= maxJ; j++)
                {
                    int i = 0;
                    while (i <= maxI)
                    {
                        if (!cells.TryGetValue(CellKey(i, j), out int e))
                        {
                            i++;
                            continue;
                        }

                        int band = bands[e];
                        int runEnd = i + 1;
                        while (regular[e] && runEnd <= maxI &&
                               cells.TryGetValue(CellKey(runEnd, j), out int next) &&
                               regular[next] && bands[next] == band)
                        {
                            runEnd++;
                        }

                        int first = cells[CellKey(i, j)];
                        int last = cells[CellKey(runEnd - 1, j)];
                        int[] firstNodes = mesh.Elements[first].Nodes;
                        int[] lastNodes = mesh.Elements[last].Nodes;
                        XYZ p0 = ToPoint(mesh.Nodes[firstNodes[0]], zFeet);
                        XYZ p1 = ToPoint(mesh.Nodes[lastNodes[1]], zFeet);
                        XYZ p2 = ToPoint(mesh.Nodes[lastNodes[2]], zFeet);
                        XYZ p3 = ToPoint(mesh.Nodes[firstNodes[3]], zFeet);
                        AddRegion(view, _typeIds[band], invisibleLineStyleId, p0, p1, p2, p3);
                        i = runEnd;
                    }
                }

                if (_regionIds.Count > 0)
                {
                    _document.Regenerate();
                    DetailElementOrderUtils.BringToFront(_document, view, _regionIds);
                }
                transaction.Commit();
            }
        }

        private void AddRegion(View view, ElementId typeId, ElementId invisibleLineStyleId,
            XYZ p0, XYZ p1, XYZ p2, XYZ p3)
        {
            if (p0.DistanceTo(p1) < 0.001 || p1.DistanceTo(p2) < 0.001 ||
                p2.DistanceTo(p3) < 0.001 || p3.DistanceTo(p0) < 0.001)
                return;

            var loop = new CurveLoop();
            loop.Append(Line.CreateBound(p0, p1));
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p0));
            // Заливка строится в текущем виде (плане этажа) как view-specific filled region.
            // Перегрузка с SketchPlane предназначена для 3D-семейств и в проекте не подходит.
            FilledRegion region = FilledRegion.Create(_document, typeId, view.Id,
                new List<CurveLoop> { loop });
            if (region == null) return;
            if (invisibleLineStyleId != ElementId.InvalidElementId)
            {
                try { region.SetLineStyleId(invisibleLineStyleId); } catch { }
            }
            _regionIds.Add(region.Id);
        }

        private static int GetBand(double value, bool useDiscrete, double scaleMin, double range, int bandCount)
        {
            if (bandCount < 1) return 0;
            if (useDiscrete)
            {
                int band = (int)Math.Round(value);
                if (band < 0) band = 0;
                if (band >= bandCount) band = bandCount - 1;
                return band;
            }

            double t = (value - scaleMin) / range;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            int continuousBand = (int)Math.Floor(t * 10.0);
            if (continuousBand < 0) continuousBand = 0;
            if (continuousBand >= bandCount) continuousBand = bandCount - 1;
            return continuousBand;
        }

        private static long CellKey(int i, int j) => ((long)i << 32) | (uint)j;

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
