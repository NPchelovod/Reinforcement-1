using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    internal sealed class GruntProjectDimensions
    {
        public double A;
        public double B;
        public double H;
    }

    internal static class GruntDimensions
    {
        private const double FeetToMeters = 0.3048;

        internal static GruntProjectDimensions Read(UIDocument uiDocument)
        {
            if (uiDocument == null) throw new ArgumentNullException(nameof(uiDocument));
            Document document = uiDocument.Document;
            if (document == null) throw new InvalidOperationException("Нет активного документа Revit.");

            Floor raft = FindRaft(document, uiDocument.Selection.GetElementIds());
            BoundingBoxXYZ raftBox = raft.get_BoundingBox(null);
            if (raftBox == null)
                throw new InvalidOperationException("Не удалось определить габарит ростверка.");

            double topZ = raftBox.Max.Z;
            foreach (Element element in GetBuildingElements(document))
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box == null) continue;
                if (!OverlapsInPlan(box, raftBox)) continue;
                if (box.Max.Z > topZ) topZ = box.Max.Z;
            }

            return new GruntProjectDimensions
            {
                A = Math.Abs(raftBox.Max.X - raftBox.Min.X) * FeetToMeters,
                B = Math.Abs(raftBox.Max.Y - raftBox.Min.Y) * FeetToMeters,
                H = Math.Abs(topZ - raftBox.Min.Z) * FeetToMeters
            };
        }

        internal static GruntProjectDimensions ReadBuilding(UIDocument uiDocument)
        {
            if (uiDocument == null) throw new ArgumentNullException(nameof(uiDocument));
            Document document = uiDocument.Document;
            if (document == null) throw new InvalidOperationException("Нет активного документа Revit.");

            Floor raft = FindRaft(document, uiDocument.Selection.GetElementIds());
            BoundingBoxXYZ raftBox = raft.get_BoundingBox(null);
            if (raftBox == null)
                throw new InvalidOperationException("Не удалось определить габарит ростверка.");

            double topZ = raftBox.Max.Z;
            double minX = raftBox.Min.X, maxX = raftBox.Max.X;
            double minY = raftBox.Min.Y, maxY = raftBox.Max.Y;
            bool foundFootprint = false;

            foreach (Element element in GetBuildingElements(document))
            {
                BoundingBoxXYZ box = element.get_BoundingBox(null);
                if (box == null) continue;
                if (!OverlapsInPlan(box, raftBox)) continue;
                if (box.Max.Z > topZ) topZ = box.Max.Z;

                if (element.Id.Equals(raft.Id)) continue;
                if (!IsFootprintElement(element)) continue;
                if (box.Min.X < minX) minX = box.Min.X;
                if (box.Max.X > maxX) maxX = box.Max.X;
                if (box.Min.Y < minY) minY = box.Min.Y;
                if (box.Max.Y > maxY) maxY = box.Max.Y;
                foundFootprint = true;
            }

            if (!foundFootprint)
            {
                minX = raftBox.Min.X;
                maxX = raftBox.Max.X;
                minY = raftBox.Min.Y;
                maxY = raftBox.Max.Y;
            }

            return new GruntProjectDimensions
            {
                A = Math.Abs(maxX - minX) * FeetToMeters,
                B = Math.Abs(maxY - minY) * FeetToMeters,
                H = Math.Abs(topZ - raftBox.Min.Z) * FeetToMeters
            };
        }

        private static bool IsFootprintElement(Element element)
        {
            if (element == null || element.Category == null) return false;
            int category = element.Category.Id.IntegerValue;
            return category == (int)BuiltInCategory.OST_Walls ||
                   category == (int)BuiltInCategory.OST_Floors ||
                   category == (int)BuiltInCategory.OST_Columns ||
                   category == (int)BuiltInCategory.OST_StructuralFraming ||
                   category == (int)BuiltInCategory.OST_GenericModel;
        }

        private static Floor FindRaft(Document document, ICollection<ElementId> selectedIds)
        {
            List<Floor> floors = SlabRevitGeometry.GetFloors(document);
            Floor selectedFloor = null;
            Floor selectedFoundation = null;
            foreach (ElementId id in selectedIds)
            {
                Floor floor = document.GetElement(id) as Floor;
                if (floor == null) continue;
                if (selectedFloor == null) selectedFloor = floor;
                if (IsFoundationFloor(floor))
                {
                    selectedFoundation = floor;
                    break;
                }
            }

            if (selectedFoundation != null) return selectedFoundation;

            List<Floor> foundations = floors.Where(IsFoundationFloor).ToList();
            if (foundations.Count > 0)
            {
                return foundations
                    .OrderByDescending(floor => PlanArea(floor.get_BoundingBox(null)))
                    .First();
            }

            if (selectedFloor != null) return selectedFloor;
            throw new InvalidOperationException(
                "Не найден ростверк/фундаментная плита. Выделите ростверк или создайте фундаментную плиту.");
        }

        private static bool IsFoundationFloor(Floor floor)
        {
            if (floor == null) return false;
            if (floor.Category != null &&
                floor.Category.Id.IntegerValue == (int)BuiltInCategory.OST_StructuralFoundation)
                return true;

            string typeName = (SlabRevitGeometry.GetTypeName(floor) ?? "").ToLowerInvariant();
            return typeName.Contains("фундамент") || typeName.Contains("ростверк") ||
                   typeName.Contains("фунд") || typeName.Contains("фпм") ||
                   typeName.Contains("raft") || typeName.Contains("foundation");
        }

        private static double PlanArea(BoundingBoxXYZ box)
        {
            if (box == null) return 0.0;
            return Math.Abs(box.Max.X - box.Min.X) * Math.Abs(box.Max.Y - box.Min.Y);
        }

        private static bool OverlapsInPlan(BoundingBoxXYZ box, BoundingBoxXYZ raftBox)
        {
            return box.Max.X > raftBox.Min.X && box.Min.X < raftBox.Max.X &&
                   box.Max.Y > raftBox.Min.Y && box.Min.Y < raftBox.Max.Y;
        }

        private static bool IsPileLike(Element element)
        {
            if (element == null) return false;
            string typeName = (SlabRevitGeometry.GetTypeName(element) ?? "").ToLowerInvariant();
            string name = (element.Name ?? "").ToLowerInvariant();
            string family = "";
            var instance = element as FamilyInstance;
            if (instance != null && instance.Symbol != null && instance.Symbol.Family != null)
                family = (instance.Symbol.Family.Name ?? "").ToLowerInvariant();
            return typeName.Contains("сва") || name.Contains("сва") || family.Contains("сва") ||
                   typeName.Contains("pile") || name.Contains("pile") || family.Contains("pile");
        }

        private static IEnumerable<Element> GetBuildingElements(Document document)
        {
            var categoryIds = new List<ElementId>
            {
                new ElementId(BuiltInCategory.OST_Walls),
                new ElementId(BuiltInCategory.OST_Floors),
                new ElementId(BuiltInCategory.OST_Roofs),
                new ElementId(BuiltInCategory.OST_Columns),
                new ElementId(BuiltInCategory.OST_StructuralFraming),
                new ElementId(BuiltInCategory.OST_Ceilings),
                new ElementId(BuiltInCategory.OST_Stairs),
                new ElementId(BuiltInCategory.OST_Ramps),
                new ElementId(BuiltInCategory.OST_GenericModel)
            };
            var filter = new ElementMulticategoryFilter(categoryIds);
            return new FilteredElementCollector(document)
                .WherePasses(filter)
                .WhereElementIsNotElementType()
                .Where(element => element.Category != null && !IsPileLike(element));
        }
    }
}
