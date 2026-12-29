using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private void ApplyPileChanges()
        {
            var elements = new HashSet<Element>(AllPiles.Select(pile => pile.Element));
            if (Settings.RotorPiles && NumPilesRotateAndMove.RotatePiles(Document, elements) != Result.Succeeded)
                throw new InvalidOperationException("Не удалось повернуть сваи.");

            if (Settings.AdjustPilePositions || Settings.AdjustPositionsRound)
                AdjustCoordinates(elements);

            if (Settings.RecreateAllPiles)
            {
                InTransaction("Пересоздание свай", () => elements = RecreatePiles.CopyInPlace(Document, AllPiles));
                AllPiles = ReadPiles(elements);
            }

            if (Settings.SetNumComment) PlanPileComments();
            if (Settings.UstanUGO) PlanPileSymbols();
            if (Settings.SetNumComment || Settings.UstanUGO)
            {
                InTransaction("Запись комментариев и УГО", () =>
                {
                    if (Settings.SetNumComment)
                        foreach (PileData pile in AllPiles)
                            SetText(pile, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, "Комментарии", pile.Commentary);
                    if (Settings.UstanUGO) ApplyPileSymbols();
                });
                if (Settings.UstanNumPile) AllPiles = ReadPiles(elements);
            }

            if (Settings.UstanNumPile)
            {
                PlanPileNumbers();
                InTransaction("Нумерация свай", () =>
                {
                    foreach (PileData pile in AllPiles)
                        SetText(pile, BuiltInParameter.ALL_MODEL_MARK, "Марка", pile.MarkNewString);
                });
            }

            if (Settings.ReloadUGO) RefreshPileSymbols();
            AllPiles = ReadPiles(elements);
            if (Settings.AdjustPilePositions && Boundary != null)
            {
                Boundary = RaftSelection.Read(Document, Settings.RaftId, Settings.EdgeDistance);
                var invalid = AllPiles.FirstOrDefault(p => !Boundary.Accepts(p.X, p.Y));
                if (invalid != null)
                    throw new InvalidOperationException($"Нарушен отступ от края ростверка у сваи Id {invalid.IdValue}.");
                PileLayout.CheckSpacing(WithVisibleNeighbors(), AllPiles.Count, Settings.MinDistanceBetweenPiles);
            }
        }

        private int MovedCount { get; set; }
        private double MaxMove { get; set; }

        private int FixedCount { get; set; }

        // При частичном выборе видимые соседи тех же семейств участвуют только в проверке расстояний.
        private List<CoordElement> WithVisibleNeighbors()
        {
            var points = AllPiles.Select(pile => new CoordElement(pile.Element)).ToList();
            if (!Settings.SelectionOnly) return points;

            var ids = new HashSet<ElementId>(AllPiles.Select(p => p.Element.Id));
            var families = new HashSet<ElementId>(AllPiles.Select(p => p.Element).OfType<FamilyInstance>()
                .Select(e => e.Symbol.Family.Id));
            var view = Document.ActiveView;
            if (!FilteredElementCollector.IsViewValidForElementIteration(Document, view.Id))
            {
                if (Settings.AdjustPilePositions && Settings.ApplyChanges)
                    throw new InvalidOperationException("Откройте вид модели, чтобы учесть соседние сваи.");
                return points;
            }
            points.AddRange(new FilteredElementCollector(Document, view.Id).OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>().Where(e => !ids.Contains(e.Id) && families.Contains(e.Symbol.Family.Id)
                    && e.Location is LocationPoint).OrderBy(e => e.Id.Value).Select(e => new CoordElement(e)));
            return points;
        }

        private void AdjustCoordinates(HashSet<Element> elements)
        {
            var points = Settings.AdjustPilePositions ? WithVisibleNeighbors()
                : AllPiles.Select(p => new CoordElement(p.Element)).ToList();
            int count = AllPiles.Count;
            var movable = points.Select((p, i) => i < count && !p.Element.Pinned
                && p.Element.GroupId == ElementId.InvalidElementId
                && (p.Element as FamilyInstance)?.SuperComponent == null).ToArray();
            FixedCount = movable.Take(count).Count(canMove => !canMove);
            double step = Settings.AdjustPositionsRound ? Settings.CoordinateRoundingStep : 0;
            double minimum = Settings.AdjustPilePositions ? Settings.MinDistanceBetweenPiles : 0;
            PileLayout.Plan(points, movable, count, step, Settings.AdjustPositionsRoundZ,
                minimum, Settings.Staggered, Settings.MaxDisplacement, Settings.AdjustPilePositions ? Boundary : null);

            var changes = points.Take(count).Where(p => PileLayout.Shift(p) > PileLayout.Tolerance).ToList();
            MovedCount = changes.Count;
            if (changes.Count == 0) return;
            MaxMove = changes.Max(PileLayout.Shift);
            InTransaction("Корректировка координат свай", () => MovePiles(changes));
            AllPiles = ReadPiles(elements);
            // Ограничения Revit могут сдвинуть соседей или вернуть элемент на исходное место.
            foreach (var target in points)
            {
                if (!(target.Element.Location is LocationPoint))
                    throw new InvalidOperationException($"Не найдено положение сваи Id {target.IdValue}.");
                var actual = new CoordElement(target.Element);
                if (actual.Dist(target) > PileLayout.Tolerance || Math.Abs(actual.Z - target.Z) > PileLayout.Tolerance)
                    throw new InvalidOperationException($"Revit изменил расчётное положение сваи Id {target.IdValue}. Проверьте зависимости.");
                target.X = actual.X;
                target.Y = actual.Y;
            }
            PileLayout.CheckSpacing(points, count, minimum);
        }

        private static void MovePiles(IEnumerable<CoordCorrectData> coordinates)
        {
            foreach (var coordinate in coordinates.OrderBy(point => point.Element.Id.Value))
            {
                var delta = new XYZ(UnitUtils.ConvertToInternalUnits(coordinate.X - coordinate.pX, units),
                    UnitUtils.ConvertToInternalUnits(coordinate.Y - coordinate.pY, units),
                    UnitUtils.ConvertToInternalUnits(coordinate.Z - coordinate.pZ, units));
                if (!(coordinate.Element.Location is LocationPoint location) || !location.Move(delta))
                    throw new InvalidOperationException($"Не удалось переместить сваю Id {coordinate.Element.Id.Value}.");
            }
        }
    }

    internal static class PileNeighbors
    {
        internal static IEnumerable<(int Left, int Right, double SquaredDistance)> Find<T>(
            IReadOnlyList<T> points, double distance) where T : Coord
        {
            if (distance <= 0) yield break;
            var cells = new Dictionary<(long X, long Y), List<int>>();
            double limit = distance * distance;
            for (int i = 0; i < points.Count; i++)
            {
                var point = points[i];
                var cell = ((long)Math.Floor(point.X / distance), (long)Math.Floor(point.Y / distance));
                for (long x = cell.Item1 - 1; x <= cell.Item1 + 1; x++)
                {
                    for (long y = cell.Item2 - 1; y <= cell.Item2 + 1; y++)
                    {
                        if (!cells.TryGetValue((x, y), out var candidates)) continue;
                        foreach (int j in candidates)
                        {
                            double dx = point.X - points[j].X;
                            double dy = point.Y - points[j].Y;
                            double squared = dx * dx + dy * dy;
                            if (squared <= limit) yield return (j, i, squared);
                        }
                    }
                }
                if (!cells.TryGetValue(cell, out var bucket))
                    cells.Add(cell, bucket = new List<int>());
                bucket.Add(i);
            }
        }
    }
}
