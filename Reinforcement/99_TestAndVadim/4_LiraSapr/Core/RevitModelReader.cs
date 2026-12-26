using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Reinforcement;

namespace LiraSapr.Core
{
    /// <summary>
    /// Чтение модели Revit так, как это делает модуль армирования архитектурных стен
    /// (13_Configuration_AR\2_Architecture\3_CalcAllWalls: CalcWalls.GetWalls / ReadWall / ReadDoorAndWindow / LevelSlabOutline):
    ///   * стены — ось + толщина + тип (кирпич / газобетон / монолит / утеплитель …);
    ///   * проёмы — через Wall.FindInserts, положение вдоль оси стены;
    ///   * перекрытия — верхние грани, наружные контуры и отверстия;
    ///   * колонны, балки, сваи — по габариту/точке.
    /// Вся геометрия переводится в плоские координаты плана в мм.
    /// </summary>
    public static class RevitModelReader
    {
        public static SaprModel Read(Document doc, SaprSettings settings, Action<string> log)
        {
            return Read(doc, settings, log, new SlabWallSource(), new SlabWallSource(), null);
        }

        internal static SaprModel Read(Document doc, SaprSettings settings, Action<string> log,
            SlabWallSource architecture, SlabWallSource piles, Level pileTarget)
        {
            if (log == null) log = delegate { };
            if (doc == null) throw new ArgumentNullException("doc");
            if (settings == null) settings = new SaprSettings();

            var model = new SaprModel { DocumentTitle = doc.Title };
            var levels = new Dictionary<long, SaprLevelData>();

            int wallCount = 0, skippedCurtain = 0, noCurve = 0, doorCount = 0, windowCount = 0,
                openingCount = 0, slabCount = 0, columnCount = 0, beamCount = 0, pileCount = 0;

            // ------------------------------- стены -------------------------------
            var hostLevels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(x => x.ProjectElevation).ToList();
            var unmatched = new Dictionary<long, SaprLevelData>();
            var mapping = new Dictionary<long, SaprLevelData>();
            var arTransform = Transform.Identity;
            Document ar = architecture == null ? null : architecture.Resolve(doc, out arTransform);
            ReadWalls(doc, Transform.Identity, false);
            if (architecture?.LinkUid != null) ReadWalls(ar, arTransform, true);

            SaprLevelData LinkedLevel(Level level, Transform transform)
            {
                if (mapping.TryGetValue(level.Id.Value, out var mapped)) return mapped;
                double z = transform.OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z;
                var nearest = hostLevels.OrderBy(x => Math.Abs(x.ProjectElevation - z)).FirstOrDefault();
                if (nearest != null && Mm(Math.Abs(nearest.ProjectElevation - z)) <= 200)
                {
                    mapped = GetLevel(levels, nearest);
                    log($"АР «{level.Name}» → {nearest.Name}, разница {Mm(z - nearest.ProjectElevation):0} мм");
                }
                else
                {
                    mapped = new SaprLevelData { LevelId = -level.Id.Value, LevelName = level.Name, ElevationM = Meters(z) };
                    unmatched[level.Id.Value] = mapped;
                    log($"Проверьте АР «{level.Name}» на {mapped.ElevationM:0.000} м. Нет уровня КР в пределах 200 мм, создана отдельная рамка.");
                }
                mapping[level.Id.Value] = mapped;
                return mapped;
            }

            void ReadWalls(Document source, Transform transform, bool linked)
            {
                var walls = CollectOfClass<Wall>(source, linked ? null : settings, BuiltInCategory.OST_Walls);
                foreach (var wall in walls)
                {
                    var wallType = wall.WallType;
                    if (wallType == null || wallType.Kind == WallKind.Stacked) continue;
                    if (wallType.Kind == WallKind.Curtain && !settings.IncludeCurtainWalls)
                    {
                        skippedCurtain++;
                        continue;
                    }
                    double width = GetWallThicknessMm(wall, wallType);
                    string name = wallType.Name;
                    var kind = CalcWalls.ClassifyWallName(name);
                    string layer = SaprLayers.ResolveWallLayer(name, width, IsExteriorWall(wall, wallType), settings, out _);
                    if (kind == EWallTypes.AR_Otdelca || kind == EWallTypes.AR_Vitrage ||
                        name.IndexOf("штукатур", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    bool bearing = wall.StructuralUsage != StructuralWallUsage.NonBearing ||
                        layer == SaprLayers.Bearing || kind == EWallTypes.KR_Reinforcement;
                    // КР только из основного проекта. АР только из одного выбранного экземпляра.
                    if (bearing ? linked : architecture == null || linked != (architecture.LinkUid != null)) continue;
                    if (bearing) layer = SaprLayers.Bearing;

                    var level = ResolveBaseLevel(source, wall);
                    var path = BuildWallPath(wall, source, out double height);
                    if (level == null || path == null || path.Count < 2 || width <= 0)
                    {
                        noCurve++;
                        continue;
                    }
                    var data = linked ? LinkedLevel(level, transform) : GetLevel(levels, level);
                    int first = data.Elements.Count;
                    data.MaxWallHeightMm = Math.Max(data.MaxWallHeightMm, height);
                    var element = new SaprElement
                    {
                        Kind = SaprKind.Wall, Layer = layer, SourceName = name,
                        SourceId = wall.Id.Value, ThicknessMm = width
                    };
                    if (bearing)
                    {
                        double extend = settings.ExtendWallEnds ? width * 0.5 : 0;
                        for (int i = 1; i < path.Count; i++)
                            element.AddPolyline(Geo2.RectFromAxis(path.Points[i - 1], path.Points[i], width,
                                i == 1 ? extend : 0, i == path.Count - 1 ? extend : 0));
                    }
                    else element.AddPolyline(new Poly2(path.Points, false));
                    if (element.Polylines.Count == 0) continue;
                    data.Elements.Add(element);
                    wallCount++;
                    if (settings.IncludeWindowsDoors)
                        ReadInserts(source, wall, path, width, data, ref doorCount, ref windowCount, ref openingCount);
                    // Проемы сначала проецируются на ось в координатах документа-источника.
                    if (!linked) continue;
                    for (int k = first; k < data.Elements.Count; k++)
                    foreach (var poly in data.Elements[k].Polylines)
                    for (int j = 0; j < poly.Points.Count; j++)
                    {
                        var p = poly.Points[j];
                        XYZ host = transform.OfPoint(new XYZ(p.X / 304.8, p.Y / 304.8, level.ProjectElevation));
                        poly.Points[j] = new Pt2(Mm(host.X), Mm(host.Y));
                    }
                }
            }

            // ------------------------------- перекрытия -------------------------------
            if (settings.IncludeSlabs)
            {
                var floors = CollectOfClass<Floor>(doc, settings, BuiltInCategory.OST_Floors)
                    .Concat(CollectOfClass<Floor>(doc, settings, BuiltInCategory.OST_StructuralFoundation));
                foreach (Floor floor in floors)
                {
                    if (floor == null) continue;
                    Level level = ResolveElementLevel(doc, floor);
                    if (level == null) continue;
                    SaprLevelData levelData = GetLevel(levels, level);

                    string name = floor.Name.ToLowerInvariant();
                    string layer = floor.Category.BuiltInCategory == BuiltInCategory.OST_StructuralFoundation ||
                        name.Contains("ростверк") || name.Contains("фундамент") ? SaprLayers.Raft :
                        name.Contains("балкон") || name.Contains("лоджи") ? SaprLayers.Balcony :
                        name.Contains("лестнич") && name.Contains("площад") ? SaprLayers.StairsLanding :
                        name.Contains("лестнич") ? SaprLayers.Stairs : SaprLayers.SlabContour;
                    var holes = new List<Poly2>();
                    var outer = GetTopFaceContours(floor, holes).ToList();
                    if (outer.Count == 0) log("Пропущена плита без верхнего контура, ID " + floor.Id.Value);
                    foreach (Poly2 contour in outer.Concat(holes))
                    {
                        var slab = new SaprElement
                        {
                            Kind = holes.Contains(contour) ? SaprKind.Opening : SaprKind.Slab,
                            Layer = holes.Contains(contour) ? SaprLayers.Opening : layer,
                            SourceName = floor.Name,
                            SourceId = floor.Id.Value
                        };
                        slab.AddPolyline(contour);
                        if (slab.Polylines.Count == 0) continue;
                        levelData.Elements.Add(slab);
                        if (slab.Kind == SaprKind.Opening) openingCount++; else slabCount++;
                    }
                }
            }

            // ------------------------------- колонны -------------------------------
            if (settings.IncludeColumns)
            {
                foreach (BuiltInCategory category in new[] { BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns })
                {
                    var columns = CollectOfClass<FamilyInstance>(doc, settings, category);
                    foreach (FamilyInstance column in columns)
                    {
                        Level level = ResolveElementLevel(doc, column);
                        if (level == null) continue;
                        var levelData = GetLevel(levels, level);
                        BoundingBoxXYZ box = SafeBox(column);
                        if (box == null) continue;
                        Poly2 rect = Geo2.RectFromBox(Mm(box.Min.X), Mm(box.Min.Y), Mm(box.Max.X), Mm(box.Max.Y));
                        var element = new SaprElement
                        {
                            Kind = SaprKind.Column,
                            Layer = SaprLayers.Column,
                            SourceName = column.Name,
                            SourceId = column.Id.Value
                        };
                        element.AddPolyline(rect);
                        if (element.Polylines.Count == 0) continue;
                        levelData.Elements.Add(element);
                        columnCount++;
                    }
                }
            }

            // ------------------------------- балки -------------------------------
            if (settings.IncludeBeams)
            {
                var beams = CollectOfClass<FamilyInstance>(doc, settings, BuiltInCategory.OST_StructuralFraming);
                foreach (FamilyInstance beam in beams)
                {
                    Level level = ResolveElementLevel(doc, beam);
                    var axis = (beam.Location as LocationCurve)?.Curve;
                    if (level == null || axis == null) continue;
                    var levelData = GetLevel(levels, level);
                    var line = new Poly2(axis.Tessellate().Select(p => new Pt2(Mm(p.X), Mm(p.Y))), false);
                    var element = new SaprElement
                    {
                        Kind = SaprKind.Beam,
                        Layer = SaprLayers.Beams,
                        SourceName = beam.Name,
                        SourceId = beam.Id.Value
                    };
                    element.AddPolyline(line);
                    if (element.Polylines.Count == 0) continue;
                    levelData.Elements.Add(element);
                    beamCount++;
                }
            }

            // ------------------------------- сваи -------------------------------
            if (settings.IncludePiles && piles != null)
            {
                var source = piles.Resolve(doc, out var transform);
                var rafts = hostLevels.Where(x => levels.TryGetValue(x.Id.Value, out var d) &&
                    d.Elements.Any(e => e.Layer == SaprLayers.Raft)).ToList();
                foreach (var pile in CollectOfClass<FamilyInstance>(source, null, BuiltInCategory.OST_StructuralFoundation))
                {
                    if (!IsPile(pile)) continue;
                    var box = SafeBox(pile);
                    XYZ pos = (pile.Location as LocationPoint)?.Point;
                    if (pos == null && box != null) pos = (box.Min + box.Max) * 0.5;
                    if (pos == null) { log("Нет координат сваи ID " + pile.Id.Value); continue; }
                    var point = transform.OfPoint(new XYZ(pos.X, pos.Y, box?.Max.Z ?? pos.Z));
                    var target = pileTarget ?? (rafts.Count == 0 ? hostLevels : rafts)
                        .OrderBy(x => Math.Abs(x.ProjectElevation - point.Z)).FirstOrDefault();
                    if (target == null) throw new InvalidOperationException("Нет уровня КР для размещения свай.");
                    var data = GetLevel(levels, target);
                    data.Elements.Add(new SaprElement
                    {
                        Kind = SaprKind.Pile, Layer = SaprLayers.Piles,
                        SourceName = pile.Name, SourceId = pile.Id.Value,
                        Points = { new Pt2(Mm(point.X), Mm(point.Y)) }
                    });
                    pileCount++;
                }
                if (pileCount == 0) log("В выбранном источнике не распознаны сваи категории «Фундаменты».");
                foreach (var data in levels.Values.Where(x => x.CountOfKind(SaprKind.Pile) > 0))
                    log($"Сваи → {data.LevelName}: {data.CountOfKind(SaprKind.Pile)} шт.");
            }

            model.Levels = levels.Values.Concat(unmatched.Values).OrderBy(l => l.ElevationM).ToList();
            model.RecalcBounds();

            log(string.Format(
                "Прочитано: стен {0}, окон {1}, дверей {2}, отверстий {3}, плит {4}, колонн {5}, балок {6}, свай {7}",
                wallCount, windowCount, doorCount, openingCount, slabCount, columnCount, beamCount, pileCount));
            if (pileTarget == null && pileCount > 0) log("Проверьте автоматическую привязку свай по отметке верха.");
            if (skippedCurtain > 0) log("Пропущено витражей/витрин (WallKind.Curtain): " + skippedCurtain);
            if (noCurve > 0) log("Пропущено стен без уровня, ширины или оси: " + noCurve);
            if (model.Levels.Count == 0) log("ВНИМАНИЕ: не найдено ни одного уровня с геометрией.");
            else log(string.Format("Уровней с геометрией: {0}, габарит плана: {1:0} x {2:0} мм",
                model.Levels.Count, model.WidthMm, model.HeightMm));

            return model;
        }

        // ==========================================================================
        //  Проёмы
        // ==========================================================================

        private static void ReadInserts(Document doc, Wall wall, Path2 path, double thicknessMm,
            SaprLevelData levelData, ref int doorCount, ref int windowCount, ref int openingCount)
        {
            IList<ElementId> insertIds;
            try { insertIds = wall.FindInserts(true, true, true, true); }
            catch { return; }

            foreach (ElementId insertId in insertIds)
            {
                Element insert;
                try { insert = doc.GetElement(insertId); }
                catch { continue; }
                if (insert == null || insert.Category == null) continue;

                SaprKind kind;
                string layer;
                BuiltInCategory insertCategory;
                try { insertCategory = insert.Category.BuiltInCategory; }
                catch { continue; }

                switch (insertCategory)
                {
                    case BuiltInCategory.OST_Doors:
                        kind = SaprKind.Door; layer = SaprLayers.Door; break;
                    case BuiltInCategory.OST_Windows:
                        kind = SaprKind.Window; layer = SaprLayers.Window; break;
                    case BuiltInCategory.OST_ShaftOpening:
                        kind = SaprKind.Opening; layer = SaprLayers.Opening; break;
                    default:
                        continue;
                }

                double from, to;
                if (!TryGetInsertSpan(insert, path, out from, out to)) continue;
                if (to - from < 10.0) continue;

                var element = new SaprElement
                {
                    Kind = kind,
                    Layer = layer,
                    SourceName = insert is FamilyInstance fi ? fi.Symbol.FamilyName + " / " + insert.Name : insert.Name,
                    SourceId = insert.Id.Value,
                    ThicknessMm = thicknessMm
                };

                foreach (var segment in path.Segments(from, to))
                    element.AddPolyline(kind == SaprKind.Opening
                        ? Geo2.RectFromAxis(segment.Item1, segment.Item2, thicknessMm)
                        : new Poly2(new[] { segment.Item1, segment.Item2 }, false));

                if (element.Polylines.Count == 0) continue;
                levelData.Elements.Add(element);

                if (kind == SaprKind.Door) doorCount++;
                else if (kind == SaprKind.Window) windowCount++;
                else openingCount++;
            }
        }

        /// <summary>Положение проёма вдоль оси стены (мм от начала оси).</summary>
        private static bool TryGetInsertSpan(Element insert, Path2 path, out double from, out double to)
        {
            from = 0; to = 0;

            double widthMm = ReadWidthMm(insert);
            LocationPoint locationPoint = insert.Location as LocationPoint;
            if (locationPoint != null && widthMm > 1.0)
            {
                double along, offset;
                if (!path.Project(new Pt2(Mm(locationPoint.Point.X), Mm(locationPoint.Point.Y)), out along, out offset))
                    return false;

                from = along - widthMm * 0.5;
                to = along + widthMm * 0.5;
                return true;
            }

            BoundingBoxXYZ box = SafeBox(insert);
            if (box == null) return false;

            var corners = new[]
            {
                new Pt2(Mm(box.Min.X), Mm(box.Min.Y)),
                new Pt2(Mm(box.Max.X), Mm(box.Min.Y)),
                new Pt2(Mm(box.Max.X), Mm(box.Max.Y)),
                new Pt2(Mm(box.Min.X), Mm(box.Max.Y))
            };

            double min = double.MaxValue;
            double max = double.MinValue;
            int hits = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                double along, offset;
                if (!path.Project(corners[i], out along, out offset)) continue;
                if (along < min) min = along;
                if (along > max) max = along;
                hits++;
            }
            if (hits == 0 || max <= min) return false;

            from = min;
            to = max;
            return true;
        }

        private static double ReadWidthMm(Element insert)
        {
            try
            {
                Parameter width = insert.get_Parameter(BuiltInParameter.DOOR_WIDTH)
                                  ?? insert.get_Parameter(BuiltInParameter.WINDOW_WIDTH)
                                  ?? (insert as FamilyInstance)?.Symbol?.get_Parameter(BuiltInParameter.FAMILY_WIDTH_PARAM);
                if (width != null && width.HasValue && width.StorageType == StorageType.Double)
                    return Mm(width.AsDouble());
            }
            catch
            {
                // ignore
            }
            return 0.0;
        }

        // ==========================================================================
        //  Перекрытия
        // ==========================================================================

        private static IEnumerable<Poly2> GetTopFaceContours(Floor floor, List<Poly2> holes)
        {
            var result = new List<Poly2>();
            IList<Reference> topFaces;
            try { topFaces = HostObjectUtils.GetTopFaces(floor); }
            catch { return result; }

            foreach (Reference reference in topFaces)
            {
                Face face = null;
                try { face = floor.GetGeometryObjectFromReference(reference) as Face; }
                catch { }
                if (face == null) continue;

                var loops = new List<Poly2>();
                Poly2 best = null;
                double bestArea = 0.0;
                try
                {
                    foreach (CurveLoop loop in face.GetEdgesAsCurveLoops())
                    {
                        var points = new List<Pt2>();
                        foreach (Curve edge in loop)
                        {
                            IList<XYZ> tessellated = edge.Tessellate();
                            for (int i = 0; i < tessellated.Count; i++)
                            {
                                if (i == 0 && points.Count > 0) continue; // не дублируем стык сегментов
                                points.Add(new Pt2(Mm(tessellated[i].X), Mm(tessellated[i].Y)));
                            }
                        }

                        var candidate = new Poly2(points, true).RemoveDuplicates();
                        if (!candidate.IsValid) continue;
                        double area = Math.Abs(Geo2.Area(candidate.Points));
                        if (area > 1) loops.Add(candidate);
                        if (area > bestArea)
                        {
                            bestArea = area;
                            best = candidate;
                        }
                    }
                }
                catch
                {
                    // ignore
                }

                if (best == null || bestArea <= 1.0) continue;
                result.Add(best);
                holes.AddRange(loops.Where(x => x != best));
            }
            return result;
        }

        // ==========================================================================
        //  Вспомогательное
        // ==========================================================================

        private static List<T> CollectOfClass<T>(Document doc, SaprSettings settings, BuiltInCategory category) where T : Element
        {
            using (var collector = settings != null && settings.OnlyActiveView && doc.ActiveView != null && CanCollectFromView(doc.ActiveView)
                ? new FilteredElementCollector(doc, doc.ActiveView.Id) : new FilteredElementCollector(doc))
                return collector.OfCategory(category).WhereElementIsNotElementType().OfClass(typeof(T)).Cast<T>()
                    .Where(e => e.DemolishedPhaseId == ElementId.InvalidElementId &&
                        (e.DesignOption == null || e.DesignOption.IsPrimary)).ToList();
        }

        private static bool CanCollectFromView(View view)
        {
            switch (view.ViewType)
            {
                case ViewType.DrawingSheet:
                case ViewType.Legend:
                case ViewType.Schedule:
                case ViewType.ColumnSchedule:
                case ViewType.PanelSchedule:
                    return false;
                default:
                    return true;
            }
        }

        private static SaprLevelData GetLevel(Dictionary<long, SaprLevelData> levels, Level level)
        {
            SaprLevelData data;
            long key = level.Id.Value;
            if (!levels.TryGetValue(key, out data))
            {
                data = new SaprLevelData
                {
                    LevelId = key,
                    LevelName = level.Name,
                    ElevationM = Meters(level.ProjectElevation)
                };
                levels[key] = data;
            }
            return data;
        }

        private static Level ResolveBaseLevel(Document doc, Wall wall)
        {
            try
            {
                ElementId levelId = wall.LevelId;
                if (levelId != null && levelId != ElementId.InvalidElementId)
                {
                    Level level = doc.GetElement(levelId) as Level;
                    if (level != null) return level;
                }

                Parameter baseConstraint = wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT);
                if (baseConstraint != null)
                {
                    ElementId id = baseConstraint.AsElementId();
                    if (id != null && id != ElementId.InvalidElementId) return doc.GetElement(id) as Level;
                }
            }
            catch
            {
                // ignore
            }
            return null;
        }

