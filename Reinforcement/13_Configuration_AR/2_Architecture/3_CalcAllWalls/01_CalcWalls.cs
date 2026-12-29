using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using static Autodesk.Revit.DB.SpecTypeId;

namespace Reinforcement
{


    [Transaction(TransactionMode.Manual)]
    public class CalcWalls : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = RevitAPI.UiDocument;
            if (uidoc == null) return Result.Succeeded;
            Document doc = uidoc.Document;
            //сбор всех стен

            var lw = GetWalls(doc);//все стены


            //затем мои методы подсчета, мой алгоритм
            return Result.Succeeded;
        }
        private static BuiltInCategory OSTWall = BuiltInCategory.OST_Walls;
        private static void ClearCash()
        {
            DictECWalls.Clear();
            DictECDoorOrWindow.Clear();
            DictECLevels.Clear();
            DictWallType.Clear();
            DictECRooms.Clear();
        }
        public static List<ECWall> GetWalls(Document doc)
        {
            return GetWalls(doc, true);
        }
        public static List<ECWall> GetWallsOnActiveView(Document doc)
        {
            return GetWalls(doc, false);
        }
        internal static List<ECWall> GetWalls(Document doc, bool useSelection, WallAnalysis trace = null)
        {
            if (doc == null) return null;

            ClearCash();
            UIDocument uidoc = RevitAPI.UiDocument;
            if (uidoc == null) return null;

            View view = doc.ActiveView;
            if (view == null || view.Id == ElementId.InvalidElementId) return null;

            var walls = new List<Wall>();

            // 1) пробуем собрать из выделения — ТОЛЬКО если оно не пустое
            var selectedIds = useSelection ? uidoc.Selection.GetElementIds() : null;
            if (useSelection && selectedIds != null && selectedIds.Count > 0)
            {
                walls = new FilteredElementCollector(doc, selectedIds)
                    .OfCategory(BuiltInCategory.OST_Walls)
                    .OfClass(typeof(Wall))
                    .Cast<Wall>()
                    .ToList();
            }

            if (trace != null) trace.FromSelection = walls.Count > 0;

            // 2) если в выделении стен нет — собираем со всего вида
            if (walls.Count == 0 && CanCollectFromView(view))
            {
                try
                {
                    bool temporaryVisibility = view.IsTemporaryHideIsolateActive();
                    walls = new FilteredElementCollector(doc, view.Id)
                        .OfCategory(BuiltInCategory.OST_Walls)
                        .OfClass(typeof(Wall))
                        .Cast<Wall>()
                        .Where(w => !temporaryVisibility || view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, w.Id))
                        .ToList();
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException)
                {
                    // вид не подходит для коллектора — перейдём к п.3
                    walls.Clear();
                }
            }


            if (walls.Count == 0)
            {
                return null;
            }


            //теперь мы анализируем все элементы
            var answer = new List<ECWall>();
            foreach (var wall in walls)
            {
                Element element = (Element)wall;          // явное приведение

                if (element == null) continue;
                //OST получаем
                BuiltInCategory bic = BuiltInCategory.INVALID;
                if (element.Category != null)
                {
                    bic = element.Category.BuiltInCategory;
                }
                if (bic != OSTWall) continue;
                var w = GetECWall(element, doc);
                if (w != null)
                {
                    answer.Add(w);
                }
            }
            if (trace != null) trace.Source = answer;
            return answer;
        }
        /// <summary>
        /// Не всякий вид допустим в FilteredElementCollector(doc, viewId):
        /// листы, спецификации и легенды выбросят ArgumentException.
        /// </summary>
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
        private static Dictionary<long, ECWall> DictECWalls = new Dictionary<long, ECWall>();

        private static ECWall GetECWall(Element element, Document doc)
        {
            Wall wall = element as Wall;
            if (wall == null) return null;
            long id = element.Id.Value;
            if (DictECWalls.TryGetValue(id, out ECWall eCWall))
            {
                //не повторяемся
                return null;
            }
            //тут заполняем все данные 
            eCWall = new ECWall();
            eCWall.Element = element;
            eCWall.ElementId = element.Id;
            eCWall.Id = id;
            eCWall.Name = element.Name;

            DictECWalls[eCWall.Id] = eCWall;

            //Затем заполняем уровень стены
            ReadLevel(eCWall, element, doc);

            //затем внутреннии характеристики стены

            ReadWallType(eCWall, wall, element, doc);


            ReadWall(eCWall, wall, element, doc);

            //дверные проемы в стене и другое
            ReadDoorAndWindow(eCWall, wall, element, doc);


            //другие свойства
            ReadWallOtherData(eCWall, wall, element, doc);
            return eCWall;
        }

        private static void ReadLevel(ECWall eCWall, Element element, Document doc)
        {
            ElementId levelId = element.LevelId;
            if (levelId == null || levelId == ElementId.InvalidElementId)
                return;

            long levelIdInt = levelId.Value;
            if (DictECLevels.TryGetValue(levelIdInt, out ECLevel eCLevel))
            {
                eCWall.ECLevel = eCLevel;
                return;
            }

            Level level = doc.GetElement(levelId) as Level;
            if (level == null)
                return;

            //заполняем в словари и в ответ
            eCLevel = new ECLevel();
            DictECLevels[levelIdInt] = eCLevel;

            eCWall.ECLevel = eCLevel;

            //заполняем параметры уровня
            eCLevel.Id = levelIdInt;
            eCLevel.Element = level;
            eCLevel.Level = level;

            eCLevel.Name = level.Name;                 // <-- имя уровня
            eCLevel.LevelElevation = level.ProjectElevation; // отметка уровня от проектного нуля 
        }



        private static Dictionary<long, ECLevel> DictECLevels = new Dictionary<long, ECLevel>();

        /// <summary>
        /// Параметры типоразмера стены
        /// </summary>
        /// <param name="eCWall"></param>
        /// <param name="wall"></param>
        /// <param name="element"></param>
        /// <param name="doc"></param>
        private static void ReadWallType(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            ElementId typeId = wall.GetTypeId();
            string name = wall.Name;
            ECWallType wt;
            if (DictWallType.TryGetValue(typeId.Value, out wt))
            {
                eCWall.WallType = wt;
                return;
            }
            wt = new ECWallType();
            // The first instance must receive the same type and width as subsequent instances.
            eCWall.WallType = wt;
            DictWallType[typeId.Value] = wt;
            wt.Name = name;
            eCWall.Name = name;

            wt.WidthM = RevitAPI.ToMm(wall.Width) / 1000;
            wt.EWallTypes = ClassifyWallName(name);

            WallType wallType = doc.GetElement(typeId) as WallType;
            if (wallType != null)
            {

                ReadECWallTypeLayers(wallType, typeId, wt, doc);
            }

        }
        // Не требует активного вида или кэша элементов, в том числе для связанного документа.
        internal static EWallTypes ClassifyWallName(string name)
        {
            EWallTypes eWallTypes = EWallTypes.None;
            //начинаем анализировать EWallTypes

            if (name.Contains("Газобетон"))
            {
                eWallTypes = EWallTypes.AR_Aerocrete;
            }
            if (name.IndexOf("Вентфасад", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Венфасад", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                eWallTypes = EWallTypes.AR_VentFasad;
            }
            else if (name.Contains("Бетон"))
            {
                eWallTypes = EWallTypes.KR_Reinforcement;
            }
            else if (name.Contains("Кирпич"))
            {
                eWallTypes = EWallTypes.AR_Brick;
            }
            else if (name.IndexOf("Утеплитель", StringComparison.OrdinalIgnoreCase) >= 0
                || name.StartsWith("СШ", StringComparison.OrdinalIgnoreCase))
            {
                eWallTypes = EWallTypes.AR_Uteplitel;
            }
            else if (name.Contains("Отделка"))
            {
                eWallTypes = EWallTypes.AR_Otdelca;
            }
            else if (name.Contains("ПГП") || name.Contains("ГКЛ"))
            {
                eWallTypes = EWallTypes.AR_PGPorGKL;
            }
            else if (name.Contains("Витраж") || name.Contains("Дверь"))
            {
                //ненадежно да и ладно, пусть
                eWallTypes = EWallTypes.AR_Vitrage;
            }
            else if (name.IndexOf("штукатур", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                //но это может быть просто многослойная стена
                eWallTypes = EWallTypes.AR_shutkarutorka;
            }
            return eWallTypes;
        }

        private static Dictionary<long, ECWallType> DictWallType = new Dictionary<long, ECWallType>();



        private static void ReadECWallTypeLayers(WallType wallType, ElementId typeId, ECWallType wt, Document doc)
        {
            wt.Id = typeId.Value;
            wt.FamilyName = wallType.FamilyName; // напр. "Basic Wall" (Базовая стена)

            CompoundStructure cs = wallType.GetCompoundStructure();
            if (cs == null) return; // у сэндвич-стен (Stacked) структуры нет


            // общая толщина типа (в футах) — надёжнее, чем wall.Width у экземпляра
            wt.WidthM = UnitUtils.ConvertFromInternalUnits(cs.GetWidth(), UnitTypeId.Meters);

            IList<CompoundStructureLayer> apiLayers = cs.GetLayers();
            int varIdx = cs.VariableLayerIndex; // индекс переменного слоя или -1

            List<ECLayerWall> layers = new List<ECLayerWall>();

            for (int i = 0; i < apiLayers.Count; i++)
            {
                CompoundStructureLayer layer = apiLayers[i];

                ECLayerWall ec = new ECLayerWall();
                ec.Index = i;
                ec.WidthM = UnitUtils.ConvertFromInternalUnits(cs.GetLayerWidth(i), UnitTypeId.Meters);
                ec.Function = layer.Function;
                ec.IsCore = cs.IsCoreLayer(i);
                ec.IsVariable = (i == varIdx);
                ec.Wraps = layer.LayerCapFlag;

                ElementId matId = cs.GetMaterialId(i);
                ec.ElementId = matId;
                ec.Id = matId.Value;
                Autodesk.Revit.DB.Material mat = doc.GetElement(matId) as Autodesk.Revit.DB.Material;
                if (mat != null)
                {
                    ec.Name = mat.Name;
                    ec.Element = mat;
                    ec.MaterialClass = mat.MaterialClass;
                    Parameter pDesc = mat.get_Parameter(BuiltInParameter.ALL_MODEL_DESCRIPTION);
                    ec.MaterialDescription = (pDesc != null && pDesc.HasValue) ? pDesc.AsString() : null;
                    ec.MaterialColor = mat.Color;

                    // Плотность: у самого Material её нет — она лежит в структурном активе
                    PropertySetElement psa = doc.GetElement(mat.StructuralAssetId) as PropertySetElement;
                    if (psa != null)
                    {
                        Parameter pDens = psa.get_Parameter(BuiltInParameter.PHY_MATERIAL_PARAM_STRUCTURAL_DENSITY);
                        if (pDens != null && pDens.HasValue && pDens.StorageType == StorageType.Double)
                            ec.DensityKgM3 = pDens.AsDouble(); // кг/м³
                    }

                    // Теплопроводность — из теплового актива
                    PropertySetElement pseThermal = doc.GetElement(mat.ThermalAssetId) as PropertySetElement;
                    if (pseThermal != null)
                    {
                        ThermalAsset ta = pseThermal.GetThermalAsset();
                        ec.ThermalConductivityWmK = ta.ThermalConductivity; // Вт/(м·К)
                    }
                }

                layers.Add(ec);
            }

            wt.ECLayerWalls = layers;

        }

        public static void GetRooms(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            GetRoomAtSide(eCWall, wall, element, doc, true);//1 сторона
            GetRoomAtSide(eCWall, wall, element, doc, false);//2 сторона

            //поиск комнат относительно дверей и окон
            GetRoomsFromDoorWindow(eCWall, wall, doc);
        }
        // комнаты по обе стороны стены (или null, если с этой стороны нет помещения)
        private static double offsetRoomF = UnitUtils.ConvertToInternalUnits(70, UnitTypeId.Millimeters);//мм

        //для балкона
        private static double offsetRoomBalcon = UnitUtils.ConvertToInternalUnits(450, UnitTypeId.Millimeters);//мм
        public static void GetRoomAtSide(ECWall eCWall, Wall wall, Element element, Document doc, bool exteriorSide)
        {
            LocationCurve lc = wall.Location as LocationCurve;
            if (lc == null) return;

            Curve curve = lc.Curve;
            XYZ mid = curve.Evaluate(0.5, true);

            // перпендикуляр к оси в плане
            XYZ dir = (curve.GetEndPoint(1) - curve.GetEndPoint(0)).Normalize();
            XYZ nrm = new XYZ(-dir.Y, dir.X, 0);          // влево по ходу оси
            if (!exteriorSide) nrm = -nrm;                 // у стен ось: наружу — наружная грань (Flipped! см. ниже)

            double half = wall.Width / 2.0;
            double offset = half + offsetRoomF; // +50 мм запас чтобы найти комнату

            XYZ pt = mid + nrm * offset;
            Room room = doc.GetRoomAtPoint(pt);
            if (room == null) return;
            // GetRoomAtPoint может вернуться из другого уровня — проверьте высоту точки:
            // она должна попадать в вертикальный диапазон помещения (BaseOffset..BaseOffset+Height)
            var ecRoom = GetECRoom(room, doc);
            if (ecRoom == null) return;

            eCWall.ECRooms.Add(ecRoom);
            return;
        }

        public static ECRoom GetECRoom(Room room, Document doc)
        {
            if (room == null) return null;
            long id = room.Id.Value;
            if (DictECRooms.TryGetValue(id, out var ecRoom))
            {
                return ecRoom;
            }
            ecRoom = new ECRoom();
            DictECRooms[id] = ecRoom;
            ecRoom.Id = id;
            ecRoom.ElementId = room.Id;
            ecRoom.Element = room;
            ecRoom.Room = room;
            string name = room.Name;                 // «Кабинет 101» (Name + Number вместе)
            string number = room.Number;             // «101»
            ElementId levelId = room.LevelId;        // уровень, на котором комната
            Level level = doc.GetElement(levelId) as Level;
            double area = room.Area;                 // площадь в кв. футах (внутренние единицы)
            double volume = room.Volume;            // объём в куб. футах
            double perimeter = room.Perimeter;       // периметр (если границы замкнуты)

            // Конвертация в привычные единицы
            double areaM2 = UnitUtils.ConvertFromInternalUnits(area, UnitTypeId.SquareMeters);
            double volM3 = UnitUtils.ConvertFromInternalUnits(volume, UnitTypeId.CubicMeters);
            double perM = UnitUtils.ConvertFromInternalUnits(perimeter, UnitTypeId.Meters);

            ecRoom.Name = name;//Кухня-столовая
            ecRoom.Number = number;//3-36
            ecRoom.AreaM2 = areaM2;
            ecRoom.VolumeM3 = volM3;
            ecRoom.PerimeterM = perM;

            Parameter tk = room.LookupParameter("Тип квартиры");//Квартира №5(1 комнатная)
            if (tk != null)
            {
                ecRoom.TypeOfKvartir = tk.AsString();
            }

            //да, 1-жилое, 2-нежилое, 3-лоджия, 4- балкон
            Parameter tp = room.LookupParameter("ADSK_Тип помещения");//2 - номер какой то
            if (tp != null)
            {
                ecRoom.TypeOfRoom = tp.AsString();
            }
            Parameter tn = room.LookupParameter("Имя");//Кухня-столовая
            if (tp != null)
            {
                ecRoom.NameFromParam = tn.AsString();
            }

            if (ecRoom.Name.Contains("Балкон") || ecRoom.NameFromParam.Contains("Балкон"))
            {
                ecRoom.ETypeRoom = ETypeRoom.Balcon;
            }
            else if (ecRoom.Name.Contains("Лоджия") || ecRoom.NameFromParam.Contains("Лоджия"))
            {
                ecRoom.ETypeRoom = ETypeRoom.Logii;
            }

            return ecRoom;
        }
        /// <summary>
        /// Собирает комнаты для стены, идя от центров дверей/окон <see cref="ECWall.ECDoorOrWindows"/>
        /// в обе стороны перпендикулярно оси стены на фиксированный шаг <see cref="offsetRoomBalcon"/>.
        /// <para>
        /// Применяется как запасной/дополнительный проход, когда стандартный
        /// <see cref="GetRoomAtSide"/> не находит помещение из-за толстого утеплителя
        /// (типовой случай — балкон/лоджия: реальная толщина стены с утеплителем
        /// больше, чем <c>wall.Width/2 + 50мм</c>).
        /// </para>
        /// </summary>
        private static void GetRoomsFromDoorWindow(ECWall eCWall, Wall wall, Document doc)
        {
            if (eCWall == null || wall == null || doc == null) return;
            var openings = eCWall.ECDoorOrWindows;
            if (openings == null || openings.Count == 0) return;

            if (!(wall.Location is LocationCurve lc) || lc.Curve == null) return;
            Curve curve = lc.Curve;

            XYZ p0 = curve.GetEndPoint(0);
            XYZ p1 = curve.GetEndPoint(1);
            XYZ axis = p1 - p0;
            if (axis.GetLength() < 1e-9) return;

            XYZ dir = axis.Normalize();
            XYZ nrm = new XYZ(-dir.Y, dir.X, 0);          // горизонтальная нормаль к оси
            if (nrm.GetLength() < 1e-9) return;
            nrm = nrm.Normalize();

            foreach (var dw in openings)
            {
                if (dw == null) continue;

                // --- Центр проёма ---
                XYZ center;
                if (dw.Element?.Location is LocationPoint lp)
                    center = lp.Point;
                else if (dw.StartPt != null && dw.EndPt != null)
                    center = (dw.StartPt + dw.EndPt) * 0.5;
                else
                    continue;

                // --- Z-пробы: низ проёма (пол) и середина по высоте ---
                // LocationPoint двери обычно на уровне пола; середина — страховка,
                // если пол балкона смещён (порог, плита).
                var zProbes = new List<double> { center.Z };
                if (dw.HeightM > 0.01)
                    zProbes.Add(center.Z + UnitUtils.ConvertToInternalUnits(dw.HeightM / 2.0, UnitTypeId.Meters));

                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    // Пробуем основной шаг и один запасной — на случай нетиповой толщины
                    foreach (double radius in new[] { offsetRoomBalcon, offsetRoomBalcon * 1.5 })
                    {
                        bool roomFound = false;

                        foreach (double zProbe in zProbes)
                        {
                            XYZ pt = new XYZ(
                                center.X + sign * nrm.X * radius,
                                center.Y + sign * nrm.Y * radius,
                                zProbe);

                            Room room = doc.GetRoomAtPoint(pt);
                            if (room == null) continue;

                            // Проверяем, что точка действительно в вертикальном диапазоне комнаты
                            var bbRoom = room.get_BoundingBox(null);
                            if (bbRoom != null && (zProbe < bbRoom.Min.Z || zProbe > bbRoom.Max.Z))
                                continue;

                            var ecRoom = GetECRoom(room, doc);
                            if (ecRoom != null)
                            {
                                eCWall.ECRooms.Add(ecRoom);
                                roomFound = true;
                                dw.ECRooms.Add(ecRoom);
                                break;
                            }
                        }

                        if (roomFound) break; // нашли комнату с этой стороны — на этом радиусе хватит
                    }
                }
            }
        }

        private static Dictionary<long, ECRoom> DictECRooms = new Dictionary<long, ECRoom>();

        /// <summary>
        /// Параметры конкретной стены
        /// </summary>
        /// <param name="eCWall"></param>
        /// <param name="wall"></param>
        /// <param name="element"></param>
        /// <param name="doc"></param>
        private static void ReadWall(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            // ============================================================
            // 1. Длина по оси
            // ============================================================
            double lengthFt = 0;

            //параметры конкретной стены
            LocationCurve locCurve = wall.Location as LocationCurve;
            //выбери один из дувух параметров
            if (wall.Location is LocationCurve lc && lc.Curve != null)
            {
                eCWall.Curve = lc.Curve;
                lengthFt = lc.Curve.Length;
            }
            else
            {
                var pLen = wall.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                if (pLen != null && pLen.HasValue) lengthFt = pLen.AsDouble();
            }
            eCWall.LengthM = UnitUtils.ConvertFromInternalUnits(lengthFt, UnitTypeId.Meters);
            // ============================================================
            // 2. Высота (учитываем привязку к уровню сверху)
            // ============================================================
            double heightFt = GetWallHeight(wall, doc);
            eCWall.HeightM = UnitUtils.ConvertFromInternalUnits(heightFt, UnitTypeId.Meters);


            // ============================================================
            // 3. Чистая площадь с учётом проёмов (из Revit)
            // ============================================================
            var pArea = wall.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
            if (pArea != null && pArea.HasValue)
                eCWall.AreaNetM2 = UnitUtils.ConvertFromInternalUnits(
                    pArea.AsDouble(), UnitTypeId.SquareMeters);

            // ============================================================
            // 4. Объём с учётом проёмов (из Revit)
            // ============================================================
            var pVol = wall.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
            if (pVol != null && pVol.HasValue)
                eCWall.VolumeM3 = UnitUtils.ConvertFromInternalUnits(
                    pVol.AsDouble(), UnitTypeId.CubicMeters);

            // ============================================================
            // 5. Габаритная площадь без вычета проёмов
            //    (Face.Area внешней грани; fallback → Length × Height)
            // ============================================================
            //double grossAreaSqFt = GetWallGrossAreaSqFt(wall);
            //eCWall.AreaGrossM2 = UnitUtils.ConvertFromInternalUnits(
            //    grossAreaSqFt, UnitTypeId.SquareMeters);
            eCWall.AreaGrossM2 = eCWall.LengthM * eCWall.HeightM;

            // ============================================================
            // 6. Площадь проёмов = все отверстия (двери + окна + прочие)
            // ============================================================
            eCWall.OpeningsAreaM2 = Math.Max(0.0, eCWall.AreaGrossM2 - eCWall.AreaNetM2);

            // ============================================================
            // 7. Площади сечения (торцевая) и в плане (вид сверху)
            // ============================================================
            //eCWall.CrossSectionAreaM2 = eCWall.HeightM * eCWall.WidthM; // с торца
            eCWall.PlanAreaM2 = eCWall.LengthM * eCWall.WidthM; // сверху


            // --- Площадь и объём (вычисляемые параметры) ---
            Parameter areaParam = wall.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
            if (areaParam != null && areaParam.HasValue)
                eCWall.AreaNetM2 = UnitUtils.ConvertFromInternalUnits(
                areaParam.AsDouble(),
                UnitTypeId.SquareMeters); // или DisplayUnitType.DUT_SQUARE_METERS для старых версий

            Parameter volumeParam = wall.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED);
            if (volumeParam != null && volumeParam.HasValue)
                eCWall.VolumeM3 = UnitUtils.ConvertFromInternalUnits(
                volumeParam.AsDouble(),
                UnitTypeId.CubicMeters);

            //определим, является ли стена наружная по названию


        }
        private static void ReadWallOtherData(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            //наружная ли это стена пытаемся определить сразу по названию
            eCWall.ECOutsideWall.Initializator(eCWall);
            GetRooms(eCWall, wall, element, doc);
            eCWall.ECParameters.Initialization(eCWall.Element);

            //тут надо определить может стены КР и другие стены к которым окна примыкают???
        }


        private static double GetWallHeight(Wall wall, Document doc)
        {
            var pTopLevel = wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE);
            ElementId topLevelId = pTopLevel?.AsElementId();

            if (topLevelId != null && topLevelId != ElementId.InvalidElementId)
            {
                Level baseLevel = doc.GetElement(wall.LevelId) as Level;
                Level topLevel = doc.GetElement(topLevelId) as Level;
                if (baseLevel != null && topLevel != null)
                {
                    double baseOff = wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET)?.AsDouble() ?? 0.0;
                    double topOff = wall.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET)?.AsDouble() ?? 0.0;
                    double h = (topLevel.Elevation + topOff) - (baseLevel.Elevation + baseOff);
                    if (h > 1e-6) return h;
                }
            }

            // Не привязана → Unconnected Height
            var pUnconn = wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM);
            if (pUnconn != null && pUnconn.HasValue) return pUnconn.AsDouble();

            // Fallback: bounding box
            var bb = wall.get_BoundingBox(null);
            return bb != null ? (bb.Max.Z - bb.Min.Z) : 0.0;
        }
        // ----------------------------------------------------------------
        // Габаритная площадь внешней грани (без вычета проёмов)
        // ----------------------------------------------------------------
        private static double GetWallGrossAreaSqFt(Wall wall)
        {
            //не верно - он с учетом проемов считает
            try
            {
                var sideRefs = HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior);
                if (sideRefs != null && sideRefs.Count > 0)
                {
                    if (wall.GetGeometryObjectFromReference(sideRefs[0]) is Face face)
                        return face.Area; // площать в кв.футах, без вычета отверстий
                }
            }
            catch
            {
                // HostObjectUtils иногда не работает для нестандартных стен — молча уходим в fallback
            }

            // Fallback: габаритный прямоугольник
            double h = wall.get_Parameter(BuiltInParameter.WALL_USER_HEIGHT_PARAM)?.AsDouble() ?? 0.0;
            double l = (wall.Location as LocationCurve)?.Curve?.Length ?? 0.0;
            return l * h;
        }
        private static void ReadDoorAndWindow(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            //var dependentElements = wall.GetDependentElements(new ElementMulticategoryFilter(
            //new List<BuiltInCategory> { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows }));
            // FindInserts(true, true, true, true) вернет двери, окна и отверстия
            IList<ElementId> insertIds = wall.FindInserts(true, true, true, true);
            foreach (ElementId depId in insertIds)
            {
                Element dep = doc.GetElement(depId);
                if (dep == null) continue;
                if (dep.Category == null) continue;
                var bic = dep.Category.BuiltInCategory;


                // --- 1. Определяем, что это ---
                bool isDoor = bic == BuiltInCategory.OST_Doors;
                bool isWind = bic == BuiltInCategory.OST_Windows;

                bool isCurtainWall = dep is Wall depWall
                                  && depWall.WallType?.Kind == WallKind.Curtain;

                if (!isDoor && !isWind && !isCurtainWall) continue;

                
                // Проверяем, что элемент хостится именно в этой стене,
                // а не во встроенной (embedded) стене
                if (dep is FamilyInstance fi)
                {
                    if (fi.Host == null || fi.Host.Id != wall.Id) continue;
                }
                else if (dep is Wall depWall2)
                {
                    //Без этого includeSharedEmbeddedInserts: true подкинет в ECDoorOrWindows витражи из вложенных витражей.
                    var hostId = depWall2.get_Parameter(BuiltInParameter.HOST_ID_PARAM)?.AsElementId();
                    if (hostId == null || hostId != wall.Id) continue;   // ✅ фикс №3
                }

                //надо получить окна и двери их размеры габаритные
                var dw = GetECDoorOrWindow(dep, eCWall, wall, bic, doc);
                if (dw != null)
                {
                    eCWall.ECDoorOrWindows.Add(dw);
                }

            }
        }
        private static Dictionary<long, ECDoorOrWindow> DictECDoorOrWindow = new Dictionary<long, ECDoorOrWindow>();
        private static ECDoorOrWindow GetECDoorOrWindow(
     Element doorOrWind, ECWall eCWall, Wall wall, BuiltInCategory bic, Document doc)
        {
            ElementId id = doorOrWind.Id;
            long idL = id.Value;

            if (DictECDoorOrWindow.TryGetValue(idL, out var dw))
            {
                dw.ECWalls.Add(eCWall);
                // Если это сработало для двери/окна — один элемент хостится в нескольких стенах,
              
                //это нормально для наружных стен когда дверь вырезает и кирпич и утеплитель

                return dw;
            }

            ETypeInsidersWalls type = ETypeInsidersWalls.None;
            switch (bic)
            {
                case BuiltInCategory.OST_Doors: type = ETypeInsidersWalls.Door; break;
                case BuiltInCategory.OST_Windows: type = ETypeInsidersWalls.Window; break;
                case BuiltInCategory.OST_Walls: type = ETypeInsidersWalls.Vitrage; break;
            }

            dw = new ECDoorOrWindow
            {
                ElementId = id,
                Id = idL,
                Element = doorOrWind,
                Name = doorOrWind.Name,
                TypeInsidersWalls = type,
            };
            dw.ECParameters.Initialization(dw.Element);
            dw.ECWalls.Add(eCWall);

            // ============================================================
            // 1. Габариты (ширина / высота)
            // ============================================================
            var widthParam = doorOrWind.get_Parameter(BuiltInParameter.DOOR_WIDTH)
                           ?? doorOrWind.get_Parameter(BuiltInParameter.WINDOW_WIDTH);
            var heightParam = doorOrWind.get_Parameter(BuiltInParameter.DOOR_HEIGHT)
                           ?? doorOrWind.get_Parameter(BuiltInParameter.WINDOW_HEIGHT);

            double widthM = 0, heightM = 0;

            if (type != ETypeInsidersWalls.Vitrage)
            {
                widthM = (widthParam != null && widthParam.HasValue)
                    ? RevitAPI.ToMm(widthParam.AsDouble()) / 1000.0 : 0.0;
                heightM = (heightParam != null && heightParam.HasValue)
                    ? RevitAPI.ToMm(heightParam.AsDouble()) / 1000.0 : 0.0;
            }
            else if (doorOrWind is Wall vitrage)
            {
                if (DictECWalls.TryGetValue(idL, out var vitrageECWall) && vitrageECWall.LengthM > 0)
                {
                    // ✅ LengthM — длина оси, а не толщина стены (WidthM)
                    heightM = vitrageECWall.HeightM;
                    widthM = vitrageECWall.LengthM;
                }
                else
                {
                    double lenFt = 0;
                    if (vitrage.Location is LocationCurve lc && lc.Curve != null)
                    {
                        lenFt = lc.Curve.Length;
                    }
                    else
                    {
                        var pLen = vitrage.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                        if (pLen != null && pLen.HasValue) lenFt = pLen.AsDouble();
                    }
                    widthM = UnitUtils.ConvertFromInternalUnits(lenFt, UnitTypeId.Meters);
                    double heightFt = GetWallHeight(vitrage, doc);
                    heightM = UnitUtils.ConvertFromInternalUnits(heightFt, UnitTypeId.Meters);
                }
            }

            dw.LengthM = widthM;
            dw.HeightM = heightM;
            dw.AreaM2 = widthM * heightM;
            dw.BuiltInCategory = bic;

            if (wall == null) return dw;

            // ============================================================
            // 2. Отметка низа проёма от уровня
            // ============================================================
            var sillParam = doorOrWind.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
            if (sillParam != null && sillParam.HasValue)
                dw.SillAboveLevelM = RevitAPI.ToMm(sillParam.AsDouble()) / 1000.0;
            // ============================================================
            // 2b. Отметка низа проёма относительно низа host-стены, м
            // ============================================================
            {
                var bbOpen = doorOrWind.get_BoundingBox(null);
                var bbWall = wall.get_BoundingBox(null);

                if (bbOpen != null && bbWall != null)
                {
                    double diffFt = bbOpen.Min.Z - bbWall.Min.Z;
                    dw.BottomRelWallM = UnitUtils.ConvertFromInternalUnits(diffFt, UnitTypeId.Meters);
                }
                else
                {
                    // Резервный путь: sill height (относительно уровня) − base offset стены
                    double sillFt = (sillParam != null && sillParam.HasValue) ? sillParam.AsDouble() : 0.0;

                    double baseOffsetFt = 0.0;
                    var pBase = wall.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET);
                    if (pBase != null && pBase.HasValue) baseOffsetFt = pBase.AsDouble();

                    // Если стена и окно на разных уровнях — добавляем разницу высот уровней
                    double levelDiffFt = 0.0;
                    var wLevel = doc.GetElement(wall.LevelId) as Level;
                    var oLevel = doorOrWind.LevelId != ElementId.InvalidElementId
                        ? doc.GetElement(doorOrWind.LevelId) as Level
                        : null;
                    if (wLevel != null && oLevel != null && oLevel.Id != wLevel.Id)
                        levelDiffFt = oLevel.ProjectElevation - wLevel.ProjectElevation;

                    double diffFt = sillFt + levelDiffFt - baseOffsetFt;
                    dw.BottomRelWallM = UnitUtils.ConvertFromInternalUnits(diffFt, UnitTypeId.Meters);
                }
            }
            // ============================================================
            // 3. Ось host-стены
            // ============================================================
            if (!(wall.Location is LocationCurve locCurve) || locCurve.Curve == null) return dw;
            Curve wallCurve = locCurve.Curve;

            double p0 = wallCurve.GetEndParameter(0);
            double p1 = wallCurve.GetEndParameter(1);
            double wallLen = wallCurve.Length;
            if (Math.Abs(p1 - p0) < 1e-9 || wallLen < 1e-9) return dw;

            // ============================================================
            // 4. Геометрия проёма вдоль оси стены
            // ============================================================
            double startDistRaw, endDistRaw;

            if (doorOrWind is Wall vitrageWall
                && vitrageWall.Location is LocationCurve vitCurve
                && vitCurve.Curve != null)
            {
                // ✅ Витраж: LocationCurve. Проецируем ОБА конца на ось стены —
                //    устойчиво к непараллельности (в т.ч. если ось витража смещена).
                Curve vc = vitCurve.Curve;
                IntersectionResult prS = wallCurve.Project(vc.GetEndPoint(0));
                IntersectionResult prE = wallCurve.Project(vc.GetEndPoint(1));
                if (prS == null || prE == null) return dw;

                double tS = (prS.Parameter - p0) / (p1 - p0);
                double tE = (prE.Parameter - p0) / (p1 - p0);
                startDistRaw = Math.Min(tS, tE) * wallLen;
                endDistRaw = Math.Max(tS, tE) * wallLen;
            }
            else if (doorOrWind.Location is LocationPoint locPoint)
            {
                IntersectionResult projection = wallCurve.Project(locPoint.Point);
                if (projection == null) return dw;

                double normCenter = (projection.Parameter - p0) / (p1 - p0);
                double centerDist = normCenter * wallLen;
                double halfWidthFt = UnitUtils.ConvertToInternalUnits(widthM / 2.0, UnitTypeId.Meters);

                startDistRaw = centerDist - halfWidthFt;
                endDistRaw = centerDist + halfWidthFt;
            }
            else return dw;

            // ============================================================
            // 5. Клампинг в пределах стены + производные поля
            // ============================================================
            double startDist = Math.Max(0.0, Math.Min(wallLen, startDistRaw));
            double endDist = Math.Max(0.0, Math.Min(wallLen, endDistRaw));

            dw.StartPt = wallCurve.Evaluate(startDist / wallLen, true);
            dw.EndPt = wallCurve.Evaluate(endDist / wallLen, true);

            double distToStart = startDist;            // ft
            double distToEnd = wallLen - endDist;    // ft

            // Мин. расстояние от ближайшего торца стены до ближайшего торца проёма, м
            dw.MinDistEndWallM = UnitUtils.ConvertFromInternalUnits(
                Math.Min(distToStart, distToEnd), UnitTypeId.Meters);

            // Торец оси стены, ближайший к проёму
            dw.NearlyPtWall = (distToStart <= distToEnd)
                ? wallCurve.GetEndPoint(0)
                : wallCurve.GetEndPoint(1);

            return dw;
        }

        internal static void UpdateOpeningNeighbours(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall)
        {
            if (eCDoorOrWindow == null || eCWall == null) return;
            var answer = new HashSet<ECWall>();
            eCDoorOrWindow.ECWallsNearly = answer;
            if (eCWall.RelationsWalls == null || eCWall.RelationsWalls.Count == 0) return;
            if (eCDoorOrWindow.StartPt == null || eCDoorOrWindow.EndPt == null) return;

            // Порог 20 мм в футах (внутренние единицы Revit)
            double toleranceFt = UnitUtils.ConvertToInternalUnits(20, UnitTypeId.Millimeters);

            // ---------- Геометрия проёма ----------
            XYZ pStart = eCDoorOrWindow.StartPt;      // на оси host-стены
            XYZ pEnd = eCDoorOrWindow.EndPt;        // на оси host-стены
            XYZ dir = pEnd - pStart;
            if (dir.GetLength() < 1e-9) return;
            dir = dir.Normalize();

            // Горизонтальная нормаль к оси host-стены
            XYZ normal = new XYZ(-dir.Y, dir.X, 0.0);
            if (normal.GetLength() < 1e-9) return;
            normal = normal.Normalize();

            double hostHalfT = UnitUtils.ConvertToInternalUnits(eCWall.WidthM / 2.0, UnitTypeId.Meters);

            // Вертикальный диапазон проёма — по bounding box элемента
            double zMinOpen, zMaxOpen;
            BoundingBoxXYZ bb = eCDoorOrWindow.Element?.get_BoundingBox(null);
            if (bb != null)
            {
                zMinOpen = bb.Min.Z;
                zMaxOpen = bb.Max.Z;
            }
            else
            {
                zMinOpen = pStart.Z + UnitUtils.ConvertToInternalUnits(eCDoorOrWindow.BottomRelWallM, UnitTypeId.Meters);
                zMaxOpen = zMinOpen + UnitUtils.ConvertToInternalUnits(eCDoorOrWindow.HeightM, UnitTypeId.Meters);
            }

            // 4 вертикальных ребра проёма (по углам проёма в плане, через всю толщу host-стены)
            var openingEdges = new List<Line>(4);
            foreach (var basePt in new[] { pStart, pEnd })
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    XYZ bottom = new XYZ(
                        basePt.X + sign * hostHalfT * normal.X,
                        basePt.Y + sign * hostHalfT * normal.Y,
                        zMinOpen);
                    XYZ top = new XYZ(bottom.X, bottom.Y, zMaxOpen);
                    if (bottom.DistanceTo(top) < 1e-9) continue;
                    openingEdges.Add(Line.CreateBound(bottom, top));
                }
            }

            // ---------- Проверка каждой соседней стены ----------
            foreach (var neighbor in eCWall.RelationsWalls)
            {
                if (neighbor == null || ReferenceEquals(neighbor, eCWall)) continue;

                Curve nAxis = neighbor.Curve;
                if (nAxis == null) continue;

                double neighborHalfT = UnitUtils.ConvertToInternalUnits(neighbor.WidthM / 2.0, UnitTypeId.Meters);
                BoundingBoxXYZ neighborBox = neighbor.Element?.get_BoundingBox(null);
                double nZMin = neighborBox?.Min.Z ?? Math.Min(nAxis.GetEndPoint(0).Z, nAxis.GetEndPoint(1).Z);
                double nZMax = neighborBox?.Max.Z ?? nZMin + UnitUtils.ConvertToInternalUnits(neighbor.HeightM, UnitTypeId.Meters);

                double minDist = double.MaxValue;
                foreach (var edge in openingEdges)
                {
                    double d = DistanceVerticalSegmentToWall(
                        edge, nAxis, neighborHalfT, nZMin, nZMax);
                    if (d < minDist)
                    {
                        minDist = d;
                        if (minDist < toleranceFt) break; // досрочный выход
                    }
                }

                if (minDist < toleranceFt)
                    answer.Add(neighbor);
            }
            
        }

        /// <summary>
        /// Минимальное расстояние от вертикального отрезка (ребра проёма) до стены,
        /// заданной осевой кривой, полуторщиной и вертикальным диапазоном.
        /// Учитывает реальную толщину стены: <c>distance = max(0, distToAxis − halfT)</c>.
        /// </summary>
        private static double DistanceVerticalSegmentToWall(
            Line verticalEdge,
            Curve wallAxis,
            double wallHalfT,
            double wallZMin,
            double wallZMax)
        {
            if (verticalEdge == null || wallAxis == null) return double.MaxValue;

            XYZ eA = verticalEdge.GetEndPoint(0);
            XYZ eB = verticalEdge.GetEndPoint(1);
            double zEdgeMin = Math.Min(eA.Z, eB.Z);
            double zEdgeMax = Math.Max(eA.Z, eB.Z);

            // Горизонтальное расстояние от XY ребра до оси стены.
            // Ось стандартной стены горизонтальна — проецируем точку на плоскость оси.
            double axisZ = wallAxis.GetEndPoint(0).Z;
            XYZ probe = new XYZ(eA.X, eA.Y, axisZ);
            IntersectionResult proj = wallAxis.Project(probe);
            if (proj == null) return double.MaxValue;

            double xyDist = proj.XYZPoint.DistanceTo(probe);
            double surfaceDist = Math.Max(0.0, xyDist - wallHalfT);

            // Вертикальный зазор (если Z-диапазоны не перекрываются)
            double vertGap = 0.0;
            if (zEdgeMax < wallZMin) vertGap = wallZMin - zEdgeMax;
            else if (zEdgeMin > wallZMax) vertGap = zEdgeMin - wallZMax;

            return Math.Sqrt(surfaceDist * surfaceDist + vertGap * vertGap);
        }



        private static void CalcJoinWalls(ECWall eCWall, Wall wall, Element element, Document doc)
        {
            //ненадежно, может не работать!!!!
            //анализ соединенных стен - только когда все стены заполнены
            IList<ElementId> joinedIds = JoinGeometryUtils.GetJoinedElements(doc, wall).ToList();
            foreach (ElementId id in joinedIds)
            {
                Element elem = doc.GetElement(id);
                if (elem is Wall joinedWall)
                {
                    // это стена, с которой данная стена соединена геометрией
                }
            }
        }



    }
}
