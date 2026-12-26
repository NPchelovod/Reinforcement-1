using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>Свая, попадающая в план и толщу фундаментной плиты.</summary>
    internal sealed class PileRaftPile
    {
        public ElementId Id;
        public string Name = "";
        public string UniqueId = "";
        public double XMm;
        public double YMm;
        public double TopZmm;
        public double BottomZmm;
    }

    internal static class PileRaftGeometry
    {
        private const double FeetToMm = 304.8;

        /// <summary>
        /// Ищет точечные семейства свай по именам (как в «Свай номера») и оставляет те,
        /// которые пересекают фундаментную плиту по плану и по высоте.
        /// </summary>
        public static List<PileRaftPile> FindPiles(Document document, SlabSlabInfo slab,
            IEnumerable<string> nameTerms, double verticalToleranceMm, string pileLinkUniqueId = null)
        {
            var result = new List<PileRaftPile>();
            if (document == null || slab == null) return result;

            Document pileDocument = document;
            Transform toHost = Transform.Identity;
            if (!string.IsNullOrEmpty(pileLinkUniqueId))
            {
                var link = document.GetElement(pileLinkUniqueId) as RevitLinkInstance;
                if (link == null)
                    throw new InvalidOperationException("Связь со сваями удалена. Выберите связь заново или сбросьте выбор.");
                pileDocument = link.GetLinkDocument();
                if (pileDocument == null)
                    throw new InvalidOperationException($"Связь со сваями «{link.Name}» выгружена. Загрузите её или выберите другой источник.");
                toHost = link.GetTotalTransform();
            }

            string[] terms = (nameTerms ?? Enumerable.Empty<string>())
                .Select(term => (term ?? "").Trim())
                .Where(term => term.Length > 0)
                .ToArray();
            double slabBottom = slab.TopZmm - slab.ThicknessMm;

            var instances = new FilteredElementCollector(pileDocument)
                .OfClass(typeof(FamilyInstance))
                .WhereElementIsNotElementType()
                .Cast<FamilyInstance>()
                .OrderBy(instance => instance.Id.Value);

            foreach (FamilyInstance instance in instances)
            {
                if (!(instance.Location is LocationPoint location)) continue;
                if (instance.Symbol == null) continue;
                if (terms.Length > 0 && !Matches(instance, terms)) continue;

                XYZ point = location.Point;
                if (point == null) continue;
                point = toHost.OfPoint(point);
                double xmm = point.X * FeetToMm;
                double ymm = point.Y * FeetToMm;
                if (!SlabRevitGeometry.ContainsPoint(slab, xmm, ymm)) continue;

                BoundingBoxXYZ box = instance.get_BoundingBox(null);
                if (box == null) continue;
                GetHostZRange(box, toHost, out double bottom, out double top);
                if (top < slabBottom - verticalToleranceMm) continue;
                if (bottom > slab.TopZmm + verticalToleranceMm) continue;

                result.Add(new PileRaftPile
                {
                    Id = instance.Id,
                    Name = instance.Symbol.FamilyName + " / " + instance.Symbol.Name,
                    UniqueId = instance.UniqueId,
                    XMm = xmm,
                    YMm = ymm,
                    TopZmm = top,
                    BottomZmm = bottom
                });
            }
            return result;
        }

        private static void GetHostZRange(BoundingBoxXYZ box, Transform toHost, out double bottomMm, out double topMm)
        {
            XYZ min = box.Min;
            XYZ max = box.Max;
            if (toHost.IsIdentity)
            {
                bottomMm = min.Z * FeetToMm;
                topMm = max.Z * FeetToMm;
                return;
            }

            // У габарита элемента оси совпадают с осями исходного документа.
            bottomMm = double.MaxValue;
            topMm = double.MinValue;
            foreach (double x in new[] { min.X, max.X })
            foreach (double y in new[] { min.Y, max.Y })
            foreach (double z in new[] { min.Z, max.Z })
            {
                double hostZ = toHost.OfPoint(new XYZ(x, y, z)).Z * FeetToMm;
                bottomMm = Math.Min(bottomMm, hostZ);
                topMm = Math.Max(topMm, hostZ);
            }
        }

        private static bool Matches(FamilyInstance instance, string[] terms)
        {
            string family = instance.Symbol.FamilyName ?? "";
            string type = instance.Symbol.Name ?? "";
            for (int i = 0; i < terms.Length; i++)
            {
                if (family.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0 ||
                    type.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Стены, которые стоят на верхней грани ростверка или проходят через неё.
        /// Для ростверка это жёсткие опоры (жёсткая связь w = θx = θy = 0).
        /// </summary>
        public static List<SlabSupportWall> ReadSupportWallsAbove(Document document,
            SlabSlabInfo slab, double verticalToleranceMm)
        {
            var result = new List<SlabSupportWall>();
            if (document == null || slab == null) return result;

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

                // Стена должна доходить до верха ростверка и подниматься выше него.
                if (wallBottom > slab.TopZmm + verticalToleranceMm) continue;
                if (wallTop <= slab.TopZmm + 20.0) continue;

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
                    Name = SlabRevitGeometry.GetTypeName(wall),
                    WidthMm = Math.Abs(wall.Width) * FeetToMm,
                    IsRigid = true,
                    Polyline = polyline
                });
            }
            return result;
        }
    }
}
