using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Linq;
using static Reinforcement.OvShaft;

namespace Reinforcement
{
    internal static class OvFragment
    {
        internal static ViewPlan Create(Document doc, ElementId planType, OvShaft s, OvOptions opt)
        {
            if (opt.Dimensions && (s.AxisX == null || s.AxisY == null))
                throw new InvalidOperationException("Нет пары осей. Снимите флажок размеров для создания без привязок.");

            var view = ViewPlan.Create(doc, planType, s.Level.Id);
            view.ViewTemplateId = ElementId.InvalidElementId;
            view.Name = s.ViewName;
            view.Scale = opt.Scale;
            view.Discipline = ViewDiscipline.Coordination;
            view.DetailLevel = ViewDetailLevel.Fine;
            view.AreAnnotationCategoriesHidden = false;
            double z = s.Level.ProjectElevation;
            using (var range = view.GetViewRange())
            {
                void Plane(PlanViewPlane plane, double elevation)
                {
                    if (plane != PlanViewPlane.CutPlane && range.GetLevelId(plane) != s.Level.Id)
                        range.SetLevelId(plane, s.Level.Id);
                    range.SetOffset(plane, elevation - z);
                }
                Plane(PlanViewPlane.TopClipPlane, s.Box.Max.Z + Ft(100));
                Plane(PlanViewPlane.CutPlane, s.CutZ);
                Plane(PlanViewPlane.BottomClipPlane, s.Box.Min.Z - Ft(100));
                Plane(PlanViewPlane.ViewDepthPlane, s.Box.Min.Z - Ft(100));
                view.SetViewRange(range);
            }

            // Не изменяем шаблон, границы 3D-осей или видимость на исходном плане.
            var keep = new HashSet<long> { (long)BuiltInCategory.OST_GenericModel, (long)BuiltInCategory.OST_Grids,
                (long)BuiltInCategory.OST_Dimensions, (long)BuiltInCategory.OST_TextNotes, (long)BuiltInCategory.OST_DetailComponents };
            foreach (Category c in doc.Settings.Categories)
            {
                if (c.Parent != null || !view.CanCategoryBeHidden(c.Id)) continue;
                bool hide = !keep.Contains(c.Id.Value);
                if (view.GetCategoryHidden(c.Id) != hide) view.SetCategoryHidden(c.Id, hide);
            }

            view.CropBoxActive = true;
            view.CropBoxVisible = false;
            var crop = view.CropBox;
            var toView = crop.Transform.Inverse;
            var points = new List<XYZ>();
            foreach (var x in new[] { s.Box.Min.X, s.Box.Max.X })
            foreach (var y in new[] { s.Box.Min.Y, s.Box.Max.Y })
                points.Add(toView.OfPoint(new XYZ(x, y, z)));
            foreach (Grid axis in new[] { s.AxisX, s.AxisY })
            {
                if (axis == null) continue;
                var near = axis.Curve.Project(s.Center).XYZPoint;
                points.Add(toView.OfPoint(new XYZ(near.X, near.Y, z)));
            }
            double pad = Ft(opt.Padding * view.Scale);
            crop.Min = new XYZ(points.Min(p => p.X) - pad, points.Min(p => p.Y) - pad, crop.Min.Z);
            crop.Max = new XYZ(points.Max(p => p.X) + pad, points.Max(p => p.Y) + pad, crop.Max.Z);
            view.CropBox = crop;
            var annotation = view.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
            if (annotation != null && !annotation.IsReadOnly) annotation.Set(1);
            doc.Regenerate();

            var ids = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id)
                .WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Grids, BuiltInCategory.OST_GenericModel }))
                .WhereElementIsNotElementType().ToElementIds());
            if (!ids.Remove(s.Instance.Id)) throw new InvalidOperationException("Шахта не видна в диапазоне плана.");
            foreach (Grid axis in new[] { s.AxisX, s.AxisY })
            {
                if (axis == null) continue;
                if (!ids.Remove(axis.Id))
                    throw new InvalidOperationException("Ось «" + axis.Name + "» не видна на плане.");
            }
            var hideIds = ids.Where(id => doc.GetElement(id).CanBeHidden(view)).ToList();
            if (hideIds.Count != 0) view.HideElements(hideIds);

            if (opt.Dimensions)
            {
                var faces = new List<Surface>();
                var geometry = s.Instance.get_Geometry(new Options { ComputeReferences = true });
                Collect(geometry, Transform.Identity, faces);
                DimensionToGrid(doc, view, s, s.AxisX, s.X, s.Y, s.Footprint.Width, s.Footprint.Length, faces);
                DimensionToGrid(doc, view, s, s.AxisY, s.Y, s.X, s.Footprint.Length, s.Footprint.Width, faces);
            }
            if (opt.Labels)
            {
                var type = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                var point = crop.Transform.OfPoint(new XYZ((crop.Min.X + crop.Max.X) / 2,
                    crop.Max.Y - Ft(2 * opt.Scale), toView.OfPoint(s.Center).Z));
                TextNote.Create(doc, view.Id, point, s.Row.Size + " мм",
                    new TextNoteOptions(type) { HorizontalAlignment = HorizontalTextAlignment.Center });
            }
            return view;
        }

        private sealed class Surface
        {
            internal XYZ Point, Normal;
            internal Reference Reference;
        }

        // Только исходная геометрия символа даёт ссылки для постоянных размеров.
        private static void Collect(GeometryElement geometry, Transform t, List<Surface> faces)
        {
            if (geometry == null) return;
            foreach (GeometryObject obj in geometry)
            {
                if (obj is GeometryInstance instance)
                    Collect(instance.GetSymbolGeometry(), t.Multiply(instance.Transform), faces);
                else if (obj is Solid solid)
                {
                    foreach (Face face in solid.Faces)
                        if (face is PlanarFace plane && plane.Reference != null)
                            faces.Add(new Surface { Point = t.OfPoint(plane.Origin),
                                Normal = t.OfVector(plane.FaceNormal), Reference = plane.Reference });
                }
                else if (obj is Line line && line.IsBound && line.Reference != null)
                {
                    var normal = t.OfVector(line.Direction).CrossProduct(XYZ.BasisZ);
                    if (normal.GetLength() > 0.999999)
                        faces.Add(new Surface { Point = t.OfPoint(line.GetEndPoint(0)), Normal = normal.Normalize(),
                            Reference = line.Reference });
                }
            }
        }

        private static void DimensionToGrid(Document doc, ViewPlan view, OvShaft s, Grid grid, XYZ normal,
            XYZ along, double width, double length, List<Surface> faces)
        {
            double axis = (grid.Curve.GetEndPoint(0) - s.Center).DotProduct(normal);
            double edge = (axis >= 0 ? 1 : -1) * Ft(width / 2);
            // При совпадении оси с гранью показываем размер до противоположной грани.
            if (Math.Abs(axis - edge) < Ft(0.1)) edge = -edge;
            double expected = Math.Abs(axis - edge);
            double offset = Ft(length / 2 + 7 * view.Scale);
            if (along.DotProduct(view.UpDirection) > 0.5 || along.DotProduct(view.RightDirection) > 0.5)
                offset = -offset;
            var start = s.Center + along * offset;
            var line = Line.CreateBound(start + normal * (Math.Min(edge, axis) - Ft(100)),
                start + normal * (Math.Max(edge, axis) + Ft(100)));

            var references = faces.Where(f => Math.Abs(f.Normal.DotProduct(normal)) > 1 - 1e-8 &&
                Math.Abs((f.Point - s.Center).DotProduct(normal) - edge) < Ft(0.5))
                .Select(f => f.Reference).ToList();
            bool localX = Math.Abs(s.X.DotProduct(normal)) > 0.99;
            var type = localX ? (edge < 0 ? FamilyInstanceReferenceType.Left : FamilyInstanceReferenceType.Right)
                : (edge < 0 ? FamilyInstanceReferenceType.Front : FamilyInstanceReferenceType.Back);
            var planes = s.Instance.GetReferences(type);
            if (planes != null) references.AddRange(planes);

            foreach (var reference in references)
            {
                using (var trial = new SubTransaction(doc))
                {
                    trial.Start();
                    try
                    {
                        var refs = new ReferenceArray();
                        refs.Append(new Reference(grid));
                        refs.Append(reference);
                        var dim = doc.Create.NewDimension(view, line, refs);
                        doc.Regenerate();
                        if (dim != null && dim.AreReferencesAvailable && dim.Value.HasValue &&
                            Math.Abs(dim.Value.Value - expected) < Ft(0.5) && trial.Commit() == TransactionStatus.Committed)
                            return;
                    }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
                    if (trial.GetStatus() == TransactionStatus.Started) trial.RollBack();
                }
            }
            throw new InvalidOperationException("Ось «" + grid.Name + "» — нет надёжной ссылки на грань. Проверьте ориентацию и размеры семейства.");
        }
    }
}
