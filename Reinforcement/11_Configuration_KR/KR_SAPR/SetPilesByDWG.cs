using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using Autodesk.Revit.DB.Structure;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    //для корректировки позиций
    public interface IPileCorrect
    {
        double initialX { get; set; }
        double initialY { get; set; }

        //int initialXint { get; set; }
        //int initialYint { get; set; }


        double itogX { get; set; }
        double itogY { get; set; }

        bool intersect { get; set; }
        bool zapretChangeCoord { get; set; }
        double intersectDist { get; set; }
        HashSet<IPileCorrect> PilesSosed { get; set; }
    }


[Transaction(TransactionMode.Manual)]
    public class SetPilesByDWG : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication application = commandData.Application;
            UIDocument uiDocument = application.ActiveUIDocument;
            if (uiDocument == null || uiDocument.Document.IsFamilyDocument)
            {
                message = "Откройте проект Revit.";
                return Result.Cancelled;
            }

            try
            {
                RevitModelessWindow.Show(application, session =>
                    new PileDWGSettingsWindow(session, DwgPileService.ReadChoices(uiDocument)));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }

        public static HashSet<IPileCorrect> MethodDepthPile(HashSet<IPileCorrect> piles, double minDist = 900, double roundingStep = 50, bool applyRounding=false, double minChangeThreshold = 2.0)
        {

            // Если roundingStep = 0 или applyRounding = false, округление не применяется
            if (applyRounding && roundingStep > 0)
            {
                // Начальное округление координат до заданного шага
                foreach (var pile in piles)
                {
                    pile.itogX = Math.Round(pile.initialX / roundingStep) * roundingStep;
                    pile.itogY = Math.Round(pile.initialY / roundingStep) * roundingStep;
                }
            }
            else
            {
                // Без округления используем исходные координаты
                foreach (var pile in piles)
                {
                    pile.itogX = pile.initialX;
                    pile.itogY = pile.initialY;
                }
            }

            var distNeighbor = 3 * minDist;
            var pileList = piles.ToList();
            var intersectingPiles = new Dictionary<IPileCorrect, HashSet<IPileCorrect>>();

            bool recalculateNeighbors = true;
            int iteration = 0;
            int maxIterations = 100;

            while (iteration < maxIterations)
            {
                iteration++;
                intersectingPiles.Clear();

                foreach (var pile in piles)
                {
                    pile.intersect = false;
                    pile.zapretChangeCoord = false;
                    pile.intersectDist = 0;
                }

                // Пересчет соседей
                if (recalculateNeighbors)
                {
                    recalculateNeighbors = false;

                    // Очищаем списки соседей
                    foreach (var pile in piles)
                    {
                        pile.PilesSosed.Clear();
                    }

                    // Находим соседей (сваи в пределах 3 * minDist)
                    for (int i = 0; i < pileList.Count; i++)
                    {
                        var pile1 = pileList[i];
                        var coord1 = (pile1.itogX, pile1.itogY);

                        for (int j = i + 1; j < pileList.Count; j++)
                        {
                            var pile2 = pileList[j];
                            var coord2 = (pile2.itogX, pile2.itogY);

                            double dx = Math.Abs(coord2.itogX - coord1.itogX);
                            double dy = Math.Abs(coord2.itogY - coord1.itogY);

                            if (dx > distNeighbor || dy > distNeighbor) continue;

                            double distance = Math.Sqrt(dx * dx + dy * dy);

                            if (distance < distNeighbor + 1) // +1 для учета погрешности
                            {
                                pile1.PilesSosed.Add(pile2);
                                pile2.PilesSosed.Add(pile1);
                            }
                        }
                    }
                }

                // Находим пересечения
                foreach (var pile1 in piles)
                {
                    var coord1 = (pile1.itogX, pile1.itogY);

                    foreach (IPileCorrect pile2Obj in pile1.PilesSosed)
                    {
                        if (pile1 == pile2Obj) continue;

                        var pile2 = pile2Obj;
                        var coord2 = (pile2.itogX, pile2.itogY);

                        double dx = Math.Abs(coord2.itogX - coord1.itogX);
                        double dy = Math.Abs(coord2.itogY - coord1.itogY);

                        if (dx > minDist || dy > minDist) continue;

                        double distance = Math.Sqrt(dx * dx + dy * dy);

                        if (distance < minDist - 1) // -1 для учета погрешности
                        {
                            pile1.intersect = true;
                            pile2.intersect = true;

                            pile1.intersectDist = Math.Max(pile1.intersectDist, distance);
                            pile2.intersectDist = Math.Max(pile2.intersectDist, distance);

                            // Добавляем в словарь пересечений
                            if (!intersectingPiles.ContainsKey(pile1))
                                intersectingPiles[pile1] = new HashSet<IPileCorrect> { pile2 };
                            else
                                intersectingPiles[pile1].Add(pile2);

                            if (!intersectingPiles.ContainsKey(pile2))
                                intersectingPiles[pile2] = new HashSet<IPileCorrect> { pile1 };
                            else
                                intersectingPiles[pile2].Add(pile1);
                        }
                    }
                }

                // Если пересечений нет, завершаем
                if (intersectingPiles.Count == 0) break;

                // Сортируем сваи по количеству пересечений (больше пересечений -> раньше корректируем)
                var sortedPiles = intersectingPiles
                    .OrderByDescending(kvp => kvp.Value.Count)
                    .Select(kvp => kvp.Key)
                    .ToList();

                bool anyCorrectionMade = false;

                foreach (var pile in sortedPiles)
                {
                    if (!intersectingPiles.TryGetValue(pile, out var conflictingPiles) ||
                        pile.zapretChangeCoord) continue;

                    // Сохраняем текущие координаты для сравнения
                    double oldX = pile.itogX;
                    double oldY = pile.itogY;

                    // Корректируем позицию сваи
                    CorrectPilePosition(pile, conflictingPiles, minDist, roundingStep, applyRounding, minChangeThreshold);
                    pile.zapretChangeCoord = true;

                    // Проверяем, изменились ли координаты
                    if (Math.Abs(oldX - pile.itogX) + Math.Abs(oldY - pile.itogY) >= minChangeThreshold)
                    {
                        anyCorrectionMade = true;
                    }

                    // Запрещаем изменение для конфликтующих свай в этой итерации
                    foreach (var other in conflictingPiles)
                    {
                        other.zapretChangeCoord = true;
                    }
                }

                // Если в этой итерации не было сделано ни одной коррекции, выходим
                if (!anyCorrectionMade) break;

                // После обработки всех свай сбрасываем флаги запрета для следующей итерации
                foreach (var pile in piles)
                {
                    pile.zapretChangeCoord = false;
                }

                // Пересчитываем соседей на следующей итерации
                recalculateNeighbors = true;
            }

            return piles;


            //return HashPileDataCorrect;

        }

        private static void CorrectPilePosition(IPileCorrect pile,
                                HashSet<IPileCorrect> conflictingPiles,
                                double minDist,
                                double roundingStep,
                                bool applyRounding,
                                              double minChangeThreshold = 2.0)
        {
            // Проверяем, есть ли вообще конфликты
            if (conflictingPiles == null || conflictingPiles.Count == 0) return;
            // Векторный подход: вычисляем результирующий вектор смещения
            double totalDx = 0;
            double totalDy = 0;
            int count = 0;

            foreach (var other in conflictingPiles)
            {
                double dx = pile.itogX - other.itogX;
                double dy = pile.itogY - other.itogY;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                if (distance < minDist && distance > 0)
                {
                    // Вычисляем необходимый сдвиг
                    double overlap = minDist - distance;
                    double pushFactor = overlap / distance;

                    totalDx += dx * pushFactor;
                    totalDy += dy * pushFactor;
                    count++;
                }
            }

            if (count == 0) return;

            // Усредняем вектор смещения
            double avgDx = totalDx / count;
            double avgDy = totalDy / count;

            
            // Проверяем, достаточно ли велико смещение для применения
            double totalChange = Math.Abs(avgDx) + Math.Abs(avgDy);
            if (totalChange < minChangeThreshold)
            {
                // Смещение слишком мало, пропускаем
                return;
            }
            // Применяем смещение
            double newX = pile.itogX + avgDx;
            double newY = pile.itogY + avgDy;
            // Если нужно, округляем координаты
            if (applyRounding && roundingStep > 0)
            {
                newX = Math.Round(newX / roundingStep) * roundingStep;
                newY = Math.Round(newY / roundingStep) * roundingStep;
            }

            // Проверяем, что новая позиция не создает новые пересечения
            if (IsValidPosition(newX, newY, pile, conflictingPiles, minDist))
            {
                pile.itogX = newX;
                pile.itogY = newY;
            }
            else
            {
                // Если позиция невалидна, ищем альтернативную позицию по спирали
                FindAlternativePosition(pile, conflictingPiles, minDist, roundingStep, applyRounding);
            }
        }

        private static bool IsValidPosition(double x, double y, IPileCorrect currentPile,
                                    HashSet<IPileCorrect> otherPiles, double minDist)
        {
            foreach (var other in otherPiles)
            {
                if (other == currentPile) continue;

                double dx = x - other.itogX;
                double dy = y - other.itogY;
                double distance = Math.Sqrt(dx * dx + dy * dy);

                if (distance < minDist - 1) // -1 для погрешности
                    return false;
            }
            return true;
        }

        private static void FindAlternativePosition(IPileCorrect pile,
                                            HashSet<IPileCorrect> conflictingPiles,
                                            double minDist,
                                            double roundingStep,
                                            bool applyRounding, double minChangeThreshold = 1)
        {
            double minDistSq = minDist * minDist;

            // Поиск по спирали от начальной позиции
            for (int radius = 1; radius <= 10; radius++) // до 10 шагов
            {
                for (int angleStep = 0; angleStep < 360; angleStep += 45) // каждые 45 градусов
                {
                    double angle = angleStep * Math.PI / 180.0;
                    double testX = pile.initialX + radius * minDist * Math.Cos(angle);
                    double testY = pile.initialY + radius * minDist * Math.Sin(angle);

                    // Округляем если нужно
                    if (applyRounding && roundingStep > 0)
                    {
                        testX = Math.Round(testX / roundingStep) * roundingStep;
                        testY = Math.Round(testY / roundingStep) * roundingStep;
                    }
                    // Проверяем минимальное изменение
                    double totalChange = Math.Abs(pile.initialX - testX) + Math.Abs(pile.initialY - testY);
                    if (totalChange < minChangeThreshold)
                    {
                        continue;
                    }
                    if (IsValidPosition(testX, testY, pile, conflictingPiles, minDist))
                    {
                        pile.itogX = testX;
                        pile.itogY = testY;
                        return;
                    }
                }
            }

            // Если не нашли подходящую позицию, оставляем как есть
        }

    }


    public class PileDataCorrect : IPileCorrect
    {
        public double initialX { get; set; } = 0;
        public double initialY { get; set; } = 0;

        //public int initialXint { get; set; } = 0; // эти нужны для итераций
        //public int initialYint { get; set; } = 0;


        public double itogX { get; set; } = 0; // эти нужны для итераций
        public double itogY { get; set; } = 0;


        //public double initialXfeet = 0;//в футах
        //public double initialYfeet = 0;
        public double initialZfeet = 0;


        public bool intersect { get; set; } = false; // пересекается ли с кем либо
        public bool zapretChangeCoord { get; set; } = false;// запрет двигать координаты если мы соседа подвигали для корректной отработки
        public double intersectDist { get; set; } = 0; // величина пересечения

        public HashSet<IPileCorrect> PilesSosed { get; set; } = new HashSet<IPileCorrect>(); // сваи соседи


        public (int Xs, int Ys) Sector = (0, 0);

        public PileDataCorrect(double initialX, double initialY, int initialXint, int initialYint, double initialZfeet)
        {
            this.initialX = initialX;
            this.initialY = initialY;

            //this.initialXint = initialXint;
            //this.initialYint = initialYint;

            this.initialZfeet = initialZfeet;

            itogX = initialX;
            itogY = initialY;
        }


    }
