using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json;

namespace Reinforcement {
 internal sealed class RealPart {
    public long id;
    public string uid,name,kind,level,usage;
    public double[] box,line;
    public double width,volume;
    public bool dj;
    public List<double[]> faces=new List<double[]>();
    public List<double[][]> holes=new List<double[][]>();
 }
 internal sealed class RealHouse {
    public string project,version;
    public List<RealPart> parts=new List<RealPart>();
    public List<string> warnings=new List<string>();
    public Dictionary<string,double> levels=new Dictionary<string,double>();
    public List<string> links=new List<string>();
    static double M(double x)=>Math.Round(.3048*x,5);
    static double[] Pt(XYZ a)=>new[]{M(a.X),M(a.Y),M(a.Z)};
    static IEnumerable<Solid> Solids(GeometryElement g){
        if(g==null)yield break;
        foreach(var o in g){
            if(o is Solid s && s.Faces.Size>0&&s.Volume>1e-6)yield return s;
            if(o is GeometryInstance i)foreach(var sub in Solids(i.GetInstanceGeometry()))yield return sub;
        }
    }
    internal static RealHouse Read(Document doc){
        var result=new RealHouse{project=doc.Title,version=doc.Application.VersionNumber};
        foreach(Level l in new FilteredElementCollector(doc).OfClass(typeof(Level)))result.levels[l.Name]=M(l.ProjectElevation);
        foreach(RevitLinkInstance link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)))
            result.links.Add(link.Name+(link.GetLinkDocument()==null?" (выгружена)":" (отдельная модель)"));
        var cats=new List<BuiltInCategory>{BuiltInCategory.OST_Floors,BuiltInCategory.OST_Walls,BuiltInCategory.OST_StructuralColumns,BuiltInCategory.OST_StructuralFoundation,BuiltInCategory.OST_StructuralFraming,BuiltInCategory.OST_GenericModel,BuiltInCategory.OST_Roofs};
        var opts=new Options{DetailLevel=ViewDetailLevel.Fine,IncludeNonVisibleObjects=false};
        foreach(var e in new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(cats)).WhereElementIsNotElementType()){
            try{
                var family=(e as FamilyInstance)?.Symbol?.FamilyName??"";
                string label=(family+" "+e.Name).Trim(),low=label.ToLowerInvariant();
                long cat=e.Category.Id.Value;
                bool pile=low.Contains("сва")&&!low.Contains("свар");
                if(cat==(long)BuiltInCategory.OST_GenericModel&&!pile)continue;
                if(e.DemolishedPhaseId!=ElementId.InvalidElementId||e.DesignOption!=null&&!e.DesignOption.IsPrimary)continue;
                var b=e.get_BoundingBox(null);if(b==null)continue;
                var a=new RealPart{id=e.Id.Value,uid=e.UniqueId,name=label,level=doc.GetElement(e.LevelId)?.Name,
                    box=Pt(b.Min).Concat(Pt(b.Max)).ToArray(),
                    dj=low.Contains("пилон")||low.Contains("дж")||low.Contains("диафраг")};
                bool foundation=cat==(long)BuiltInCategory.OST_StructuralFoundation;
                a.kind=e is Wall?"wall":e is Floor||e is RoofBase?(foundation?"raft":"slab"):pile?"pile":foundation?"foot":cat==(long)BuiltInCategory.OST_StructuralFraming?"beam":"column";
                var lc=(e.Location as LocationCurve)?.Curve;
                if(lc is Line line)a.line=Pt(line.GetEndPoint(0)).Concat(Pt(line.GetEndPoint(1))).ToArray();
                if(e is Wall w){
                    a.width=M(w.Width);a.usage=w.StructuralUsage.ToString();
                    if(a.line==null)result.warnings.Add("Непрямая стена "+a.id);
                }
                if(e.Location is LocationPoint loc&&a.line==null)a.line=Pt(loc.Point);
                if(a.kind=="pile"||a.kind=="column"||a.kind=="beam"){
                    a.volume=Math.Round((e.get_Parameter(BuiltInParameter.HOST_VOLUME_COMPUTED)?.AsDouble()??0)*.028316846592,5);
                    result.parts.Add(a);continue;
                }
                var solids=Solids(e.get_Geometry(opts)).ToList();
                double side=0,sumArea=0;var sides=new List<PlanarFace>();
                foreach(var solid in solids){
                    a.volume+=solid.Volume*.028316846592;
                    foreach(Face f in solid.Faces){
                        if(!(f is PlanarFace pf))continue;
                        var n=pf.FaceNormal;
                        if(e is Wall){
                            if(Math.Abs(n.Z)>.001||lc==null||!(lc is Line ll)||Math.Abs(ll.Direction.DotProduct(n))>.01)continue;
                            if(pf.Area>side){side=pf.Area;sides.Clear();sides.Add(pf);}
                            continue;
                        }
                        if(n.Z<.99999)continue;
                        sumArea+=pf.Area*.09290304;
                        var mesh=pf.Triangulate();
                        for(int j=0;j<mesh.NumTriangles;j++){
                            var t=mesh.get_Triangle(j);
                            a.faces.Add(Pt(t.get_Vertex(0)).Concat(Pt(t.get_Vertex(1))).Concat(Pt(t.get_Vertex(2))).ToArray());
                        }
                        sides.Add(pf);
                    }
                }
                if(!(e is Wall)&&sumArea>0)a.width=Math.Round(a.volume/sumArea,4);
                foreach(var pf in sides){
                    var loops=pf.GetEdgesAsCurveLoops().Select(loop=>loop.SelectMany(c=>{var pts=c.Tessellate();return pts.Take(pts.Count-1);}).ToArray()).ToList();
                    double Area(XYZ[] pts){double area=0;for(int i=1;i+1<pts.Length;i++)area+=(pts[i]-pts[0]).CrossProduct(pts[i+1]-pts[0]).GetLength();return area;}
                    foreach(var loop in loops.OrderByDescending(Area).Skip(1))a.holes.Add(loop.Select(Pt).ToArray());
                    if(e is Wall){
                        var mesh=pf.Triangulate();
                        for(int j=0;j<mesh.NumTriangles;j++){
                            var t=mesh.get_Triangle(j);
                            a.faces.Add(Pt(t.get_Vertex(0)).Concat(Pt(t.get_Vertex(1))).Concat(Pt(t.get_Vertex(2))).ToArray());
                        }
                    }
                }
                if(a.faces.Count==0)result.warnings.Add("Нет плоской грани "+a.id);
                result.parts.Add(a);
            }catch(Exception error){result.warnings.Add(e.Id.Value+" "+error.Message);}
        }
        return result;
    }
 }
}