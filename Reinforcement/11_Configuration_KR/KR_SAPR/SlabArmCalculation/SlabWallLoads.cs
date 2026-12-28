using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace Reinforcement
{
    internal sealed class SlabWallSource
    {
        public string LinkUid;
        public string Name;
        public override string ToString() => Name;

        public static List<SlabWallSource> List(Document host)
        {
            var sources = new List<SlabWallSource> { new SlabWallSource { Name = "Текущий проект" } };
            using (var links = new FilteredElementCollector(host))
                foreach (var link in links.OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .Where(x => x.GetLinkDocument() != null).OrderBy(x => x.Name))
                    sources.Add(new SlabWallSource { LinkUid = link.UniqueId, Name = link.Name + " · ID " + link.Id.Value });
            return sources;
        }

        public Document Resolve(Document host, out Transform transform)
        {
            transform = Transform.Identity;
            if (LinkUid == null) return host;
            var link = host.GetElement(LinkUid) as RevitLinkInstance;
            var linked = link?.GetLinkDocument();
            if (linked == null)
                throw new InvalidOperationException("Связь АР удалена или выгружена. Обновите список и выберите источник стен.");
            transform = link.GetTotalTransform();
            return linked;
        }
    }

    internal sealed class SlabWallTypeInfo
    {
        public string Uid;
        public string Name;
        public bool Selected;
        public double Density;
        public string Origin;
    }

    internal sealed class SlabWallLoads
    {
        public SlabWallSource Source;
        public double Factor;
        public readonly Dictionary<string, double> Densities = new Dictionary<string, double>();
        private const double FeetToMm = 304.8;
        private const double BaseToleranceMm = 150;

        // У типа стены нет единой плотности. Для многослойных стен усредняем по толщине.
        private static double MaterialDensity(WallType type)
        {
            var cs = type.GetCompoundStructure();
            if (cs == null || cs.IsVerticallyCompound) return 0;
            double sum = 0, width = 0;
            foreach (var layer in cs.GetLayers())
            {
                if (layer.Width <= 0) continue;
                var material = type.Document.GetElement(layer.MaterialId) as Material;
                if (material == null) return 0;
                var asset = type.Document.GetElement(material.StructuralAssetId) as PropertySetElement;
                if (asset == null) return 0;
                double rho = UnitUtils.ConvertFromInternalUnits(asset.GetStructuralAsset().Density, UnitTypeId.KilogramsPerCubicMeter);
                if (!PlateSection.Finite(rho) || rho <= 0) return 0;
                width += layer.Width;
                sum += layer.Width * rho;
            }
            return width > 0 ? sum / width : 0;
        }

        private static bool Eligible(Wall wall) =>
            wall.StructuralUsage == StructuralWallUsage.NonBearing &&
            wall.DemolishedPhaseId == ElementId.InvalidElementId &&
            (wall.DesignOption == null || wall.DesignOption.IsPrimary);

        public static List<SlabWallTypeInfo> Types(Document host, SlabWallSource source)
        {
            Document doc = source.Resolve(host, out _);
            var result = new List<SlabWallTypeInfo>();
            using (var walls = new FilteredElementCollector(doc))
            {
                var ids = walls.OfClass(typeof(Wall)).Cast<Wall>().Where(Eligible)
                    .Select(w => w.GetTypeId()).Distinct().ToList();
                foreach (var id in ids)
                {
                    var type = doc.GetElement(id) as WallType;
                    if (type == null || type.Kind != WallKind.Basic) continue;
                    string name = type.Name;
                    var kind = CalcWalls.ClassifyWallName(name);
                    if (kind == EWallTypes.KR_Reinforcement) continue;
                    bool exterior = type.Function == WallFunction.Exterior;
                    bool selected = kind == EWallTypes.AR_Brick || kind == EWallTypes.AR_Aerocrete ||
                        kind == EWallTypes.AR_PGPorGKL || (kind == EWallTypes.None && (exterior ||
                            name.IndexOf("перегород", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("наружн", StringComparison.OrdinalIgnoreCase) >= 0));
                    double rho = MaterialDensity(type);
                    string origin = rho > 0 ? "по слоям Revit" : "введите плотность";
                    if (rho == 0 && kind == EWallTypes.AR_Brick)
                    {
                        rho = 1800;
                        origin = "пример кирпича";
                    }
                    result.Add(new SlabWallTypeInfo { Uid = type.UniqueId, Name = name, Selected = selected,
                        Density = rho, Origin = origin });
                }
            }
            return result.OrderByDescending(t => t.Selected).ThenBy(t => t.Name).ToList();
        }

        // Сбор опор ведётся только в основном файле. ID связанной стены с ним не сравниваем.
        public bool IsHostPartition(Wall wall) => Source.LinkUid == null && Eligible(wall) &&
            Densities.ContainsKey(wall.WallType.UniqueId);

        private static Outline SearchBox(IReadOnlyList<SlabSlabInfo> parts, Transform inverse)
        {
            var points = new List<XYZ>();
            foreach (double x in new[] { parts.Min(p => p.MinX), parts.Max(p => p.MaxX) })
            foreach (double y in new[] { parts.Min(p => p.MinY), parts.Max(p => p.MaxY) })
            foreach (double z in new[] { parts.Min(p => p.TopZmm) - BaseToleranceMm, parts.Max(p => p.TopZmm) + BaseToleranceMm })
                points.Add(inverse.OfPoint(new XYZ(x / FeetToMm, y / FeetToMm, z / FeetToMm)));
            return new Outline(new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)),
                new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)));
        }

        public SlabGridLoads Build(Document host, IReadOnlyList<SlabSlabInfo> parts, SlabFeMesh mesh)
        {
            var result = new SlabGridLoads();
            var traces = result.Traces;
            var doc = Source.Resolve(host, out Transform transform);
            var forces = new double[mesh.Nodes.Count];
            var weights = new double[forces.Length];
            var missing = new HashSet<string>();
            var clipped = new List<long>();
            double totalLength = 0, expectedKn = 0, transferredKn = 0, outsideM = 0;
            var gaps = new HashSet<long>();
            int count = 0;
            using (var box = SearchBox(parts, transform.Inverse))
            using (var walls = new FilteredElementCollector(doc))
            {
                foreach (var wall in walls.OfClass(typeof(Wall)).WherePasses(new BoundingBoxIntersectsFilter(box)).Cast<Wall>())
                {
                    if (!Eligible(wall) || !Densities.TryGetValue(wall.WallType.UniqueId, out double density)) continue;
                    var bounds = wall.get_BoundingBox(null);
                    if (bounds == null) continue;
                    double bottom = transform.OfPoint(bounds.Transform.OfPoint(bounds.Min)).Z * FeetToMm;
                    var regions = parts.Where(p => Math.Abs(p.TopZmm - bottom) <= BaseToleranceMm).ToList();
                    if (regions.Count == 0) continue;

                    var curve = (wall.Location as LocationCurve)?.Curve;
                    if (curve == null || !curve.IsBound)
                        throw new InvalidOperationException("Нет оси стены ID " + wall.Id.Value + " в " + Source.Name);
                    var axis = curve.Tessellate().Select(p => transform.OfPoint(p))
                        .Select(p => new SlabPoint(p.X * FeetToMm, p.Y * FeetToMm)).ToList();
                    double length = 0;
                    for (int i = 1; i < axis.Count; i++)
                    {
                        double x = axis[i].X - axis[i - 1].X, y = axis[i].Y - axis[i - 1].Y;
                        length += Math.Sqrt(x*x + y*y) / 1000;
                    }
                    Array.Clear(weights, 0, weights.Length);
                    var trace = new SlabWallTrace { WallId = wall.Id.Value };
                    double used = SlabLineLoad.ApplyToSlab(mesh, axis, 1, weights, regions, trace);
                    if (trace.OnSlabM <= 1e-9) continue;
                    outsideM += Math.Max(0, length - trace.OnSlabM);
                    if (trace.OnSlabM < length - 0.001) clipped.Add(wall.Id.Value);
                    if (used < trace.OnSlabM - 1e-6) gaps.Add(wall.Id.Value);
                    if (!(density > 0))
                    {
                        missing.Add(wall.Name);
                        continue;
                    }
                    // Чистый объём Revit после вырезов. Масса проёмов вычтена один раз.
                    var volumeParam = wall.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
                    double volume = volumeParam != null && volumeParam.HasValue
                        ? UnitUtils.ConvertFromInternalUnits(volumeParam.AsDouble(), UnitTypeId.CubicMeters) : 0;
                    if (!(volume > 0))
                        throw new InvalidOperationException("Проверьте объём стены ID " + wall.Id.Value + " в " + Source.Name);
                    double knPerM = volume * density / 1000 * PlatePressure.KnPerTonneForce * Factor / length;
                    expectedKn += trace.OnSlabM * knPerM;
                    transferredKn += trace.TransferredM * knPerM;
                    if (used <= 0) continue;
                    for (int n = 0; n < forces.Length; n++) forces[n] += weights[n] * knPerM;
                    trace.KnPerM = knPerM;
                    traces?.Add(trace);
                    totalLength += used;
                    count++;
                }
            }
            if (missing.Count > 0)
                throw new InvalidOperationException("Укажите плотность в разделе «Типы стен АР» для " + string.Join(", ", missing));
            if (count == 0 && gaps.Count == 0)
                throw new InvalidOperationException("На плите нет подходящих осей стен. Проверьте источник, типы стен и отметку низа (±150 мм от верха плиты).");
            string summary = string.Format("Стены АР · {0} · стен {1} · длина {2:0.##} м · γf = {3:0.###} · добавлено {4:0.##} кН",
                Source.Name, count, totalLength, Factor, forces.Sum());
            summary += $"\nПо геометрии плиты {expectedKn:0.##} кН · на узлах {forces.Sum():0.##} кН" +
                $" · из них у границ вне ячеек {transferredKn:0.##} кН.";
            if (gaps.Count > 0)
                summary += $"\nВНИМАНИЕ! Сетка не приняла {expectedKn-forces.Sum():0.###} кН. Уточните шаг. Стены ID " +
                    string.Join(", ",gaps.Take(10)) + (gaps.Count > 10 ? "…" : "");
            if (clipped.Count > 0) summary += $"\nЗа границей плит или над проёмами исключено {outsideM:0.###} м осей. Стен: " +
                clipped.Count + " (ID " + string.Join(", ", clipped.Take(10)) + (clipped.Count > 10 ? "…" : "") + ").";
            result.Summary = summary;
            result.MissingKn = Math.Max(0,expectedKn-forces.Sum());
            result.Forces = forces;
            return result;
        }
    }
}
