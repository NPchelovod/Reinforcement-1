using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal sealed class OvOptions
    {
        internal int Scope, Scale;
        internal string Family, Parameter, Value, Width, Length;
        internal bool Unique, Dimensions, Labels, Sheets;
        internal double Padding, Bottom;
        internal long TitleBlock;
    }

    internal sealed class OvRow
    {
        public bool Include { get; set; }
        public long Id { get; set; }
        public string Floor { get; set; }
        public string Size { get; set; }
        public string Axes { get; set; }
        public string Status { get; set; }
        public bool Ready { get; set; }
        internal string Signature;
        internal long ViewId, SheetId;
    }

    internal sealed class OvShaft
    {
        internal FamilyInstance Instance;
        internal Level Level;
        internal XYZ Center, X, Y;
        internal BoundingBoxXYZ Box;
        internal OvLayout.Footprint Footprint;
        internal Grid AxisX, AxisY;
        internal double CutZ;
        internal readonly OvRow Row = new OvRow();
        internal string ViewName => "ОВ · ВШ " + Row.Id + " — " + Row.Floor;

        internal static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        internal static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

        private sealed class Axis
        {
            internal Grid Grid;
            internal XYZ Start, Direction;
            internal double Length, Bottom, Top;
        }

        private static Parameter ParameterOf(FamilyInstance e, string name)
        {
            var p = e.LookupParameter(name);
            return p != null && p.HasValue ? p : e.Symbol.LookupParameter(name);
        }

        private static double LengthOf(FamilyInstance e, string name)
        {
            var p = ParameterOf(e, name);
            return p != null && p.StorageType == StorageType.Double && p.HasValue ? Mm(p.AsDouble()) : 0;
        }

        internal static List<OvShaft> Find(UIDocument ui, OvOptions opt)
        {
            var doc = ui.Document;
            var selected = ui.Selection.GetElementIds();
            if (opt.Scope == 1 && selected.Count == 0)
                throw new InvalidOperationException("Сначала выделите шахты в Revit.");
            if (opt.Scope == 0 && !FilteredElementCollector.IsViewValidForElementIteration(doc, ui.ActiveView.Id))
                throw new InvalidOperationException("Откройте план или 3D-вид с шахтами.");
            var collector = opt.Scope == 0 ? new FilteredElementCollector(doc, ui.ActiveView.Id)
                : opt.Scope == 1 ? new FilteredElementCollector(doc, selected) : new FilteredElementCollector(doc);
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(l => l.ProjectElevation).ToList();
            var axes = new List<Axis>();
            foreach (Grid grid in new FilteredElementCollector(doc).OfClass(typeof(Grid)))
            {
                if (!(grid.Curve is Line line) || !line.IsBound) continue;
                var ext = grid.GetExtents();
                axes.Add(new Axis { Grid = grid, Start = line.GetEndPoint(0), Direction = line.Direction,
                    Length = line.Length, Bottom = ext.MinimumPoint.Z, Top = ext.MaximumPoint.Z });
            }

            var result = new List<OvShaft>();
            foreach (FamilyInstance e in collector.OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_GenericModel))
            {
                if (opt.Family.Length > 0 && !Matches(e.Symbol.FamilyName, opt.Family) && !Matches(e.Name, opt.Family)) continue;
                if (opt.Parameter.Length > 0)
                {
                    var p = ParameterOf(e, opt.Parameter);
                    if (p == null || !Matches(p.StorageType == StorageType.String ? p.AsString() : p.AsValueString(), opt.Value))
                        continue;
                }

                var shaft = new OvShaft { Instance = e };
                result.Add(shaft);
                ReadInstance(shaft, levels, axes);
            }
            var valid = result.Where(s => s.Footprint != null).ToList();
            var floors = valid.GroupBy(s => s.Level.Id.Value).OrderBy(g => g.First().Level.ProjectElevation);
            var samples = new List<List<OvLayout.Footprint>>();
            var names = new List<string>();
            var existing = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id.Value, StringComparer.OrdinalIgnoreCase);
            var placed = new Dictionary<long, long>();
            if (valid.Any(s => existing.ContainsKey(s.ViewName)))
            {
                foreach (Viewport viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)))
                    if (viewport.SheetId != ElementId.InvalidElementId)
                        placed[viewport.ViewId.Value] = viewport.SheetId.Value;
            }
            foreach (var floor in floors)
            {
                var items = floor.Select(s => s.Footprint).ToList();
                int index = opt.Unique ? samples.FindIndex(previous => OvLayout.SameFloor(previous, items)) : -1;
                if (index < 0 && opt.Unique) { samples.Add(items); names.Add(floor.First().Row.Floor); }
                foreach (var shaft in floor)
                {
                    var row = shaft.Row;
                    if (existing.TryGetValue(shaft.ViewName, out row.ViewId))
                    {
                        placed.TryGetValue(row.ViewId, out row.SheetId);
                        row.Status = row.SheetId == 0 ? "Вид уже есть" : "Вид уже на листе";
                    }
                    else if (index >= 0) row.Status = "Повтор этажа «" + names[index] + "»";
                    else
                    {
                        row.Include = row.Ready = true;
                        row.Status = shaft.AxisX == null || shaft.AxisY == null
                            ? "Нет пары прямых осей" : "Готово к созданию";
                    }
                }
            }
            return result.OrderBy(s => s.Level?.ProjectElevation ?? double.MaxValue)
                .ThenBy(s => s.Row.Id).ToList();

            void ReadInstance(OvShaft shaft, List<Level> available, List<Axis> grids)
            {
                var e = shaft.Instance;
                var row = shaft.Row;
                row.Id = e.Id.Value;
                var box = shaft.Box = e.get_BoundingBox(null);
                if (box == null || !(e.Location is LocationPoint loc))
                {
                    row.Status = "Нет габарита или точки вставки";
                    return;
                }
                var level = doc.GetElement(e.LevelId) as Level ?? available
                    .Where(l => Math.Abs(l.ProjectElevation - loc.Point.Z) <= Ft(500))
                    .OrderBy(l => Math.Abs(l.ProjectElevation - loc.Point.Z)).FirstOrDefault();
                if (level == null) { row.Status = "Уровень не определён"; return; }
                shaft.Level = level;
                row.Floor = level.Name;
                double width = LengthOf(e, opt.Width), length = LengthOf(e, opt.Length);
                if (width <= 0 || length <= 0)
                {
                    row.Status = "Проверьте параметры ширины и длины";
                    return;
                }
                var transform = e.GetTransform();
                if (Math.Abs(transform.BasisZ.Z) < 1 - 1e-8) { row.Status = "Наклонная шахта"; return; }
                shaft.X = transform.BasisX;
                shaft.Y = transform.BasisY;
                shaft.Center = new XYZ(loc.Point.X, loc.Point.Y, level.ProjectElevation);
                shaft.CutZ = (box.Min.Z + box.Max.Z) / 2;
                shaft.Footprint = new OvLayout.Footprint { X = Mm(loc.Point.X), Y = Mm(loc.Point.Y),
                    Width = width, Length = length, Rotation = Math.Atan2(shaft.X.Y, shaft.X.X) };
                row.Size = shaft.Footprint.Size;
                shaft.AxisX = shaft.Nearest(grids, shaft.X);
                shaft.AxisY = shaft.Nearest(grids, shaft.Y);
                row.Axes = (shaft.AxisX?.Name ?? "—") + " / " + (shaft.AxisY?.Name ?? "—");
                row.Signature = FormattableString.Invariant(
                    $"{e.UniqueId}|{level.Id}|{loc.Point.X:R}|{loc.Point.Y:R}|{shaft.CutZ:R}|{shaft.Footprint.Rotation:R}|{width:R}|{length:R}|{shaft.AxisX?.Id}|{shaft.AxisY?.Id}");
            }
        }

        private static bool Matches(string value, string expected) =>
            string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

        private Grid Nearest(List<Axis> axes, XYZ normal)
        {
            Grid nearest = null;
            double best = double.MaxValue;
            foreach (var axis in axes)
            {
                if (Math.Abs(axis.Direction.DotProduct(normal)) > 1e-7 ||
                    CutZ < axis.Bottom - Ft(1) || CutZ > axis.Top + Ft(1)) continue;
                var delta = Center - axis.Start;
                double along = delta.DotProduct(axis.Direction);
                if (along < -Ft(1) || along > axis.Length + Ft(1)) continue;
                double distance = Math.Abs(delta.DotProduct(normal));
                if (distance < best) { best = distance; nearest = axis.Grid; }
            }
            return nearest;
        }
    }
}
