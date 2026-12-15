using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace LiraSapr.Core
{
    /// <summary>
    /// Чтение модели Revit так, как это делает модуль армирования архитектурных стен
    /// (13_Configuration_AR\2_Architecture\3_CalcAllWalls: CalcWalls.GetWalls / ReadWall / ReadDoorAndWindow / LevelSlabOutline):
    ///   * стены — ось + толщина + тип (кирпич / газобетон / монолит / утеплитель …);
    ///   * проёмы — через Wall.FindInserts, положение вдоль оси стены;
    ///   * перекрытия — верхняя грань, наружный контур;
    ///   * колонны, балки, сваи — по габариту/точке.
    /// Вся геометрия переводится в плоские координаты плана в мм.
    /// </summary>
    public static class RevitModelReader
    {
        public static SaprModel Read(Document doc, SaprSettings settings, Action<string> log)
        {
            if (log == null) log = delegate { };
            if (doc == null) throw new ArgumentNullException("doc");
            if (settings == null) settings = new SaprSettings();

            var model = new SaprModel { DocumentTitle = doc.Title };
            var levels = new Dictionary<long, SaprLevelData>();

            int wallCount = 0, skippedCurtain = 0, noCurve = 0, doorCount = 0, windowCount = 0,
                openingCount = 0, slabCount = 0, columnCount = 0, beamCount = 0, pileCount = 0;

            // ------------------------------- стены -------------------------------
            var walls = CollectOfClass<Wall>(doc, settings, BuiltInCategory.OST_Walls);
            log("Стен в модели: " + walls.Count);

            foreach (Wall wall in walls)
            {
                if (wall == null) continue;

                WallType wallType = null;
                try { wallType = wall.WallType; } catch { }

                if (wallType != null && wallType.Kind == WallKind.Curtain && !settings.IncludeCurtainWalls)
                {
                    skippedCurtain++;
                    continue;
                }

                Level level = ResolveBaseLevel(doc, wall);
                if (level == null) continue;
                SaprLevelData levelData = GetLevel(levels, level);

                double thicknessMm = GetWallThicknessMm(wall, wallType);
                string typeName = wallType != null ? wallType.Name : wall.Name;
                bool exterior = IsExteriorWall(wall, wallType);

                string reason;
                string layer = SaprLayers.ResolveWallLayer(typeName, thicknessMm, exterior, settings, out reason);

                double heightMm;
                Path2 path = BuildWallPath(wall, doc, out heightMm);
                if (path == null || path.Count < 2)
                {
                    noCurve++;
                    continue;
                }

                if (heightMm > levelData.MaxWallHeightMm) levelData.MaxWallHeightMm = heightMm;

                var wallElement = new SaprElement
                {
                    Kind = SaprKind.Wall,
                    Layer = layer,
                    SourceName = typeName,
                    SourceId = wall.Id.Value,
                    ThicknessMm = thicknessMm
                };

                double extend = settings.ExtendWallEnds ? Math.Abs(thicknessMm) * 0.5 : 0.0;
                for (int i = 1; i < path.Count; i++)
                {
                    Poly2 rect = Geo2.RectFromAxis(path.Points[i - 1], path.Points[i], thicknessMm, extend, extend);
                    wallElement.AddPolyline(rect);
                }

                if (wallElement.Polylines.Count > 0)
                {
                    levelData.Elements.Add(wallElement);
                    wallCount++;
                }

                if (settings.IncludeWindowsDoors)
                {
                    ReadInserts(doc, wall, path, thicknessMm, levelData,
                        ref doorCount, ref windowCount, ref openingCount);
                }
            }

            // ------------------------------- перекрытия -------------------------------
            if (settings.IncludeSlabs)
            {
                var floors = CollectOfClass<Floor>(doc, settings, BuiltInCategory.OST_Floors);
                foreach (Floor floor in floors)
                {
                    if (floor == null) continue;
                    Level level = ResolveElementLevel(doc, floor);
                    if (level == null) continue;
                    SaprLevelData levelData = GetLevel(levels, level);

                    foreach (Poly2 contour in GetTopFaceOuterContours(floor))
                    {
                        var slab = new SaprElement
                        {
                            Kind = SaprKind.Slab,
                            Layer = SaprLayers.SlabContour,
                            SourceName = floor.Name,
                            SourceId = floor.Id.Value
                        };
                        slab.AddPolyline(contour);
                        if (slab.Polylines.Count == 0) continue;
                        levelData.Elements.Add(slab);
                        slabCount++;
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
                        SaprLevelData levelData;
                        if (level == null || !levels.TryGetValue(level.Id.Value, out levelData)) continue;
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
                    SaprLevelData levelData;
                    if (level == null || !levels.TryGetValue(level.Id.Value, out levelData)) continue;
                    BoundingBoxXYZ box = SafeBox(beam);
                    if (box == null) continue;
                    Poly2 rect = Geo2.RectFromBox(Mm(box.Min.X), Mm(box.Min.Y), Mm(box.Max.X), Mm(box.Max.Y));
                    if (rect == null) continue;
                    var element = new SaprElement
                    {
                        Kind = SaprKind.Beam,
                        Layer = SaprLayers.Beams,
                        SourceName = beam.Name,
                        SourceId = beam.Id.Value
                    };
                    element.AddPolyline(rect);
                    if (element.Polylines.Count == 0) continue;
                    levelData.Elements.Add(element);
                    beamCount++;
                }
            }

            // ------------------------------- сваи -------------------------------
            if (settings.IncludePiles)
            {
                var foundations = CollectOfClass<FamilyInstance>(doc, settings, BuiltInCategory.OST_StructuralFoundation);
                foreach (FamilyInstance pile in foundations)
                {
                    if (pile == null || !IsPile(pile)) continue;
                    Level level = ResolveElementLevel(doc, pile);
                    SaprLevelData levelData;
                    if (level == null || !levels.TryGetValue(level.Id.Value, out levelData)) continue;

                    Pt2 point;
                    LocationPoint lp = pile.Location as LocationPoint;
                    if (lp != null)
                    {
                        point = new Pt2(Mm(lp.Point.X), Mm(lp.Point.Y));
                    }
                    else
                    {
                        BoundingBoxXYZ box = SafeBox(pile);
                        if (box == null) continue;
                        point = new Pt2(Mm((box.Min.X + box.Max.X) * 0.5), Mm((box.Min.Y + box.Max.Y) * 0.5));
                    }

                    var element = new SaprElement
                    {
                        Kind = SaprKind.Pile,
                        Layer = SaprLayers.Piles,
                        SourceName = pile.Name,
                        SourceId = pile.Id.Value
                    };
                    element.Points.Add(point);
                    levelData.Elements.Add(element);
                    pileCount++;
                }
            }

            model.Levels = levels.Values.OrderBy(l => l.ElevationM).ToList();
            model.RecalcBounds();

            log(string.Format(
                "Прочитано: стен {0}, окон {1}, дверей {2}, отверстий {3}, плит {4}, колонн {5}, балок {6}, свай {7}",
                wallCount, windowCount, doorCount, openingCount, slabCount, columnCount, beamCount, pileCount));
            if (skippedCurtain > 0) log("Пропущено витражей/витрин (WallKind.Curtain): " + skippedCurtain);
            if (noCurve > 0) log("Пропущено стен без осевой линии: " + noCurve);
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
                    SourceName = insert.Name,
                    SourceId = insert.Id.Value,
                    ThicknessMm = thicknessMm
                };

                List<Tuple<Pt2, Pt2>> segments = path.Segments(from, to);
                if (segments.Count == 0)
                {
                    Pt2 a = path.PointAt(from);
                    Pt2 b = path.PointAt(to);
                    element.AddPolyline(Geo2.RectFromAxis(a, b, thicknessMm, 0, 0));
                }
                else
                {
                    for (int i = 0; i < segments.Count; i++)
                        element.AddPolyline(Geo2.RectFromAxis(segments[i].Item1, segments[i].Item2, thicknessMm, 0, 0));
                }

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
                                  ?? insert.get_Parameter(BuiltInParameter.WINDOW_WIDTH);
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

        private static IEnumerable<Poly2> GetTopFaceOuterContours(Floor floor)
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
                        double area = Geo2.Area(candidate.Points);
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

                if (best != null && bestArea > 1.0) result.Add(best);
            }
            return result;
        }

        // ==========================================================================
        //  Вспомогательное
        // ==========================================================================

        private static List<T> CollectOfClass<T>(Document doc, SaprSettings settings, BuiltInCategory category) where T : Element
        {
            try
            {
                FilteredElementCollector collector;
                if (settings != null && settings.OnlyActiveView && doc.ActiveView != null && CanCollectFromView(doc.ActiveView))
                    collector = new FilteredElementCollector(doc, doc.ActiveView.Id);
                else
                    collector = new FilteredElementCollector(doc);

                return collector
                    .OfCategory(category)
                    .WhereElementIsNotElementType()
                    .OfClass(typeof(T))
                    .Cast<T>()
                    .ToList();
            }
            catch
            {
                return new List<T>();
            }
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
            return name.Contains("свая") || name.Contains("сваи") || family.Contains("свая") || family.Contains("сваи")
                || name.Contains("pile") || family.Contains("pile");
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
