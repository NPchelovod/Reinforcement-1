using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using Direction = Reinforcement.PointDimensionLayout.Direction;

namespace Reinforcement
{
    internal static class PointDimensionPlacement
    {
        private static double Mm(double value) => UnitUtils.ConvertFromInternalUnits(value, UnitTypeId.Millimeters);
        private static double Feet(double value) => UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Millimeters);

        internal static string Execute(UIDocument uiDoc, Direction direction, bool reverse, double offset, bool combine)
        {
            return Create(uiDoc, direction, reverse, offset, combine, false, true);
        }

        internal static string ExecuteLines(UIDocument uiDoc, bool above, double offset, bool combine, bool useAxes)
        {
            return Create(uiDoc, Direction.Horizontal, above, offset, combine, true, useAxes);
        }

        private static string Create(UIDocument uiDoc, Direction direction, bool reverse, double offset,
            bool combine, bool bars, bool useAxes)
        {
            var view = uiDoc.ActiveView;
            if (bars && !WallStraightPlacement.IsSideView(view)) return "Выделите прямые на вертикальном разрезе или фасаде.";
            if (!bars && !(view is ViewPlan)) return "Выделите точки на плане.";
            var doc = uiDoc.Document;
            var selected = uiDoc.Selection.GetElementIds().Select(doc.GetElement).ToList();
            var instances = selected.OfType<FamilyInstance>().Where(e => bars
                ? WallStraightPlacement.IsBar(e, view) : ReinforcementDrawingCommand.IsPoint(e)).ToList();
            if (instances.Count == 0) return bars ? "Выделите вертикальные прямые арматуры." : "Выделите на текущем плане точки арматуры.";
            var right = view.RightDirection;
            var up = view.UpDirection;
            var locations = instances.Select(e => bars ? WallStraightPlacement.Axis(e).GetEndPoint(0)
                : ((LocationPoint)e.Location).Point).ToList();
            var origin = locations[0];
            if (bars)
            {
                // Ставим линию за крайним торцом даже при разной длине прямых.
                var heights = locations.Concat(instances.Select(e => WallStraightPlacement.Axis(e).GetEndPoint(1)))
                    .Select(p => (p - origin).DotProduct(up)).ToList();
                origin += up * (reverse ? heights.Max() : heights.Min());
            }
            var coords = instances.Select((instance, i) =>
            {
                var delta = locations[i] - origin;
                return (instance.Id.Value, Mm(delta.DotProduct(right)), bars ? 0.0 : Mm(delta.DotProduct(up)));
            }).ToList();

            var layout = PointDimensionLayout.ChooseRow(coords, direction, reverse);
            if (!bars && layout.Count == 1 && instances.Count > 1)
                return "В этом направлении нет ряда из разных точек. Проверьте выделение и направление.";
            var along = layout.Horizontal ? right : up;
            var across = layout.Horizontal ? up : right;
            var grids = useAxes ? selected.OfType<Grid>().ToList() : new List<Grid>();
            bool explicitAxes = grids.Count > 0;
            if (useAxes && !explicitAxes)
            {
                using (var collector = new FilteredElementCollector(doc, view.Id))
                    grids = collector.OfClass(typeof(Grid)).Cast<Grid>().ToList();
            }
            var axes = new List<(long Id, double Along)>();
            foreach (var grid in grids)
            {
                if (grid.Curve is Line axis && Math.Abs(axis.Direction.DotProduct(along)) < 1e-7)
                    axes.Add((grid.Id.Value, Mm((axis.GetEndPoint(0) - origin).DotProduct(along))));
            }
            string error = layout.BuildChain(axes, explicitAxes, combine, useAxes);
            if (error != null) return error;

            double lineOffset = layout.Across + (reverse ? 1 : -1) * offset * view.Scale;
            var anchor = origin + across * Feet(lineOffset);
            var line = Line.CreateBound(anchor + along * Feet(layout.Nodes.First().Along - 100),
                anchor + along * Feet(layout.Nodes.Last().Along + 100));
            var elements = instances.Cast<Element>().Concat(grids).ToDictionary(e => e.Id.Value);
            var references = new List<List<Reference>>();
            foreach (var node in layout.Nodes)
            {
                var element = elements[node.Id];
                var options = element is Grid ? new List<Reference> { new Reference(element) }
                    : CenterReferences((FamilyInstance)element, along);
                if (options.Count == 0)
                    return $"У элемента ID {node.Id} нет доступной опорной плоскости по центру. Проверьте семейство.";
                references.Add(options);
            }

            if (AlreadyPlaced(doc, view, anchor, across, layout))
                return "Такая размерная цепочка здесь уже есть.";
            using (var transaction = new Transaction(doc, RevitAPI.GetTranzactionName(bars ? "Стена — размеры прямых" : "Выпуски — размеры")))
            {
                if (transaction.Start() != TransactionStatus.Started) return "Не удалось начать создание размера.";
                var failures = new InvalidDimensionReferencesPreprocessor();
                failures.AttachTo(transaction);
                Dimension dimension = null;
                // У одного семейства порядок опорных плоскостей одинаков. Если
                // центральных нет, проверяем сильные и слабые ссылки по длинам.
                for (int k = 0; k < references.Max(r => r.Count); k++)
                {
                    using (var trial = new SubTransaction(doc))
                    {
                        trial.Start();
                        try
                        {
                            var array = new ReferenceArray();
                            foreach (var options in references) array.Append(options[options.Count == 1 ? 0 : k % options.Count]);
                            var candidate = doc.Create.NewDimension(view, line, array);
                            doc.Regenerate();
                            if (candidate != null && candidate.AreReferencesAvailable && SetPrefixes(candidate, layout))
                            {
                                if (trial.Commit() == TransactionStatus.Committed) dimension = candidate;
                                break;
                            }
                        }
                        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                        trial.RollBack();
                    }
                }
                if (dimension == null)
                {
                    transaction.RollBack();
                    return "Не удалось привязать размер к центрам элементов. Проверьте опорные плоскости семейства и направление осей.";
                }
                failures.Track(dimension);
                if (transaction.Commit() != TransactionStatus.Committed || !dimension.IsValidObject || failures.HandledCount != 0)
                    return "Revit не сохранил размер. Проверьте ссылки на элементы и оси.";
            }

            string names = string.Join(", ", layout.Nodes.Select(n => elements[n.Id]).OfType<Grid>().Select(g => g.Name));
            string kind = bars ? "Прямых" : "Точек";
            string result = $"Создана цепочка по {(layout.Horizontal ? "X" : "Y")}. {kind} в ряду — {layout.Count} из {instances.Count}.";
            return string.IsNullOrEmpty(names) ? result : result + $" Оси — {names}.";
        }

