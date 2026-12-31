using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class HouseVariatorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
            VariatorCommand.Open(data,ref message,true);
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class VariatorCommand : IExternalCommand
    {
        private static VariatorWindow standard, house;

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements) =>
            Open(data,ref message,false);

        internal static Result Open(ExternalCommandData data,ref string message,bool building)
        {
            var window=building?house:standard;
            try
            {
                var app = data.Application;
                var ui = app.ActiveUIDocument;
                if (ui == null || ui.Document.IsFamilyDocument) return Result.Cancelled;
                if (window != null)
                {
                    if (window.IsVisible && window.Host.Equals(ui.Document))
                    {
                        window.WindowState = System.Windows.WindowState.Normal;
                        window.Activate();
                        return Result.Succeeded;
                    }
                    window.Close();
                }
                var dialog = new VariatorWindow(ui,building);
                if(building)house=dialog;else standard=dialog;
                dialog.Closed += (s,e) => { if (house == dialog) house = null; if (standard == dialog) standard = null; };
                new System.Windows.Interop.WindowInteropHelper(dialog) { Owner = app.MainWindowHandle };
                dialog.Show();
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
        }
    }

    internal sealed class DjHandler : IExternalEventHandler, ISelectionFilter
    {
        public Action<UIDocument> Request;
        public Action<string> Fail;
        public string GetName() => "Вариатор · пилоны Дж";
        public bool AllowElement(Element e) => e is Floor;
        public bool AllowReference(Reference reference, XYZ point) => false;
        public void Execute(UIApplication app)
        {
            var action = Request;
            Request = null;
            try { action?.Invoke(app.ActiveUIDocument); }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { Fail("Выбор отменён."); }
            catch (Exception error) { Fail(error.Message); }
        }
    }

    internal static class DjRevit
    {
        private const double Mm = 304.8;
        private static readonly Guid PreviewId = new Guid("4097DD38-136B-40B1-8488-CA93AF10F244");
        private static SlabPoint XY(XYZ p) => new SlabPoint(p.X * Mm, p.Y * Mm);
        private static bool Active(Wall w) => w.DemolishedPhaseId == ElementId.InvalidElementId &&
            (w.DesignOption == null || w.DesignOption.IsPrimary) && w.WallType.Kind == WallKind.Basic;
        internal static bool IsDj(Wall w)
        {
            string value = w.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
            if (string.IsNullOrWhiteSpace(value)) value = w.LookupParameter("Марка")?.AsString();
            if (string.IsNullOrWhiteSpace(value)) value = w.WallType.LookupParameter("Марка")?.AsString();
            return string.Equals(value?.Trim(), "Дж", StringComparison.OrdinalIgnoreCase);
        }

        internal static double FloorArea(Floor f)
        {
            var area=f.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED);
            return area!=null && area.HasValue && area.StorageType==StorageType.Double ?
                area.AsDouble()*.3048*.3048 : 0;
        }

        internal static Floor LargestFloor(Document doc)
        {
            var plan=doc.ActiveView as ViewPlan;
            var level=plan?.GenLevel;
            if(level==null || plan.IsTemplate ||
                (plan.ViewType!=ViewType.FloorPlan && plan.ViewType!=ViewType.EngineeringPlan))
                throw new InvalidOperationException("Для автопоиска откройте план этажа или план несущих конструкций.");
            using(var collector=new FilteredElementCollector(doc,plan.Id))
            {
                var candidates=collector.OfClass(typeof(Floor)).OfCategory(BuiltInCategory.OST_Floors)
                    .WhereElementIsNotElementType().Cast<Floor>()
                    .Where(f=>f.LevelId==level.Id && f.DemolishedPhaseId==ElementId.InvalidElementId && !f.IsHidden(plan))
                    .ToList();
                long id=DjOptions.LargestOnLevel(candidates.Select(f=>new KeyValuePair<long,double>(f.Id.Value,FloorArea(f))));
                return candidates.FirstOrDefault(f=>f.Id.Value==id) ??
                    throw new InvalidOperationException($"На плане «{plan.Name}» нет видимого перекрытия уровня «{level.Name}» с известной площадью. Выберите плиту вручную.");
            }
        }

        private static Material StructuralMaterial(Wall wall)
        {
            var type=wall.WallType;
            var doc=wall.Document;
            // Отделка из бетона не определяет материал самой стены.
            var layer=type.GetCompoundStructure()?.GetLayers()
                .Where(x=>x.Function==MaterialFunctionAssignment.Structure)
                .OrderByDescending(x=>x.Width).FirstOrDefault();
            var mat=layer==null?null:doc.GetElement(layer.MaterialId) as Material;
            if(mat==null)
            {
                var id=type.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId();
                if(id!=null && id!=ElementId.InvalidElementId)mat=doc.GetElement(id) as Material;
            }
            return mat;
        }

        internal static bool IsConcrete(Wall wall)
        {
            var type=wall.WallType;
            var doc=wall.Document;
            var mat=StructuralMaterial(wall);
            if(mat!=null)
            {
                var asset=doc.GetElement(mat.StructuralAssetId) as PropertySetElement;
                if(asset!=null)
                {
                    var kind=asset.GetStructuralAsset().StructuralAssetClass;
                    if(kind!=StructuralAssetClass.Generic && kind!=StructuralAssetClass.Basic &&
                        kind!=StructuralAssetClass.Undefined)return kind==StructuralAssetClass.Concrete;
                }
                if(DjAxis.ConcreteName(mat.Name) || DjAxis.ConcreteName(mat.MaterialClass))return true;
                if(System.Text.RegularExpressions.Regex.IsMatch(mat.Name,@"газобетон|пенобетон|кирпич|brick|wood|steel|сталь|дерев",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))return false;
            }
            return DjAxis.ConcreteName(type.Name);
        }

        private static List<SlabPoint> Exterior(PlanarFace face)
        {
            // Та же грань, что в расчёте. Внутренние петли отверстий и шахт исключаем.
            List<SlabPoint> outline=null;
            double largest=0;
            foreach(var loop in face.GetEdgesAsCurveLoops())
            {
                var points=new List<SlabPoint>();
                foreach(Curve curve in loop)
                {
                    var segment=curve.Tessellate();
                    for(int i=0;i<segment.Count-1;i++)points.Add(XY(segment[i]));
                }
                if(points.Count<3)continue;
                double area=0;
                var origin=points[0];
                for(int i=2;i<points.Count;i++)
                {
                    var a=points[i-1];var b=points[i];
                    area+=(a.X-origin.X)*(b.Y-origin.Y)-(a.Y-origin.Y)*(b.X-origin.X);
                }
                if(Math.Abs(area)>largest){largest=Math.Abs(area);outline=points;}
            }
            return outline ?? throw new InvalidOperationException("Не определён наружный контур плиты для закрепления торцов Дж.");
        }

        public static DjInput Read(Document doc, Floor floor, DjOptions options, SlabWallSource source,
            ICollection<ElementId> selection, bool above, bool architectural=false, SlabWallLoads wallLoads=null)
        {
            var slab = SlabRevitGeometry.ReadSlab(floor, doc, out var top);
            var outline=Exterior(top);
            var result = new DjInput { Options = options, Plate = slab, Outline = outline,
                FloorId=floor.Id.Value, FloorLevel=slab.LevelName, ViewName=doc.ActiveView.Name };
            int omitted = 0, walls = 0, curved = 0, blocked = 0, columns = 0;
            var selected = new HashSet<long>(selection.Select(id => id.Value));
            var host = SlabRevitGeometry.ReadSupportWalls(doc, slab, 70, wallLoads:wallLoads);
            var detected=new List<long>();
            var concrete=new Dictionary<long,bool>();
            bool Concrete(Wall wall)
            {
                long type=wall.GetTypeId().Value;
                if(!concrete.TryGetValue(type,out bool found)) concrete[type]=found=IsConcrete(wall);
                return found;
            }
            var neighbours=new List<DjAxis>();
            if(options.AutoDj)
            {
                foreach(var support in host)
                {
                    var wall=doc.GetElement(new ElementId(support.WallId.Value)) as Wall;
                    if(wall==null || !Active(wall))continue;
                    var box=wall.get_BoundingBox(null);
                    if(box==null || box.Min.Z*Mm>=slab.BottomZmm-50)continue;
                    if(wall.StructuralUsage==StructuralWallUsage.NonBearing && !IsDj(wall) && !Concrete(wall))continue;
                    for(int j=1;j<support.Polyline.Count;j++)
                        neighbours.Add(new DjAxis(support.Polyline[j-1],support.Polyline[j],support.WidthMm){Id=wall.Id.Value});
                }
            }
            var permanentColumns=new List<DjAxis>();
            foreach (var c in SlabRevitGeometry.ReadColumns(doc, slab, architectural))
            {
                var vertices = c.Section.SelectMany(x => new[] { x.A, x.B, x.C }).ToList();
                double x0=vertices.Min(p=>p.X), x1=vertices.Max(p=>p.X), y0=vertices.Min(p=>p.Y), y1=vertices.Max(p=>p.Y);
                double dx=x1-x0, dy=y1-y0, width=Math.Min(dx,dy);
                var mid = new SlabPoint((x0+x1)/2, (y0+y1)/2);
                double u = dx >= dy ? Math.Max(1, (dx-width)/2) : 0;
                double v = dx < dy ? Math.Max(1, (dy-width)/2) : 0;
                var a = new DjAxis(new SlabPoint(mid.X-u,mid.Y-v),new SlabPoint(mid.X+u,mid.Y+v),width)
                    { Fixed = true, Column = true, Id = c.Id,
                        SectionMm2=c.Section.Sum(t=>Math.Abs((t.B.X-t.A.X)*(t.C.Y-t.A.Y)-(t.B.Y-t.A.Y)*(t.C.X-t.A.X))/2) };
                if(options.AutoDj)neighbours.Add(a);
                if (!Touches(slab,a)) continue;
                columns++;
                permanentColumns.Add(a);
            }


            foreach (var support in host)
            {
                var wall = doc.GetElement(new ElementId(support.WallId.Value)) as Wall;
                if (wall == null || !Active(wall)) continue;
                var bbox = wall.get_BoundingBox(null);
                if (bbox == null || bbox.Min.Z * Mm >= slab.BottomZmm - 50) continue;
                var kind = CalcWalls.ClassifyWallName(wall.WallType.Name);
                bool dj = IsDj(wall);
                bool concreteSupport=options.AutoDj && !dj && Concrete(wall);
                if (!dj && !concreteSupport && wall.StructuralUsage == StructuralWallUsage.NonBearing &&
                    kind != EWallTypes.KR_Reinforcement && kind != EWallTypes.None) continue;
                var axes = new List<DjAxis>();
                for (int i = 1; i < support.Polyline.Count; i++)
                {
                    var a = new DjAxis(support.Polyline[i-1], support.Polyline[i], support.WidthMm)
                        { Id = wall.Id.Value, Fixed = true };
                    if (Touches(slab, a)) axes.Add(a);
                }
                if (axes.Count == 0) continue;
                var first=axes[0];
                result.WallTypes[wall.Id.Value]=wall.WallType.Name;
                string reason;
                if(dj)reason="Марка Дж";
                else if(!options.AutoDj)reason="Автоопределение выключено";
                else if(!concreteSupport)reason="Не распознан бетон";
                else if(support.Polyline.Count!=2 || !((wall.Location as LocationCurve)?.Curve is Line))reason="Сложная ось";
                else if(!first.IsolatedDj(options,new DjAxis[0]))reason="Размеры вне диапазона";
                else if(!first.IsolatedDj(options,neighbours))reason="Примыкание другой стены или колонны";
                else if(wall.FindInserts(true,false,true,true).Count>0)reason="Вставки или проёмы";
                else
                {
                    dj=true;first.Detected=true;detected.Add(wall.Id.Value);
                    reason="Автоопределение Дж";
                }
                result.Recognition[wall.Id.Value]=reason;
                if(dj)
                {
                    var material=StructuralMaterial(wall);
                    if(material!=null)result.WallMaterials[wall.Id.Value]=material.Name;
                }
                if(dj && options.LockEdgeEnds && !options.ExistingBuilding && support.Polyline.Count==2)
                {
                    axes[0].Pylon=true;
                    axes[0].CheckEdge(outline);
                }
                if (dj && axes[0].EdgeEnd==0 && (options.Mode == DjMode.Replace ||
                    (options.SkipSelected && selected.Contains(wall.Id.Value))))
                {
                    if(options.Mode==DjMode.Replace)
                    {
                        foreach(var a in axes) { a.Pylon=true; result.Replaced.Add(a); }
                        if(support.Polyline.Count!=2 || wall.FindInserts(true,false,true,true).Count!=0)
                            result.Blocked.AddRange(axes);
                    }
                    omitted++; continue;
                }
                if (dj && support.Polyline.Count == 2)
                {
                    DjAxis p = axes[0];
                    p.Pylon = true;
                    p.Fixed = p.EdgeEnd==2 || (!p.Detected && Math.Abs(p.Width - 250)>2 && Math.Abs(p.Width - 200)>2) || wall.FindInserts(true,false,true,true).Count > 0;
                    result.Existing.Add(p);
                }
                else
                {
                    if (dj) curved++;
                    result.Supports.AddRange(axes);
                    walls++;
                }
            }
            result.Supports.AddRange(permanentColumns);
            string autoInfo=options.AutoDj ? $" Автоопределение Дж · длина {options.MinDjLength}–{options.MaxDjLength} мм, толщина {options.MinDjWidth}–{options.MaxDjWidth} мм. Найдено {detected.Count} до исключений."+
                (detected.Count==0?"":" ID стен "+string.Join(", ",detected.OrderBy(x=>x))+".") : "";
            if(options.ExistingBuilding)
            {
                foreach(var p in result.Existing) p.Fixed=true;
                result.Info=$"Существующая плита {slab.ThicknessMm:0} мм. Стен {walls}, колонн {columns}, Дж {result.Existing.Count}. Без варьирования."+autoInfo;
                return result;
            }
            Document ar = source.Resolve(doc, out Transform toHost);
            double z = above ? slab.TopZmm + 200 : slab.BottomZmm - 200;
            result.WallSource=source.Name;
            result.Above=above;
            result.WallCutMm=z;
            using (var collector = new FilteredElementCollector(ar))
            {
                foreach (Wall w in collector.OfClass(typeof(Wall)).Cast<Wall>())
                {
                    if (!Active(w)) continue;
                    bool candidate=w.StructuralUsage == StructuralWallUsage.NonBearing && !IsDj(w) && !(ar==doc && detected.Contains(w.Id.Value));
                    if(!candidate && !options.CanRoom)continue;
                    bool brick=(Math.Abs(w.Width*Mm-250)<=2 || Math.Abs(w.Width*Mm-200)<=2) &&
                        CalcWalls.ClassifyWallName(w.WallType.Name)==EWallTypes.AR_Brick;
                    var box = w.get_BoundingBox(null);
                    if (box == null || toHost.OfPoint(box.Min).Z*Mm > z || toHost.OfPoint(box.Max).Z*Mm < z) continue;
                    var curve=(w.Location as LocationCurve)?.Curve;
                    if(options.CanRoom)
                    {
                        // Стена целиком вместе с дверями и окнами. Учитываем кривые
                        // и координаты экземпляра связи АР. Сомнительные габариты резервируем.
                        if(curve!=null && curve.IsBound && w.Width>0)
                        {
                            var pts=curve.Tessellate().Select(q=>XY(toHost.OfPoint(q))).ToList();
                            for(int j=1;j<pts.Count;j++)
                            {
                                var u=pts[j-1];var v=pts[j];
                                if(Math.Abs(u.X-v.X)>=1 || Math.Abs(u.Y-v.Y)>=1)
                                    result.RoomObstacles.Add(new DjAxis(u,v,w.Width*Mm));
                            }
                        }
                        else
                        {
                            var mid=(box.Min+box.Max)*.5;
                            XYZ End(double x)=>toHost.OfPoint(box.Transform.OfPoint(new XYZ(x,mid.Y,mid.Z)));
                            result.RoomObstacles.Add(new DjAxis(XY(End(box.Min.X-1/Mm)),XY(End(box.Max.X+1/Mm)),
                                (box.Max.Y-box.Min.Y)*Mm+2));
                        }
                    }
                    if(!candidate)continue;
                    if (!(curve is Line axis)) { if(brick)curved++; continue; }
                    var rail = new DjAxis(XY(toHost.OfPoint(axis.GetEndPoint(0))), XY(toHost.OfPoint(axis.GetEndPoint(1))),brick?(w.Width*Mm<225?200:250):w.Width*Mm);
                    if (!Touches(slab, rail)) continue;
                    var cuts = new List<Tuple<double,double>>();
                    bool uncertain = false;
                    foreach (var id in w.FindInserts(true,false,true,true))
                    {
                        var b = ar.GetElement(id)?.get_BoundingBox(null);
                        if (b == null) { uncertain = true; break; }
                        var corners = new List<double>();
                        foreach (double x in new[]{b.Min.X,b.Max.X})
                        foreach (double y in new[]{b.Min.Y,b.Max.Y})
                            corners.Add(rail.Along(XY(toHost.OfPoint(b.Transform.OfPoint(new XYZ(x,y,b.Min.Z))))));
                        cuts.Add(Tuple.Create(corners.Min()-50, corners.Max()+50));
                    }
                    if (uncertain) { if(brick)blocked++; result.Blocked.Add(rail); continue; }
                    double start = -rail.Length / 2, end = rail.Length / 2;
                    foreach (var cut in cuts.OrderBy(c=>c.Item1))
                    {
                        AddRail(rail,cut.Item1,cut.Item2,result.Blocked);
                        if (cut.Item1 > start + 10)
                            AddRail(rail, start, Math.Min(end,cut.Item1),brick?result.Rails:result.Partitions);
                        start = Math.Max(start,cut.Item2);
                    }
                    AddRail(rail,start,end,brick?result.Rails:result.Partitions);
                }
            }
            if (options.SkipSelected && options.Mode != DjMode.Replace && omitted == 0)
                throw new InvalidOperationException("Нет доступных для исключения Дж под плитой. Проверьте выделение и галочку закрепления торцов.");
            result.PrepareLanes();
            int locked = result.Existing.Count(a=>a.Fixed);
            result.Info = $"Стены АР · {source.Name} · {(above?"над плитой":"под плитой")} · Z {z:0.##} мм во внутренних координатах. "+
                $"Опоры под плитой: стен {walls}, колонн {columns}, Дж {result.Existing.Count} (ограничены {locked}), исключено {omitted}. " +
                $"Закреплено у контура Дж: {result.Existing.Count(p=>p.EdgeEnd!=0)}. Участков под Дж: {result.Rails.Count}, криволинейных пропущено или закреплено {curved}, без габаритов проёмов {blocked}."+autoInfo;
            if(options.Mode==DjMode.Replace && !options.LockEdgeEnds)
                result.Info+=" Все Дж заново · торцы не закреплены, распознанные Дж исключены из старта.";
            if(options.Mode==DjMode.Replace)
                result.Info+=options.ContinueBrick
                    ? $" Условная кладка на месте снятых Дж, участков {result.Infill.Count}. Проверьте их по АР. На кромке в прежнем пятне возможно опирание половиной ширины. Проверьте узел и контакт с плитой."
                    : " Используются только фактические стены АР.";
            return result;
        }

        private static bool Touches(SlabRegion s, DjAxis axis)
        {
            int n = (int)Math.Ceiling(axis.Length/250);
            for (int i=0; i<=n; i++)
            for (int j=-1; j<=1; j++)
            {
                var p = axis.At((i/(double)n-.5)*axis.Length, j*axis.Width*.49);
                if (s.Contains(p.X,p.Y)) return true;
            }
            return false;
        }

        private static void AddRail(DjAxis source, double start, double end, List<DjAxis> lines)
        {
            if (end > start + 10) lines.Add(new DjAxis(source.At(start),source.At(end),source.Width));
        }

        public static int Preview(UIDocument ui, DjVariant variant, string floorUid, DjInput data=null)
        {
            var doc = ui.Document;
            var view = doc.ActiveView;
            if (!(view is ViewPlan) || view.IsTemplate || Math.Abs(view.ViewDirection.Z) < .999)
                throw new InvalidOperationException("Откройте горизонтальный план для заливок Дж.");
            Schema schema = Schema.Lookup(PreviewId);
            int count = 0;
            using (var tx = new Transaction(doc, variant == null ? "Вариатор · убрать заливки" : "Вариатор · показать Дж"))
            {
                tx.Start();
                if (schema != null)
                {
                    var ids = new FilteredElementCollector(doc).OwnedByView(view.Id).OfClass(typeof(FilledRegion))
                        .Where(e => e.GetEntity(schema).IsValid()).Select(e=>e.Id).ToList();
                    if (ids.Count != 0) doc.Delete(ids);
                    count = ids.Count;
                }
                if (variant != null)
                {
                    if (schema == null)
                    {
                        var b = new SchemaBuilder(PreviewId);
                        b.SetSchemaName("ReinforcementDjPreview");
                        b.AddSimpleField("FloorUid", typeof(string));
                        schema = b.Finish();
                    }
                    var types = SlabContourDisplay.RegionTypes(doc, new[] { new SlabRgb(215,49,63),
                        new SlabRgb(17,170,98), new SlabRgb(102,123,142) }, "ЕС Вариатор Дж ");
                    var change=new DjChanges(data,variant);
                    var ids = new List<ElementId>();
                    var invisible = SlabContourDisplay.GetInvisibleLineStyle(doc);
                    double z = view.GenLevel?.ProjectElevation ?? 0;
                    void Paint(DjAxis p,int color)
                    {
                        XYZ Corner(int x, int y)
                        {
                            var q = p.At(x*p.Length/2,y*p.Width/2);
                            return new XYZ(q.X/Mm,q.Y/Mm,z);
                        }
                        int before = ids.Count;
                        SlabContourDisplay.AddRegion(view,ids,types[color],invisible,
                            Corner(-1,-1),Corner(1,-1),Corner(1,1),Corner(-1,1));
                        if (before == ids.Count) throw new InvalidOperationException("Не создан контур Дж.");
                        var tag = new Entity(schema);
                        tag.Set("FloorUid",floorUid);
                        doc.GetElement(ids.Last()).SetEntity(tag);
                    }
                    if(variant.Baseline || data.Options.ExistingBuilding)
                        foreach(var p in variant.Layout.Where(a=>a.Pylon))Paint(p,2);
                    else
                        foreach(var p in change.Removed)Paint(p,0);
                    SlabContourDisplay.BringVisibleDetailsToFront(doc,view,ids);
                    // При частичном совпадении поверх старой оси виден полный новый габарит.
                    int start=ids.Count;
                    if(!variant.Baseline && !data.Options.ExistingBuilding)
                        foreach(var p in change.Proposed)Paint(p,1);
                    SlabContourDisplay.BringVisibleDetailsToFront(doc,view,ids.Skip(start).ToList());
                    count = ids.Count;
                }
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил изменения вида.");
            }
            ui.RefreshActiveView();
            return count;
        }
    }
}