        private static Level ResolveElementLevel(Document doc, Element element)
        {
            try
            {
                ElementId levelId = element.LevelId;
                if (levelId == null || levelId == ElementId.InvalidElementId)
                    levelId = element.get_Parameter(BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM)?.AsElementId()
                        ?? element.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_PARAM)?.AsElementId();
                if (levelId != null && levelId != ElementId.InvalidElementId)
                {
                    Level level = doc.GetElement(levelId) as Level;
                    if (level != null) return level;
                }
            }
            catch
            {
                // ignore
            }
            return null;
        }

        private static Path2 BuildWallPath(Wall wall, Document doc, out double heightMm)
        {
            heightMm = GetWallHeightMm(wall, doc);
            try
            {
                LocationCurve locationCurve = wall.Location as LocationCurve;
                if (locationCurve == null || locationCurve.Curve == null) return null;

                IList<XYZ> tessellated = locationCurve.Curve.Tessellate();
                if (tessellated == null || tessellated.Count < 2) return null;

                var points = new List<Pt2>(tessellated.Count);
                for (int i = 0; i < tessellated.Count; i++)
                    points.Add(new Pt2(Mm(tessellated[i].X), Mm(tessellated[i].Y)));

                return new Path2(points);
            }
            catch
            {
                return null;
            }
        }

