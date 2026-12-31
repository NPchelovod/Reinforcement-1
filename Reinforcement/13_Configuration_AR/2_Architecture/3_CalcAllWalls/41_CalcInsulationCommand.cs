using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CalcInsulationCommand : IExternalCommand
    {
        private const double MinWidthM = 0.1;

        /// <summary>
        /// Писать в диагностику разбор балконных блоков (ширины двери/окна и низ окна).
        /// Включайте при проверке на модели: список выводится в окне после расчёта.
        /// </summary>
        public static bool VerboseLineDiagnostics = false;

        public static readonly HashSet<EWallTypes> NotOuterWalls = new HashSet<EWallTypes>
        {
            EWallTypes.AR_Vitrage, EWallTypes.AR_VentFasad, EWallTypes.AR_Uteplitel
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                RevitModelessWindow.Show(commandData.Application, session => new InsulationCalculationWindow(session));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = "Расчёт охлаждаемой длины стен не выполнен: " + error.Message;
                return Result.Failed;
            }
        }


        public static List<ECWall> ExecuteLogic(Document doc, List<string> diagnostics, string outputPath)
        {
            var report = BuildReport(doc, diagnostics);
            ExcelGroupExporter.Exporter(report.Sheets, "ТеплоизолСтен", outputPath);
            return report.Walls;
        }

        internal static (List<ECWall> Walls, List<ExportElementOnSheetExcell> Sheets) BuildReport(
            Document doc, List<string> diagnostics, WallAnalysis trace = null)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            // The architects hide conflicting walls on this view. Ignore any old selection.
            List<ECWall> wallsOnView = CalcWalls.GetWalls(doc, false, trace);
            if (wallsOnView == null || wallsOnView.Count == 0)
                throw new InvalidOperationException("На активном виде нет видимых стен.");


            // Может надо отфильтровать только наружные стены которых имя содержит "Наружные" либо они КР??
            List<ECWall> walls = wallsOnView.Where(w => w != null && w.ECLevel != null &&
                w.ECOutsideWall != null && !w.ECOutsideWall.InWallFromNAmeMaterial &&
                !NotOuterWalls.Contains(w.EWallTypes) && w.WidthM > MinWidthM).ToList();

            if (walls.Count == 0)
                throw new InvalidOperationException("На активном виде нет стен после фильтрации типов.");

            // Для материала откосов и фасада нужны также стены, отсечённые из ведомости.
            IntersectWalls.CalcIntersects(doc, wallsOnView, trace);
            var firstFloor = GetFirstFloor(doc, trace);
            if (trace != null)
            {
                trace.Candidates = new HashSet<long>(walls.Select(w => w.Id));
                trace.Settings = new
                {
                    MinWidthM, ExcludedTypes = NotOuterWalls.ToArray(), SlopeToleranceM, OpeningLineRules.LengthToleranceM,
                    firstFloor.FloorFt, firstFloor.NextStoryFt, FirstFloorToleranceM = .5, OpeningNeighbourToleranceMm = 20,
                    MinimumReportedLengthM = 1e-6, ExcludeInteriorByName = true,
                    FirstReportedLine = ELineElement.Line1, LastReportedLine = ELineElement.Line9
                };
            }
            var groups = walls.GroupBy(w => w.ECLevel.Id).OrderBy(g => g.First().ECLevel.LevelElevation);
            var answerWalls = new List<List<IExportStringDoubleData>>();
            var answerInsulation = new List<List<IExportStringDoubleData>>();
            var allWalls = new List<ECWall>();

            foreach (var group in groups)
            {
                List<ECWall> ordered = ECWallPerimeterChainBuilder.FillLengthInsideM(group.ToList(), doc, diagnostics, trace);
                if (ordered.Count == 0) continue;
                //рассчитываем другие свойства
                CalcOtherProp(ordered, firstFloor, diagnostics, trace);

                allWalls.AddRange(ordered);
                answerWalls.Add(ordered.Cast<IExportStringDoubleData>().ToList());
                answerInsulation.Add(ordered.Select(w => w.ECOutsideWall)
                    .Cast<IExportStringDoubleData>().ToList());
            }

            if (allWalls.Count == 0)
                throw new InvalidOperationException("На подготовленном виде не найдены участки стен с охлаждаемой длиной.");

            var sheets = new List<ExportElementOnSheetExcell>
            {
                new ExportElementOnSheetExcell
                {
                    SheetName = "Стены", exportStringDoubleDatas = answerWalls
                },
                new ExportElementOnSheetExcell
                {
                    SheetName = "ТеплоИзол", exportStringDoubleDatas = answerInsulation
                }
            };
            return (allWalls, sheets);
        }

        /// <summary>
        /// Считает линейные элементы (откосы, примыкания, низ витражей) для всех проёмов стен уровня.
        /// Сами правила вынесены в <see cref="OpeningLineRules"/> — это чистая логика без Revit API,
        /// поэтому её можно проверять тестами и менять независимо от обхода модели.
        /// </summary>
        /// <param name="eCWalls">Стены одного уровня в порядке контура.</param>
        private static void CalcOtherProp(List<ECWall> eCWalls,
            (double? FloorFt, double? NextStoryFt) firstFloor, List<string> diagnostics, WallAnalysis trace)
        {
            if (eCWalls == null || eCWalls.Count == 0) return;

            // Проём может «резать» несколько стен (кирпич + утеплитель + вентфасад),
            // поэтому один и тот же ECDoorOrWindow встречается в нескольких стенах.
            // Считаем его один раз, иначе последняя стена затрёт результат предыдущей.
            var firstHost = new Dictionary<ECDoorOrWindow, ECWall>();
            foreach (var wall in eCWalls)
            {
                if (wall == null || wall.ECDoorOrWindows == null) continue;
                foreach (var opening in wall.ECDoorOrWindows)
                {
                    if (opening == null) continue;
                    if (!firstHost.ContainsKey(opening)) firstHost.Add(opening, wall);
                }
            }

            foreach (var pair in firstHost)
            {
                ECDoorOrWindow opening = pair.Key;
                ECWall host = pair.Value;

                opening.ECLineElements.Clear();

                CalcWalls.UpdateOpeningNeighbours(opening, host);
                OpeningLineContext context = BuildLineContext(opening, host, firstFloor, trace);
                LineLengths lengths = OpeningLineRules.Calculate(context);
                AddLineElements(opening, lengths);
                trace?.OpeningRules.Add(new
                {
                    OpeningId = opening.Id, HostId = host.Id, LevelId = host.ECLevel.Id,
                    NeighbourIds = opening.ECWallsNearly.Select(w => w.Id).ToArray(),
                    Input = context, LinesM = Enumerable.Range(1, 12).ToDictionary(i => "Line" + i, i => lengths[(ELineElement)i])
                });

                if (VerboseLineDiagnostics && diagnostics != null && context.BalconyBlock)
                {
                    diagnostics.Add(string.Format(CultureInfo.InvariantCulture,
                        "Балконный блок {0}: дверь {1:0.00} м, окно {2:0.00} м, низ окна {3:0.00} м{4}",
                        opening.Id,
                        context.BlockDoorWidthM,
                        context.BlockWindowWidthM,
                        context.BlockWindowSillM,
                        context.BlockWindowWidthM > 0 ? string.Empty : " — части не извлечены"));
                }
            }
        }

        /// <summary>Откос меньше этого значения не учитываем (м).</summary>
        private const double SlopeToleranceM = 0.03;

        /// <summary>Собирает исходные данные для правил по конкретному проёму.</summary>
        private static OpeningLineContext BuildLineContext(ECDoorOrWindow opening, ECWall host,
            (double? FloorFt, double? NextStoryFt) firstFloor, WallAnalysis trace)
        {
            var context = new OpeningLineContext();
            if (opening == null || host == null) return context;

            context.Type = opening.TypeInsidersWalls;
            context.LengthM = opening.LengthM;
            context.HeightM = opening.HeightM;

            // Стены, которые проём «режет»: несущая стена + утеплитель/вентфасад/штукатурка.
            var cutWalls = opening.ECWalls == null
                ? new List<ECWall>()
                : opening.ECWalls.Where(x => x != null).ToList();
            var structural = cutWalls.Where(x => IsMasonry(x) || IsMonolith(x)).ToList();

            bool masonry = structural.Any(IsMasonry);
            bool monolith = structural.Any(IsMonolith);

            // Соседняя стена вплотную к боковому откосу может быть из другого материала:
            // тогда один боковой откос — кладка (Line1), а второй — монолит (Line3).
            var nearly = opening.ECWallsNearly == null
                ? new List<ECWall>()
                : opening.ECWallsNearly.Where(x => x != null && x != host).ToList();
            if (!masonry && nearly.Any(IsMasonry)) masonry = true;
            if (!monolith && nearly.Any(IsMonolith)) monolith = true;

            context.MasonryWalls = masonry;
            context.MonolithWalls = monolith;

            // Материал стены ПОД проёмом: сначала host, иначе любая несущая стена проёма.
            ECWall bottomWall = (IsMasonry(host) || IsMonolith(host)) ? host : structural.FirstOrDefault();
            if (IsMonolith(bottomWall)) context.BottomMaterial = OpeningWallMaterial.Monolith;
            else if (IsMasonry(bottomWall)) context.BottomMaterial = OpeningWallMaterial.Masonry;
            else context.BottomMaterial = OpeningWallMaterial.Unknown;

            context.Facade = GetFacadeKind(host, cutWalls, nearly);

            // --- Помещения по обе стороны проёма ---
            var rooms = opening.ECRooms == null
                ? new List<ECRoom>()
                : opening.ECRooms.Where(x => x != null).ToList();

            string openingName = GetOpeningName(opening);
            bool balconyByFamily = OpeningLineRules.IsBalconyBlockName(openingName);
            context.BalconySide = rooms.Any(IsBalconyOrLoggia) || balconyByFamily;

            var warmRooms = rooms.Where(x => !IsBalconyOrLoggia(x)).ToList();
            context.RoomKind = GetRoomKind(warmRooms);

            // Балконный блок — это окно семейства «ЕС_Балконный блок…»: снаружи похоже на дверь,
            // но в Revit это окно, поэтому признак берём из имени семейства.
            context.BalconyBlock = balconyByFamily && opening.TypeInsidersWalls == ETypeInsidersWalls.Window;
            context.BalconyDoor = context.BalconySide && opening.TypeInsidersWalls == ETypeInsidersWalls.Door;

            // Дверная и оконная части балконного блока — от них зависит Line4.
            if (context.BalconyBlock)
            {
                BalconyBlockParts blockParts = BalconyBlockAnalyzer.Analyze(opening, trace);
                if (blockParts != null && blockParts.Found)
                {
                    context.BlockDoorWidthM = blockParts.DoorWidthM;
                    context.BlockWindowWidthM = blockParts.WindowWidthM;
                    context.BlockWindowSillM = blockParts.WindowSillM;
                    context.BlockWindowHeightM = blockParts.WindowHeightM;
                }
            }

            context.VitrageLike = opening.TypeInsidersWalls == ETypeInsidersWalls.Vitrage
                || OpeningLineRules.IsVitrageName(openingName)
                || cutWalls.Any(x => x.EWallTypes == EWallTypes.AR_Vitrage);

            // Для нижнего откоса отметки проёма и пола должны быть в одних координатах.
            var element = opening.Element;
            Level openingLevel = GetLevel(element);
            double? bottomFt = GetOpeningBottom(opening, openingLevel);
            var floorCandidates = trace == null ? null : new List<object>();
            double? floorFt = GetFloorElevation(warmRooms.Count > 0 ? warmRooms : rooms,
                bottomFt ?? openingLevel?.ProjectElevation, floorCandidates) ?? openingLevel?.ProjectElevation;
            context.BottomSlope = bottomFt.HasValue && floorFt.HasValue
                ? OpeningLineRules.HasBottomSlope(bottomFt, floorFt,
                    UnitUtils.ConvertToInternalUnits(SlopeToleranceM, UnitTypeId.Meters))
                : opening.SillAboveLevelM > SlopeToleranceM;

            // Верхний откос есть, если проём не доходит до верха стены.
            double wallHeightM = host.HeightM;
            if (wallHeightM <= 0 && structural.Count > 0) wallHeightM = structural[0].HeightM;
            double openingTopM = opening.BottomRelWallM + opening.HeightM;
            context.TopSlope = wallHeightM <= 0.1 || openingTopM < wallHeightM - SlopeToleranceM;

            context.FirstFloor = OpeningLineRules.IsOnFirstFloor(floorFt, bottomFt,
                firstFloor.FloorFt, firstFloor.NextStoryFt, UnitUtils.ConvertToInternalUnits(0.5, UnitTypeId.Meters));
            trace?.SlopeChecks.Add(new { OpeningId = opening.Id, HostId = host.Id, OpeningName = openingName,
                FloorFt = floorFt, BottomFt = bottomFt, OpeningTopM = openingTopM, WallHeightM = wallHeightM,
                BottomWallId = bottomWall?.Id, StructuralIds = structural.Select(w => w.Id).ToArray(),
                WarmRoomIds = warmRooms.Select(r => r.Id).ToArray(), LevelId = openingLevel?.Id.Value,
                LevelElevationFt = openingLevel?.ProjectElevation, FloorCandidates = floorCandidates });
            return context;
        }

        /// <summary>
        /// Имя проёма для проверок по названию семейства. У экземпляра Revit
        /// <see cref="Element.Name"/> может содержать только имя типоразмера,
        /// поэтому дополнительно добавляем имена символа и семейства.
        /// </summary>
        private static string GetOpeningName(ECDoorOrWindow opening)
        {
            if (opening == null) return string.Empty;
            string name = opening.Name;
            var instance = opening.Element as FamilyInstance;
            if (instance != null && instance.Symbol != null)
            {
                name = (name ?? string.Empty) + " " + (instance.Symbol.Name ?? string.Empty);
                if (instance.Symbol.Family != null)
                    name = name + " " + (instance.Symbol.Family.Name ?? string.Empty);
            }
            return name ?? string.Empty;
        }

        /// <summary>Кирпич или газобетон.</summary>
        private static bool IsMasonry(ECWall wall)
        {
            return wall != null &&
                (wall.EWallTypes == EWallTypes.AR_Brick || wall.EWallTypes == EWallTypes.AR_Aerocrete);
        }

        /// <summary>Монолит.</summary>
        private static bool IsMonolith(ECWall wall)
        {
            return wall != null && wall.EWallTypes == EWallTypes.KR_Reinforcement;
        }

        /// <summary>
        /// Тип фасада определяем по стенам, которые проём режет или к которым примыкает:
        /// вентфасад — НВФ, утеплитель/штукатурка — штукатурный.
        /// </summary>
        private static OpeningFacadeKind GetFacadeKind(ECWall host, List<ECWall> cutWalls, List<ECWall> nearbyWalls)
        {
            var candidates = cutWalls.Concat(nearbyWalls).Concat(new[] { host }).Distinct().ToList();
            OpeningFacadeKind local = ClassifyFacade(candidates, insulationAsPlaster: false);
            if (local != OpeningFacadeKind.Unknown) return local;
            return ClassifyFacade(candidates.Concat(host.RelationsWalls), insulationAsPlaster: true);
        }

        private static OpeningFacadeKind ClassifyFacade(IEnumerable<ECWall> walls, bool insulationAsPlaster)
        {
            bool plaster = false;
            foreach (ECWall wall in walls)
            {
                if (wall == null) continue;
                if (wall.EWallTypes == EWallTypes.AR_VentFasad) return OpeningFacadeKind.VentFacade;
                if (wall.EWallTypes == EWallTypes.AR_shutkarutorka
                    || (insulationAsPlaster && wall.EWallTypes == EWallTypes.AR_Uteplitel))
                    plaster = true;

                if (wall.WallType?.ECLayerWalls == null) continue;
                foreach (var layer in wall.WallType.ECLayerWalls)
                {
                    string name = layer?.Name ?? string.Empty;
                    if (name.IndexOf("вентфасад", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("венфасад", StringComparison.OrdinalIgnoreCase) >= 0)
                        return OpeningFacadeKind.VentFacade;
                    if (name.IndexOf("штукатур", StringComparison.OrdinalIgnoreCase) >= 0)
                        plaster = true;
                }
            }
            return plaster ? OpeningFacadeKind.Plaster : OpeningFacadeKind.Unknown;
        }

        /// <summary>Балкон или лоджия.</summary>
        private static bool IsBalconyOrLoggia(ECRoom room)
        {
            if (room == null) return false;
            if (room.ETypeRoom == ETypeRoom.Balcon || room.ETypeRoom == ETypeRoom.Logii) return true;
            return OpeningLineRules.IsBalconyName(room.Name) || OpeningLineRules.IsBalconyName(room.NameFromParam);
        }

        /// <summary>
        /// Категория помещения для проёма: если по обе стороны есть и жилое, и балкон,
        /// берём жилое (это проём балконного блока со стороны комнаты).
        /// </summary>
        private static OpeningRoomKind GetRoomKind(List<ECRoom> rooms)
        {
            bool living = false;
            bool nonLiving = false;
            foreach (var room in rooms)
            {
                OpeningRoomKind kind = OpeningLineRules.ClassifyRoom(
                    room.TypeOfRoom, room.Name, room.NameFromParam);
                if (kind == OpeningRoomKind.Living) living = true;
                else if (kind == OpeningRoomKind.NonLiving) nonLiving = true;
            }

            if (living) return OpeningRoomKind.Living;
            if (nonLiving) return OpeningRoomKind.NonLiving;
            return OpeningRoomKind.Unknown;
        }

        private static Level GetLevel(Element element)
        {
            return element?.Document.GetElement(element.LevelId) as Level;
        }

        private static double? GetOpeningBottom(ECDoorOrWindow opening, Level level)
        {
            Element element = opening.Element;
            Parameter sill = element?.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
            if (level != null && sill != null && sill.HasValue && sill.StorageType == StorageType.Double)
                return level.ProjectElevation + sill.AsDouble();

            return element?.get_BoundingBox(null)?.Min.Z;
        }

        private static double? GetFloorElevation(IEnumerable<ECRoom> rooms, double? openingElevationFt, List<object> candidates)
        {
            double? floorFt = null;
            foreach (ECRoom room in rooms)
            {
                Level level = GetLevel(room.Room);
                if (level == null) continue;
                double elevationFt = level.ProjectElevation + room.Room.BaseOffset;
                candidates?.Add(new { RoomId = room.Id, LevelId = level.Id.Value, LevelElevationFt = level.ProjectElevation,
                    BaseOffsetFt = room.Room.BaseOffset, FloorFt = elevationFt });
                if (!floorFt.HasValue || (openingElevationFt.HasValue
                    && Math.Abs(elevationFt - openingElevationFt.Value) < Math.Abs(floorFt.Value - openingElevationFt.Value)))
                    floorFt = elevationFt;
            }
            return floorFt;
        }

        private static (double? FloorFt, double? NextStoryFt) GetFirstFloor(Document doc, WallAnalysis trace)
        {
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .Where(level => !OpeningLineRules.IsBasementName(level.Name))
                .OrderBy(level => level.ProjectElevation).ToList();
            var stories = levels.Where(level =>
                level.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() == 1
                || OpeningLineRules.IsStoryName(level.Name)).ToList();
            if (trace != null) trace.Stories = levels.Select(l => new { Id = l.Id.Value, l.Name, l.UniqueId,
                ElevationFt = l.ProjectElevation, IsStory = stories.Contains(l) }).ToArray();
            Level first = levels.FirstOrDefault(level => OpeningLineRules.IsFirstFloorName(level.Name))
                ?? stories.FirstOrDefault() ?? levels.FirstOrDefault();
            if (first == null) return (null, null);

            double aboveFt = first.ProjectElevation + UnitUtils.ConvertToInternalUnits(0.5, UnitTypeId.Meters);
            Level next = stories.FirstOrDefault(level => level.ProjectElevation > aboveFt);
            return (first.ProjectElevation, next?.ProjectElevation);
        }

        /// <summary>Переносит посчитанные длины в <see cref="ECDoorOrWindow.ECLineElements"/>.</summary>
        private static void AddLineElements(ECDoorOrWindow opening, LineLengths lengths)
        {
            if (opening == null || lengths == null) return;
            for (int index = (int)ELineElement.Line1; index <= (int)ELineElement.Line9; index++)
            {
                var line = (ELineElement)index;
                double lengthM = lengths[line];
                if (lengthM > OpeningLineRules.LengthToleranceM)
                    opening.ECLineElements.Add(new ECLineElement(line, opening, lengthM));
            }
        }
    }

    internal sealed class InsulationCalculationWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private readonly Button _run;
        private readonly Button _report, _json;
        private WallScene _scene;
        private List<ExportElementOnSheetExcell> _sheets;
        private const string HtmlOnly = "HTML · 3D", ExcelOnly = "Excel", JsonOnly = "JSON · анализ";
        private readonly ComboBox _format = new ComboBox
        {
            ItemsSource = new[] { HtmlOnly, ExcelOnly, "Excel + HTML · 3D", JsonOnly },
            SelectedIndex = 0, MinWidth = 150, Margin = new Thickness(0, 0, 10, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        private readonly TextBlock _status;
        private readonly TextBox _diagnostics;

        internal InsulationCalculationWindow(RevitModelessWindow session)
        {
            _session = session;
            Title = "Расчёт охлаждаемой длины";
            Width = 650;
            MinWidth = 630;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResize;

            var body = new StackPanel { Margin = new Thickness(20) };
            body.Children.Add(new TextBlock
            {
                Text = "Откройте в Revit подготовленный вид и оставьте видимыми стены для расчёта. " +
                       "Нажмите «Выполнить», чтобы рассчитать и выделить стены. Затем выберите формат и нажмите «Отчёт». " +
                       "При смене формата повторный расчёт не нужен.",
                TextWrapping = TextWrapping.Wrap,
            });
            _status = new TextBlock { Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap };
            body.Children.Add(_status);
            _diagnostics = new TextBox
            {
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Visibility = System.Windows.Visibility.Collapsed, MaxHeight = 160, Margin = new Thickness(0, 8, 0, 0),
            };
            body.Children.Add(_diagnostics);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };
            _run = new Button { Content = "Выполнить", MinWidth = 116, Height = 30, IsDefault = true, Margin = new Thickness(0, 0, 16, 0) };
            _run.Click += Run_Click;
            _report = new Button { Content = "Отчёт", MinWidth = 90, Height = 30, IsEnabled = false,
                ToolTip = "Выгрузить результаты последнего расчёта без повторного обращения к модели" };
            _report.Click += Report_Click;
            _json = new Button { Content = "JSON", MinWidth = 70, Height = 30, Margin = new Thickness(8, 0, 0, 0),
                IsEnabled = false, ToolTip = "Сохранить элементы, геометрию, контуры, правила и результаты последнего расчёта для анализа" };
            _json.Click += Report_Click;
            var close = new Button { Content = "Закрыть", MinWidth = 90, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
            close.Click += (sender, args) => Close();
            buttons.Children.Add(_run);
            buttons.Children.Add(_format);
            buttons.Children.Add(_report);
            buttons.Children.Add(_json);
            buttons.Children.Add(close);
            body.Children.Add(buttons);
            Content = body;
        }

        private void Run_Click(object sender, RoutedEventArgs e)
        {
            _session.Run(Calculate, ShowResult, busy =>
            {
                _run.IsEnabled = _format.IsEnabled = !busy;
                _report.IsEnabled = _json.IsEnabled = !busy && _scene != null;
                if (!busy) return;
                _scene = null;
                _sheets = null;
                _status.Text = "Ожидание Revit…";
                _diagnostics.Visibility = System.Windows.Visibility.Collapsed;
            }, error => _status.Text = error);
        }

        private static (List<ExportElementOnSheetExcell> Sheets, string Diagnostics, WallScene Scene) Calculate(UIDocument doc)
        {
            var notes = new List<string>();
            var trace = new WallAnalysis(doc.Document);
            var report = CalcInsulationCommand.BuildReport(doc.Document, notes, trace);
            foreach (var group in report.Sheets.SelectMany(sheet => sheet.exportStringDoubleDatas))
                for (int i = 0; i < group.Count; i++)
                    group[i] = new WallReportRow(group[i]);

            var scene = WallScene.Capture(doc.Document, report.Walls, true);
            scene.Analysis = trace.Capture(scene, report.Walls, notes);
            scene.AddCoolingContext(report.Walls, trace);
            var ids = report.Walls.Where(wall => wall.ElementId != null).Select(wall => wall.ElementId).ToList();
            if (ids.Count > 0)
            {
                doc.Selection.SetElementIds(ids);
                try { doc.ShowElements(ids); }
                catch (Exception ex) { notes.Add("Не удалось показать стены на виде. " + ex.Message); }
            }
            return (report.Sheets, string.Join(Environment.NewLine, notes.Distinct()), scene);
        }

        private void ShowResult((List<ExportElementOnSheetExcell> Sheets, string Diagnostics, WallScene Scene) result)
        {
            _scene = result.Scene;
            _sheets = result.Sheets;
            _status.Text = $"Учтено стен — {_scene.ReportedCount}. Выберите формат и нажмите «Отчёт».";
            _diagnostics.Text = result.Diagnostics;
            _diagnostics.Visibility = string.IsNullOrEmpty(result.Diagnostics) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        }

        private void Report_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            string format = (string)_format.SelectedItem;
            try
            {
                if (sender == _json || format == JsonOnly)
                {
                    var message = _scene.Analysis.SaveAs(this);
                    if (message != null) _status.Text = message;
                    return;
                }
                string html = null, excel = null;
                if (format != ExcelOnly)
                {
                    html = WallScene.ChoosePath(this, true);
                    if (html == null) return;
                }
                if (format != HtmlOnly)
                {
                    var file = new Microsoft.Win32.SaveFileDialog
                    {
                        Title = "Сохранить ведомость теплоизоляции",
                        Filter = "Excel (*.xlsx)|*.xlsx", FileName = "ТеплоизолСтен.xlsx",
                    };
                    if (file.ShowDialog(this) != true) return;
                    excel = file.FileName;
                }
                _status.Text = html != null ? _scene.Save(html) : $"Учтено стен — {_scene.ReportedCount}.";
                if (excel == null) return;
                ExcelGroupExporter.Exporter(_sheets, "ТеплоизолСтен", excel);
                _status.Text += Environment.NewLine + "Excel · " + excel;
            }
            catch (Exception error)
            {
                _status.Text += Environment.NewLine + "Ошибка выгрузки. " + error.Message;
            }
        }
    }

    /// <summary>Размеры частей балконного блока (метры).</summary>
    internal sealed class BalconyBlockParts
    {
        public bool Found;
        public double TotalWidthM;
        public double DoorWidthM;
        public double WindowWidthM;
        public double WindowSillM;
        public double WindowHeightM;
    }

    /// <summary>
    /// Извлекает из семейства балконного блока дверную и оконную части.
    /// Порядок попыток: вложенная дверь (общее вложенное семейство, категория «Двери»)
    /// → параметры семейства («Ширина двери», «Ширина окна», «Высота окна», подоконник)
    /// → геометрия (горизонтальная грань подоконника).
    /// Все размеры меряются в локальных осях блока: X — по ширине, Z — вверх.
    /// </summary>
    internal static class BalconyBlockAnalyzer
    {
        private const double MinPartM = 0.15;

        internal static BalconyBlockParts Analyze(ECDoorOrWindow opening, WallAnalysis trace = null)
        {
            var parts = new BalconyBlockParts();
            if (opening == null || opening.Element == null) return parts;

            var block = opening.Element as FamilyInstance;
            if (block == null) return parts;

            double totalWidthM = opening.LengthM;
            if (totalWidthM <= 0) return parts;

            // Геометрия может быть недоступна (символические семейства) — тогда
            // работаем только по вложенной двери и параметрам.
            BlockGeometry geometry = ReadGeometry(block);

            // 1) Вложенная дверь (если семейство двери общее — shared).
            double doorWidthM = 0;
            FamilyInstance door = FindNestedDoor(block);
            if (door != null) doorWidthM = GetDoorWidthM(door, block);
            double nestedDoorWidthM = doorWidthM;

            // 2) Параметры семейства (экземпляра и типоразмера).
            if (doorWidthM <= 0) doorWidthM = FindParameterM(block, "двер", "шир");
            if (doorWidthM <= 0) doorWidthM = FindParameterM(block, "door", "width");

            double windowWidthM = FindParameterM(block, "окн", "шир");
            if (windowWidthM <= 0) windowWidthM = FindParameterM(block, "window", "width");

            double windowHeightM = FindParameterM(block, "окн", "выс");
            if (windowHeightM <= 0) windowHeightM = FindParameterM(block, "window", "height");

            double sillM = FindSillParameterM(block);

            // 3) Геометрия: самый низкий подоконник (грань уже ширины блока).
            double sillFromGeometryM;
            double windowFromGeometryM;
            FindSill(geometry, totalWidthM, doorWidthM, out sillFromGeometryM, out windowFromGeometryM);
            trace?.BalconyBlocks.Add(new
            {
                OpeningId = opening.Id, NestedDoorId = door?.Id.Value, NestedDoorUniqueId = door?.UniqueId,
                NestedDoorTypeId = door?.GetTypeId()?.Value, NestedDoorName = door?.Name, NestedDoorWidthM = nestedDoorWidthM,
                TotalWidthM = totalWidthM, DoorWidthM = doorWidthM, WindowWidthM = windowWidthM,
                WindowHeightM = windowHeightM, SillM = sillM, MinPartM,
                GeometryLocalFt = geometry, SillFromGeometryM = sillFromGeometryM, WindowFromGeometryM = windowFromGeometryM
            });

            if (windowWidthM <= MinPartM && windowFromGeometryM > MinPartM) windowWidthM = windowFromGeometryM;
            if (windowWidthM <= MinPartM && doorWidthM > MinPartM) windowWidthM = totalWidthM - doorWidthM;
            if (doorWidthM <= MinPartM && windowWidthM > MinPartM) doorWidthM = totalWidthM - windowWidthM;

            if (doorWidthM <= MinPartM || windowWidthM <= MinPartM) return parts;
            if (doorWidthM + windowWidthM > totalWidthM + 0.15) return parts;

            bool sillKnown = sillM > 0;
            if (!sillKnown && windowHeightM > 0 && opening.HeightM > 0)
            {
                sillM = Math.Max(0, opening.HeightM - windowHeightM);
                sillKnown = true;
            }
            if (!sillKnown) sillM = sillFromGeometryM;

            parts.TotalWidthM = totalWidthM;
            parts.DoorWidthM = doorWidthM;
            parts.WindowWidthM = windowWidthM;
            parts.WindowSillM = Math.Max(0, sillM);
            parts.WindowHeightM = windowHeightM > 0
                ? windowHeightM
                : Math.Max(0, opening.HeightM - parts.WindowSillM);
            parts.Found = true;
            return parts;
        }

        // ---------- вложенная дверь ----------

        private static FamilyInstance FindNestedDoor(FamilyInstance block)
        {
            try
            {
                foreach (ElementId id in block.GetSubComponentIds())
                {
                    var sub = block.Document.GetElement(id) as FamilyInstance;
                    if (sub == null || sub.Category == null) continue;
                    if (sub.Category.BuiltInCategory == BuiltInCategory.OST_Doors) return sub;
                }
            }
            catch (Exception)
            {
                // Нет доступа к вложенным элементам — работаем через параметры/геометрию.
            }
            return null;
        }

        private static double GetDoorWidthM(FamilyInstance door, FamilyInstance block)
        {
            Parameter width = door.get_Parameter(BuiltInParameter.DOOR_WIDTH);
            if (width != null && width.HasValue && width.StorageType == StorageType.Double)
            {
                double value = UnitUtils.ConvertFromInternalUnits(width.AsDouble(), UnitTypeId.Meters);
                if (value > MinPartM) return value;
            }

            Transform inverse;
            try { inverse = block.GetTransform().Inverse; }
            catch (Exception) { return 0; }

            GeometryElement geometry = door.get_Geometry(CreateOptions());
            if (geometry == null) return 0;

            var solids = new List<Solid>();
            CollectSolids(geometry, solids);

            double minX = double.MaxValue;
            double maxX = double.MinValue;
            foreach (var solid in solids)
            {
                foreach (Face face in solid.Faces)
                {
                    Mesh mesh = face.Triangulate(0.2);
                    if (mesh == null) continue;
                    for (int i = 0; i < mesh.Vertices.Count; i++)
                    {
                        double x = inverse.OfPoint(mesh.Vertices[i]).X;
                        minX = Math.Min(minX, x);
                        maxX = Math.Max(maxX, x);
                    }
                }
            }
            if (minX == double.MaxValue) return 0;
            return UnitUtils.ConvertFromInternalUnits(maxX - minX, UnitTypeId.Meters);
        }

        // ---------- геометрия ----------

        private sealed class BlockFace
        {
            public double Z;
            public double MinX;
            public double MaxX;
            public double Area;
            public double Width { get { return MaxX - MinX; } }
        }

        private sealed class BlockGeometry
        {
            public double MinZ = double.MaxValue;
            public double MaxZ = double.MinValue;
            public readonly List<BlockFace> HorizontalFaces = new List<BlockFace>();
        }

        private static Options CreateOptions()
        {
            return new Options
            {
                ComputeReferences = false,
                IncludeNonVisibleObjects = false,
                DetailLevel = ViewDetailLevel.Fine
            };
        }

        private static BlockGeometry ReadGeometry(FamilyInstance block)
        {
            Transform inverse;
            try { inverse = block.GetTransform().Inverse; }
            catch (Exception) { return null; }

            GeometryElement element = block.get_Geometry(CreateOptions());
            if (element == null) return null;

            var solids = new List<Solid>();
            CollectSolids(element, solids);
            if (solids.Count == 0) return null;

            var geometry = new BlockGeometry();
            foreach (var solid in solids)
            {
                foreach (Face face in solid.Faces)
                {
                    Mesh mesh = face.Triangulate(0.2);
                    if (mesh == null) continue;

                    double minX = double.MaxValue;
                    double maxX = double.MinValue;
                    double minZ = double.MaxValue;
                    double maxZ = double.MinValue;
                    for (int i = 0; i < mesh.Vertices.Count; i++)
                    {
                        XYZ local = inverse.OfPoint(mesh.Vertices[i]);
                        minX = Math.Min(minX, local.X);
                        maxX = Math.Max(maxX, local.X);
                        minZ = Math.Min(minZ, local.Z);
                        maxZ = Math.Max(maxZ, local.Z);
                    }
                    if (minX == double.MaxValue) continue;

                    geometry.MinZ = Math.Min(geometry.MinZ, minZ);
                    geometry.MaxZ = Math.Max(geometry.MaxZ, maxZ);

                    var planar = face as PlanarFace;
                    if (planar == null) continue;
                    if (Math.Abs(planar.FaceNormal.Z) < 0.9) continue;
                    if (maxZ - minZ > UnitUtils.ConvertToInternalUnits(0.02, UnitTypeId.Meters)) continue;

                    geometry.HorizontalFaces.Add(new BlockFace
                    {
                        Z = (minZ + maxZ) * 0.5,
                        MinX = minX,
                        MaxX = maxX,
                        Area = planar.Area
                    });
                }
            }

            if (geometry.MinZ == double.MaxValue) return null;
            return geometry;
        }

        private static void CollectSolids(GeometryElement geometry, List<Solid> solids)
        {
            if (geometry == null) return;
            foreach (GeometryObject obj in geometry)
            {
                var solid = obj as Solid;
                if (solid != null)
                {
                    if (solid.Faces.Size > 0) solids.Add(solid);
                    continue;
                }
                var instance = obj as GeometryInstance;
                if (instance != null) CollectSolids(instance.GetInstanceGeometry(), solids);
            }
        }

        /// <summary>
        /// Находит подоконник оконной части: самая низкая горизонтальная грань блока,
        /// которая уже всей ширины и (если известна ширина двери) совпадает с шириной окна.
        /// </summary>
        private static void FindSill(BlockGeometry geometry, double totalWidthM, double doorWidthM,
            out double sillM, out double windowWidthM)
        {
            sillM = 0;
            windowWidthM = 0;
            if (geometry == null) return;

            double totalFt = UnitUtils.ConvertToInternalUnits(totalWidthM, UnitTypeId.Meters);
            double expectedWindowFt = doorWidthM > MinPartM
                ? totalFt - UnitUtils.ConvertToInternalUnits(doorWidthM, UnitTypeId.Meters)
                : 0;
            double minSillFt = UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters);
            double topGapFt = UnitUtils.ConvertToInternalUnits(0.10, UnitTypeId.Meters);
            double minPartFt = UnitUtils.ConvertToInternalUnits(MinPartM, UnitTypeId.Meters);
            double widthToleranceFt = UnitUtils.ConvertToInternalUnits(0.12, UnitTypeId.Meters);

            BlockFace best = null;
            foreach (var face in geometry.HorizontalFaces)
            {
                if (face.Z < geometry.MinZ + minSillFt) continue;     // порог/низ двери
                if (face.Z > geometry.MaxZ - topGapFt) continue;      // верх блока
                if (face.Width < minPartFt) continue;                 // мелкая деталь
                if (face.Width > totalFt * 0.95) continue;            // на всю ширину — не подоконник
                if (face.Area < 0.05) continue;                       // кв. футы
                if (expectedWindowFt > 0
                    && Math.Abs(face.Width - expectedWindowFt) > widthToleranceFt) continue;

                if (best == null) { best = face; continue; }
                if (face.Z < best.Z - 0.001) { best = face; continue; }
                if (Math.Abs(face.Z - best.Z) <= 0.01 && face.Width > best.Width) best = face;
            }

            if (best == null) return;
            sillM = UnitUtils.ConvertFromInternalUnits(best.Z - geometry.MinZ, UnitTypeId.Meters);
            windowWidthM = UnitUtils.ConvertFromInternalUnits(best.Width, UnitTypeId.Meters);
        }

        // ---------- параметры ----------

        private static double FindSillParameterM(FamilyInstance block)
        {
            double value = FindParameterM(block, "подоконник", null);
            if (value > 0) return value;
            value = FindParameterM(block, "низ", "окн");
            if (value > 0) return value;
            value = FindParameterM(block, "отметк", "окн");
            if (value > 0) return value;
            return FindParameterM(block, "sill", null);
        }

        private static double FindParameterM(FamilyInstance block, string token1, string token2)
        {
            return ReadLengthM(FindParameter(block, token1, token2));
        }

        private static Parameter FindParameter(FamilyInstance block, string token1, string token2)
        {
            Parameter best = null;
            int bestScore = int.MaxValue;
            foreach (Parameter parameter in EnumerateParameters(block))
            {
                if (parameter == null || parameter.Definition == null) continue;
                string name = parameter.Definition.Name;
                if (string.IsNullOrEmpty(name)) continue;

                string lower = name.ToLowerInvariant();
                if (!lower.Contains(token1)) continue;
                if (token2 != null && !lower.Contains(token2)) continue;
                if (parameter.StorageType != StorageType.Double
                    && parameter.StorageType != StorageType.Integer
                    && parameter.StorageType != StorageType.String) continue;

                int score = name.Length;
                if (lower.Contains("в свету")) score += 100;
                if (lower.Contains("проем") || lower.Contains("проём")) score += 100;
                if (lower.Contains("от пола") || lower.Contains("от уровня")) score += 100;
                if (parameter.StorageType != StorageType.Double) score += 10;
                if (score < bestScore)
                {
                    bestScore = score;
                    best = parameter;
                }
            }
            return best;
        }

        private static IEnumerable<Parameter> EnumerateParameters(FamilyInstance element)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter == null || !parameter.HasValue || parameter.Definition == null) continue;
                string name = parameter.Definition.Name;
                if (!string.IsNullOrEmpty(name) && seen.Add(name)) yield return parameter;
            }

            FamilySymbol symbol = element.Symbol;
            if (symbol == null) yield break;
            foreach (Parameter parameter in symbol.Parameters)
            {
                if (parameter == null || !parameter.HasValue || parameter.Definition == null) continue;
                string name = parameter.Definition.Name;
                if (!string.IsNullOrEmpty(name) && seen.Add(name)) yield return parameter;
            }
        }

        private static double ReadLengthM(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return 0;

            double raw;
            if (parameter.StorageType == StorageType.Double)
            {
                raw = parameter.AsDouble();
            }
            else if (parameter.StorageType == StorageType.Integer)
            {
                raw = parameter.AsInteger();
            }
            else if (parameter.StorageType == StorageType.String)
            {
                return OpeningLineRules.ParseTextLengthM(parameter.AsString());
            }
            else
            {
                return 0;
            }

            if (Math.Abs(raw) < 1e-9) return 0;

            ForgeTypeId dataType = null;
            try { dataType = parameter.Definition.GetDataType(); }
            catch (Exception) { dataType = null; }

            if (dataType != null && dataType == SpecTypeId.Length)
                return Math.Abs(UnitUtils.ConvertFromInternalUnits(raw, UnitTypeId.Meters));

            // Параметр-число: больше 10 — миллиметры, иначе метры.
            if (Math.Abs(raw) > 10) return Math.Abs(raw) / 1000.0;
            return Math.Abs(raw);
        }
    }

    /// <summary>
    /// Типы линейных элементов для учёта откосов, примыканий и низа витражей.
    /// 
    /// Базовые элементы (применяются всегда):
    /// Line1 — боковые и нижние откосы в кирпиче/газобетоне.
    ///         В жилых помещениях: окна и балконные двери (у балконных дверей учитываются только боковые откосы).
    ///         В местах общего пользования: окна и витражные двери лестнично-лифтового узла.
    ///         В нежилых помещениях: витражные окна и витражные двери.
    /// Line2 — верхний откос с перемычкой.
    ///         В жилых помещениях применяется к окнам, включая балконные блоки.
    /// Line3 — боковые и нижние откосы в монолитных стенах.
    /// Line4 — нижний откос балконного блока (только для жилых помещений).
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line5 — примыкание балконной плиты к кирпичной/газобетонной стене.
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line6 — примыкание балконной плиты к монолитной стене.
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line7 — низ витражей и витражных дверей на 1-м этаже.
    /// 
    /// Дополнительные элементы (применяются только при штукатурном фасаде на балконах):
    /// Line8 — боковые и нижние откосы в кирпиче/газобетоне для балконных окон и дверей.
    ///         Нижние откосы учитываются только у окон.
    ///         Если окно на балконе не в пол — нижний откос учитывается.
    ///         Если окно в пол — нижний откос не учитывается.
    /// Line9 — боковые и нижние откосы в монолитных стенах (на балконах).
    /// </summary>
    public enum ELineElement
    {
        None = 0,
        Line1 = 1,
        Line2 = 2,
        Line3 = 3,
        Line4 = 4,
        Line5 = 5,
        Line6 = 6,
        Line7 = 7,
        Line8 = 8,
        Line9 = 9,
        Line10 = 10,
        Line11 = 11,
        Line12 = 12,
    }

    /// <summary>Категория помещения для правил линейных элементов.</summary>
    public enum OpeningRoomKind
    {
        Unknown = 0,
        Living = 1,
        NonLiving = 2,
    }

    /// <summary>Тип наружного фасада — от него зависят Line8 и Line9.</summary>
    public enum OpeningFacadeKind
    {
        Unknown = 0,
        Plaster = 1,
        VentFacade = 2,
    }

    /// <summary>Материал несущей стены проёма.</summary>
    public enum OpeningWallMaterial
    {
        Unknown = 0,
        Masonry = 1,
        Monolith = 2,
    }

    /// <summary>
    /// Исходные данные для расчёта линейных элементов одного проёма.
    /// Заполняется в <see cref="CalcInsulationCommand"/> из данных Revit.
    /// </summary>
    public sealed class OpeningLineContext
    {
        public ETypeInsidersWalls Type;
        public OpeningRoomKind RoomKind;
        public OpeningFacadeKind Facade;
        /// <summary>В проёме есть кирпичная или газобетонная стена.</summary>
        public bool MasonryWalls;
        /// <summary>В проёме есть монолитная стена.</summary>
        public bool MonolithWalls;
        /// <summary>Материал стены под проёмом — куда отнести нижний откос.</summary>
        public OpeningWallMaterial BottomMaterial;
        /// <summary>Проём выходит на балкон или лоджию.</summary>
        public bool BalconySide;
        /// <summary>Окно семейства «Балконный блок» (в нём обычно есть дверь).</summary>
        public bool BalconyBlock;
        /// <summary>Дверь на балкон или лоджию.</summary>
        public bool BalconyDoor;
        /// <summary>Балконный блок: ширина дверной части (м), 0 — не извлечена.</summary>
        public double BlockDoorWidthM;
        /// <summary>Балконный блок: ширина оконной части (м), 0 — не извлечена.</summary>
        public double BlockWindowWidthM;
        /// <summary>Балконный блок: низ оконной части над полом (м), 0 — окно «в пол».</summary>
        public double BlockWindowSillM;
        /// <summary>Балконный блок: высота оконной части (м).</summary>
        public double BlockWindowHeightM;
        /// <summary>Витраж, витражное окно или витражная дверь.</summary>
        public bool VitrageLike;
        /// <summary>Есть нижний откос: проём не «в пол».</summary>
        public bool BottomSlope;
        /// <summary>Есть верхний откос: проём не доходит до верха стены.</summary>
        public bool TopSlope;
        /// <summary>Проём на 1-м этаже.</summary>
        public bool FirstFloor;
        public double LengthM;
        public double HeightM;
    }

    /// <summary>Длины линейных элементов, посчитанные для одного проёма.</summary>
    public sealed class LineLengths
    {
        private readonly double[] _values = new double[13];

        public double this[ELineElement line]
        {
            get
            {
                int index = (int)line;
                return index >= 0 && index < _values.Length ? _values[index] : 0.0;
            }
            private set
            {
                int index = (int)line;
                if (index >= 0 && index < _values.Length) _values[index] = value;
            }
        }

        public void Add(ELineElement line, double lengthM)
        {
            if (lengthM > 0) this[line] = this[line] + lengthM;
        }
    }

    /// <summary>
    /// Правила заполнения <see cref="ECDoorOrWindow.ECLineElements"/>.
    /// Чистая логика без Revit API: на входе <see cref="OpeningLineContext"/>,
    /// на выходе длины по типам <see cref="ELineElement"/>.
    /// <para>
    /// Базовые элементы: Line1 (откосы в кладке), Line2 (верхний откос с перемычкой),
    /// Line3 (откосы в монолите), Line4 (низ балконного блока), Line5/Line6 (примыкание
    /// балконной плиты), Line7 (низ витражей на 1-м этаже).
    /// </para>
    /// <para>
    /// Для проёмов, выходящих на балкон, при штукатурном фасаде Line8/Line9 заменяют
    /// Line1/Line3, а при НВФ остаются базовые Line1/Line3.
    /// </para>
    /// </summary>
    public static class OpeningLineRules
    {
        /// <summary>Длины меньше этого значения не пишем в линейные элементы (м).</summary>
        public const double LengthToleranceM = 0.001;

        internal static bool HasBottomSlope(double? bottom, double? floor, double tolerance)
        {
            return bottom.HasValue && floor.HasValue && bottom.Value - floor.Value > tolerance;
        }

        internal static bool IsOnFirstFloor(double? floor, double? bottom,
            double? firstFloor, double? nextStory, double tolerance)
        {
            if (!firstFloor.HasValue) return false;
            if (bottom.HasValue && (bottom.Value < firstFloor.Value - tolerance
                || (nextStory.HasValue && bottom.Value >= nextStory.Value))) return false;
            if (floor.HasValue) return Math.Abs(floor.Value - firstFloor.Value) <= tolerance;
            return bottom.HasValue && (nextStory.HasValue || bottom.Value <= firstFloor.Value + tolerance);
        }

        internal static double ParseTextLengthM(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            if (!double.TryParse(text.Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double value) || double.IsNaN(value) || double.IsInfinity(value))
                return 0;

            value = Math.Abs(value);
            return value > 10 ? value / 1000.0 : value;
        }

        public static LineLengths Calculate(OpeningLineContext context)
        {
            var result = new LineLengths();
            if (context == null) return result;
            if (context.LengthM <= LengthToleranceM || context.HeightM <= LengthToleranceM) return result;
            if (context.Type == ETypeInsidersWalls.None) return result;

            // Line8/Line9 заменяют Line1/Line3 у проёмов на балконе, но только при штукатурном фасаде.
            bool useBalconyLines = context.BalconySide && context.Facade == OpeningFacadeKind.Plaster;

            if (context.Type == ETypeInsidersWalls.Vitrage)
            {
                // У витража нет обычных откосов-«отливов»: только боковые примыкания и низ на 1-м этаже.
                AddSlopes(result, context, useBalconyLines, 0.0);
                if (context.TopSlope) result.Add(ELineElement.Line2, context.LengthM);
                if (context.FirstFloor) result.Add(ELineElement.Line7, context.LengthM);
                return result;
            }

            if (context.Type == ETypeInsidersWalls.Door)
            {
                if (context.BalconyDoor || context.BalconyBlock)
                {
                    // Балконный блок (окно с дверью): только боковые откосы,
                    // низ — отдельный элемент Line4, плюс примыкание плиты Line5/Line6.
                    AddSlopes(result, context, useBalconyLines, 0.0);
                    result.Add(ELineElement.Line4, context.LengthM);
                    AddBalconySlabJunction(result, context);
                    return result;
                }

                // Двери в жилых помещениях не учитываем. В нежилых помещениях и МОП
                // это витражные двери — у них только боковые откосы (и низ на 1-м этаже).
                if (context.RoomKind == OpeningRoomKind.Living) return result;

                AddSlopes(result, context, useBalconyLines, 0.0);
                if (context.TopSlope) result.Add(ELineElement.Line2, context.LengthM);
                if (context.VitrageLike && context.FirstFloor) result.Add(ELineElement.Line7, context.LengthM);
                return result;
            }

            // --- Окно ---
            // Нижний откос обычного окна; у балконного блока его заменяет Line4,
            // у витражного окна — Line7 на 1-м этаже.
            double bottomLengthM = 0.0;
            if (!context.BalconyBlock && !context.VitrageLike && context.BottomSlope)
                bottomLengthM = context.LengthM;

            AddSlopes(result, context, useBalconyLines, bottomLengthM);

            if (context.TopSlope)
                result.Add(ELineElement.Line2, context.LengthM);

            if (context.BalconyBlock)
            {
                AddBalconyBlockBottom(result, context);
                AddBalconySlabJunction(result, context);
            }

            // Нижний откос у проёма может быть только один: Line4 у блока, Line7 у витража.
            if (context.VitrageLike && context.FirstFloor && !context.BalconyBlock)
                result.Add(ELineElement.Line7, context.LengthM);

            return result;
        }

        /// <summary>
        /// Боковые откосы (и нижний, если он не выделен в Line4/Line7).
        /// Если в проёме встречаются и кладка, и монолит, откосы делятся по одному на материал.
        /// </summary>
        private static void AddSlopes(LineLengths result, OpeningLineContext context,
            bool useBalconyLines, double bottomLengthM)
        {
            bool masonry = context.MasonryWalls;
            bool monolith = context.MonolithWalls;
            if (!masonry && !monolith) masonry = true; // материал не определён — считаем как кладку

            double masonrySides;
            double monolithSides;
            if (masonry && monolith) { masonrySides = 1; monolithSides = 1; }
            else if (masonry) { masonrySides = 2; monolithSides = 0; }
            else { masonrySides = 0; monolithSides = 2; }

            double masonryLength = masonrySides * context.HeightM;
            double monolithLength = monolithSides * context.HeightM;

            if (bottomLengthM > 0)
            {
                if (context.BottomMaterial == OpeningWallMaterial.Monolith && monolith)
                    monolithLength += bottomLengthM;
                else if (masonry)
                    masonryLength += bottomLengthM;
                else
                    monolithLength += bottomLengthM;
            }

            if (useBalconyLines)
            {
                result.Add(ELineElement.Line8, masonryLength);
                result.Add(ELineElement.Line9, monolithLength);
            }
            else
            {
                result.Add(ELineElement.Line1, masonryLength);
                result.Add(ELineElement.Line3, monolithLength);
            }
        }

        /// <summary>Примыкание балконной плиты: Line5 для кладки, Line6 для монолита.</summary>
        private static void AddBalconySlabJunction(LineLengths result, OpeningLineContext context)
        {
            if (context.BottomMaterial == OpeningWallMaterial.Monolith)
                result.Add(ELineElement.Line6, context.LengthM);
            else
                result.Add(ELineElement.Line5, context.LengthM);
        }

        /// <summary>
        /// Низ балконного блока. В семействе блока есть дверная и оконная части:
        /// если окно «в пол» (по высоте как дверь) — Line4 по всей ширине блока;
        /// если окно с подоконником — Line4 только по ширине двери, а низ окна
        /// уходит в базовый откос Line1/Line3.
        /// Если части не извлечены — Line4 по всей ширине (прежнее поведение).
        /// </summary>
        private static void AddBalconyBlockBottom(LineLengths result, OpeningLineContext context)
        {
            double totalWidthM = context.LengthM;
            double doorWidthM = context.BlockDoorWidthM;
            double windowWidthM = context.BlockWindowWidthM;

            bool partsKnown = doorWidthM > LengthToleranceM
                && windowWidthM > LengthToleranceM
                && doorWidthM + windowWidthM <= totalWidthM + 0.15
                && doorWidthM < totalWidthM - LengthToleranceM;

            if (!partsKnown)
            {
                result.Add(ELineElement.Line4, totalWidthM);
                return;
            }

            bool windowToFloor;
            if (context.BlockWindowSillM > 0)
                windowToFloor = context.BlockWindowSillM <= 0.05;
            else if (context.BlockWindowHeightM > 0 && context.HeightM > 0)
                windowToFloor = context.BlockWindowHeightM >= context.HeightM - 0.05;
            else
                windowToFloor = true; // части не извлечены — Line4 по всей ширине

            if (windowToFloor)
            {
                // Окно такой же высоты, что и дверь: низ блока — вся ширина (дверь + окно).
                result.Add(ELineElement.Line4, totalWidthM);
                return;
            }

            // Окно не «в пол»: низ двери — Line4, низ окна — базовый откос.
            result.Add(ELineElement.Line4, doorWidthM);
            AddBlockWindowBottom(result, context, windowWidthM);
        }

        /// <summary>
        /// Низ оконной части блока — в базовый откос по материалу стены (Line1/Line3),
        /// по уточнению — не в Line8/Line9.
        /// </summary>
        private static void AddBlockWindowBottom(LineLengths result, OpeningLineContext context, double widthM)
        {
            if (context.BottomMaterial == OpeningWallMaterial.Monolith && context.MonolithWalls)
                result.Add(ELineElement.Line3, widthM);
            else if (context.MasonryWalls)
                result.Add(ELineElement.Line1, widthM);
            else if (context.MonolithWalls)
                result.Add(ELineElement.Line3, widthM);
            else
                result.Add(ELineElement.Line1, widthM);
        }

        /// <summary>
        /// Уровень называется как 1-й этаж: «1 этаж», «1-й этаж», «Этаж 1», «Первый этаж».
        /// «11 этаж» и подобные не подходят.
        /// </summary>
        public static bool IsFirstFloorName(string name)
        {
            if (string.IsNullOrEmpty(name) || IsBasementName(name)) return false;
            string lower = name.ToLowerInvariant().Replace('ё', 'е');
            if (lower.Contains("первый") && lower.Contains("этаж")) return true;
            if (Regex.IsMatch(lower, @"(?<!\d)1\s*[.\-]?\s*(?:й|ый)?\s*этаж")) return true;
            if (Regex.IsMatch(lower, @"этаж\s*[.\-]?\s*(?<!\d)1(?!\d)")) return true;
            return false;
        }

        internal static bool IsStoryName(string name)
        {
            if (string.IsNullOrEmpty(name) || IsBasementName(name)) return false;
            return IsFirstFloorName(name) || Regex.IsMatch(name,
                @"(?<!\d)\d+\s*[.\-]?\s*(?:й|ый)?\s*этаж|этаж\s*[.№:]?\s*\d+", RegexOptions.IgnoreCase);
        }

        /// <summary>Подвал, цоколь, техподполье, паркинг — это не 1-й этаж.</summary>
        public static bool IsBasementName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            return lower.Contains("подвал") || lower.Contains("цоколь")
                || lower.Contains("техподполь") || lower.Contains("паркинг")
                || lower.Contains("автостоянк")
                || Regex.IsMatch(lower, @"(?<!\d)[-−]\s*\d+\s*[.\-]?\s*(?:й|ый)?\s*этаж|этаж\s*[.№:]?\s*[-−]\s*\d+");
        }

        /// <summary>
        /// Категория помещения по ADSK_Тип помещения: 1 — жилое, 2 — нежилое,
        /// 3 — лоджия, 4 — балкон. Если тип не заполнен — по имени («Комната» — жилое).
        /// </summary>
        public static OpeningRoomKind ClassifyRoom(string typeOfRoom, string roomName, string nameFromParam)
        {
            string type = typeOfRoom == null ? "" : typeOfRoom.Trim();
            string lowerType = type.ToLowerInvariant();
            if (lowerType.Contains("нежил")) return OpeningRoomKind.NonLiving;
            if (lowerType.Contains("жил")) return OpeningRoomKind.Living;
            if (IsCode(type, "1")) return OpeningRoomKind.Living;
            if (IsCode(type, "2") || IsCode(type, "3") || IsCode(type, "4"))
                return OpeningRoomKind.NonLiving;

            string name = ((roomName ?? "") + " " + (nameFromParam ?? "")).ToLowerInvariant();
            if (name.Contains("комната")) return OpeningRoomKind.Living;
            return OpeningRoomKind.Unknown;
        }

        /// <summary>Проверяет код вида «1», «1-жилое», «1. Жилое».</summary>
        private static bool IsCode(string value, string code)
        {
            if (string.IsNullOrEmpty(value)) return false;
            string trimmed = value.Trim();
            if (trimmed == code) return true;
            if (!trimmed.StartsWith(code)) return false;
            return !char.IsDigit(trimmed[code.Length]);
        }

        /// <summary>Имя комнаты указывает на балкон или лоджию.</summary>
        public static bool IsBalconyName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string lower = name.ToLowerInvariant();
            return lower.Contains("балкон") || lower.Contains("лоджия");
        }

        /// <summary>Имя семейства балконного блока, например «ЕС_Балконный блок 2Б.1».</summary>
        public static bool IsBalconyBlockName(string name)
        {
            return !string.IsNullOrEmpty(name)
                && name.IndexOf("балконный блок", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Имя элемента указывает на витраж.</summary>
        public static bool IsVitrageName(string name)
        {
            return !string.IsNullOrEmpty(name)
                && name.IndexOf("витраж", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
