using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class SlabTriangle2
    {
        public SlabPoint A;
        public SlabPoint B;
        public SlabPoint C;
    }

    internal sealed class SlabSlabInfo
    {
        public Floor Floor;
        public string Name = "";
        public string LevelName = "";
        public string MaterialName = "";
        public string ConcreteClass = "B25";
        public double ThicknessMm = 200.0;
        public double TopZmm;
        public double MinX;
        public double MaxX;
        public double MinY;
        public double MaxY;
        public double AreaMm2;
        public readonly List<SlabTriangle2> FaceTriangles = new List<SlabTriangle2>();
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
                .ThenBy(floor => floor.Id.IntegerValue)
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

        public static SlabSlabInfo ReadSlab(Floor floor, Document document)
        {
            if (floor == null) throw new ArgumentNullException(nameof(floor));
            if (document == null) throw new ArgumentNullException(nameof(document));

            SlabSlabInfo info = ReadSlabSummary(floor, document);
            GeometryElement geometry = floor.get_Geometry(new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false
            });
            var solids = new List<Solid>();
            CollectSolids(geometry, solids);

            PlanarFace topFace = null;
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
                    }
                }
            }
            if (topFace == null)
                throw new InvalidOperationException("Не найдена горизонтальная верхняя грань плиты. Расчёт поддерживает горизонтальные плиты.");

            info.TopZmm = topFace.Origin.Z * FeetToMm;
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

        /// <summary>Попадает ли точка в план плиты (по триангуляции верхней грани).</summary>
        public static bool ContainsPoint(SlabSlabInfo slab, double xMm, double yMm)
        {
            if (slab == null || slab.FaceTriangles.Count == 0) return false;
            if (xMm < slab.MinX - 1e-6 || xMm > slab.MaxX + 1e-6 ||
                yMm < slab.MinY - 1e-6 || yMm > slab.MaxY + 1e-6)
                return false;
            return IsInsideFace(slab.FaceTriangles, xMm, yMm);
        }

        public static List<SlabSupportWall> ReadSupportWalls(Document document, SlabSlabInfo slab,
            double verticalToleranceMm, double rigidToleranceMm = 20.0)
        {
            var result = new List<SlabSupportWall>();
            if (document == null || slab == null) return result;
            double slabBottom = slab.TopZmm - slab.ThicknessMm;
            var walls = new FilteredElementCollector(document)
                .OfClass(typeof(Wall))
                .Cast<Wall>()
                .Where(wall => wall.WallType != null && wall.WallType.Kind != WallKind.Curtain)
                .ToList();
            int index = 0;
            foreach (Wall wall in walls)
            {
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
                    Name = GetTypeName(wall),
                    WidthMm = Math.Abs(wall.Width) * FeetToMm,
                    IsRigid = wallTop > slab.TopZmm + rigidToleranceMm,
                    Polyline = polyline
                });
            }
            return result;
        }

        public static SlabFeMesh BuildMesh(SlabSlabInfo slab, double requestedMeshSizeMm, int maxElements)
        {
            if (slab == null) throw new ArgumentNullException(nameof(slab));
            return BuildMeshFromTriangles(slab.FaceTriangles, slab.MinX, slab.MaxX, slab.MinY, slab.MaxY,
                slab.AreaMm2, requestedMeshSizeMm, maxElements, slab.TopZmm, "плиты");
        }

        /// <summary>
        /// Общий построитель сетки Q4 по плоскому контуру. Используется плитой и стеной.
        /// </summary>
        public static SlabFeMesh BuildMeshFromTriangles(IList<SlabTriangle2> triangles,
            double minX, double maxX, double minY, double maxY, double areaMm2,
            double requestedMeshSizeMm, int maxElements, double topZmm, string name = "контура")
        {
            if (triangles == null || triangles.Count == 0)
                throw new InvalidOperationException("Не задан плоский контур для сетки.");
            if (maxElements < 20) maxElements = 20;
            double width = maxX - minX;
            double height = maxY - minY;
            if (width <= 1.0 || height <= 1.0)
                throw new InvalidOperationException("Габариты " + name + " некорректны.");

            double h = requestedMeshSizeMm > 0.0
                ? requestedMeshSizeMm
                : Math.Sqrt(Math.Max(1.0, areaMm2) / maxElements);
            h = Math.Max(50.0, h);

            SlabFeMesh mesh = null;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                mesh = BuildMeshOnce(triangles, minX, maxX, minY, maxY, topZmm, h);
                if (mesh.Elements.Count <= maxElements) break;
                h *= 1.12;
            }
            if (mesh == null || mesh.Elements.Count == 0)
                throw new InvalidOperationException("Сетка не попала внутрь " + name + ". Увеличьте шаг сетки или проверьте геометрию.");
            return mesh;
        }

        private static SlabFeMesh BuildMeshOnce(IList<SlabTriangle2> triangles,
            double minX, double maxX, double minY, double maxY, double topZmm, double h)
        {
            double width = maxX - minX;
            double height = maxY - minY;
            int nx = Math.Max(1, (int)Math.Ceiling(width / h));
            int ny = Math.Max(1, (int)Math.Ceiling(height / h));
            nx = Math.Min(nx, 400);
            ny = Math.Min(ny, 400);
            double dx = width / nx;
            double dy = height / ny;

            var mesh = new SlabFeMesh
            {
                TopZmm = topZmm,
                MinX = minX, MaxX = maxX,
                MinY = minY, MaxY = maxY,
                DxMm = dx, DyMm = dy
            };
            var nodeMap = new Dictionary<long, int>();
            Func<int, int, int> getNode = delegate (int i, int j)
            {
                long key = ((long)i << 32) | (uint)j;
                int index;
                if (nodeMap.TryGetValue(key, out index)) return index;
                index = mesh.Nodes.Count;
                nodeMap[key] = index;
                mesh.Nodes.Add(new SlabFeNode
                {
                    Index = index,
                    X = minX + i * dx,
                    Y = minY + j * dy
                });
                return index;
            };

            for (int j = 0; j < ny; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    double cx = minX + (i + 0.5) * dx;
                    double cy = minY + (j + 0.5) * dy;
                    if (!IsInsideFace(triangles, cx, cy)) continue;
                    int n0 = getNode(i, j);
                    int n1 = getNode(i + 1, j);
                    int n2 = getNode(i + 1, j + 1);
                    int n3 = getNode(i, j + 1);
                    mesh.Elements.Add(new SlabFeQuad
                    {
                        Index = mesh.Elements.Count,
                        Nodes = new[] { n0, n1, n2, n3 }
                    });
                }
            }
            return mesh;
        }

        private static bool IsInsideFace(IList<SlabTriangle2> triangles, double x, double y)
        {
            for (int i = 0; i < triangles.Count; i++)
            {
                SlabTriangle2 t = triangles[i];
                double d1 = Cross(t.A, t.B, x, y);
                double d2 = Cross(t.B, t.C, x, y);
                double d3 = Cross(t.C, t.A, x, y);
                bool hasNeg = d1 < -1e-7 || d2 < -1e-7 || d3 < -1e-7;
                bool hasPos = d1 > 1e-7 || d2 > 1e-7 || d3 > 1e-7;
                if (!(hasNeg && hasPos)) return true;
            }
            return false;
        }

        private static double Cross(SlabPoint a, SlabPoint b, double x, double y)
        {
            return (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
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
                    GeometryElement symbol = instance.GetSymbolGeometry();
                    CollectSolids(symbol, solids);
                }
            }
        }
    }
}
