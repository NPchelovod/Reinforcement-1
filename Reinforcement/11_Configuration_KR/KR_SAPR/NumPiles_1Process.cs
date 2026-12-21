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
            {
                var points = AllPiles.Select(pile => (CoordCorrectData)new CoordElement(pile.Element)).ToList();
                var coordinates = new HashSet<CoordCorrectData>();
                double distance = Settings.MinDistanceBetweenPiles;
                if (Settings.AdjustPositionsRound)
                {
                    NumPilesRotateAndMove.GetSosedCoordElement(points, distance * 2);
                    coordinates.UnionWith(NumPilesRotateAndMove.RoundCoords(points, Settings.CoordinateRoundingStep,
                        Settings.AdjustPositionsRoundZ, Settings.AdjustPilePositions && distance > 0, distance));
                }
                if (Settings.AdjustPilePositions && distance > 0)
                    coordinates.UnionWith(NumPilesRotateAndMove.CorrectCoordMinDist(distance, coordElements: points));
                if (coordinates.Count > 0)
                    InTransaction("Корректировка координат свай", () => MovePiles(coordinates));
                AllPiles = ReadPiles(elements);
            }

            if (Settings.RecreateAllPiles)
            {
                InTransaction("Пересоздание свай", () => elements = RecreatePiles.CopyInPlace(Document, AllPiles));
                AllPiles = ReadPiles(elements);
            }

            if (Settings.SetNumComment) PlanPileComments();
            if (Settings.UstanNumPile) PlanPileNumbers();
            if (Settings.UstanUGO) PlanPileSymbols();

            if (Settings.SetNumComment || Settings.UstanNumPile || Settings.UstanUGO)
            {
                InTransaction("Запись марок, комментариев и УГО", () =>
                {
                    foreach (PileData pile in AllPiles)
                    {
                        if (Settings.SetNumComment)
                            SetText(pile, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, "Комментарии", pile.Commentary);
                        if (Settings.UstanNumPile)
                            SetText(pile, BuiltInParameter.ALL_MODEL_MARK, "Марка", pile.MarkNewString);
                    }
                    if (Settings.UstanUGO) ApplyPileSymbols();
                });
            }

            if (Settings.ReloadUGO) RefreshPileSymbols();
            AllPiles = ReadPiles(elements);
        }

        private static void MovePiles(IEnumerable<CoordCorrectData> coordinates)
        {
            foreach (var coordinate in coordinates.OrderBy(point => point.Element.Id.Value))
            {
                var delta = new XYZ(UnitUtils.ConvertToInternalUnits(coordinate.X - coordinate.pX, units),
                    UnitUtils.ConvertToInternalUnits(coordinate.Y - coordinate.pY, units),
                    UnitUtils.ConvertToInternalUnits(coordinate.Z - coordinate.pZ, units));
                if (delta.GetLength() < 1e-6) continue;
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
