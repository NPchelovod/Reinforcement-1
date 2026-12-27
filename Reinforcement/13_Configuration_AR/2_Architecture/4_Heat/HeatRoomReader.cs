using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using Reinforcement.Heat;

namespace Reinforcement
{
    // All model reads are confined to one ExternalEvent. Only the SI snapshot leaves it.
    internal sealed class HeatRoomReader
    {
        private sealed class Filter : ISelectionFilter
        {
            public bool AllowElement(Element element) => element is Room;
            public bool AllowReference(Reference reference, XYZ point) => false;
        }

        private readonly Room _room;
        private readonly Document _doc;
        private readonly Phase _phase;
        private readonly RoomEnvelope _result = new RoomEnvelope();
        private readonly HashSet<string> _warnings = new HashSet<string>();
        private readonly List<FamilyInstance> _roomInserts = new List<FamilyInstance>();
        private readonly HashSet<long> _openings = new HashSet<long>();
        private readonly List<Tuple<HostObject, Solid>> _plates = new List<Tuple<HostObject, Solid>>();
        private readonly Dictionary<long, RoomPiece> _types = new Dictionary<long, RoomPiece>();

        private HeatRoomReader(Room room)
        {
            _room = room;
            _doc = room.Document;
            var phaseParam = room.get_Parameter(BuiltInParameter.ROOM_PHASE_ID);
            var phaseId = phaseParam?.StorageType == StorageType.ElementId ? phaseParam.AsElementId() : room.CreatedPhaseId;
            _phase = _doc.GetElement(phaseId) as Phase;
        }

        internal static RoomEnvelope Pick(UIDocument ui)
        {
            try
            {
                var picked = ui.Selection.PickObject(ObjectType.Element, new Filter(),
                    "Выберите помещение на плане. При необходимости наведите на границу и нажмите Tab.");
                var room = ui.Document.GetElement(picked) as Room;
                if (room == null || room.Area <= 0 || !SpatialElementGeometryCalculator.CanCalculateGeometry(room))
                    throw new InvalidOperationException("Выберите размещённое замкнутое помещение с положительной площадью.");
                return new HeatRoomReader(room).Read();
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return null; }
        }

