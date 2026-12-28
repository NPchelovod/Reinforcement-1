using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class SlabSlabInfo : SlabRegion
    {
        public Floor Floor;
        public string Name = "";
        public string LevelName = "";
        public string MaterialName = "";
        public string ConcreteClass = "B25";
    }

    internal static class SlabRevitGeometry
    {
        private const double FeetToMm = 304.8;

        public static List<Floor> GetFloors(Document document)
        {
            if (document == null) return new List<Floor>();
            return new FilteredElementCollector(document)
                .OfClass(typeof(Floor))
                .Cast<Floor>()
                .Where(floor => floor.Category != null)
                .OrderBy(floor => GetLevelElevation(document, floor))
                .ThenBy(floor => floor.Id.Value)
                .ToList();
        }

        public static string GetTypeName(Element element)
        {
            if (element == null) return "";
            Element type = element.Document.GetElement(element.GetTypeId());
            return type != null && !string.IsNullOrEmpty(type.Name) ? type.Name : (element.Name ?? "");
        }

        private static double GetLevelElevation(Document document, Floor floor)
        {
            Element level = document.GetElement(floor.LevelId);
            Level value = level as Level;
            return value != null ? value.Elevation : 0.0;
        }

        public static SlabSlabInfo ReadSlabSummary(Floor floor, Document document)
        {
            if (floor == null) throw new ArgumentNullException(nameof(floor));
            if (document == null) throw new ArgumentNullException(nameof(document));

            var info = new SlabSlabInfo { Floor = floor };
            info.Name = GetTypeName(floor);
            Element level = document.GetElement(floor.LevelId);
            if (level != null) info.LevelName = level.Name;

            Parameter thicknessParameter = floor.get_Parameter(BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM);
            if (thicknessParameter == null)
            {
                FloorType floorType = document.GetElement(floor.GetTypeId()) as FloorType;
                if (floorType != null)
                    thicknessParameter = floorType.get_Parameter(BuiltInParameter.FLOOR_ATTR_THICKNESS_PARAM);
            }
            if (thicknessParameter != null)
                info.ThicknessMm = Math.Abs(thicknessParameter.AsDouble()) * FeetToMm;
            if (info.ThicknessMm < 10.0) info.ThicknessMm = 200.0;

            foreach (ElementId materialId in floor.GetMaterialIds(false))
            {
                Material material = document.GetElement(materialId) as Material;
                if (material == null) continue;
                if (string.IsNullOrEmpty(info.MaterialName)) info.MaterialName = material.Name;
                string parsed = SlabMaterialTable.ParseConcreteClass(material.Name);
                if (parsed != null)
                {
                    info.ConcreteClass = parsed;
                    info.MaterialName = material.Name;
                    break;
                }
            }
            info.ConcreteClass = info.ConcreteClass ?? "B25";
            return info;
        }

        public static SlabSlabInfo ReadSlab(Floor floor, Document document) =>
            ReadSlab(floor, document, out _);

        internal static SlabSlabInfo ReadSlab(Floor floor, Document document, out PlanarFace face)
        {
            var info = ReadFace(floor, document, out face);
            CubicOpenings.Read(floor, face, info.Openings, Project);
            return info;
        }

        private static SlabSlabInfo ReadFace(Floor floor, Document document, out PlanarFace topFace,
            bool optional = false)
        {
            if (floor == null) throw new ArgumentNullException(nameof(floor));
            if (document == null) throw new ArgumentNullException(nameof(document));

            SlabSlabInfo info = ReadSlabSummary(floor, document);
            GeometryElement geometry = floor.get_Geometry(new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = false
            });
            var solids = new List<Solid>();
            CollectSolids(geometry, solids);

            topFace = null;
            Solid topSolid = null;
            double topArea = -1.0;
            foreach (Solid solid in solids)
            {
                foreach (Face face in solid.Faces)
                {
                    PlanarFace planar = face as PlanarFace;
                    if (planar == null) continue;
                    if (planar.FaceNormal.Z < 0.98) continue;
                    if (planar.Area > topArea)
                    {
                        topArea = planar.Area;
                        topFace = planar;
                        topSolid = solid;
                    }
                }
            }
            if (topFace == null && optional) return null;
            if (topFace == null)
                throw new InvalidOperationException("Не найдена горизонтальная верхняя грань плиты. Расчёт поддерживает горизонтальные плиты.");

            info.TopZmm = topFace.Origin.Z * FeetToMm;
            // Учитываем фактическую подошву тела после подрезки в Revit. Редактируемая
            // толщина в форме задаёт жёсткость, но не сдвигает сечение поиска колонн.
            if (topFace.FaceNormal.Z > 0.999999)
            {
                var underside = topSolid.Faces.OfType<PlanarFace>()
                    .Where(f => f.FaceNormal.Z < -0.999999)
                    .OrderByDescending(f => f.Area).FirstOrDefault();
                if (underside != null && underside.Origin.Z < topFace.Origin.Z)
                    info.SupportZmm = underside.Origin.Z * FeetToMm;
            }
            info.AreaMm2 = Math.Max(1.0, topFace.Area * FeetToMm * FeetToMm);

            Mesh mesh = topFace.Triangulate(0.5);
            if (mesh == null || mesh.NumTriangles == 0)
                throw new InvalidOperationException("Не удалось получить триангуляцию верхней грани плиты.");

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            for (int i = 0; i < mesh.NumTriangles; i++)
            {
                MeshTriangle triangle = mesh.get_Triangle(i);
                XYZ pa = mesh.Vertices[(int)triangle.get_Index(0)];
                XYZ pb = mesh.Vertices[(int)triangle.get_Index(1)];
                XYZ pc = mesh.Vertices[(int)triangle.get_Index(2)];
                var a = new SlabPoint(pa.X * FeetToMm, pa.Y * FeetToMm);
                var b = new SlabPoint(pb.X * FeetToMm, pb.Y * FeetToMm);
                var c = new SlabPoint(pc.X * FeetToMm, pc.Y * FeetToMm);
                info.FaceTriangles.Add(new SlabTriangle2 { A = a, B = b, C = c });
                minX = Math.Min(minX, Math.Min(a.X, Math.Min(b.X, c.X)));
                maxX = Math.Max(maxX, Math.Max(a.X, Math.Max(b.X, c.X)));
                minY = Math.Min(minY, Math.Min(a.Y, Math.Min(b.Y, c.Y)));
                maxY = Math.Max(maxY, Math.Max(a.Y, Math.Max(b.Y, c.Y)));
            }
            info.MinX = minX; info.MaxX = maxX; info.MinY = minY; info.MaxY = maxY;
            return info;
        }

        private static SlabPoint Project(XYZ p) => new SlabPoint(p.X * FeetToMm, p.Y * FeetToMm);

        public static List<SlabSlabInfo> ReadAssembly(Floor floor, Document document, bool includeAdjacent)
        {
            var seed = ReadFace(floor, document, out var seedFace);
            var faces = new Dictionary<long, PlanarFace> { [floor.Id.Value] = seedFace };
            var cache = new Dictionary<long, SlabSlabInfo> { [floor.Id.Value] = seed };
            var parts = includeAdjacent && floor.Category?.Id.Value == (long)BuiltInCategory.OST_Floors
                ? SlabAssembly.Connected(seed, Neighbors)
                : new List<SlabSlabInfo> { seed };

            foreach (var part in parts)
                CubicOpenings.Read(part.Floor, faces[part.Floor.Id.Value], part.Openings, Project);
            return parts;

            IEnumerable<SlabSlabInfo> Neighbors(SlabSlabInfo part)
            {
                // Быстрый фильтр только отбирает кандидатов. Стыки проверяются по треугольникам,
                // в том числе после подрезки соединённых в Revit тел.
                using (var bounds = Bounds(part, part.BottomZmm - 1, part.TopZmm + 1))
                using (var collector = new FilteredElementCollector(document))
                {
                    foreach (Floor other in collector.OfClass(typeof(Floor)).OfCategory(BuiltInCategory.OST_Floors)
                        .WherePasses(new BoundingBoxIntersectsFilter(bounds)).Cast<Floor>())
                    {
                        long id = other.Id.Value;
                        if (!cache.TryGetValue(id, out var candidate))
                        {
                            candidate = ReadFace(other, document, out var face, true);
                            cache.Add(id, candidate);
                            if (candidate != null) faces.Add(id, face);
                        }
                        if (candidate != null) yield return candidate;
                    }
                }
            }
        }

        private static Outline Bounds(SlabRegion part, double bottom, double top) =>
            new Outline(new XYZ(part.MinX - 1, part.MinY - 1, bottom) / FeetToMm,
                        new XYZ(part.MaxX + 1, part.MaxY + 1, top) / FeetToMm);

        public static List<SlabColumn> ReadColumns(Document document, SlabSlabInfo part, bool architectural)
        {
            var result = new List<SlabColumn>();
            var categories = new List<BuiltInCategory> { BuiltInCategory.OST_StructuralColumns };
            if (architectural) categories.Add(BuiltInCategory.OST_Columns);
            // Плоскость проходит на 1 мм ниже подошвы, внутри тела колонны,
            // даже если Revit подрезал её точно по низу перекрытия.
            double z = (part.BottomZmm - 1) / FeetToMm;
            using (var plane = Plane.CreateByNormalAndOrigin(-XYZ.BasisZ, new XYZ(0, 0, z)))
            using (var bounds = Bounds(part, part.BottomZmm - 1, part.BottomZmm))
            using (var collector = new FilteredElementCollector(document))
            {
                foreach (Element column in collector.WhereElementIsNotElementType()
                    .WherePasses(new ElementMulticategoryFilter(categories))
                    .WherePasses(new BoundingBoxIntersectsFilter(bounds)))
                {
                    try
                    {
                        var solids = new List<Solid>();
                        CollectSolids(column.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }), solids);
                        var section = new List<SlabTriangle2>();
                        foreach (var solid in solids)
                        {
                            if (Math.Abs(solid.Volume) < 1e-9) continue;
                            using (var lower = BooleanOperationsUtils.CutWithHalfSpace(solid, plane))
                            {
                                if (lower == null || Math.Abs(lower.Volume) < 1e-9) continue;
                                foreach (Face surface in lower.Faces)
                                {
                                    if (!(surface is PlanarFace cap) || cap.FaceNormal.Z < 0.999999 ||
                                        Math.Abs(cap.Origin.Z - z) > 1e-6) continue;
                                    Mesh mesh = cap.Triangulate(0.5);
                                    for (int i = 0; i < mesh.NumTriangles; i++)
                                    {
                                        var t = mesh.get_Triangle(i);
                                        section.Add(new SlabTriangle2
                                        {
                                            A = Project(t.get_Vertex(0)), B = Project(t.get_Vertex(1)),
                                            C = Project(t.get_Vertex(2))
                                        });
                                    }
                                }
                            }
                        }
                        if (section.Count > 0)
                            result.Add(new SlabColumn { Id = column.Id.Value, Region = part, Section = section });
                    }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException("Не удалось получить сечение колонны ID " +
                            column.Id + " под плитой ID " + part.Floor.Id + ". " + error.Message, error);
                    }
                }
            }
            return result;
        }

        /// <summary>Попадает ли точка в план плиты (по триангуляции верхней грани).</summary>
        public static bool ContainsPoint(SlabSlabInfo slab, double xMm, double yMm)
        {
            if (slab == null || slab.FaceTriangles.Count == 0) return false;
            if (xMm < slab.MinX - 1e-6 || xMm > slab.MaxX + 1e-6 ||
                yMm < slab.MinY - 1e-6 || yMm > slab.MaxY + 1e-6)
                return false;
            return PlateGrid.IsInsideFace(slab.FaceTriangles, xMm, yMm) && !slab.Openings.Contains(xMm, yMm);
        }

        public static List<SlabSupportWall> ReadSupportWalls(Document document, SlabSlabInfo slab,
            double verticalToleranceMm, double rigidToleranceMm = 20.0, SlabWallLoads wallLoads = null)
        {
            var result = new List<SlabSupportWall>();
            if (document == null || slab == null) return result;
            double slabBottom = slab.BottomZmm;
            using (var bounds = Bounds(slab, slabBottom - verticalToleranceMm, slabBottom + verticalToleranceMm))
            using (var collector = new FilteredElementCollector(document))
            {
                var walls = collector.OfClass(typeof(Wall))
                    .WherePasses(new BoundingBoxIntersectsFilter(bounds))
                    .Cast<Wall>()
                    .Where(wall => wall.WallType != null && wall.WallType.Kind != WallKind.Curtain)
                    .ToList();
                int index = 0;
                foreach (Wall wall in walls)
                {
                    if (wallLoads != null && wallLoads.IsHostPartition(wall)) continue;
                    BoundingBoxXYZ box = wall.get_BoundingBox(null);
                    if (box == null) continue;
                    double wallBottom = box.Min.Z * FeetToMm;
                    double wallTop = box.Max.Z * FeetToMm;
                    if (wallTop < slabBottom - verticalToleranceMm) continue;
                    if (wallBottom > slabBottom + verticalToleranceMm) continue;

                    LocationCurve location = wall.Location as LocationCurve;
                    if (location == null || location.Curve == null) continue;
                    IList<XYZ> points = location.Curve.Tessellate();
                    if (points == null || points.Count < 2) continue;
                    var polyline = new List<SlabPoint>();
                    foreach (XYZ point in points)
                        polyline.Add(new SlabPoint(point.X * FeetToMm, point.Y * FeetToMm));
                    result.Add(new SlabSupportWall
                    {
                        Index = index++,
                        WallId = wall.Id.Value,
                        RegionNodes = slab.NodeIndices,
                        Name = GetTypeName(wall),
                        WidthMm = Math.Abs(wall.Width) * FeetToMm,
                        IsRigid = wallTop > slab.TopZmm + rigidToleranceMm,
                        Polyline = polyline
                    });
                }
            }
            return result;
        }

        public static SlabFeMesh BuildMesh(SlabSlabInfo slab, double requestedMeshSizeMm, int maxElements)
        {
            if (slab == null) throw new ArgumentNullException(nameof(slab));
            return PlateGrid.BuildMeshFromTriangles(slab.FaceTriangles, slab.MinX, slab.MaxX, slab.MinY, slab.MaxY,
                slab.AreaMm2, requestedMeshSizeMm, maxElements, slab.TopZmm, "плиты", slab.Openings);
        }

        private static void CollectSolids(GeometryElement geometry, List<Solid> solids)
        {
            if (geometry == null) return;
            foreach (GeometryObject obj in geometry)
            {
                Solid solid = obj as Solid;
                if (solid != null)
                {
                    if (solid.Faces.Size > 0) solids.Add(solid);
                    continue;
                }
                GeometryInstance instance = obj as GeometryInstance;
                if (instance != null)
                {
                    GeometryElement symbol = instance.GetInstanceGeometry();
                    CollectSolids(symbol, solids);
                }
            }
        }
    }
}
