using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CreateCubesAtIntersections : IExternalCommand
    {
        private static string Cubic = "Кубик_Перекрытие_Прямоугольный";
        private static string VS = "ВШ_";
        private const double Tol = 1e-6;
        // Шаг округления Длины/Ширины кубика, мм
        private static double RoundStepFt = UnitUtils.ConvertToInternalUnits(5.0, UnitTypeId.Millimeters);

        //не менее такого размера пересечение
        private static double MinLengthFt= UnitUtils.ConvertToInternalUnits(50.0, UnitTypeId.Millimeters);

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
            if (selectedIds.Count == 0) { message = "Не выделено ни одного элемента."; return Result.Cancelled; }

            var verticalElements = new List<Element>();
            foreach (var id in selectedIds)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;
                if (el.Category?.Id.IntegerValue != (int)BuiltInCategory.OST_VerticalCirculation) continue;
                if (!(doc.GetElement(el.GetTypeId()) is ElementType et)) continue;
                if (!et.Name.StartsWith(VS)) continue;
                verticalElements.Add(el);
            }
            if (verticalElements.Count == 0)
            {
                message = "Нет выделенных семейств OST_VerticalCirculation с типом 'ВШ_...'.";
                return Result.Cancelled;
            }

            FamilySymbol cubeSymbol = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericModel)
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs => fs.Family.Name.Contains(Cubic) || fs.Name.Contains(Cubic));
            if (cubeSymbol == null)
            {
                message = $"Не найден типоразмер '{Cubic}'.";
                return Result.Cancelled;
            }

            // Является ли семейство level-based?
            bool isLevelBased = cubeSymbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;

            int createdCount = 0;
            // Список отложенных выравниваний — только для не-level-based
            var pendingAligns = new List<(FamilyInstance Cube, double MinZ, double MaxZ)>();

            using (var tx = new Transaction(doc, "Создание кубиков по пересечениям ВШ и перекрытий"))
            {
                tx.Start();
                if (!cubeSymbol.IsActive) cubeSymbol.Activate();

                foreach (var verticalEl in verticalElements)
                {
                    var intersectionFilter = new ElementIntersectsElementFilter(verticalEl);
                    var intersectingFloors = new FilteredElementCollector(doc)
                        .OfClass(typeof(Floor))
                        .WherePasses(intersectionFilter)
                        .ToList();

                    var vSolids = GetAllSolids(verticalEl);
                    if (vSolids.Count == 0) continue;

                    foreach (var floor in intersectingFloors)
                    {
                        var fSolids = GetAllSolids(floor);
                        if (fSolids.Count == 0) continue;

                        double floorThickness = GetFloorThickness(floor);
                        var floorLevel = doc.GetElement(floor.LevelId) as Level;

                        // Z-диапазон плиты
                        double fMinZ = double.MaxValue, fMaxZ = double.MinValue;
                        foreach (var sf0 in fSolids)
                        {
                            var bb = sf0.GetBoundingBox();
                            if (bb == null) continue;
                            fMinZ = Math.Min(fMinZ, bb.Min.Z);
                            fMaxZ = Math.Max(fMaxZ, bb.Max.Z);
                        }
                        if (fMaxZ <= fMinZ) continue;
                        double floorCenterZ = (fMinZ + fMaxZ) / 2.0;

                        foreach (var sv in vSolids)
                            foreach (var sf in fSolids)
                            {
                                Solid inter;
                                try { inter = BooleanOperationsUtils.ExecuteBooleanOperation(sv, sf, BooleanOperationsType.Intersect); }
                                catch { continue; }
                                if (inter == null || inter.Volume <= Tol) continue;

                                IList<Solid> pieces;
                                try { pieces = SolidUtils.SplitVolumes(inter); }
                                catch { pieces = new List<Solid> { inter }; }

                                foreach (var piece in pieces)
                                {
                                    if (piece == null || piece.Volume <= Tol) continue;
                                    var bbox = piece.GetBoundingBox();
                                    if (bbox == null) continue;

                                    // Параметры — без Regenerate между итерациями
                                    double length = RoundToStep(bbox.Max.Y - bbox.Min.Y);
                                    double width = RoundToStep(bbox.Max.X - bbox.Min.X);

                                    if (length <= MinLengthFt && width <= MinLengthFt) { continue; }

                                    var centroid = piece.ComputeCentroid();

                                    double placementZ = (isLevelBased && floorLevel != null)
                                        ? floorLevel.Elevation
                                        : floorCenterZ;

                                    XYZ placement = new XYZ(centroid.X, centroid.Y, placementZ);

                                    FamilyInstance cube;
                                    if (isLevelBased && floorLevel != null)
                                    {
                                        cube = doc.Create.NewFamilyInstance(
                                            placement, cubeSymbol, floorLevel, StructuralType.NonStructural);
                                    }
                                    else
                                    {
                                        cube = doc.Create.NewFamilyInstance(
                                            placement, cubeSymbol, StructuralType.NonStructural);
                                    }

                                    SetParameter(cube, "Длина", length);
                                    SetParameter(cube, "Ширина", width);
                                    if (floorThickness > Tol)
                                        SetParameter(cube, "Толщина плиты", floorThickness);

                                    if (isLevelBased && floorLevel != null)
                                    {
                                        // Уровень назначен при создании, offset обнуляем — и всё.
                                        // AlignZToRange для level-based НЕ нужен вовсе.
                                        SetOffsetToZero(cube);
                                    }
                                    else
                                    {
                                        // Откладываем до одного общего Regenerate
                                        pendingAligns.Add((cube, fMinZ, fMaxZ));
                                    }

                                    createdCount++;
                                }
                            }
                    }
                }

                // Одним проходом выравниваем только тех, кому это реально нужно
                foreach (var (cube, minZ, maxZ) in pendingAligns)
                    AlignZToRange(doc, cube, minZ, maxZ);

                // ОДИН Regenerate на всю пачку — параметры и offset применены
                doc.Regenerate();
                

                tx.Commit();
            }

            TaskDialog.Show("Готово", $"Создано кубиков: {createdCount}");
            return Result.Succeeded;
        }

        private static double RoundToStep(double valueFeet)
        {
            if (RoundStepFt <= 0) return valueFeet;
            return Math.Round(valueFeet / RoundStepFt) * RoundStepFt;
        }
        /// <summary>Принудительно ставит смещение от уровня = 0.</summary>
        private static void SetOffsetToZero(FamilyInstance fi)
        {
            Parameter p = fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);

            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);

            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = fi.LookupParameter("Смещение")
                 ?? fi.LookupParameter("Отметка от уровня")
                 ?? fi.LookupParameter("Offset")
                 ?? fi.LookupParameter("Elevation from Level");

            if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
                p.Set(0.0);
        }
        /// <summary>Толщина плиты: CompoundStructure, иначе Z-габарит солида.</summary>
        private static double GetFloorThickness(Element floor)
        {
            if (floor is Floor f && f.FloorType != null)
            {
                CompoundStructure cs = f.FloorType.GetCompoundStructure();
                if (cs != null)
                {
                    double w = cs.GetWidth();
                    if (w > Tol) return w;
                }
            }
            var solids = GetAllSolids(floor);
            double zMin = double.MaxValue, zMax = double.MinValue;
            foreach (var s in solids)
            {
                var bb = s.GetBoundingBox();
                if (bb == null) continue;
                zMin = Math.Min(zMin, bb.Min.Z);
                zMax = Math.Max(zMax, bb.Max.Z);
            }
            return zMax > zMin ? zMax - zMin : 0;
        }

        /// <summary>Назначает экземпляру параметр Уровня.</summary>
        private static void SetLevelParameter(FamilyInstance fi, ElementId levelId)
        {
            if (levelId == null || levelId == ElementId.InvalidElementId) return;

            Parameter p = fi.get_Parameter(BuiltInParameter.FAMILY_LEVEL_PARAM)
                       //?? fi.get_Parameter(BuiltInParameter.INSTANCE_LEVEL_PARAM)
                       ?? fi.LookupParameter("Уровень")
                       ?? fi.LookupParameter("Level");

            if (p != null && !p.IsReadOnly && p.StorageType == StorageType.ElementId)
                p.Set(levelId);
        }

        /// <summary>Сдвигает кубик по Z так, чтобы центр его bbox совпал с центром диапазона.</summary>
        private static void AlignZToRange(Document doc, FamilyInstance cube, double targetMinZ, double targetMaxZ)
        {
            BoundingBoxXYZ cbb = cube.get_BoundingBox(null);
            if (cbb == null) return;

            double cCenterZ = (cbb.Min.Z + cbb.Max.Z) / 2.0;
            double tCenterZ = (targetMinZ + targetMaxZ) / 2.0;
            double deltaZ = tCenterZ - cCenterZ;

            if (Math.Abs(deltaZ) > Tol)
                ElementTransformUtils.MoveElement(doc, cube.Id, new XYZ(0, 0, deltaZ));
        }

        private static List<Solid> GetAllSolids(Element element)
        {
            var result = new List<Solid>();
            Options options = new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Fine };
            GeometryElement geometry = element.get_Geometry(options);
            if (geometry == null) return result;
            CollectSolids(geometry, result);
            return result;
        }

        private static void CollectSolids(GeometryElement geometry, List<Solid> result)
        {
            foreach (GeometryObject geoObj in geometry)
            {
                if (geoObj is Solid solid)
                {
                    if (solid.Volume > 0) result.Add(solid);
                }
                else if (geoObj is GeometryInstance gi)
                {
                    GeometryElement instanceGeom = gi.GetInstanceGeometry();
                    if (instanceGeom != null) CollectSolids(instanceGeom, result);
                }
            }
        }

        private static void SetParameter(Element instance, string paramName, double value)
        {
            Parameter param = instance.LookupParameter(paramName);
            if (param != null && !param.IsReadOnly)
                param.Set(value);
        }
    }
}