        private static double M(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
        private static double Ft(double metres) => UnitUtils.ConvertToInternalUnits(metres, UnitTypeId.Meters);
        private static double Area(double ft2) => UnitUtils.ConvertFromInternalUnits(ft2, UnitTypeId.SquareMeters);
        private static double Rounded(double n) => Math.Round(n, 4);

        private RoomEnvelope Read()
        {
            _result.Name = $"Помещение {_room.Number} · {_room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString()}  #{_room.Id}";
            _result.Area = Rounded(Area(_room.Area));
            _result.Perimeter = Rounded(M(_room.Perimeter));
            using (var options = new SpatialElementBoundaryOptions
            {
                SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish,
                StoreFreeBoundaryFaces = true
            })
            using (var calculator = new SpatialElementGeometryCalculator(_doc, options))
            using (var geometry = calculator.CalculateSpatialElementGeometry(_room))
            {
                var solid = geometry.GetGeometry();
                double volume;
                try { volume = _room.Volume; }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { volume = 0; }
                if (volume <= 0)
                {
                    volume = Math.Abs(solid.Volume);
                    _warnings.Add("Объём оценён по геометрии помещения. Проверьте высоту.");
                }
                if (volume <= 0) volume = _room.Area * _room.UnboundedHeight;
                _result.Volume = Rounded(UnitUtils.ConvertFromInternalUnits(volume, UnitTypeId.CubicMeters));
                Dimensions(options);
                FindPlates();
                FindRoomInserts();
                foreach (Face face in solid.Faces)
                {
                    if (face.Area < 1e-6) continue;
                    var triangles = Triangles(face);
                    if (triangles.Count == 0) continue;
                    var probe = triangles.OrderByDescending(t => t.Weight).First().Centre;
                    var normal = Normal(face, probe);
                    if (Math.Abs(normal.Z) > .6)
                    {
                        Horizontal(face, triangles, normal.Z > 0);
                        continue;
                    }
                    var parts = geometry.GetBoundaryFaceInfo(face);
                    double bounded = 0;
                    if (parts != null)
                    {
                        foreach (var part in parts)
                        {
                            if (!part.Valid) continue;
                            var link = part.SpatialBoundaryElement;
                            if (link == null || link.HostElementId == null || link.HostElementId == ElementId.InvalidElementId) continue;
                            var wall = _doc.GetElement(link.HostElementId) as Wall;
                            var piece = part.GetSubface();
                            if (wall == null || piece == null || piece.Area < 1e-6) continue;
                            var sample = Triangles(piece).OrderByDescending(t => t.Weight).FirstOrDefault();
                            if (sample == null) continue;
                            bounded += piece.Area;
                            ReadWall(wall, piece, sample.Centre, Normal(face, sample.Centre));
                        }
                    }
                    if (Area(face.Area - bounded) > .01)
                    {
                        _result.Faces.Add(new RoomFace { Kind = SurfaceKind.Wall, Area = Rounded(Area(face.Area - bounded)),
                            Label = "Граница без стены", Source = "Связь, разделитель или иной элемент · U из вкладки" });
                        _warnings.Add("Неопознанные границы приняты тёплыми. Проверьте их вручную.");
                    }
                }
            }
            foreach (var part in _result.Faces) part.Area = Rounded(part.Area);
            int missed = _roomInserts.Count(f => !_openings.Contains(f.Id.Value));
            if (missed > 0) _warnings.Add($"Не сопоставлено проёмов с границами — {missed}. Проверьте витражи и проёмы.");
            if (!_result.Faces.Any(f => f.Exposure != AdjacentSpace.Heated))
                _warnings.Add("Нет активных наружных границ. Проверьте стены, пол и потолок.");
            _result.Notes = string.Join(" ", _warnings);
            return _result;
        }

        private void Dimensions(SpatialElementBoundaryOptions options)
        {
            // Orient the display extents along the longest edge. They do not define area or volume.
            var curves = _room.GetBoundarySegments(options)?.SelectMany(loop => loop).Select(s => s.GetCurve()).ToList();
            if (curves == null || curves.Count == 0) throw new InvalidOperationException("Не удалось получить контур помещения.");
            var axis = curves.OfType<Line>().OrderByDescending(c => c.Length).FirstOrDefault()?.Direction ?? XYZ.BasisX;
            var across = XYZ.BasisZ.CrossProduct(axis).Normalize();
            var points = curves.SelectMany(c => c.Tessellate()).ToList();
            Func<XYZ, double> size = d => M(points.Max(x => x.DotProduct(d)) - points.Min(x => x.DotProduct(d)));
            _result.Length = Rounded(size(axis));
            _result.Width = Rounded(size(across));
        }

        private sealed class Triangle
        {
            internal XYZ A, B, C;
            internal double Weight;
            internal XYZ Centre => (A + B + C) / 3;
        }

        private static List<Triangle> Triangles(Face face)
        {
            var result = new List<Triangle>();
            using (var mesh = face.Triangulate())
            {
                for (int i = 0; i < mesh.NumTriangles; i++)
                {
                    var t = mesh.get_Triangle(i);
                    var a = t.get_Vertex(0);
                    var b = t.get_Vertex(1);
                    var c = t.get_Vertex(2);
                    double w = (b - a).CrossProduct(c - a).GetLength() / 2;
                    if (w > 1e-9) result.Add(new Triangle { A = a, B = b, C = c, Weight = w });
                }
            }
            return result;
        }

        private static XYZ Normal(Face face, XYZ point)
        {
            var projection = face.Project(point);
            if (projection != null) return face.ComputeNormal(projection.UVPoint);
            var bounds = face.GetBoundingBox();
            return face.ComputeNormal((bounds.Min + bounds.Max) * .5);
        }

        private Room Neighbour(XYZ point, XYZ direction, double width)
        {
            foreach (double offset in new[] { .07, .45 })
            {
                var query = point + direction * (width + Ft(offset));
                var next = _phase == null ? _doc.GetRoomAtPoint(query) : _doc.GetRoomAtPoint(query, _phase);
                if (next != null && next.Id != _room.Id) return next;
            }
            return null;
        }

        private static bool Contains(string name, params string[] keys) =>
            keys.Any(k => name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);

        private static AdjacentSpace Exposure(Room neighbour, bool external, out string reason)
        {
            if (neighbour != null)
            {
                reason = "Рядом " + neighbour.Name;
                if (Contains(neighbour.Name, "балкон", "лоджи", "холодн", "неотапл", "чердак", "подвал"))
                    return AdjacentSpace.Custom;
                return AdjacentSpace.Heated;
            }
            reason = external ? "Наружный тип, сосед не найден" : "Нет соседа · проверить";
            return external ? AdjacentSpace.Outside : AdjacentSpace.Heated;
        }

        // Some openings are hosted by a parallel facade layer instead of the room-bounding wall.
        private void FindRoomInserts()
        {
            var box = _room.get_BoundingBox(null);
            if (box == null) return;
            var pad = new XYZ(Ft(1), Ft(1), 0);
            using (var outline = new Outline(box.Min - pad, box.Max + pad))
            using (var collector = new FilteredElementCollector(_doc))
            {
                var filter = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Windows, BuiltInCategory.OST_Doors });
                foreach (var instance in collector.WherePasses(filter).WherePasses(new BoundingBoxIntersectsFilter(outline))
                    .WhereElementIsNotElementType().OfType<FamilyInstance>())
                {
                    if (instance.SuperComponent != null || !InPhase(instance)) continue;
                    try
                    {
                        var from = _phase == null ? instance.FromRoom : instance.get_FromRoom(_phase);
                        var to = _phase == null ? instance.ToRoom : instance.get_ToRoom(_phase);
                        if (from?.Id == _room.Id || to?.Id == _room.Id) _roomInserts.Add(instance);
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        _warnings.Add("Для части проёмов доступна только проверка по стене.");
                    }
                }
            }
        }