internal static class DwgPileService
    {
        private static readonly ForgeTypeId Millimeters = UnitTypeId.Millimeters;

        internal static DwgPileChoices ReadChoices(UIDocument uiDocument)
        {
            Document document = uiDocument.Document;
            View view = uiDocument.ActiveView;
            var imports = new List<DwgPileChoice>();
            if (view != null && FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            {
                imports = new FilteredElementCollector(document, view.Id).OfClass(typeof(ImportInstance))
                    .Cast<ImportInstance>().Where(IsDwg).Select(DescribeImport)
                    .OrderBy(choice => choice.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
            }

            var types = new FilteredElementCollector(document).OfClass(typeof(FamilySymbol))
                .OfCategory(BuiltInCategory.OST_StructuralFoundation).Cast<FamilySymbol>()
                .Where(IsPileType)
                .Select(symbol => new DwgPileChoice(symbol.Id, $"{symbol.FamilyName} · {symbol.Name}"))
                .OrderBy(choice => choice.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

            var levels = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(level => level.ProjectElevation).ThenBy(level => level.Name)
                .Select(level => new DwgPileChoice(level.Id, $"{level.Name} ({ToMm(level.ProjectElevation):0.##} мм)")).ToList();

            ElementId selected = uiDocument.Selection.GetElementIds().FirstOrDefault(id => imports.Any(item => item.Id == id));
            return new DwgPileChoices
            {
                ViewId = view?.Id,
                ViewName = view?.Name ?? "",
                Imports = imports,
                Types = types,
                Levels = levels,
                CurrentImport = selected,
                CurrentLevel = (view as ViewPlan)?.GenLevel?.Id ?? levels.FirstOrDefault()?.Id,
                SuggestedType = types.FirstOrDefault(choice =>
                    choice.Label.IndexOf("сва", StringComparison.OrdinalIgnoreCase) >= 0
                    || choice.Label.IndexOf("pile", StringComparison.OrdinalIgnoreCase) >= 0
                    || choice.Label.IndexOf("Буронабивная", StringComparison.OrdinalIgnoreCase) >= 0
                    || choice.Label.IndexOf("С 70.30-9", StringComparison.OrdinalIgnoreCase) >= 0
                    || choice.Label.IndexOf("С140.30-С", StringComparison.OrdinalIgnoreCase) >= 0)?.Id
            };
        }

        internal static DwgPileChoice PickUnderlay(UIDocument uiDocument)
        {
            Reference reference = uiDocument.Selection.PickObject(ObjectType.Element, new DwgSelectionFilter(),
                "Выберите импортированную или связанную DWG-подложку");
            return DescribeImport((ImportInstance)uiDocument.Document.GetElement(reference));
        }

        internal static string[] ReadLayers(Document document, ElementId importId, ElementId viewId) =>
            ReadPoints(document, importId, viewId).Select(point => point.Layer)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(layer => layer, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();

        internal static DwgPilePlan Analyze(Document document, DwgPileRequest request)
        {
            FamilySymbol symbol = document.GetElement(request.TypeId) as FamilySymbol;
            if (!IsPileType(symbol))
                throw new InvalidOperationException("Выберите загруженный тип фундамента с размещением по уровню.");
            var level = document.GetElement(request.LevelId) as Level;
            if (level == null) throw new InvalidOperationException("Выберите доступный уровень.");

            var source = ReadPoints(document, request.ImportId, request.ViewId);
            var filtered = source.Where(point => request.Layer == null
                || string.Equals(request.Layer, point.Layer, StringComparison.OrdinalIgnoreCase))
                .Select(point => AsCoordinates(point.Position)).ToList();
            if (filtered.Count == 0)
                throw new InvalidOperationException("На выбранном слое DWG нет объектов POINT.");

            var existing = request.SkipExisting
                ? new FilteredElementCollector(document).OfClass(typeof(FamilyInstance))
                    .OfCategory(BuiltInCategory.OST_StructuralFoundation).Cast<FamilyInstance>()
                    .Where(instance => instance.GetTypeId() == request.TypeId)
                    .Select(instance => instance.Location as LocationPoint)
                    .Where(location => location != null).Select(location => AsCoordinates(location.Point)).ToList()
                : new List<CoordElement>();

            double? fixedZ = request.UseDwgZ ? (double?)null : ToMm(level.ProjectElevation) + request.LevelOffset;
            return DwgPilePlanner.Build(filtered, existing, fixedZ, request);
        }

        internal static void Create(Document document, DwgPileRequest request, DwgPilePlan plan)
        {
            if (plan.BlockReason != null) throw new InvalidOperationException(plan.BlockReason);
            if (plan.Count == 0) return;
            if (document.IsReadOnly) throw new InvalidOperationException("Модель открыта только для чтения.");

            var symbol = (FamilySymbol)document.GetElement(request.TypeId);
            var level = (Level)document.GetElement(request.LevelId);
            var positions = plan.Positions.Select(point => new XYZ(ToFeet(point.X), ToFeet(point.Y), ToFeet(point.Z))).ToList();
            if (positions.Any(point => !XYZ.IsWithinLengthLimits(point)))
                throw new InvalidOperationException("Координаты одной или нескольких точек выходят за пределы модели Revit.");

            using (var transaction = new Transaction(document, "Расстановка свай по DWG"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не открыл транзакцию создания свай.");

                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    document.Regenerate();
                }

                var instances = new List<FamilyInstance>(positions.Count);
                foreach (XYZ position in positions)
                {
                    var instance = document.Create.NewFamilyInstance(position, symbol, level, StructuralType.Footing);
                    if (instance == null) throw new InvalidOperationException("Revit не создал экземпляр выбранного типа сваи.");
                    instances.Add(instance);
                }

                document.Regenerate();
                double tolerance = ToFeet(0.1);
                bool moved = false;
                for (int i = 0; i < instances.Count; i++)
                {
                    var instance = instances[i];
                    if (!(instance.Location is LocationPoint location) || instance.LevelId != level.Id)
                        throw new InvalidOperationException($"Revit не привязал сваю Id {instance.Id.Value} к уровню «{level.Name}».");
                    double deltaZ = positions[i].Z - location.Point.Z;
                    if (Math.Abs(deltaZ) <= tolerance) continue;
                    if (!location.Move(new XYZ(0, 0, deltaZ)))
                        throw new InvalidOperationException($"Не удалось выставить Z сваи Id {instance.Id.Value}.");
                    moved = true;
                }
                if (moved) document.Regenerate();
                for (int i = 0; i < instances.Count; i++)
                {
                    if (!(instances[i].Location is LocationPoint location)
                        || location.Point.DistanceTo(positions[i]) > tolerance)
                        throw new InvalidOperationException($"Положение сваи Id {instances[i].Id.Value} отличается от рассчитанной точки.");
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил созданные сваи.");
            }
        }

        private static bool IsDwg(ImportInstance import)
        {
            if (!(import.Document.GetElement(import.GetTypeId()) is CADLinkType type)) return false;
            string[] names = { import.Name, type.Name, import.Category?.Name ?? "" };
            if (names.Any(name => name != null && name.IndexOf(".dwg", StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            if (!import.IsLinked || !ExternalFileUtils.IsExternalFileReference(import.Document, type.Id))
                return false;
            ModelPath path = ExternalFileUtils.GetExternalFileReference(import.Document, type.Id).GetPath();
            return path != null && ModelPathUtils.ConvertModelPathToUserVisiblePath(path)
                .EndsWith(".dwg", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPileType(FamilySymbol symbol) =>
            symbol?.Category?.Id.Value == (long)BuiltInCategory.OST_StructuralFoundation
            && symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBased;

        private static DwgPileChoice DescribeImport(ImportInstance import)
        {
            string name = import.Document.GetElement(import.GetTypeId())?.Name ?? import.Name;
            return new DwgPileChoice(import.Id, $"{name} · {(import.IsLinked ? "связь" : "импорт")} · Id {import.Id.Value}");
        }

        private static List<(XYZ Position, string Layer)> ReadPoints(Document document, ElementId importId, ElementId viewId)
        {
            if (!(document.GetElement(importId) is ImportInstance import) || !IsDwg(import))
                throw new InvalidOperationException("DWG-подложка недоступна. Обновите список и выберите её заново.");
            if (!(document.GetElement(viewId) is View view))
                throw new InvalidOperationException("Вид DWG недоступен. Обновите список подложек.");

            var points = new List<(XYZ Position, string Layer)>();
            var styleNames = new Dictionary<long, string>();
            CollectPoints(import.get_Geometry(new Options { View = view }), Transform.Identity, "",
                document, styleNames, points);
            if (points.Count == 0)
                throw new InvalidOperationException("В подложке на этом виде не найдено объектов POINT.");
            return points;
        }

        private static void CollectPoints(GeometryElement geometry, Transform toModel, string inheritedLayer,
            Document document, Dictionary<long, string> styleNames, List<(XYZ Position, string Layer)> points)
        {
            if (geometry == null) return;
            foreach (GeometryObject item in geometry)
            {
                if (!(item is GeometryInstance) && !(item is Point)) continue;
                ElementId styleId = item.GraphicsStyleId;
                if (!styleNames.TryGetValue(styleId.Value, out string ownLayer))
                {
                    ownLayer = (document.GetElement(styleId) as GraphicsStyle)?.GraphicsStyleCategory?.Name ?? "";
                    styleNames.Add(styleId.Value, ownLayer);
                }
                string layer = ownLayer.Length == 0 || (ownLayer == "0" && inheritedLayer.Length != 0) ? inheritedLayer : ownLayer;
                if (item is GeometryInstance child)
                    CollectPoints(child.GetSymbolGeometry(), toModel.Multiply(child.Transform), layer, document, styleNames, points);
                else if (item is Point point)
                    points.Add((toModel.OfPoint(point.Coord), layer.Length == 0 ? "(без слоя)" : layer));
            }
        }

        private static CoordElement AsCoordinates(XYZ point) => new CoordElement(ToMm(point.X), ToMm(point.Y), ToMm(point.Z), "");
        private static double ToMm(double value) => UnitUtils.ConvertFromInternalUnits(value, Millimeters);
        private static double ToFeet(double value) => UnitUtils.ConvertToInternalUnits(value, Millimeters);

        private sealed class DwgSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element element) => element is ImportInstance import && IsDwg(import);
            public bool AllowReference(Reference reference, XYZ position) => false;
        }
    }

    internal static class DwgPilePlanner
    {
        internal static DwgPilePlan Build(List<CoordElement> source, List<CoordElement> existing, double? fixedZ,
            DwgPileRequest request)
        {
            var plan = new DwgPilePlan { ReadCount = source.Count };
            var sourceIndex = new DwgPointIndex(request.DuplicateTolerance);
            var positions = new List<CoordElement>();
            foreach (var point in source.OrderBy(point => point.X).ThenBy(point => point.Y).ThenBy(point => point.Z))
            {
                var position = new CoordElement(point.X, point.Y, fixedZ ?? point.Z, "");
                if (sourceIndex.Contains(position))
                {
                    plan.SourceDuplicates++;
                    continue;
                }
                sourceIndex.Add(position);
                if (request.RoundXY)
                {
                    position.X = Round(position.X, request.RoundStep);
                    position.Y = Round(position.Y, request.RoundStep);
                }
                positions.Add(position);
            }

            if (request.AdjustSpacing && positions.Count > 1)
                NumPilesRotateAndMove.CorrectCoordMinDist(request.MinimumSpacing, coordElements: positions.Cast<CoordCorrectData>().ToList());

            var existingIndex = new DwgPointIndex(request.DuplicateTolerance);
            foreach (var point in existing) existingIndex.Add(point);
            foreach (var position in positions)
            {
                if (existingIndex.Contains(position)) plan.ExistingCount++;
                else plan.Positions.Add(position);
                double dx = position.X - position.pX, dy = position.Y - position.pY;
                double movement = Math.Sqrt(dx * dx + dy * dy);
                if (movement > 0.001)
                {
                    plan.MovedCount++;
                    plan.MaximumShift = Math.Max(plan.MaximumShift, movement);
                }
            }

            var outputIndex = new DwgPointIndex(request.DuplicateTolerance);
            foreach (var position in positions)
            {
                if (outputIndex.Contains(position)) plan.OutputDuplicates++;
                outputIndex.Add(position);
            }

            double minimum = Math.Max(0, request.MinimumSpacing - 0.1);
            double limit = minimum * minimum;
            plan.ClosePairs = PileNeighbors.Find(positions, minimum).Count(pair => pair.SquaredDistance < limit);
            if (plan.OutputDuplicates > 0)
                plan.BlockReason = "После обработки несколько точек совпадают. Уменьшите шаг округления или измените параметры.";
            else if (request.AdjustSpacing && plan.ClosePairs > 0)
                plan.BlockReason = "Не удалось обеспечить заданное расстояние по XY. Проверьте точки или измените минимум.";

            return plan;
        }

        private static double Round(double value, double step) =>
            Math.Round(value / step, MidpointRounding.AwayFromZero) * step;

        private sealed class DwgPointIndex
        {
            private readonly double tolerance;
            private readonly double limitSquared;
            private readonly Dictionary<(long X, long Y, long Z), List<CoordElement>> buckets =
                new Dictionary<(long X, long Y, long Z), List<CoordElement>>();

            internal DwgPointIndex(double tolerance)
            {
                this.tolerance = tolerance;
                limitSquared = tolerance * tolerance;
            }

            internal bool Contains(CoordElement p)
            {
                var key = Cell(p);
                for (long x = key.X - 1; x <= key.X + 1; x++)
                for (long y = key.Y - 1; y <= key.Y + 1; y++)
                for (long z = key.Z - 1; z <= key.Z + 1; z++)
                {
                    if (!buckets.TryGetValue((x, y, z), out var cell)) continue;
                    foreach (var q in cell)
                    {
                        double dx = p.X - q.X, dy = p.Y - q.Y, dz = p.Z - q.Z;
                        if (dx * dx + dy * dy + dz * dz <= limitSquared) return true;
                    }
                }
                return false;
            }

            internal void Add(CoordElement point)
            {
                var key = Cell(point);
                if (!buckets.TryGetValue(key, out var list))
                    buckets.Add(key, list = new List<CoordElement>());
                list.Add(point);
            }

            private (long X, long Y, long Z) Cell(CoordElement p) =>
                ((long)Math.Floor(p.X / tolerance), (long)Math.Floor(p.Y / tolerance), (long)Math.Floor(p.Z / tolerance));
        }
    }

    internal sealed class DwgPileChoice
    {
        internal ElementId Id { get; }
        public string Label { get; }

        internal DwgPileChoice(ElementId id, string label)
        {
            Id = id;
            Label = label;
        }
    }

    internal sealed class DwgPileChoices
    {
        internal List<DwgPileChoice> Imports { get; set; }
        internal List<DwgPileChoice> Types { get; set; }
        internal List<DwgPileChoice> Levels { get; set; }
        internal ElementId ViewId { get; set; }
        internal string ViewName { get; set; }
        internal ElementId CurrentImport { get; set; }
        internal ElementId CurrentLevel { get; set; }
        internal ElementId SuggestedType { get; set; }
    }

    internal sealed class DwgPileRequest
    {
        internal ElementId ImportId { get; set; }
        internal ElementId ViewId { get; set; }
        internal ElementId TypeId { get; set; }
        internal ElementId LevelId { get; set; }
        internal string Layer { get; set; }
        internal bool UseDwgZ { get; set; }
        internal double LevelOffset { get; set; }
        internal bool RoundXY { get; set; }
        internal double RoundStep { get; set; }
        internal bool AdjustSpacing { get; set; }
        internal double MinimumSpacing { get; set; }
        internal bool SkipExisting { get; set; }
        internal double DuplicateTolerance { get; set; }
    }

    internal sealed class DwgPilePlan
    {
        internal int ReadCount { get; set; }
        internal int SourceDuplicates { get; set; }
        internal int OutputDuplicates { get; set; }
        internal int ExistingCount { get; set; }
        internal int ClosePairs { get; set; }
        internal int MovedCount { get; set; }
        internal double MaximumShift { get; set; }
        internal string BlockReason { get; set; }
        internal List<CoordElement> Positions { get; } = new List<CoordElement>();
        internal int Count => Positions.Count;
    }
}
