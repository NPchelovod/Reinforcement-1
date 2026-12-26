using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class WallSupportZone
    {
        public double MinX;
        public double MaxX;
        public double MinY;
        public double MaxY;
        public string Kind = "";
    }

    internal sealed class WallPanelInfo
    {
        public Wall Wall;
        public string Name = "";
        public string LevelName = "";
        public string MaterialName = "";
        public string ConcreteClass = "B25";
        public double ThicknessMm = 200.0;
        public double BaseZmm;
        /// <summary>Начало локальной оси X (план, футы) и направление вдоль стены.</summary>
        public XYZ PlanOrigin = XYZ.Zero;
        public XYZ Direction = XYZ.BasisX;
        public double MinX;
        public double MaxX;
        public double MinY;
        public double MaxY;
        public double AreaMm2;
        public readonly PlateOpenings Openings = new PlateOpenings();
        public readonly List<SlabTriangle2> FaceTriangles = new List<SlabTriangle2>();
        public readonly List<Wall> CoaxialWalls = new List<Wall>();
        public readonly List<WallSupportZone> SupportZones = new List<WallSupportZone>();
        public string MergeNote = "";
    }

    internal static class WallRevitGeometry
    {
        private const double FeetToMm = 304.8;
        public const double SupportToleranceMm = 15.0;

        private sealed class WallSegment
        {
            public Wall Wall;
            public XYZ P0;
            public XYZ P1;
            public double DirX;
            public double DirY;
            public double LengthMm;
            public double X1;
            public double X2;
            public double ZMinMm;
            public double ZMaxMm;
        }

        public static List<Wall> GetWalls(Document document)
        {
            if (document == null) return new List<Wall>();
            return new FilteredElementCollector(document)
                .OfClass(typeof(Wall))
                .Cast<Wall>()
                .Where(wall => wall.WallType != null && wall.WallType.Kind != WallKind.Curtain)
                .OrderBy(wall => GetLevelName(document, wall))
                .ThenBy(wall => wall.Id.IntegerValue)
                .ToList();
        }

        public static string GetLevelName(Document document, Wall wall)
        {
            if (document == null || wall == null) return "";
            Element level = document.GetElement(wall.LevelId);
            return level != null ? level.Name : "";
        }

        public static WallPanelInfo ReadWallSummary(Wall wall, Document document)
        {
            if (wall == null) throw new ArgumentNullException(nameof(wall));
            if (document == null) throw new ArgumentNullException(nameof(document));
            var info = new WallPanelInfo
            {
                Wall = wall,
                Name = SlabRevitGeometry.GetTypeName(wall),
                LevelName = GetLevelName(document, wall)
            };
            info.ThicknessMm = Math.Abs(wall.Width) * FeetToMm;
            if (info.ThicknessMm < 10.0) info.ThicknessMm = 200.0;
            foreach (ElementId materialId in wall.GetMaterialIds(false))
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
            return info;
        }

        public static WallPanelInfo ReadWall(Wall wall, Document document)
        {
            if (wall == null) throw new ArgumentNullException(nameof(wall));
            if (document == null) throw new ArgumentNullException(nameof(document));

            WallPanelInfo panel = ReadWallSummary(wall, document);
            WallSegment selected = ReadSegment(wall);
            if (selected == null)
                throw new InvalidOperationException("Расчёт поддерживает только прямолинейные стены.");
            XYZ u = new XYZ(selected.DirX, selected.DirY, 0.0);
            selected.X1 = 0.0;
            selected.X2 = selected.LengthMm;

            List<WallSegment> all = GetWalls(document).Select(ReadSegment)
                .Where(segment => segment != null).ToList();
            List<WallSegment> merged = new List<WallSegment> { selected };
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (WallSegment candidate in all)
                {
                    if (merged.Any(m => m.Wall.Id.IntegerValue == candidate.Wall.Id.IntegerValue)) continue;
                    if (!IsCoaxial(candidate, selected, u)) continue;
                    if (!merged.Any(m =>
                        RangesTouch(candidate.X1, candidate.X2, m.X1, m.X2, SupportToleranceMm) &&
                        RangesTouch(candidate.ZMinMm, candidate.ZMaxMm, m.ZMinMm, m.ZMaxMm, SupportToleranceMm)))
                        continue;
                    merged.Add(candidate);
                    changed = true;
                }
            }

            PlanarFace selectedFace = FindLargeVerticalFace(wall, null);
            if (selectedFace == null)
                throw new InvalidOperationException("Не найдена вертикальная грань стены.");
            XYZ normal = selectedFace.FaceNormal;
            double baseZmm = merged.Min(s => s.ZMinMm);
            panel.BaseZmm = baseZmm;
            panel.PlanOrigin = selected.P0;
            panel.Direction = u;

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            double area = 0.0;
            foreach (WallSegment segment in merged)
            {
                PlanarFace face = FindLargeVerticalFace(segment.Wall, normal);
                if (face == null) continue;
                Mesh mesh = face.Triangulate(0.5);
                if (mesh == null || mesh.NumTriangles == 0) continue;
                for (int i = 0; i < mesh.NumTriangles; i++)
                {
                    MeshTriangle triangle = mesh.get_Triangle(i);
                    XYZ pa = mesh.Vertices[(int)triangle.get_Index(0)];
                    XYZ pb = mesh.Vertices[(int)triangle.get_Index(1)];
                    XYZ pc = mesh.Vertices[(int)triangle.get_Index(2)];
                    SlabPoint a = Project(pa, selected.P0, u, baseZmm);
                    SlabPoint b = Project(pb, selected.P0, u, baseZmm);
                    SlabPoint c = Project(pc, selected.P0, u, baseZmm);
                    panel.FaceTriangles.Add(new SlabTriangle2 { A = a, B = b, C = c });
                    minX = Math.Min(minX, Math.Min(a.X, Math.Min(b.X, c.X)));
                    maxX = Math.Max(maxX, Math.Max(a.X, Math.Max(b.X, c.X)));
                    minY = Math.Min(minY, Math.Min(a.Y, Math.Min(b.Y, c.Y)));
                    maxY = Math.Max(maxY, Math.Max(a.Y, Math.Max(b.Y, c.Y)));
                    area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) * 0.5;
                }
                CubicOpenings.Read(segment.Wall, face, panel.Openings,
                    p => Project(p, selected.P0, u, baseZmm));
                panel.CoaxialWalls.Add(segment.Wall);
            }
            if (panel.FaceTriangles.Count == 0)
                throw new InvalidOperationException("Не удалось получить геометрию грани стены.");
            panel.MinX = minX;
            panel.MaxX = maxX;
            panel.MinY = minY;
            panel.MaxY = maxY;
            panel.AreaMm2 = Math.Max(1.0, area);
            panel.MergeNote = "Объединено соосных стен: " + panel.CoaxialWalls.Count;
            double minThickness = merged.Min(s => Math.Abs(s.Wall.Width) * FeetToMm);
            double maxThickness = merged.Max(s => Math.Abs(s.Wall.Width) * FeetToMm);
            if (maxThickness - minThickness > 1.0)
                panel.MergeNote += "; толщины объединённых стен различаются, принята толщина выбранной стены";

            BuildSupportZones(document, panel, merged, selected, u, baseZmm);
            return panel;
        }

        public static SlabSupportSet BuildSupports(SlabFeMesh mesh, WallPanelInfo panel, double toleranceMm)
        {
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            var set = new SlabSupportSet
            {
                Rigid = new bool[mesh.Nodes.Count],
                Hinged = new bool[mesh.Nodes.Count]
            };
            if (panel == null) return set;
            for (int n = 0; n < mesh.Nodes.Count; n++)
            {
                SlabFeNode node = mesh.Nodes[n];
                for (int z = 0; z < panel.SupportZones.Count; z++)
                {
                    WallSupportZone zone = panel.SupportZones[z];
                    if (node.X < zone.MinX - toleranceMm || node.X > zone.MaxX + toleranceMm) continue;
                    if (node.Y < zone.MinY - toleranceMm || node.Y > zone.MaxY + toleranceMm) continue;
                    set.Rigid[n] = true;
                    break;
                }
            }
            for (int n = 0; n < mesh.Nodes.Count; n++)
            {
                if (set.Rigid[n]) set.RigidNodeCount++;
            }
            set.RigidWallCount = panel.SupportZones.Count;
            set.IsStable = set.RigidNodeCount >= 2;
            if (!set.IsStable)
                set.Warning = "Недостаточно жёстких опор: закреплено менее двух узлов. Проверьте низ стены, перекрытия и примыкающие стены.";
            return set;
        }

        public static double[] BuildLateralLoads(SlabFeMesh mesh, double topKnPerM2, double bottomKnPerM2)
        {
            if (mesh == null || mesh.Elements.Count == 0) return new double[0];
            double height = mesh.MaxY - mesh.MinY;
            if (height < 1e-6) height = 1.0;
            double[] loads = new double[mesh.Elements.Count];
            for (int e = 0; e < mesh.Elements.Count; e++)
            {
                int[] nodes = mesh.Elements[e].Nodes;
                double y = 0.0;
                for (int k = 0; k < nodes.Length; k++) y += mesh.Nodes[nodes[k]].Y;
                y /= Math.Max(1, nodes.Length);
                double t = (y - mesh.MinY) / height;
                if (t < 0.0) t = 0.0;
                else if (t > 1.0) t = 1.0;
                double q = bottomKnPerM2 + (topKnPerM2 - bottomKnPerM2) * t;
                loads[e] = Math.Max(0.0, q);
            }
            return loads;
        }

        private static WallSegment ReadSegment(Wall wall)
        {
            LocationCurve location = wall.Location as LocationCurve;
            Line line = location != null ? location.Curve as Line : null;
            if (line == null) return null;
            XYZ p0 = line.GetEndPoint(0);
            XYZ p1 = line.GetEndPoint(1);
            double dx = p1.X - p0.X;
            double dy = p1.Y - p0.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) return null;
            BoundingBoxXYZ box = wall.get_BoundingBox(null);
            if (box == null) return null;
            return new WallSegment
            {
                Wall = wall,
                P0 = p0,
                P1 = p1,
                DirX = dx / length,
                DirY = dy / length,
                LengthMm = length * FeetToMm,
                X1 = double.MaxValue,
                X2 = double.MinValue,
                ZMinMm = box.Min.Z * FeetToMm,
                ZMaxMm = box.Max.Z * FeetToMm
            };
        }

        private static bool IsCoaxial(WallSegment candidate, WallSegment selected, XYZ selectedDirection)
        {
            double parallel = Math.Abs(candidate.DirX * selectedDirection.Y - candidate.DirY * selectedDirection.X);
            if (parallel > 1e-4) return false;
            double dx = candidate.P0.X - selected.P0.X;
            double dy = candidate.P0.Y - selected.P0.Y;
            double distanceFeet = Math.Abs(dx * selectedDirection.Y - dy * selectedDirection.X);
            if (distanceFeet * FeetToMm > SupportToleranceMm) return false;
            double c1x = candidate.P0.X - selected.P0.X;
            double c1y = candidate.P0.Y - selected.P0.Y;
            double c2x = candidate.P1.X - selected.P0.X;
            double c2y = candidate.P1.Y - selected.P0.Y;
            double x1 = (c1x * selectedDirection.X + c1y * selectedDirection.Y) * FeetToMm;
            double x2 = (c2x * selectedDirection.X + c2y * selectedDirection.Y) * FeetToMm;
            candidate.X1 = Math.Min(x1, x2);
            candidate.X2 = Math.Max(x1, x2);
            return true;
        }

        private static SlabPoint Project(XYZ point, XYZ planOrigin, XYZ direction, double baseZmm)
        {
            double x = ((point.X - planOrigin.X) * direction.X +
                        (point.Y - planOrigin.Y) * direction.Y) * FeetToMm;
            double y = point.Z * FeetToMm - baseZmm;
            return new SlabPoint(x, y);
        }

        private static void BuildSupportZones(Document document, WallPanelInfo panel,
            List<WallSegment> merged, WallSegment selected, XYZ direction, double baseZmm)
        {
            foreach (WallSegment segment in merged)
            {
                panel.SupportZones.Add(new WallSupportZone
                {
                    MinX = segment.X1,
                    MaxX = segment.X2,
                    MinY = segment.ZMinMm - baseZmm,
                    MaxY = segment.ZMinMm - baseZmm,
                    Kind = "низ стены"
                });
            }

            foreach (Element floor in GetFloorElements(document))
            {
                BoundingBoxXYZ box = floor.get_BoundingBox(null);
                if (box == null || !OverlapsAny(box, merged)) continue;
                WallSupportZone zone = ProjectBox(box, selected.P0, direction, baseZmm);
                if (zone != null)
                {
                    zone.Kind = "перекрытие";
                    panel.SupportZones.Add(zone);
                }
            }

            foreach (Wall wall in GetWalls(document))
            {
                if (merged.Any(m => m.Wall.Id.IntegerValue == wall.Id.IntegerValue)) continue;
                BoundingBoxXYZ box = wall.get_BoundingBox(null);
                if (box == null || !OverlapsAny(box, merged)) continue;
                WallSupportZone zone = ProjectBox(box, selected.P0, direction, baseZmm);
                if (zone != null)
                {
                    zone.Kind = "примыкающая стена";
                    panel.SupportZones.Add(zone);
                }
            }
        }

        private static List<Element> GetFloorElements(Document document)
        {
            var elements = new List<Element>();
            elements.AddRange(new FilteredElementCollector(document).OfClass(typeof(Floor)).Cast<Element>());
            return elements.GroupBy(element => element.Id.IntegerValue).Select(group => group.First()).ToList();
        }

        private static bool OverlapsAny(BoundingBoxXYZ box, List<WallSegment> merged)
        {
            foreach (WallSegment segment in merged)
            {
                BoundingBoxXYZ wallBox = segment.Wall.get_BoundingBox(null);
                if (wallBox == null) continue;
                if (RangesTouch(box.Min.X * FeetToMm, box.Max.X * FeetToMm, wallBox.Min.X * FeetToMm, wallBox.Max.X * FeetToMm, SupportToleranceMm) &&
                    RangesTouch(box.Min.Y * FeetToMm, box.Max.Y * FeetToMm, wallBox.Min.Y * FeetToMm, wallBox.Max.Y * FeetToMm, SupportToleranceMm) &&
                    RangesTouch(box.Min.Z * FeetToMm, box.Max.Z * FeetToMm, wallBox.Min.Z * FeetToMm, wallBox.Max.Z * FeetToMm, SupportToleranceMm))
                    return true;
            }
            return false;
        }

        private static WallSupportZone ProjectBox(BoundingBoxXYZ box, XYZ planOrigin, XYZ direction, double baseZmm)
        {
            double[] xs =
            {
                ((box.Min.X - planOrigin.X) * direction.X + (box.Min.Y - planOrigin.Y) * direction.Y) * FeetToMm,
                ((box.Min.X - planOrigin.X) * direction.X + (box.Max.Y - planOrigin.Y) * direction.Y) * FeetToMm,
                ((box.Max.X - planOrigin.X) * direction.X + (box.Max.Y - planOrigin.Y) * direction.Y) * FeetToMm,
                ((box.Max.X - planOrigin.X) * direction.X + (box.Min.Y - planOrigin.Y) * direction.Y) * FeetToMm
            };
            double yMin = box.Min.Z * FeetToMm - baseZmm;
            double yMax = box.Max.Z * FeetToMm - baseZmm;
            return new WallSupportZone
            {
                MinX = xs.Min(),
                MaxX = xs.Max(),
                MinY = Math.Min(yMin, yMax),
                MaxY = Math.Max(yMin, yMax)
            };
        }

        private static bool RangesTouch(double aMin, double aMax, double bMin, double bMax, double tolerance)
        {
            if (aMax < bMin - tolerance) return false;
            if (bMax < aMin - tolerance) return false;
            return true;
        }

        private static PlanarFace FindLargeVerticalFace(Wall wall, XYZ preferredNormal)
        {
            GeometryElement geometry = wall.get_Geometry(new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false
            });
            var solids = new List<Solid>();
            CollectSolids(geometry, solids);
            PlanarFace best = null;
            double bestArea = -1.0;
            foreach (Solid solid in solids)
            {
                foreach (Face face in solid.Faces)
                {
                    PlanarFace planar = face as PlanarFace;
                    if (planar == null) continue;
                    if (Math.Abs(planar.FaceNormal.Z) > 0.15) continue;
                    if (planar.Area <= 0.0) continue;
                    if (preferredNormal != null &&
                        Math.Abs(planar.FaceNormal.DotProduct(preferredNormal)) < 0.5) continue;
                    if (planar.Area > bestArea)
                    {
                        bestArea = planar.Area;
                        best = planar;
                    }
                }
            }
            return best;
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