        private void ReadWall(Wall wall, Face face, XYZ probe, XYZ normal)
        {
            bool curtain = wall.WallType.Kind == WallKind.Curtain;
            var neighbour = Neighbour(probe, normal, wall.Width);
            var part = new RoomFace { Kind = curtain ? SurfaceKind.Glazing : SurfaceKind.Wall,
                Area = Area(face.Area), Label = (curtain ? "Витраж" : "Стена") + " #" + wall.Id + " · " + wall.Name };
            if (!curtain) ReadU(wall, part);
            else part.Source = "Витраж целиком · Uw из вкладки";
            if (!curtain)
            {
                var candidates = wall.FindInserts(true, true, true, true)
                    .Concat(_roomInserts.Where(f => f.Host is Wall other &&
                        Math.Abs(other.Orientation.DotProduct(wall.Orientation)) > .98).Select(f => f.Id));
                foreach (var id in candidates)
                {
                    if (_openings.Contains(id.Value)) continue;
                    var insert = _doc.GetElement(id);
                    if (insert == null || !InPhase(insert)) continue;
                    var opening = Opening(insert, face, normal, wall);
                    if (opening == null) continue;
                    if (insert is FamilyInstance family && family.Host?.Id != wall.Id)
                        _warnings.Add("Проём в смежной стене. Проверьте полный пирог фасада и U.");
                    _openings.Add(id.Value);
                    part.Openings.Add(opening);
                }
            }
            bool hasGlass = curtain || part.Openings.Any(x => x.Kind == SurfaceKind.Glazing);
            bool outside = wall.WallType.Function == WallFunction.Exterior || Contains(wall.Name, "наруж", "фасад", "exterior") || hasGlass;
            part.Exposure = Exposure(neighbour, outside, out string reason);
            part.Source = reason + " · " + part.Source;
            if (neighbour == null && !outside) _warnings.Add("Стены без соседа и наружных признаков приняты тёплыми.");
            if (part.Exposure == AdjacentSpace.Custom) _warnings.Add("Для холодных смежных зон приняты +5 °C. Уточните температуру.");
            _result.Faces.Add(part);
        }

        private bool InPhase(Element element)
        {
            if (_phase == null || !element.HasPhases()) return true;
            var status = element.GetPhaseStatus(_phase.Id);
            return status == ElementOnPhaseStatus.Existing || status == ElementOnPhaseStatus.New;
        }