        private static double GetWallHeightMm(Wall wall, Document doc)
        {
            try
            {
                Parameter topLevelParam = wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE);
                ElementId topLevelId = topLevelParam != null ? topLevelParam.AsElementId() : ElementId.InvalidElementId;
                if (topLevelId != null && topLevelId != ElementId.InvalidElementId)
                {
                    Level baseLevel = doc.GetElement(wall.LevelId) as Level;
                    Level topLevel = doc.GetElement(topLevelId) as Level;
                    if (baseLevel != null && topLevel != null)
                    {
                        double baseOffset = ParamDouble(wall, BuiltInParameter.WALL_BASE_OFFSET);
                        double topOffset = ParamDouble(wall, BuiltInParameter.WALL_TOP_OFFSET);
                        double heightFt = (topLevel.Elevation + topOffset) - (baseLevel.Elevation + baseOffset);
                        if (heightFt > 1e-6) return Mm(heightFt);
                    }
                }

                double unconnected = ParamDouble(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM);
                if (unconnected > 1e-6) return Mm(unconnected);

                BoundingBoxXYZ box = SafeBox(wall);
                if (box != null) return Mm(box.Max.Z - box.Min.Z);
            }
            catch
            {
                // ignore
            }
            return 0.0;
        }

        private static double GetWallThicknessMm(Wall wall, WallType wallType)
        {
            try
            {
                if (wall != null && wall.Width > 1e-6) return Mm(wall.Width);
            }
            catch
            {
                // ignore
            }

            try
            {
                if (wallType != null)
                {
                    CompoundStructure structure = wallType.GetCompoundStructure();
                    if (structure != null) return Mm(structure.GetWidth());
                }
            }
            catch
            {
                // ignore
            }
            return 0.0;
        }

        private static bool IsExteriorWall(Wall wall, WallType wallType)
        {
            try
            {
                if (wallType != null && wallType.Function == WallFunction.Exterior) return true;
            }
            catch
            {
                // ignore
            }

            string name = ((wallType != null ? wallType.Name : (wall != null ? wall.Name : string.Empty)) ?? string.Empty)
                .ToLowerInvariant();
            if (name.Length == 0) return false;

            return name.Contains("наруж") || name.Contains("фасад") || name.Contains("ext");
        }

        private static bool IsPile(FamilyInstance instance)
        {
            if (instance == null) return false;
            string name = (instance.Name ?? string.Empty).ToLowerInvariant();
            string family = string.Empty;
            try { family = (instance.Symbol != null && instance.Symbol.Family != null) ? instance.Symbol.Family.Name.ToLowerInvariant() : string.Empty; }
            catch { }
            string text = family + " " + name;
            return text.Contains("свая") || text.Contains("сваи") || text.Contains("свай") ||
                text.Contains("буронабив") || text.Contains("pile");
        }

        private static BoundingBoxXYZ SafeBox(Element element)
        {
            try { return element != null ? element.get_BoundingBox(null) : null; }
            catch { return null; }
        }

        private static double ParamDouble(Element element, BuiltInParameter parameter)
        {
            try
            {
                Parameter p = element.get_Parameter(parameter);
                if (p != null && p.HasValue && p.StorageType == StorageType.Double) return p.AsDouble();
            }
            catch
            {
                // ignore
            }
            return 0.0;
        }

        private static double Mm(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        }

        private static double Meters(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
        }
    }
}
