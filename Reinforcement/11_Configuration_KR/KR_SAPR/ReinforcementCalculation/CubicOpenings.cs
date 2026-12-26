using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    // Общий словарь с 06_PeriodicHandler_Cubic.cs, включая совпадения в имени типа.
    public partial class PeriodicHandler
    {
        internal static IEnumerable<FamilyInstance> OpeningCandidates(Element host)
        {
            BoundingBoxXYZ box = host.get_BoundingBox(null);
            if (box == null) throw new InvalidOperationException("Не найдены габариты элемента " + host.Id);
            using (var outline = new Outline(box.Min, box.Max))
            using (var collector = new FilteredElementCollector(host.Document))
            {
                foreach (FamilyInstance instance in collector.OfCategory(_builtInCategoryCubic)
                    .OfClass(typeof(FamilyInstance)).WhereElementIsNotElementType()
                    .WherePasses(new BoundingBoxIntersectsFilter(outline)).Cast<FamilyInstance>())
                {
                    string name = instance.Name + " " + instance.Symbol?.FamilyName;
                    if (ExistName(_familyCubicNames, name.ToLowerInvariant())) yield return instance;
                }
            }
        }
    }

    internal static class CubicOpenings
    {
        public static void Read(Element host, PlanarFace face, PlateOpenings openings, Func<XYZ,SlabPoint> project)
        {
            // На плоской грани наружный контур имеет наибольшую площадь.
            var loops = new List<List<SlabPoint>>();
            foreach (CurveLoop loop in face.GetEdgesAsCurveLoops())
            {
                var points = new List<SlabPoint>();
                foreach (Curve edge in loop)
                {
                    IList<XYZ> vertices = edge.Tessellate();
                    for (int i = 0; i + 1 < vertices.Count; i++) points.Add(project(vertices[i]));
                }
                if (points.Count >= 3) loops.Add(points);
            }
            openings.Loops.AddRange(loops.OrderByDescending(Area).Skip(1));

            List<Solid> bodies = null;
            foreach (var cube in PeriodicHandler.OpeningCandidates(host))
            {
                try
                {
                    if (bodies == null)
                    {
                        bodies = Solids(host.get_Geometry(new Options())).ToList();
                        if (bodies.Count == 0) throw new InvalidOperationException("Нет тела конструкции.");
                    }
                    var solids = Solids(cube.get_Geometry(new Options
                    {
                        DetailLevel = ViewDetailLevel.Fine, IncludeNonVisibleObjects = false
                    })).ToList();
                    bool approximate = solids.Count == 0;
                    if (approximate) solids.Add(BoxSolid(cube.get_BoundingBox(null)));
                    foreach (Solid solid in solids)
                    foreach (Solid body in bodies)
                    {
                        using (Solid common = BooleanOperationsUtils.ExecuteBooleanOperation(
                            body, solid, BooleanOperationsType.Intersect))
                        {
                            // Футы³. Касание и уже вырезанный объём не дают нового проёма.
                            if (common == null || Math.Abs(common.Volume) <= 1e-9) continue;
                            var triangles = new List<SlabTriangle2>();
                            foreach (Face surface in common.Faces)
                            {
                                Mesh mesh = surface.Triangulate(0.5);
                                for (int i = 0; i < mesh.NumTriangles; i++)
                                {
                                    MeshTriangle t = mesh.get_Triangle(i);
                                    var a = project(t.get_Vertex(0));
                                    var b = project(t.get_Vertex(1));
                                    var c = project(t.get_Vertex(2));
                                    if (Math.Abs((b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X)) < 1e-8) continue;
                                    triangles.Add(new SlabTriangle2 { A = a, B = b, C = c });
                                }
                            }
                            if (triangles.Count == 0) throw new InvalidOperationException("Пустая проекция пересечения.");
                            openings.Cuts.Add(triangles);
                            openings.Ids.Add(cube.Id.Value);
                            if (approximate) openings.BoxIds.Add(cube.Id.Value);
                        }
                    }
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException("Не удалось проверить кубик " + cube.Id +
                        " в элементе " + host.Id + ". " + error.Message, error);
                }
            }
        }

        private static double Area(List<SlabPoint> loop)
        {
            double sum = 0;
            SlabPoint a = loop.Last();
            foreach (SlabPoint b in loop)
            {
                sum += a.X * b.Y - a.Y * b.X;
                a = b;
            }
            return Math.Abs(sum) / 2;
        }

        private static IEnumerable<Solid> Solids(GeometryElement geometry)
        {
            if (geometry == null) yield break;
            foreach (GeometryObject obj in geometry)
            {
                if (obj is Solid solid && solid.Faces.Size > 0 && Math.Abs(solid.Volume) > 1e-9)
                    yield return solid;
                if (obj is GeometryInstance nested)
                    foreach (var child in Solids(nested.GetInstanceGeometry())) yield return child;
            }
        }

        private static Solid BoxSolid(BoundingBoxXYZ box)
        {
            XYZ a = box.Min, b = box.Max;
            var corners = new[] { a, new XYZ(b.X,a.Y,a.Z), new XYZ(b.X,b.Y,a.Z), new XYZ(a.X,b.Y,a.Z) };
            var loop = new CurveLoop();
            for (int i = 0; i < 4; i++)
                loop.Append(Line.CreateBound(corners[i], corners[(i+1)%4]));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, XYZ.BasisZ, b.Z-a.Z);
        }
    }
}