        private RoomPiece Opening(Element element, Face face, XYZ normal, Wall host)
        {
            var family = element as FamilyInstance;
            bool door = element.Category?.BuiltInCategory == BuiltInCategory.OST_Doors;
            bool glass = element.Category?.BuiltInCategory == BuiltInCategory.OST_Windows;
            var embedded = element as Wall;
            if (family == null ? embedded?.WallType.Kind != WallKind.Curtain : !door && !glass) return null;
            if (family?.SuperComponent != null) return null;
            var box = element.get_BoundingBox(null);
            if (box == null) return null;
            var centre = (box.Min + box.Max) * .5;
            var location = (element.Location as LocationPoint)?.Point;
            if (location != null) centre = new XYZ(location.X, location.Y, centre.Z);
            // A facade may run past many rooms and storeys. Keep inserts on this trimmed subface only.
            var projected = face.Project(centre);
            if (projected == null || !face.IsInside(projected.UVPoint) || projected.Distance > host.Width + Ft(.6)) return null;

            double width = 0, height = 0;
            if (family != null)
            {
                width = Size(family, BuiltInParameter.FAMILY_WIDTH_PARAM, BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM);
                height = Size(family, BuiltInParameter.FAMILY_HEIGHT_PARAM, BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM);
            }
            if (embedded != null) width = (embedded.Location as LocationCurve)?.Curve.Length ?? 0;
            if (height <= 0 || width <= 0)
            {
                var size = box.Max - box.Min;
                if (height <= 0) height = size.Z;
                if (width <= 0) width = Math.Abs(normal.Y) * size.X + Math.Abs(normal.X) * size.Y;
                _warnings.Add("Часть проёмов оценена по габаритам. Проверьте площади.");
            }
            if (height <= 0 || width <= 0) return null;
            var part = new RoomPiece { Kind = door ? SurfaceKind.Door : SurfaceKind.Glazing,
                Label = (door ? "Дверь" : embedded != null ? "Витраж" : "Окно") + " #" + element.Id + $" · {M(width):0.##} × {M(height):0.##}",
                Area = Rounded(Area(width * height)), Source = door ? "Принято U = 2" : "Uw из вкладки" };
            if (family != null)
            {
                try
                {
                    using (var thermal = family.Symbol.GetThermalProperties())
                    {
                        double u = thermal?.HeatTransferCoefficient ?? 0;
                        if (u > 0 && u < 20) { part.U = Rounded(u); part.Source = "U типа Revit"; }
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) { _warnings.Add("Для части проёмов U подставлен."); }
            }
            return part;
        }

        private static double Size(FamilyInstance instance, params BuiltInParameter[] keys)
        {
            foreach (var key in keys)
                foreach (var element in new Element[] { instance, instance.Symbol })
                {
                    var parameter = element.get_Parameter(key);
                    if (parameter?.StorageType == StorageType.Double && parameter.AsDouble() > 0) return parameter.AsDouble();
                }
            return 0;
        }

        private void ReadU(HostObject host, RoomFace part)
        {
            long key = host.GetTypeId().Value;
            if (!_types.TryGetValue(key, out var data))
            {
                data = new RoomPiece { Source = "U из вкладки" };
                var layers = new List<Layer>();
                var notes = new List<string>();
                try
                {
                    HeatSelection.ReadLayers(host, false, layers, notes);
                    data.U = Rounded(1 / (1 / 8.7 + layers.Sum(l => l.R) + 1.0 / 23));
                    bool estimated = layers.Any(l => !l.Source.Contains("· λ"));
                    data.Source = (estimated ? "U ≈ по слоям, есть подстановки" : "U по слоям Revit") + " · " +
                        string.Join(", ", layers.Select(l => $"{l.Name} {l.Mm:0.#} мм, λ {l.Lambda:0.####}"));
                    if (estimated) _warnings.Add("Для части слоёв λ подобрана по названию. Проверьте U.");
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    _warnings.Add("Для конструкций без послойного состава применяется U соответствующей вкладки.");
                }
                _types.Add(key, data);
            }
            part.U = data.U;
            part.Source = data.Source;
        }

        private void FindPlates()
        {
            var box = _room.get_BoundingBox(null);
            if (box == null) return;
            var dz = XYZ.BasisZ * Ft(1.1);
            using (var outline = new Outline(box.Min - dz, box.Max + dz))
            using (var collector = new FilteredElementCollector(_doc))
            using (var opt = new Options())
            {
                var filter = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs });
                foreach (var host in collector.WherePasses(filter).WherePasses(new BoundingBoxIntersectsFilter(outline))
                    .WhereElementIsNotElementType().OfType<HostObject>())
                {
                    if (!InPhase(host)) continue;
                    var geo = host.get_Geometry(opt);
                    if (geo == null) continue;
                    foreach (var solid in geo.OfType<Solid>())
                        if (solid.Faces.Size > 0 && solid.Edges.Size > 0)
                            _plates.Add(Tuple.Create(host, solid));
                }
            }
        }

        private HostObject PlateAt(XYZ point, XYZ direction, out double far)
        {
            // Revit often derives the bottom face from the room outline, without a floor ID.
            far = 0;
            HostObject found = null;
            double nearest = double.PositiveInfinity;
            using (var ray = Line.CreateBound(point - direction * Ft(.3), point + direction * Ft(1.1)))
            using (var options = new SolidCurveIntersectionOptions())
            {
                foreach (var candidate in _plates)
                {
                    try
                    {
                        using (var hit = candidate.Item2.IntersectWithCurve(ray, options))
                        {
                            for (int i = 0; i < hit.SegmentCount; i++)
                            {
                                using (var segment = hit.GetCurveSegment(i))
                                {
                                    double a = (segment.GetEndPoint(0) - point).DotProduct(direction);
                                    double b = (segment.GetEndPoint(1) - point).DotProduct(direction);
                                    double distance = Math.Max(0, Math.Min(a, b));
                                    if (Math.Max(a, b) < -Ft(.05) || distance >= nearest) continue;
                                    nearest = distance;
                                    found = candidate.Item1;
                                    far = Math.Max(0, Math.Max(a, b));
                                }
                            }
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        _warnings.Add("Не все плиты удалось пересечь. Проверьте границы по высоте.");
                    }
                }
            }
            return found;
        }

        private static IEnumerable<XYZ> Samples(Triangle triangle, double total)
        {
            // Equal-area subtriangles. Allocate most probes to the largest room regions.
            int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(48 * triangle.Weight / total)));
            var dx = (triangle.B - triangle.A) / n;
            var dy = (triangle.C - triangle.A) / n;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n - i; j++)
                {
                    var start = triangle.A + i * dx + j * dy;
                    yield return start + (dx + dy) / 3;
                    if (i + j < n - 1) yield return start + (dx + dy) * (2.0 / 3);
                }
        }

        private void Horizontal(Face face, List<Triangle> triangles, bool above)
        {
            var groups = new Dictionary<Tuple<long, long>, RoomFace>();
            var direction = above ? XYZ.BasisZ : -XYZ.BasisZ;
            double total = triangles.Sum(t => t.Weight);
            foreach (var triangle in triangles)
            {
                var points = Samples(triangle, total).ToList();
                double share = Area(face.Area) * triangle.Weight / total / points.Count;
                foreach (var point in points)
                {
                    var plate = PlateAt(point, direction, out double far);
                    var neighbour = Neighbour(point, direction, far);
                    var key = Tuple.Create(plate?.Id.Value ?? -1, neighbour?.Id.Value ?? -1);
                    if (!groups.TryGetValue(key, out var part))
                    {
                        part = new RoomFace { Kind = above ? SurfaceKind.Ceiling : SurfaceKind.Floor,
                            Label = (above ? "Потолок" : "Пол") + (plate == null ? " · плита не найдена" : " #" + plate.Id + " · " + plate.Name) };
                        if (plate != null) ReadU(plate, part);
                        else part.Source = "U из вкладки";
                        bool outside = plate is RoofBase || (plate != null && Contains(plate.Name, "наруж", "проезд", "кровл", "покрытие крыши"));
                        part.Exposure = Exposure(neighbour, outside, out string reason);
                        part.Source = reason + " · " + part.Source;
                        if (part.Exposure == AdjacentSpace.Custom) _warnings.Add("Для холодных смежных зон приняты +5 °C. Уточните температуру.");
                        if (neighbour == null && !outside)
                            _warnings.Add("Неясные границы по высоте приняты тёплыми. Проверьте подвал, грунт и чердак.");
                        groups.Add(key, part);
                        _result.Faces.Add(part);
                    }
                    part.Area += share;
                }
            }
            if (groups.Count > 1) _warnings.Add("Доли разных плит и смежных помещений оценены по выборке точек.");
        }
    }
}
