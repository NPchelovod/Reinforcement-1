using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class CubicElPlit
    {
        public long CubicId;
        public long IdLevel;
        public long IdSlab;
        public long IdShaft;          // ← реальный id шахты вместо «номера», пока номер
        public string KeyDoc;
        public string CreatedUtc;     // ← полезно для диагностики

        public CubicElPlit() { }

        public CubicElPlit(long cubicId, long idLevel, long idSlab, long idShaft, string keyDoc, DateTime dateTime)
        {
            CubicId = cubicId;
            IdLevel = idLevel;
            IdSlab = idSlab;
            IdShaft = idShaft;
            KeyDoc = keyDoc;
            CreatedUtc = DateTime.UtcNow.ToString("o");
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CreateCubesAtIntersections : IExternalCommand
    {
        private const double Tol = 1e-6;

        // Порог «улёта»: доля в % от объёма piece задаётся в
        // CubeSettings.MinIntersectionFractionPct (поле окна настроек).

        /// <summary>
        /// последний список
        /// </summary>
        public static HashSet<long> CreatedCubeIdsLong = new HashSet<long>();

        /// <summary>
        /// Для истории чтобы знать id кубика - класс CubicElPlit
        /// </summary>
        public static Dictionary<(long id, string docKey), CubicElPlit> HistoryCubics = new Dictionary<(long id, string docKey), CubicElPlit>();


        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            Document doc = uidoc.Document;

            DateTime now = DateTime.Now;

            DocumentInfo documentInfo = RevitAPIDoc.GetDocumentInfo(doc);
            string FullPath = documentInfo.GetPathKey();//путь к централу
            string keyDoc = FullPath;//кодовое имя документа

            CreatedCubeIdsLong.Clear();
            Dictionary <long, CubicElPlit> historyTemp = new Dictionary<long, CubicElPlit> ();
            // ===== 1. Окно настроек =====
            var win = new CubeCreationSettingsWindow();
            if (win.ShowDialog() != true || !win.ContinueExecution) return Result.Cancelled;

            double minFraction = Math.Max(0.0, Math.Min(1.0, CubeSettings.MinIntersectionFractionPct / 100.0));
            double roundStep = UnitUtils.ConvertToInternalUnits(CubeSettings.RoundStepMm, UnitTypeId.Millimeters);
            double minWidth = UnitUtils.ConvertToInternalUnits(CubeSettings.MinWidthMm, UnitTypeId.Millimeters);
            double minLength = UnitUtils.ConvertToInternalUnits(CubeSettings.MinLengthMm, UnitTypeId.Millimeters);
            double gridStep = CubeSettings.SnapToGrid
                ? UnitUtils.ConvertToInternalUnits(CubeSettings.GridStepMm, UnitTypeId.Millimeters) : 0;

            AllowedValueMemory widthAllowed = null, lengthAllowed = null;
            RoundingMemory stepSnapper = new RoundingMemory(roundStep, roundStep);
            if (CubeSettings.UseAllowedWidths && CubeSettings.AllowedWidthsMm?.Count > 0)
                widthAllowed = new AllowedValueMemory(CubeSettings.AllowedWidthsMm
                    .Select(v => UnitUtils.ConvertToInternalUnits(v, UnitTypeId.Millimeters)));
            if (CubeSettings.UseAllowedLengths && CubeSettings.AllowedLengthsMm?.Count > 0)
                lengthAllowed = new AllowedValueMemory(CubeSettings.AllowedLengthsMm
                    .Select(v => UnitUtils.ConvertToInternalUnits(v, UnitTypeId.Millimeters)));
            RoundingMemory widthStepSnapper = widthAllowed == null ? stepSnapper : null;
            RoundingMemory lengthStepSnapper = lengthAllowed == null ? stepSnapper : null;
            var xSnapper = new RoundingMemory(gridStep, gridStep * 0.4);
            var ySnapper = new RoundingMemory(gridStep, gridStep * 0.4);

            // ===== 2. Сбор солидов ВШ =====
            ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
            var shaftSolids = new List<(Solid solid, long OwnerId)>();
            var tempCopyIds = new HashSet<ElementId>();

            try
            {
                if (CubeSettings.UseLinkedModel)
                {
                    // --- 2а. Из связи: копируем ВШ в хост ---
                    var linkId = selectedIds.FirstOrDefault(id => doc.GetElement(id) is RevitLinkInstance);
                    if (linkId == null || linkId == ElementId.InvalidElementId)
                    {
                        message = "Для опции 'из связанной модели' выделите связанную модель (RevitLinkInstance).";
                        return Result.Cancelled;
                    }

                    var linkInst = (RevitLinkInstance)doc.GetElement(linkId);
                    var linkDoc = linkInst.GetLinkDocument();
                    if (linkDoc == null) { message = "Связанная модель не загружена."; return Result.Cancelled; }
                    var linkTransform = linkInst.GetTotalTransform();

                    var linkShaftIds = new FilteredElementCollector(linkDoc)
                        .WhereElementIsNotElementType()
                        .Where(e => e.Category?.Id.IntegerValue == (int)BuiltInCategory.OST_VerticalCirculation)
                        .Where(e =>
                        {
                            var fs = linkDoc.GetElement(e.GetTypeId()) as FamilySymbol;
                            return fs != null &&
                                   fs.Family.Name.StartsWith(CubeSettings.ShaftPrefix, StringComparison.OrdinalIgnoreCase);
                        })
                        .Select(e => e.Id)
                        .ToList();

                    if (linkShaftIds.Count == 0)
                    {
                        message = $"В связанной модели не найдено ВШ с семейством '{CubeSettings.ShaftPrefix}...'.";
                        return Result.Cancelled;
                    }

                    // Копия в хост — отдельная транзакция
                    using (var txCopy = new Transaction(doc, "Временное копирование ВШ из связи"))
                    {
                        txCopy.Start();
                        try
                        {
                            var copied = ElementTransformUtils.CopyElements(
                                linkDoc, linkShaftIds, doc, linkTransform, new CopyPasteOptions());
                            foreach (var id in copied) tempCopyIds.Add(id);
                            doc.Regenerate();
                            txCopy.Commit();
                        }
                        catch (Exception ex)
                        {
                            if (txCopy.GetStatus() == TransactionStatus.Started) txCopy.RollBack();
                            message = $"Не удалось скопировать ВШ из связи: {ex.Message}";
                            return Result.Cancelled;
                        }
                    }

                    // Солиды из копий — это уже host-геометрия, ElementIntersectsSolidFilter работает
                    foreach (var id in tempCopyIds)
                    {
                        var el = doc.GetElement(id);
                        if (el != null)
                        {
                            shaftSolids.AddRange(GetAllSolids(el));  // OwnerId = id шахты
                        }
                    }
                }
                else
                {
                    // --- 2б. Из хоста: выделение или автопоиск ---
                    IEnumerable<Element> sourceElements = new List<Element>();

                    if (selectedIds.Count == 0)
                    {
                        View activeView = doc.ActiveView;
                        if (activeView is ViewSheet || activeView is ViewSchedule)
                        {
                            message = "Пустое выделение: активный вид должен быть планом или 3D-видом.";
                            return Result.Cancelled;
                        }

                        sourceElements = new FilteredElementCollector(doc, activeView.Id)
                            .WhereElementIsNotElementType()
                            .Where(e => e.Category?.Id.IntegerValue == (int)BuiltInCategory.OST_VerticalCirculation)
                            .Where(e =>
                            {
                                var fs = doc.GetElement(e.GetTypeId()) as FamilySymbol;
                                return fs != null &&
                                       fs.Family.Name.StartsWith(CubeSettings.ShaftPrefix, StringComparison.OrdinalIgnoreCase);
                            })
                            .ToList();

                        if (!sourceElements.Any())
                        {
                            message = $"На виде '{activeView.Name}' не найдено ВШ с семейством '{CubeSettings.ShaftPrefix}...'.";
                            return Result.Cancelled;
                        }
                    }
                    else
                    {
                        var verticalElements = new List<Element>();
                        foreach (var id in selectedIds)
                        {
                            var el = doc.GetElement(id);
                            if (el == null) continue;
                            if (el.Category?.Id.IntegerValue != (int)BuiltInCategory.OST_VerticalCirculation) continue;
                            var fs = doc.GetElement(el.GetTypeId()) as FamilySymbol;
                            if (fs == null) continue;
                            if (!fs.Family.Name.StartsWith(CubeSettings.ShaftPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                            verticalElements.Add(el);
                        }
                        sourceElements = verticalElements;

                        if (!sourceElements.Any())
                        {
                            message = $"Среди выделенных нет ВШ с семейством '{CubeSettings.ShaftPrefix}...'.";
                            return Result.Cancelled;
                        }
                    }

                    foreach (var el in sourceElements)
                        shaftSolids.AddRange(GetAllSolids(el));
                }

                if (shaftSolids.Count == 0)
                {
                    message = "Не найдено валидных солидов ВШ.";
                    return Result.Cancelled;
                }

                // ===== 3. Символ кубика =====
                var cubeSymbol = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .OfCategory(BuiltInCategory.OST_GenericModel)
                    .Cast<FamilySymbol>()
                    .FirstOrDefault(fs =>
                        fs.Family.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0
                     || fs.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0);

                if (cubeSymbol == null) { message = $"Не найден типоразмер '{CubeSettings.CubeFamilyName}'."; return Result.Cancelled; }
                bool isLevelBased = cubeSymbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;

                // ===== 4. Старые кубики =====
                var oldCubeIds = new HashSet<ElementId>(
                    new FilteredElementCollector(doc)
                        .OfClass(typeof(FamilyInstance))
                        .OfCategory(BuiltInCategory.OST_GenericModel)
                        .Cast<FamilyInstance>()
                        .Where(fi => fi.Symbol.Family.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0
                                  || fi.Symbol.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(fi => fi.Id));

                int badCubeIdsCountForInfo = 0;
                var newCubes = new List<(FamilyInstance Cube, Solid SourceShaft, double PieceVolume)>();
                var pendingAligns = new List<(FamilyInstance Cube, double MinZ, double MaxZ)>();

                using (var tx = new Transaction(doc, "Создание кубиков по пересечениям ВШ и перекрытий"))
                {
                    tx.Start();
                    if (!cubeSymbol.IsActive) cubeSymbol.Activate();

                    // ===== 5. Основной цикл — ВЕРНУЛИ ElementIntersectsSolidFilter =====
                    int numShaft = 0;
                    foreach (var shaftSolidData in shaftSolids)
                    {
                        var shaftSolid = shaftSolidData.solid;
                        long shaftId = shaftSolidData.OwnerId;   // ← вот настоящий id шахты
                        numShaft++;
                        List<Element> floors;
                        try
                        {
                            floors = new FilteredElementCollector(doc)
                                .OfClass(typeof(Floor))
                                .WherePasses(new ElementIntersectsSolidFilter(shaftSolid))
                                .ToList();
                        }
                        catch { continue; } // на всякий случай, если солид окажется «грязным»

                        foreach (var floor in floors)
                        {
                            var fSolids = GetAllSolids(floor);
                            if (fSolids.Count == 0) continue;

                            double floorThickness = GetFloorThickness(floor);
                            var floorLevel = doc.GetElement(floor.LevelId) as Level;

                            var idFloor = floor.Id.Value;
                            // Z-диапазон плиты в МИРОВЫХ координатах: Element.get_BoundingBox(null)
                            // даёт гарантированно модельные координаты, в отличие от Solid.GetBoundingBox()
                            var floorBb = floor.get_BoundingBox(null);
                            if (floorBb == null) continue;
                            double fMinZ = floorBb.Min.Z;
                            double fMaxZ = floorBb.Max.Z;
                            if (fMaxZ <= fMinZ) continue;
                            double floorCenterZ = (fMinZ + fMaxZ) / 2.0;

                            foreach (var sfData in fSolids)
                            {
                                var sf = sfData.solid;
                                Solid inter;
                                try { inter = BooleanOperationsUtils.ExecuteBooleanOperation(shaftSolid, sf, BooleanOperationsType.Intersect); }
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

                                    double rawWidth = bbox.Max.X - bbox.Min.X;
                                    double rawLength = bbox.Max.Y - bbox.Min.Y;

                                    double width = ApplySize(rawWidth, minWidth, CubeSettings.SkipIfSmallerThanMin, widthAllowed, widthStepSnapper);
                                    double length = ApplySize(rawLength, minLength, CubeSettings.SkipIfSmallerThanMin, lengthAllowed, lengthStepSnapper);
                                    if (width < 0 || length < 0) continue;

                                    var centroid = piece.ComputeCentroid();

                                    double x = CubeSettings.SnapToGrid ? xSnapper.Snap(centroid.X) : centroid.X;
                                    double y = CubeSettings.SnapToGrid ? ySnapper.Snap(centroid.Y) : centroid.Y;
                                    double z = (isLevelBased && floorLevel != null) ? floorLevel.Elevation : floorCenterZ;

                                    XYZ placement = new XYZ(x, y, z);

                                    FamilyInstance cube;
                                    if (isLevelBased && floorLevel != null)
                                        cube = doc.Create.NewFamilyInstance(placement, cubeSymbol, floorLevel, StructuralType.NonStructural);
                                    else
                                        cube = doc.Create.NewFamilyInstance(placement, cubeSymbol, StructuralType.NonStructural);

                                    SetParameter(cube, "Длина", length);
                                    SetParameter(cube, "Ширина", width);
                                    if (floorThickness > Tol) SetParameter(cube, "Толщина плиты", floorThickness);

                                    // Сброс смещения (для level-based), чтобы стартовать с известного состояния
                                    if (isLevelBased && floorLevel != null) SetOffsetToZero(cube);

                                    // ФИКС: выравниваем по фактическому Z-диапазону плиты ВСЕГДА,
                                    // в т.ч. для level-based — MoveElement корректно сдвинет offset от уровня
                                    pendingAligns.Add((cube, fMinZ, fMaxZ));
                                    newCubes.Add((cube, shaftSolid, piece.Volume));
                                    long idLevel = floorLevel != null ? floorLevel.Id.Value : 0;
                                    
                                    historyTemp[cube.Id.Value] = new CubicElPlit(
                                        cubicId: cube.Id.Value,
                                        idLevel: idLevel,              // ← уровень плиты
                                        idSlab: idFloor,       // ← сама плита
                                        idShaft: shaftId,//неверно, пусть пока будет номер щахты
                                        keyDoc: keyDoc,
                                        dateTime: now);
                                }
                            }
                        }
                    }

                    // ===== 6. Regenerate =====
                    doc.Regenerate();

                    // ===== 7. Z-выравнивание =====
                    foreach (var (cube, minZ, maxZ) in pendingAligns)
                        AlignZToRange(doc, cube, minZ, maxZ);
                    doc.Regenerate();

                    // ===== 7.5. Страховка =====
                    if (CubeSettings.DeleteNonIntersectingCubes)
                    {
                        var badCubeIds = new HashSet<ElementId>();
                        foreach (var info in newCubes)
                        {
                            if (!info.Cube.IsValidObject) { badCubeIds.Add(info.Cube.Id); continue; }
                            double intersectVol = IntersectionVolumeWithShaft(info.Cube, info.SourceShaft);
                            double threshold = info.PieceVolume * minFraction;
                            if (intersectVol < threshold) badCubeIds.Add(info.Cube.Id);
                        }

                        if (badCubeIds.Count > 0)
                        {
                            foreach (var id in badCubeIds)
                                if (doc.GetElement(id) != null) doc.Delete(id);
                            newCubes.RemoveAll(i => badCubeIds.Contains(i.Cube.Id));
                            badCubeIdsCountForInfo = badCubeIds.Count;
                            doc.Regenerate();
                        }
                    }

                    // ===== 8. Пересечения со старыми кубиками =====
                    if (CubeSettings.DeleteOldOverlappingCubes || CubeSettings.SkipNewOverlappingCubes)
                    {
                        var oldToDelete = new HashSet<ElementId>();
                        var newToDelete = new HashSet<ElementId>();
                        foreach (var info in newCubes)
                        {
                            var newCube = info.Cube;
                            if (!newCube.IsValidObject) continue;

                            var hits = new FilteredElementCollector(doc)
                                .OfClass(typeof(FamilyInstance))
                                .WherePasses(new ElementIntersectsElementFilter(newCube))
                                .Where(e => e.Id != newCube.Id && oldCubeIds.Contains(e.Id))
                                .ToList();

                            if (hits.Count == 0) continue;

                            if (CubeSettings.SkipNewOverlappingCubes) newToDelete.Add(newCube.Id);
                            else foreach (var h in hits) oldToDelete.Add(h.Id);
                        }

                        foreach (var id in oldToDelete)
                            if (doc.GetElement(id) != null) doc.Delete(id);
                        foreach (var id in newToDelete)
                            if (doc.GetElement(id) != null) doc.Delete(id);
                    }

                    tx.Commit();
                } // ← конец using (var tx = new Transaction(...))
                  // ===== 8.5. Выделяем созданные кубики в проекте =====
                var createdCubeIds = new List<ElementId>();
                foreach (var info in newCubes)
                {
                    if (info.Cube == null || !info.Cube.IsValidObject) continue;
                    var id = info.Cube.Id;
                    if (id == null || id == ElementId.InvalidElementId) continue;
                    if (doc.GetElement(id) == null) continue; // мог быть удалён в п.8
                    createdCubeIds.Add(id);
                    CreatedCubeIdsLong.Add(id.Value);
                }

                if (createdCubeIds.Count > 0)
                {
                    try { uidoc.Selection.SetElementIds(createdCubeIds); }
                    catch { /* не критично, если вид не поддерживает выделение */ }
                }
                var ht = historyTemp.Where(x=> CreatedCubeIdsLong.Contains(x.Key)).Select(x => x.Value);
                foreach (var cubicElPlit in ht)
                {
                    HistoryCubics[(cubicElPlit.CubicId, keyDoc)] = cubicElPlit;
                }
                TaskDialog.Show("Готово",
                    $"Создано кубиков: {newCubes.Count}\n" +
                    $"Выделено в модели: {createdCubeIds.Count}\n" +
                    $"Отброшено на страховке (не пересекают ВШ): {badCubeIdsCountForInfo}");
                //var diag = string.Join("\n", newCubes.Take(5).Select(i =>
                //{
                //    var b = i.Cube.IsValidObject ? i.Cube.get_BoundingBox(null) : null;
                //    var lvl = doc.GetElement(i.Cube.LevelId) as Level;
                //    return $"id={i.Cube.Id.IntegerValue} lvl={lvl?.Name} " +
                //           $"bbZ=[{(b != null ? b.Min.Z : 0):F2}..{(b != null ? b.Max.Z : 0):F2}]";
                //}));
                //TaskDialog.Show("Диагностика", diag);
                return Result.Succeeded;
            }
            finally
            {
                // ===== 9. Удаляем временные копии ВШ (всегда) =====
                if (tempCopyIds.Count > 0)
                {
                    try
                    {
                        using (var txDel = new Transaction(doc, "Удаление временных копий ВШ"))
                        {
                            txDel.Start();
                            foreach (var id in tempCopyIds)
                                if (doc.GetElement(id) != null) doc.Delete(id);
                            txDel.Commit();
                        }
                    }
                    catch { /* ничего не поделать, копии останутся — пользователь удалит вручную */ }
                }
            }
        }

        // ===== Вспомогательные =====
        private static double ApplySize(double raw, double min, bool skipIfSmaller,
         AllowedValueMemory allowed, RoundingMemory step)
        {
            if (skipIfSmaller && raw < min) return -1;

            double target = Math.Max(raw, min);

            if (allowed != null && allowed.HasValues)
                return allowed.Snap(target, min);

            return step != null ? step.Snap(target) : target;
        }

        //private static double Snap(double value, double step)
        //{
        //    if (step <= Tol) return value;
        //    return Math.Round(value / step) * step;
        //}

        private static void SetOffsetToZero(FamilyInstance fi)
        {
            var p = fi.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = fi.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);
            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = fi.LookupParameter("Смещение") ?? fi.LookupParameter("Отметка от уровня")
                 ?? fi.LookupParameter("Offset") ?? fi.LookupParameter("Elevation from Level");
            if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
                p.Set(0.0);
        }

        private static double GetFloorThickness(Element floor)
        {
            if (floor is Floor f && f.FloorType != null)
            {
                var cs = f.FloorType.GetCompoundStructure();
                if (cs != null)
                {
                    double w = cs.GetWidth();
                    if (w > Tol) return w;
                }
            }
            double zMin = double.MaxValue, zMax = double.MinValue;
            foreach (var sData in GetAllSolids(floor))
            {
                var s = sData.solid;
                var bb = s.GetBoundingBox(); if (bb == null) continue;
                zMin = Math.Min(zMin, bb.Min.Z); zMax = Math.Max(zMax, bb.Max.Z);
            }
            return zMax > zMin ? zMax - zMin : 0;
        }

        private static void AlignZToRange(Document doc, FamilyInstance cube, double targetMinZ, double targetMaxZ)
        {
            if (cube == null || !cube.IsValidObject) return;
            var cbb = cube.get_BoundingBox(null);
            if (cbb == null) return;

            double cCenterZ = (cbb.Min.Z + cbb.Max.Z) / 2.0;
            double tCenterZ = (targetMinZ + targetMaxZ) / 2.0;
            double deltaZ = tCenterZ - cCenterZ;
            if (Math.Abs(deltaZ) <= Tol) return;

            // 1) "Отметка от уровня" — первичный параметр Z для level-based
            var p = cube.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM);
            // 2) "Смещение" (на случай других шаблонов)
            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = cube.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
            // 3) по именам
            if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double)
                p = cube.LookupParameter("Отметка от уровня")
                 ?? cube.LookupParameter("Смещение")
                 ?? cube.LookupParameter("Elevation from Level")
                 ?? cube.LookupParameter("Offset");

            if (p != null && !p.IsReadOnly && p.StorageType == StorageType.Double)
            {
                p.Set(p.AsDouble() + deltaZ);
                return;
            }

            // 4) последний резерв — MoveElement
            try { ElementTransformUtils.MoveElement(doc, cube.Id, new XYZ(0, 0, deltaZ)); }
            catch { }
        }

        private static List<(Solid solid, long OwnerId)> GetAllSolids(Element element)
        {
            var result = new List<(Solid solid, long IdShaft)>();
            var options = new Options { ComputeReferences = false, DetailLevel = ViewDetailLevel.Fine };
            var geometry = element.get_Geometry(options);
            if (geometry == null) return result;
            long IdShaft = element.Id.Value;
            CollectSolids(geometry, result, IdShaft);
            return result;
        }

        private static void CollectSolids(GeometryElement geometry, List<(Solid solid, long IdShaft)> result, long IdShaft)
        {
            foreach (var geoObj in geometry)
            {
                if (geoObj is Solid solid) { if (solid.Volume > 0) result.Add((solid, IdShaft)); }
                else if (geoObj is GeometryInstance gi)
                {
                    GeometryElement ig = null;
                    try { ig = gi.GetInstanceGeometry(); }
                    catch { }
                    if (ig != null) CollectSolids(ig, result, IdShaft);
                }
            }
        }

        private static void SetParameter(Element instance, string paramName, double value)
        {
            var param = instance.LookupParameter(paramName);
            if (param != null && !param.IsReadOnly) param.Set(value);
        }
        /// <summary>
        /// Суммарный объём пересечения кубика с исходным солидом ВШ.
        /// Возвращает 0, если пересечения нет или булева операция упала.
        /// </summary>
        private static double IntersectionVolumeWithShaft(FamilyInstance cube, Solid shaft)
        {
            if (shaft == null) return 0;

            double total = 0;
            foreach (var sData in GetAllSolids(cube))
            {
                Solid inter;
                var s = sData.solid;
                try
                {
                    inter = BooleanOperationsUtils.ExecuteBooleanOperation(
                        s, shaft, BooleanOperationsType.Intersect);
                }
                catch { continue; }

                if (inter != null) total += inter.Volume;
            }
            return total;
        }
    }
}