        private static List<Reference> CenterReferences(FamilyInstance point, XYZ along)
        {
            var transform = point.GetTransform();
            var refs = new List<Reference>();
            void Read(FamilyInstanceReferenceType type)
            {
                var items = point.GetReferences(type);
                if (items != null) refs.AddRange(items);
            }
            if (Math.Abs(transform.BasisX.DotProduct(along)) > 1 - 1e-8)
                Read(FamilyInstanceReferenceType.CenterLeftRight);
            else if (Math.Abs(transform.BasisY.DotProduct(along)) > 1 - 1e-8)
                Read(FamilyInstanceReferenceType.CenterFrontBack);
            if (refs.Count == 0)
            {
                Read(FamilyInstanceReferenceType.StrongReference);
                Read(FamilyInstanceReferenceType.WeakReference);
            }
            if (WallStraightPlacement.Axis(point)?.Reference is Reference axis) refs.Add(axis);
            return refs;
        }

        private static bool SetPrefixes(Dimension dimension, PointDimensionLayout layout)
        {
            int count = layout.Prefixes.Count;
            if (dimension.NumberOfSegments != (count == 1 ? 0 : count)) return false;
            // Порядок сегментов соответствует порядку ссылок, в том числе
            // когда Revit разворачивает цепочку на повёрнутом плане.
            var ids = dimension.References.Cast<Reference>().Select(r => r.ElementId.Value).ToList();
            bool reversed = ids.Count > 0 && ids[0] == layout.Nodes.Last().Id;
            if (reversed) ids.Reverse();
            if (!ids.SequenceEqual(layout.Nodes.Select(n => n.Id))) return false;
            for (int i = 0; i < count; i++)
            {
                int j = reversed ? count - 1 - i : i;
                var segment = count == 1 ? null : dimension.Segments.get_Item(j);
                double? value = segment == null ? dimension.Value : segment.Value;
                double expected = layout.Nodes[i + 1].Along - layout.Nodes[i].Along;
                if (!value.HasValue || Math.Abs(Mm(value.Value) - expected) > 0.05) return false;
                string prefix = layout.Prefixes[i];
                if (prefix.Length == 0) continue;
                if (segment == null) dimension.Prefix = prefix;
                else segment.Prefix = prefix;
            }
            return true;
        }

        private static bool AlreadyPlaced(Document doc, View view, XYZ anchor, XYZ across, PointDimensionLayout layout)
        {
            var ids = layout.Nodes.Select(n => n.Id).OrderBy(id => id).ToArray();
            using (var collector = new FilteredElementCollector(doc, view.Id))
            foreach (Dimension dimension in collector.OfClass(typeof(Dimension)))
            {
                if (dimension.DimensionShape != DimensionShape.Linear || !(dimension.Curve is Line line) ||
                    Math.Abs(line.Direction.DotProduct(across)) > 1e-7 ||
                    Math.Abs(Mm((line.Origin - anchor).DotProduct(across))) > 0.1) continue;
                if (dimension.References.Cast<Reference>().Select(r => r.ElementId.Value).OrderBy(id => id).SequenceEqual(ids))
                    return true;
            }
            return false;
        }
    }
}
