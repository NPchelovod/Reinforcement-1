using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text;
using System.Windows;
using System.Windows.Interop;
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
            UIApplication app = commandData?.Application;
            UIDocument uidoc = app?.ActiveUIDocument;
            if (uidoc == null)
            {
                message = "Нет активного документа Revit.";
                return Result.Failed;
            }

            // Окно настроек немодальное: Revit остаётся доступным, связи выбираются
            // прямо из окна, а обработка запускается кнопкой «Продолжить» через ExternalEvent.
            CubeCreationSession.Get(app, uidoc.Document).OpenWindow(app.MainWindowHandle);
            return Result.Succeeded;
        }

        /// <summary>
        /// Создание кубиков. Вызывается только из ExternalEvent — то есть в контексте Revit,
        /// после того как пользователь нажал «Продолжить» в немодальном окне.
        /// summary — текст итогового сообщения, message — причина отказа.
        /// </summary>
        internal static Result CreateCubes(UIDocument uidoc, ref string message, out string summary,
            out List<CubeReportRow> report)
        {
            summary = null;
            report = null;
            if (uidoc == null || uidoc.Document == null)
            {
                message = "Нет активного документа Revit.";
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;

            DateTime now = DateTime.Now;

            DocumentInfo documentInfo = RevitAPIDoc.GetDocumentInfo(doc);
            string FullPath = documentInfo.GetPathKey();//путь к централу
            string keyDoc = FullPath;//кодовое имя документа

            CreatedCubeIdsLong.Clear();
            Dictionary <long, CubicElPlit> historyTemp = new Dictionary<long, CubicElPlit> ();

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

            // ===== 2. Источники данных: выбранные связи =====
            // Связь не выбрана — данные берутся из текущего документа.
            var shaftLinkInst = CubeLinkSources.GetLinkInstance(doc, CubeSettings.ShaftLinkUniqueId);
            var floorLinkInst = CubeLinkSources.GetLinkInstance(doc, CubeSettings.FloorLinkUniqueId);
            Document shaftLinkDoc = shaftLinkInst?.GetLinkDocument();
            Document floorLinkDoc = floorLinkInst?.GetLinkDocument();
            Transform shaftToHost = shaftLinkInst != null ? shaftLinkInst.GetTotalTransform() : Transform.Identity;
            Transform floorToHost = floorLinkInst != null ? floorLinkInst.GetTotalTransform() : Transform.Identity;

            if (shaftLinkInst != null && shaftLinkDoc == null)
            {
                message = $"Связанная модель '{shaftLinkInst.Name}' с вентшахтами не загружена.";
                return Result.Cancelled;
            }

            if (floorLinkInst != null && floorLinkDoc == null)
            {
                message = $"Связанная модель '{floorLinkInst.Name}' с перекрытиями не загружена.";
                return Result.Cancelled;
            }

            // ===== 3. Сбор солидов ВШ (в координатах текущего документа) =====
            ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
            var shaftSolids = new List<(Solid solid, long OwnerId)>();

            if (shaftLinkInst != null)
            {
                // --- 3а. ВШ из выбранной связи ---
                var linkShaftIds = CubeLinkSources.FindShaftIds(shaftLinkDoc, CubeSettings.ShaftPrefix);
                if (linkShaftIds.Count == 0)
                {
                    message = $"В связанной модели '{shaftLinkInst.Name}' не найдено ВШ с семейством '{CubeSettings.ShaftPrefix}...'.";
                    return Result.Cancelled;
                }

                foreach (var linkShaftId in linkShaftIds)
                {
                    var linkShaft = shaftLinkDoc.GetElement(linkShaftId);
                    if (linkShaft == null) continue;

                    foreach (var s in GetAllSolids(linkShaft))
                    {
                        // Геометрия связи приводится к координатам текущего документа,
                        // дальше работаем так же, как со своим проектом
                        var hostSolid = TransformSolid(s.solid, shaftToHost);
                        if (hostSolid != null) shaftSolids.Add((hostSolid, linkShaftId.Value));
                    }
                }
            }
            else
            {
                // --- 3б. Из текущего документа: выделение или автопоиск ---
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
                        .Where(e => CubeLinkSources.IsShaftElement(doc, e, CubeSettings.ShaftPrefix))
                        .ToList();

                    if (!sourceElements.Any())
                    {
                        message = $"На виде '{activeView.Name}' не найдено ВШ с семейством '{CubeSettings.ShaftPrefix}...'.";
                        return Result.Cancelled;
                    }
                }
                else
                {
                    // Если в текущем проекте что-то выделено — берём только выделенные ВШ
                    sourceElements = selectedIds
                        .Select(id => doc.GetElement(id))
                        .Where(el => CubeLinkSources.IsShaftElement(doc, el, CubeSettings.ShaftPrefix))
                        .ToList();

                    if (!sourceElements.Any())
                    {
                        message = $"Среди выделенных нет ВШ с семейством '{CubeSettings.ShaftPrefix}...'.\n" +
                                  "Чтобы взять ВШ из связанной модели, выберите её кнопкой «Выбрать связь с ВШ» в окне настроек.";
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

            // ===== 4. Символ кубика =====
            var cubeSymbol = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_GenericModel)
                .Cast<FamilySymbol>()
                .FirstOrDefault(fs =>
                    fs.Family.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0
                 || fs.Name.IndexOf(CubeSettings.CubeFamilyName, StringComparison.OrdinalIgnoreCase) >= 0);

            if (cubeSymbol == null) { message = $"Не найден типоразмер '{CubeSettings.CubeFamilyName}'."; return Result.Cancelled; }
            bool isLevelBased = cubeSymbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;

            // ===== 5. Старые кубики =====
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

            // Отчёт: id кубиков и что с ними сделано (создан / удалён страховкой / удалён из-за пересечения).
            var reportRows = new List<CubeReportRow>();
            var rowByCubeId = new Dictionary<long, CubeReportRow>();

            using (var tx = new Transaction(doc, "Создание кубиков по пересечениям ВШ и перекрытий"))
            {
                tx.Start();
                if (!cubeSymbol.IsActive) cubeSymbol.Activate();

                // ===== 6. Основной цикл — ВЕРНУЛИ ElementIntersectsSolidFilter =====
                foreach (var shaftSolidData in shaftSolids)
                {
                    var shaftSolid = shaftSolidData.solid;
                    long shaftId = shaftSolidData.OwnerId;   // ← вот настоящий id шахты

                    // Перекрытия: из выбранной связи или из текущего документа.
                    // Геометрия уже в координатах текущего документа.
                    var floorCandidates = GetFloorCandidates(doc, floorLinkDoc, floorToHost, shaftSolid);
                    if (floorCandidates.Count == 0) continue;

                    foreach (var floorData in floorCandidates)
                    {
                        var floor = floorData.Floor;
                        var fSolids = floorData.Solids;
                        if (floor == null || fSolids.Count == 0) continue;

                        // Z-диапазон плиты в МИРОВЫХ координатах текущего документа
                        double fMinZ = floorData.MinZ;
                        double fMaxZ = floorData.MaxZ;
                        if (fMaxZ <= fMinZ) continue;

                        double floorThickness = GetFloorThickness(floor);
                        // Для перекрытия из связи — ближайший уровень текущего проекта
                        var floorLevel = floorData.HostLevel;

                        var idFloor = floor.Id.Value;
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

                                // Для level-based семейства уровень нужен обязательно. Если подходящий
                                // уровень не найден (перекрытие из связи), берём ближайший уровень проекта —
                                // по Z кубик всё равно выровняется ниже, в AlignZToRange.
                                if (isLevelBased && floorLevel == null)
                                    floorLevel = FindNearestHostLevelAny(doc, floorCenterZ);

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

                                // Строка отчёта по созданному кубику
                                var reportRow = new CubeReportRow
                                {
                                    Id = cube.Id.Value,
                                    LevelId = idLevel,
                                    LevelName = floorLevel?.Name,
                                    SlabId = idFloor,
                                    ShaftId = shaftId,
                                    WidthMm = ToMm(width),
                                    LengthMm = ToMm(length),
                                    ThicknessMm = floorThickness > Tol ? ToMm(floorThickness) : (double?)null,
                                    Action = "создан"
                                };
                                reportRows.Add(reportRow);
                                rowByCubeId[reportRow.Id] = reportRow;
                            }
                        }
                    }
                }

                // ===== 7. Regenerate =====
                doc.Regenerate();

                // ===== 8. Z-выравнивание =====
                foreach (var (cube, minZ, maxZ) in pendingAligns)
                    AlignZToRange(doc, cube, minZ, maxZ);
                doc.Regenerate();

                // ===== 8.5. Страховка =====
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
                        {
                            if (rowByCubeId.TryGetValue(id.Value, out var row))
                            {
                                row.Action = "удалён: не пересекает ВШ";
                                row.Note = "доля пересечения ниже порога страховки";
                            }

                            if (doc.GetElement(id) != null) doc.Delete(id);
                        }
                        newCubes.RemoveAll(i => badCubeIds.Contains(i.Cube.Id));
                        badCubeIdsCountForInfo = badCubeIds.Count;
                        doc.Regenerate();
                    }
                }

                // ===== 9. Пересечения со старыми кубиками =====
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

                    // Старые кубики, которые удаляем из-за пересечения с новыми — тоже в отчёт
                    foreach (var id in oldToDelete)
                    {
                        var oldElement = doc.GetElement(id);
                        if (oldElement != null)
                        {
                            var oldRow = CreateRowFromExistingCube(doc, oldElement,
                                "удалён старый: пересекается с новым");
                            if (oldRow != null) reportRows.Add(oldRow);
                            doc.Delete(id);
                        }
                    }

                    foreach (var id in newToDelete)
                    {
                        if (rowByCubeId.TryGetValue(id.Value, out var row))
                        {
                            row.Action = "удалён: пересекается со старым";
                            row.Note = "включена галочка «Не создавать новый, если попадает на старый»";
                        }

                        if (doc.GetElement(id) != null) doc.Delete(id);
                    }
                }

                tx.Commit();
            } // ← конец using (var tx = new Transaction(...))

            // ===== 10. Выделяем созданные кубики в проекте =====
            var createdCubeIds = new List<ElementId>();
            foreach (var info in newCubes)
            {
                if (info.Cube == null || !info.Cube.IsValidObject) continue;
                var id = info.Cube.Id;
                if (id == null || id == ElementId.InvalidElementId) continue;
                if (doc.GetElement(id) == null) continue; // мог быть удалён в п.9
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
            summary = $"Создано кубиков: {newCubes.Count}\n" +
                      $"Выделено в модели: {createdCubeIds.Count}\n" +
                      $"Отброшено на страховке (не пересекают ВШ): {badCubeIdsCountForInfo}";
            report = reportRows;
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

        /// <summary>
        /// Копия солида в другую систему координат (например, из связи в текущий документ).
        /// </summary>
        private static Solid TransformSolid(Solid solid, Transform transform)
        {
            if (solid == null) return null;
            if (transform == null || transform.IsIdentity) return solid;
            try { return SolidUtils.CreateTransformed(solid, transform); }
            catch { return null; }
        }

        /// <summary>
        /// Перекрытия, пересекающие ВШ. Если выбрана связь перекрытий — берём из неё,
        /// при этом геометрия приводится к координатам текущего документа.
        /// Возвращаемые MinZ/MaxZ и Solids — уже в координатах текущего документа.
        /// </summary>
        private static List<(Floor Floor,
                             List<(Solid solid, long OwnerId)> Solids,
                             double MinZ,
                             double MaxZ,
                             Level HostLevel)>
            GetFloorCandidates(Document hostDoc, Document floorLinkDoc, Transform floorToHost, Solid shaftSolidHost)
        {
            var result = new List<(Floor Floor,
                                   List<(Solid solid, long OwnerId)> Solids,
                                   double MinZ,
                                   double MaxZ,
                                   Level HostLevel)>();
            if (hostDoc == null || shaftSolidHost == null) return result;

            bool fromLink = floorLinkDoc != null && !ReferenceEquals(floorLinkDoc, hostDoc);
            Document floorDoc = fromLink ? floorLinkDoc : hostDoc;

            try
            {
                // Фильтр работает в координатах того документа, в котором ищем перекрытия
                Solid filterSolid = shaftSolidHost;
                if (fromLink)
                {
                    Transform toLink;
                    try { toLink = floorToHost.Inverse; }
                    catch { return result; }

                    filterSolid = TransformSolid(shaftSolidHost, toLink);
                    if (filterSolid == null) return result;
                }

                var floors = new FilteredElementCollector(floorDoc)
                    .OfClass(typeof(Floor))
                    .WherePasses(new ElementIntersectsSolidFilter(filterSolid))
                    .Cast<Floor>()
                    .ToList();

                foreach (var floor in floors)
                {
                    var solids = new List<(Solid solid, long OwnerId)>();

                    foreach (var s in GetAllSolids(floor))
                    {
                        var solid = fromLink ? TransformSolid(s.solid, floorToHost) : s.solid;
                        if (solid != null) solids.Add((solid, floor.Id.Value));
                    }

                    if (solids.Count == 0) continue;

                    // ФИКС (как в старой версии): Z-диапазон плиты берём по габариту ЭЛЕМЕНТА
                    // (Element.get_BoundingBox(null) — модельные координаты). Solid.GetBoundingBox()
                    // хранит границы в локальных координатах + трансформацию, из-за чего все
                    // кубики выравнивались по Z ≈ 0, то есть «падали» на первый этаж.
                    if (!TryGetFloorZRange(floor, fromLink, floorToHost, out double minZ, out double maxZ))
                    {
                        // Резерв: по солидам, но с учётом локальной трансформации их габаритов
                        minZ = double.MaxValue;
                        maxZ = double.MinValue;
                        foreach (var s in solids)
                        {
                            if (!TryGetSolidZRange(s.solid, fromLink ? floorToHost : null,
                                    out double solidMinZ, out double solidMaxZ))
                                continue;

                            minZ = Math.Min(minZ, solidMinZ);
                            maxZ = Math.Max(maxZ, solidMaxZ);
                        }
                    }

                    if (maxZ <= minZ) continue;

                    Level hostLevel = fromLink
                        ? FindHostLevelForLinkFloor(hostDoc, floorDoc, floorToHost, floor)
                        : hostDoc.GetElement(floor.LevelId) as Level;

                    result.Add((floor, solids, minZ, maxZ, hostLevel));
                }
            }
            catch
            {
                // «Грязный» солид/плита не должны ломать весь цикл
            }

            return result;
        }

        /// <summary>
        /// Z-диапазон перекрытия в координатах текущего документа.
        /// Для перекрытия из связи габарит элемента переводится из координат связи.
        /// </summary>
        private static bool TryGetFloorZRange(Floor floor, bool fromLink, Transform floorToHost,
            out double minZ, out double maxZ)
        {
            minZ = double.MaxValue;
            maxZ = double.MinValue;

            var bb = floor.get_BoundingBox(null);
            if (bb == null) return false;

            // Для связи поворачиваем весь габарит: Min/Max в координатах связи
            for (int i = 0; i < 8; i++)
            {
                var point = new XYZ(
                    (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                    (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                    (i & 4) == 0 ? bb.Min.Z : bb.Max.Z);

                if (fromLink && floorToHost != null)
                    point = floorToHost.OfPoint(point);

                minZ = Math.Min(minZ, point.Z);
                maxZ = Math.Max(maxZ, point.Z);
            }

            return maxZ > minZ;
        }

        /// <summary>
        /// Z-диапазон солида с учётом трансформации его габарита
        /// (Solid.GetBoundingBox() отдаёт границы в локальных координатах).
        /// </summary>
        private static bool TryGetSolidZRange(Solid solid, Transform extraTransform,
            out double minZ, out double maxZ)
        {
            minZ = double.MaxValue;
            maxZ = double.MinValue;
            if (solid == null) return false;

            var bb = solid.GetBoundingBox();
            if (bb == null) return false;

            for (int i = 0; i < 8; i++)
            {
                var point = new XYZ(
                    (i & 1) == 0 ? bb.Min.X : bb.Max.X,
                    (i & 2) == 0 ? bb.Min.Y : bb.Max.Y,
                    (i & 4) == 0 ? bb.Min.Z : bb.Max.Z);

                if (bb.Transform != null)
                    point = bb.Transform.OfPoint(point);

                if (extraTransform != null)
                    point = extraTransform.OfPoint(point);

                minZ = Math.Min(minZ, point.Z);
                maxZ = Math.Max(maxZ, point.Z);
            }

            return maxZ > minZ;
        }

        /// <summary>
        /// Уровень текущего проекта, соответствующий уровню перекрытия из связи.
        /// Нужен для создания level-based кубиков.
        /// </summary>
        private static Level FindHostLevelForLinkFloor(Document hostDoc, Document linkDoc, Transform floorToHost, Floor floor)
        {
            var linkLevel = linkDoc?.GetElement(floor.LevelId) as Level;
            if (linkLevel == null) return null;

            double hostZ = floorToHost.OfPoint(new XYZ(0, 0, linkLevel.Elevation)).Z;
            return FindNearestHostLevel(hostDoc, hostZ);
        }

        private static Level FindNearestHostLevel(Document doc, double elevation)
        {
            Level best = null;
            double bestDist = double.MaxValue;

            foreach (var level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
            {
                double d = Math.Abs(level.Elevation - elevation);
                if (d < bestDist) { bestDist = d; best = level; }
            }

            double tol = UnitUtils.ConvertToInternalUnits(20.0, UnitTypeId.Millimeters);
            return bestDist <= tol ? best : null;
        }

        /// <summary>
        /// Ближайший уровень проекта без ограничения по допуску — страховка для level-based
        /// семейств, когда перекрытие пришло из связи с другими отметками.
        /// </summary>
        private static Level FindNearestHostLevelAny(Document doc, double elevation)
        {
            Level best = null;
            double bestDist = double.MaxValue;

            foreach (var level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
            {
                double d = Math.Abs(level.Elevation - elevation);
                if (d < bestDist) { bestDist = d; best = level; }
            }

            return best;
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

        // ===================================================================
        //  Отчёт: id кубиков и что с ними сделано (+ выгрузка в CSV)
        // ===================================================================

        private static double ToMm(double internalLength)
            => UnitUtils.ConvertFromInternalUnits(internalLength, UnitTypeId.Millimeters);

        private static double? GetParamMm(Element element, string paramName)
        {
            var p = element?.LookupParameter(paramName);
            if (p == null || p.StorageType != StorageType.Double) return null;
            try { return ToMm(p.AsDouble()); }
            catch { return null; }
        }

        /// <summary>Строка отчёта для уже существующего (старого) кубика, который удаляем.</summary>
        private static CubeReportRow CreateRowFromExistingCube(Document doc, Element element, string action)
        {
            if (element == null) return null;

            ElementId levelId = element.LevelId;
            if (levelId == null || levelId == ElementId.InvalidElementId) levelId = null;

            var row = new CubeReportRow
            {
                Id = element.Id.Value,
                LevelId = levelId != null ? levelId.Value : 0,
                LevelName = levelId != null ? (doc.GetElement(levelId) as Level)?.Name : null,
                WidthMm = GetParamMm(element, "Ширина"),
                LengthMm = GetParamMm(element, "Длина"),
                ThicknessMm = GetParamMm(element, "Толщина плиты"),
                Action = action
            };
            return row;
        }

        /// <summary>Итоговое окно: сводка + команда «Сохранить отчёт в CSV…».</summary>
        internal static void ShowReportDialog(string summary, List<CubeReportRow> report)
        {
            var td = new TaskDialog("Кубики перекрытий — готово");
            td.MainInstruction = summary;

            if (report == null || report.Count == 0)
            {
                td.MainContent = "Кубики не создавались.";
            }
            else
            {
                var preview = new StringBuilder();
                preview.AppendLine("Id кубиков и что с ними сделано:");
                foreach (CubeReportRow row in report.Take(12))
                {
                    preview.Append($"ID {row.Id}: {row.Action}");
                    if (!string.IsNullOrEmpty(row.Note)) preview.Append(" (").Append(row.Note).Append(')');
                    preview.AppendLine();
                }
                if (report.Count > 12)
                    preview.AppendLine($"… ещё {report.Count - 12}. Полный список — в CSV.");

                td.MainContent = preview.ToString();

                td.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
                    "Сохранить отчёт в CSV…",
                    $"{report.Count} строк: Id, уровень, плита, шахта, размеры, действие");
            }

            td.CommonButtons = TaskDialogCommonButtons.Close;
            TaskDialogResult result = td.Show();

            if (result == TaskDialogResult.CommandLink1)
                SaveReportCsv(report);
        }

        /// <summary>CSV: разделитель «;» и UTF-8 с BOM — Excel покажет колонки и кириллицу.</summary>
        private static void SaveReportCsv(IList<CubeReportRow> report)
        {
            if (report == null || report.Count == 0) return;

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV для Excel (*.csv)|*.csv|Все файлы (*.*)|*.*",
                FileName = "cubes_created_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv",
                Title = "Сохранить отчёт по кубикам"
            };

            if (dlg.ShowDialog() != true) return;

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(";", new[]
                {
                    "Id", "Уровень", "Id уровня", "Id плиты", "Id шахты",
                    "Ширина, мм", "Длина, мм", "Толщина плиты, мм",
                    "Действие", "Примечание"
                }));

                foreach (CubeReportRow row in report)
                {
                    sb.AppendLine(string.Join(";", new[]
                    {
                        row.Id.ToString(CultureInfo.InvariantCulture),
                        CsvText(row.LevelName),
                        row.LevelId == 0 ? string.Empty : row.LevelId.ToString(CultureInfo.InvariantCulture),
                        row.SlabId == 0 ? string.Empty : row.SlabId.ToString(CultureInfo.InvariantCulture),
                        row.ShaftId == 0 ? string.Empty : row.ShaftId.ToString(CultureInfo.InvariantCulture),
                        NumOrEmpty(row.WidthMm), NumOrEmpty(row.LengthMm), NumOrEmpty(row.ThicknessMm),
                        CsvText(row.Action), CsvText(row.Note)
                    }));
                }

                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                TaskDialog.Show("Экспорт CSV", "Сохранено:\n" + dlg.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                TaskDialog.Show("Экспорт CSV", "Не удалось сохранить файл:\n" + ex.Message);
            }
        }

        private static string CsvText(string value)
            => "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

        private static string NumOrEmpty(double? value)
            => value.HasValue ? value.Value.ToString("0.###", CultureInfo.CurrentCulture) : string.Empty;
    }

    /// <summary>Одна строка отчёта по кубику: что с ним сделано.</summary>
    internal sealed class CubeReportRow
    {
        public long Id;
        public long LevelId;
        public string LevelName;
        public long SlabId;
        public long ShaftId;
        public double? WidthMm;
        public double? LengthMm;
        public double? ThicknessMm;
        public string Action;
        public string Note;
    }

    /// <summary>
    /// Работа с выбранными связями (RevitLinkInstance) как источниками данных:
    /// поиск связи по id, поиск вентшахт по префиксу семейства.
    /// </summary>
    internal static class CubeLinkSources
    {
        /// <summary>
        /// Возвращает связь по UniqueId или null, если связь не выбрана/не найдена.
        /// </summary>
        public static RevitLinkInstance GetLinkInstance(Document doc, string linkUniqueId)
        {
            if (doc == null || string.IsNullOrWhiteSpace(linkUniqueId)) return null;
            try { return doc.GetElement(linkUniqueId) as RevitLinkInstance; }
            catch { return null; }
        }

        /// <summary>
        /// Является ли элемент вентшахтой: категория OST_VerticalCirculation
        /// и имя семейства начинается с заданного префикса.
        /// </summary>
        public static bool IsShaftElement(Document doc, Element element, string familyPrefix)
        {
            if (doc == null || element == null) return false;
            if (string.IsNullOrWhiteSpace(familyPrefix)) return false;

            try
            {
                if (element.Category?.Id.Value != (long)BuiltInCategory.OST_VerticalCirculation)
                    return false;

                var symbol = doc.GetElement(element.GetTypeId()) as FamilySymbol;
                return symbol != null &&
                       symbol.Family.Name.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Id всех вентшахт документа с заданным префиксом семейства.
        /// </summary>
        public static List<ElementId> FindShaftIds(Document doc, string familyPrefix)
        {
            if (doc == null || string.IsNullOrWhiteSpace(familyPrefix))
                return new List<ElementId>();

            return new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .Where(e => IsShaftElement(doc, e, familyPrefix))
                .Select(e => e.Id)
                .ToList();
        }
    }

    // ===================================================================
    //  Немодальное окно настроек + запуск операций через ExternalEvent
    // ===================================================================
    internal sealed class CubeCreationSession
    {
        private static readonly List<CubeCreationSession> Sessions = new List<CubeCreationSession>();

        public Document Document { get; }
        public UIApplication UiApp { get; }
        public CubeCreationHandler Handler { get; private set; }
        public ExternalEvent ExternalEvent { get; private set; }
        public CubeCreationSettingsWindow Window { get; private set; }

        private CubeCreationSession(UIApplication app, Document doc)
        {
            UiApp = app;
            Document = doc;
        }

        public static CubeCreationSession Get(UIApplication app, Document doc)
        {
            // Убираем сессии закрытых документов вместе с их ExternalEvent
            foreach (var dead in Sessions
                         .Where(s => s.Document == null || !s.Document.IsValidObject)
                         .ToList())
            {
                Sessions.Remove(dead);
                dead.Release();
            }

            var session = Sessions.FirstOrDefault(s => s.Document.Equals(doc));
            if (session == null)
            {
                session = new CubeCreationSession(app, doc);
                Sessions.Add(session);
            }
            return session;
        }

        public void OpenWindow(IntPtr owner)
        {
            if (Window != null)
            {
                if (Window.WindowState == WindowState.Minimized)
                    Window.WindowState = WindowState.Normal;
                Window.Activate();
                return;
            }

            // ExternalEvent живёт столько же, сколько сессия документа:
            // окно можно закрывать и открывать повторно, обработка остаётся доступной.
            if (Handler == null)
            {
                Handler = new CubeCreationHandler(this);
                ExternalEvent = ExternalEvent.Create(Handler);
            }

            var window = new CubeCreationSettingsWindow(UiApp?.ActiveUIDocument, this);
            Window = window;
            window.ContinueRequested += RunCreateCubes;
            window.Closed += (s, e) =>
            {
                if (ReferenceEquals(Window, window)) Window = null;
            };
            new WindowInteropHelper(window).Owner = owner;
            window.Show();
        }

        /// <summary>
        /// Выполнить операцию в контексте Revit API (окно немодальное).
        /// completed вызывается в UI-потоке после завершения работы.
        /// </summary>
        public void Run(Action<UIDocument> work, Action<Exception> completed)
        {
            if (Handler == null || ExternalEvent == null)
            {
                completed?.Invoke(new InvalidOperationException("Окно не активно. Повторите команду."));
                return;
            }

            // Пока не выполнена предыдущая операция, новую не ставим:
            // Revit выполнит только одну из них.
            if (Handler.PendingWork != null) return;

            Handler.PendingWork = work;
            Handler.PendingCompleted = completed;

            try
            {
                ExternalEventRequest status = ExternalEvent.Raise();
                if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending)
                    return;
            }
            catch
            {
                // ниже — общая очистка
            }

            Handler.PendingWork = null;
            Handler.PendingCompleted = null;
            completed?.Invoke(new InvalidOperationException("Revit занят. Повторите действие."));
        }

        /// <summary>Кнопка «Продолжить»: ставим задачу и будим Revit.</summary>
        private void RunCreateCubes()
        {
            string info = null;
            string message = string.Empty;
            List<CubeReportRow> report = null;
            Result result = Result.Cancelled;

            Run(
                uidoc => result = CreateCubesAtIntersections.CreateCubes(uidoc, ref message, out info, out report),
                error =>
                {
                    if (error != null)
                    {
                        TaskDialog.Show("Кубики перекрытий", "Ошибка: " + error.Message);
                        return;
                    }

                    if (result == Result.Succeeded)
                    {
                        CreateCubesAtIntersections.ShowReportDialog(info ?? "Готово", report);
                    }
                    else if (!string.IsNullOrWhiteSpace(message))
                    {
                        TaskDialog.Show("Кубики перекрытий", message);
                    }
                });
        }

        private void Release()
        {
            try { if (Window != null) Window.Close(); }
            catch { }
            Window = null;

            try { if (ExternalEvent != null) ExternalEvent.Dispose(); }
            catch { }
            ExternalEvent = null;
            Handler = null;
        }
    }

    internal sealed class CubeCreationHandler : IExternalEventHandler
    {
        private readonly CubeCreationSession _session;

        public Action<UIDocument> PendingWork;
        public Action<Exception> PendingCompleted;

        public CubeCreationHandler(CubeCreationSession session)
        {
            _session = session;
        }

        public void Execute(UIApplication app)
        {
            var work = PendingWork;
            var completed = PendingCompleted;
            PendingWork = null;
            PendingCompleted = null;

            if (work == null) return;

            Exception error = null;
            try
            {
                UIDocument uidoc = app == null ? null : app.ActiveUIDocument;
                if (uidoc == null
                    || _session.Document == null
                    || !_session.Document.IsValidObject
                    || !_session.Document.Equals(uidoc.Document))
                {
                    throw new InvalidOperationException(
                        "Активна другая модель. Активируйте проект, из которого открыто окно, и повторите действие.");
                }

                work(uidoc);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                error = ex;
            }

            // Обработчик завершения выполняется в UI-потоке. Он не должен
            // выбрасывать исключение наружу из ExternalEvent.
            try
            {
                completed?.Invoke(error);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        public string GetName() => "Создание кубиков по пересечениям ВШ и перекрытий";
    }
}
