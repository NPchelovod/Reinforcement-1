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
        private const string ContourPrefix = "ЕС_Изополе_";
        private SlabFeMesh _shownMesh;
        private SlabField _shownField;
        private string _firstRegionId;
        private double _topZmm;
        public bool HasContours => _firstRegionId != null;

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
                DeleteRegions(_document.ActiveView, ContourPrefix);
                SlabViewLegend.Delete(_document.ActiveView);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил очистку изополей.");
                _firstRegionId = null;
                _shownField = null;
                _shownMesh = null;
            }
        }

        public void PlaceLegend()
        {
            View view = _document.ActiveView;
            if (!HasContours || _document.GetElement(_firstRegionId)?.OwnerViewId != view.Id)
                throw new InvalidOperationException("Сначала покажите нужное изополе на активном плане с включённой заливкой.");

            using (var transaction = new Transaction(_document, "ЕС: шкала изополей"))
            {
                transaction.Start();
                SlabViewLegend.Delete(view);
                SlabViewLegend.Draw(view, _shownMesh, _shownField, _topZmm);
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил шкалу на виде.");
            }
        }

        public void Show(SlabFeMesh mesh, SlabField field, double topZmm)
        {
            if (_document == null || !_document.IsValidObject || mesh == null || field?.Values == null) return;
            View view = _document.ActiveView;
            if (view == null)
                throw new InvalidOperationException("Откройте план этажа для показа изополей плиты.");

            using (var transaction = new Transaction(_document, "ЕС: изополя расчёта плиты"))
            {
                transaction.Start();
                DeleteRegions(view, ContourPrefix);
                bool hadLegend = SlabViewLegend.Delete(view);
                ElementId firstRegion = Draw(view, mesh, field, topZmm);
                if (hadLegend) SlabViewLegend.Draw(view, mesh, field, topZmm);
                SlabWallLoadDisplay.BringToFront(view);
                string firstId = _document.GetElement(firstRegion).UniqueId;
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил изополя на виде.");
                _firstRegionId = firstId;
                _shownMesh = mesh;
                _shownField = field;
                _topZmm = topZmm;
            }
        }

        // Вызывается внутри транзакции, в том числе для новых, ещё не открытых планов.
        internal static ElementId Draw(View view, SlabFeMesh mesh, SlabField field, double topZmm)
        {
            var regionIds = new List<ElementId>();
            var typeIds = RegionTypes(view.Document, field.Colors(), ContourPrefix);

            double zFeet = (topZmm + 1.0) * MmToFeet;
            ElementId invisibleLineStyleId = GetInvisibleLineStyle(view.Document);

            // Соседние КЭ одной полосы объединяем в строке в один прямоугольник.
            // На больших сетках это уменьшает число FilledRegion.
            int elementCount = Math.Min(mesh.Elements.Count, field.Values.Length);
            int[] bands = new int[elementCount];
            var regular = new bool[elementCount];
            var cells = new Dictionary<long, int>(elementCount);
            int maxI = -1, maxJ = -1;
            for (int e = 0; e < elementCount; e++)
            {
                if (field.SplitCells != null && field.SplitCells.TryGetValue(e, out var pieces))
                {
                    foreach (PlatePatch piece in pieces)
                    {
                        XYZ Point(int index) => new XYZ(piece.Corners[index].X * MmToFeet,
                            piece.Corners[index].Y * MmToFeet, zFeet);
                        AddRegion(view, regionIds, typeIds[piece.Band], invisibleLineStyleId,
                            Point(0), Point(1), Point(2), Point(3));
                    }
                    continue;
                }
                bands[e] = field.Band(e);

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
                    AddRegion(view, regionIds, typeIds[band], invisibleLineStyleId, p0, p1, p2, p3);
                    i = runEnd;
                }
            }

            if (regionIds.Count == 0)
                throw new InvalidOperationException("Не удалось создать заливку на плане «" + view.Name + "».");
            BringVisibleDetailsToFront(view.Document, view, regionIds);
            return regionIds[0];
        }

        internal static void BringVisibleDetailsToFront(Document document, View view, ICollection<ElementId> ids)
        {
            if (ids.Count == 0) return;
            document.Regenerate();
            var orderable = ids.Where(id => DetailElementOrderUtils.IsDetailElement(document, view, id)).ToList();
            if (orderable.Count == 0) return;

            try
            {
                DetailElementOrderUtils.BringToFront(document, view, orderable);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Обрезка вида может исключить часть элементов. Сохраняем заливку и подписи в исходном порядке.
            }
        }

        internal static void AddRegion(View view, ICollection<ElementId> ids, ElementId typeId, ElementId invisibleLineStyleId,
            XYZ p0, XYZ p1, XYZ p2, XYZ p3)
        {
            double tolerance = view.Document.Application.ShortCurveTolerance;
            if (p0.DistanceTo(p1) <= tolerance || p1.DistanceTo(p2) <= tolerance ||
                p2.DistanceTo(p3) <= tolerance || p3.DistanceTo(p0) <= tolerance)
                return;

            var loop = new CurveLoop();
            loop.Append(Line.CreateBound(p0, p1));
            loop.Append(Line.CreateBound(p1, p2));
            loop.Append(Line.CreateBound(p2, p3));
            loop.Append(Line.CreateBound(p3, p0));
            // Заливка строится в текущем виде (плане этажа) как view-specific filled region.
            // Перегрузка с SketchPlane предназначена для 3D-семейств и в проекте не подходит.
            FilledRegion region = FilledRegion.Create(view.Document, typeId, view.Id,
                new List<CurveLoop> { loop });
            if (region == null) return;
            if (invisibleLineStyleId != ElementId.InvalidElementId)
            {
                try { region.SetLineStyleId(invisibleLineStyleId); } catch { }
            }
            ids.Add(region.Id);
        }

        private static long CellKey(int i, int j) => ((long)i << 32) | (uint)j;

        private static XYZ ToPoint(SlabFeNode node, double zFeet)
        {
            return new XYZ(node.X * MmToFeet, node.Y * MmToFeet, zFeet);
        }

        internal static ElementId GetInvisibleLineStyle(Document document)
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

        internal static bool DeleteRegions(View view, string prefix)
        {
            Document document = view.Document;
            var typeIds = new HashSet<ElementId>(new FilteredElementCollector(document)
                .OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>()
                .Where(type => type.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(type => type.Id));
            var ids = new FilteredElementCollector(document).OwnedByView(view.Id)
                .OfClass(typeof(FilledRegion)).Where(region => typeIds.Contains(region.GetTypeId()))
                .Select(region => region.Id).ToList();
            if (ids.Count == 0) return false;
            document.Delete(ids);
            return true;
        }

        // Тип заливки общий для документа. Имя по RGB сохраняет цвета на других планах.
        internal static ElementId[] RegionTypes(Document document, SlabRgb[] colors, string prefix)
        {
            var types = new FilteredElementCollector(document)
                .OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
            FilledRegionType template = types.FirstOrDefault(t => !t.IsMasking) ?? types.FirstOrDefault();
            if (template == null)
                throw new InvalidOperationException("В документе не найден тип заполненной области для изополей.");

            ElementId solidFillId = FindSolidFillPatternId(document);
            var ids = new ElementId[colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                SlabRgb color = colors[i];
                string name = prefix + $"{color.R:X2}{color.G:X2}{color.B:X2}";
                var type = types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                if (type == null)
                {
                    type = (FilledRegionType)template.Duplicate(name);
                    type.ForegroundPatternId = solidFillId;
                    type.BackgroundPatternId = solidFillId;
                    type.ForegroundPatternColor = new Color(color.R, color.G, color.B);
                    type.BackgroundPatternColor = new Color(color.R, color.G, color.B);
                    type.IsMasking = false;
                    type.LineWeight = 1;
                    types.Add(type);
                }
                ids[i] = type.Id;
            }
            return ids;
        }

        private static ElementId FindSolidFillPatternId(Document document)
        {
            FillPatternElement pattern = new FilteredElementCollector(document)
                .OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>()
                .FirstOrDefault(p => p.GetFillPattern() != null && p.GetFillPattern().IsSolidFill);
            if (pattern == null)
                throw new InvalidOperationException("В документе не найдена сплошная штриховка для изополей.");
            return pattern.Id;
        }
    }
}
