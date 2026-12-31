using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Box = Reinforcement.WallScheme.Box;

namespace Reinforcement
{
    // Разрез стенки по середине толщины. Положение сохраняем в координатах вида.
    internal sealed class WallSectionProfile
    {
        internal Box Bounds;
        internal readonly List<Box> Cuts=new List<Box>(), Upper=new List<Box>();
        private readonly View _view;
        private readonly XYZ _base;
        private readonly double _depth;
        internal double DepthMm=>Mm(_depth);
        private static double Mm(double ft)=>ft*304.8;
        private double X(XYZ pt)=>Mm(pt.DotProduct(_view.RightDirection));
        private static List<Solid> Solids(Element e)=>e.get_Geometry(new Options{DetailLevel=ViewDetailLevel.Fine})
            .OfType<Solid>().Where(s=>s.Faces.Size>0 && s.Volume>1e-8).ToList();

        private List<(double L,double R)> Slice(List<Solid> solids,double z)
        {
            var parts=new List<(double L,double R)>();
            var start=_base+XYZ.BasisZ*(z/304.8);
            var line=Line.CreateBound(start+_view.RightDirection*((Bounds.L-50)/304.8),
                                      start+_view.RightDirection*((Bounds.R+50)/304.8));
            using(var options=new SolidCurveIntersectionOptions())
            foreach(var s in solids)
            using(var hit=s.IntersectWithCurve(line,options))
                for(int i=0;i<hit.SegmentCount;i++)
                {
                    var c=hit.GetCurveSegment(i);
                    double a=X(c.GetEndPoint(0)), b=X(c.GetEndPoint(1));
                    parts.Add((Math.Min(a,b),Math.Max(a,b)));
                }
            var result=new List<(double L,double R)>();
            foreach(var p in parts.OrderBy(a=>a.L))
            {
                int n=result.Count-1;
                if(n<0 || p.L>result[n].R+0.5)result.Add(p);
                else result[n]=(result[n].L,Math.Max(p.R,result[n].R));
            }
            return result;
        }

        internal WallSectionProfile(Wall wall,View view,List<FamilyInstance> symbols,WallScheme.Settings settings,Action<string> note)
        {
            if(!((wall.Location as LocationCurve)?.Curve is Line line) ||
                Math.Abs(line.Direction.DotProduct(view.RightDirection))<0.99999999 ||
                wall.CrossSection!=WallCrossSection.Vertical || wall.WallType.Kind!=WallKind.Basic)
                throw new InvalidOperationException("Нужна вертикальная прямая стена параллельно плоскости разреза.");
            _view=view;
            var solids=Solids(wall);
            var points=solids.SelectMany(s=>s.Edges.Cast<Edge>()).SelectMany(a=>a.Tessellate()).ToList();
            if(points.Count==0)throw new InvalidOperationException("Нет доступного тела стены.");
            double D(XYZ p)=>p.DotProduct(view.ViewDirection);
            _depth=(points.Min(D)+points.Max(D))/2;
            _base=view.ViewDirection*_depth;
            Bounds=new Box(points.Min(X),points.Max(X),Mm(points.Min(p=>p.Z)),Mm(points.Max(p=>p.Z)));
            var heights=points.Select(p=>Mm(p.Z)).OrderBy(z=>z).Aggregate(new List<double>(),(a,z)=>{
                if(a.Count==0 || z-a.Last()>0.5)a.Add(z);return a;});
            if(heights.Count>150)throw new InvalidOperationException("Сложный профиль. Проверьте вручную.");
            for(int i=1;i<heights.Count;i++)
            {
                double b=heights[i-1],t=heights[i];
                var low=Slice(solids,b+0.2*(t-b));
                var high=Slice(solids,t-0.2*(t-b));
                if(low.Count==0 || low.Count!=high.Count || low.Where((p,j)=>Math.Abs(p.L-high[j].L)>1 || Math.Abs(p.R-high[j].R)>1).Any())
                    throw new InvalidOperationException("Ступенчатый торец, косой край или непрямоугольный вырез. Нужна ручная проверка.");
                // Прямоугольный вырез может выходить на торец стены.
                for(int j=0;j<=low.Count;j++)
                {
                    double l=j==0?Bounds.L:low[j-1].R,r=j==low.Count?Bounds.R:low[j].L;
                    if(r-l<=0.5)continue;
                    var prior=Cuts.FirstOrDefault(h=>Math.Abs(h.L-l)<1 && Math.Abs(h.R-r)<1 && Math.Abs(h.T-b)<1);
                    if(prior!=null)prior.T=t;else Cuts.Add(new Box(l,r,b,t));
                }
            }
            if(Cuts.Any(h=>(h.L<=Bounds.L+0.5 || h.R>=Bounds.R-0.5) && (h.B<=Bounds.B+0.5 || h.T>=Bounds.T-0.5)))
                throw new InvalidOperationException("Ступенчатый торец. Нужна ручная проверка.");
            foreach(var f in symbols)
            {
                if(!(f.Location is LocationPoint lp))continue;
                double x=X(lp.Point),y=Mm(lp.Point.Z);
                if(!Bounds.InsideX(x)||y<Bounds.B||y>Bounds.T)continue;
                double Read(string key)=>(f.LookupParameter(key)??f.Symbol.LookupParameter(key))?.AsDouble()*304.8??0;
                double a=Read("Обозначение_длина"),b=Read("Обозначение_ширина");
                double dot=Math.Abs(f.GetTransform().BasisX.DotProduct(view.RightDirection));
                if(a<=0 || b<=0 || (dot>1e-6 && dot<0.999999))throw new InvalidOperationException("Не распознан прямоугольник обозначения "+f.Id);
                if(dot<0.5){double swap=a;a=b;b=swap;}
                var h=new Box(x-a/2,x+a/2,Math.Max(y-b/2,Bounds.B),y+b/2);
                if(Cuts.Any(k=>k.Overlaps(h) && Math.Abs(k.L-h.L)<5 && Math.Abs(k.R-h.R)<5 && Math.Abs(k.T-h.T)<5 && Math.Abs(k.B-h.B)<5))
                    continue;
                if(h.L<=Bounds.L||h.R>=Bounds.R||h.T>=Bounds.T||Cuts.Any(k=>k.Overlaps(h)))
                    throw new InvalidOperationException("Обозначение "+f.Id+" пересекает другой контур или выходит за стену.");
                Cuts.Add(h);
            }
            if(Cuts.Any(h=>h.T>=Bounds.T-1))throw new InvalidOperationException("Вырез открыт сверху.");
            if(settings.Bends || (settings.Bars && settings.Continue))
                ReadUpper(wall,settings.Bars && settings.Continue?settings.Lap:1,note);
        }

        private void ReadUpper(Wall wall,double lap,Action<string> note)
        {
            var bb=wall.get_BoundingBox(null);
            var range=new Outline(new XYZ(bb.Min.X-0.1,bb.Min.Y-0.1,bb.Max.Z-0.1),bb.Max+new XYZ(0.1,0.1,(1200+lap)/304.8));
            var floors=new List<Box>();
            var next=new List<Box>();
            using(var nearby=WallStraightPlacement.ModelNeighbors(wall,_view))
            foreach(var e in nearby.WherePasses(new ElementMulticlassFilter(new List<Type>{typeof(Wall),typeof(Floor)}))
                .WherePasses(new BoundingBoxIntersectsFilter(range)))
            {
                if(e.Id==wall.Id || e.DesignOption?.Id!=wall.DesignOption?.Id)continue;
                var box=e.get_BoundingBox(null);
                if(box==null)continue;
                double b=Mm(box.Min.Z),t=Mm(box.Max.Z);
                if(e is Floor)
                {
                    if(Math.Abs(b-Bounds.T)>10 || t<=Bounds.T)continue;
                    var solids=Solids(e);
                    foreach(var p in Slice(solids,(b+t)/2))floors.Add(new Box(p.L,p.R,b,t));
                }
                if(e is Wall up && up.CrossSection==WallCrossSection.Vertical &&
                    (up.Location as LocationCurve)?.Curve is Line axis &&
                    Math.Abs(axis.Direction.DotProduct(_view.RightDirection))>0.99999999 &&
                    b>=Bounds.T-10 && t>=b+lap-0.5)
                {
                    var solids=Solids(up);
                    var levels=solids.SelectMany(s=>s.Edges.Cast<Edge>()).SelectMany(edge=>edge.Tessellate())
                        .Select(p=>Mm(p.Z)).Where(z=>z>b+0.1&&z<b+lap-0.1).Concat(new[]{b,b+lap}).Distinct().OrderBy(z=>z).ToList();
                    var spans=new List<(double L,double R)>{(Bounds.L,Bounds.R)};
                    for(int i=1;i<levels.Count && spans.Count>0;i++)
                    {
                        var slice=Slice(solids,(levels[i-1]+levels[i])/2);
                        spans=(from p in spans from q in slice
                            let l=Math.Max(p.L,q.L) let r=Math.Min(p.R,q.R) where r>l+1 select (l,r)).ToList();
                    }
                    foreach(var p in spans)next.Add(new Box(p.L,p.R,b,t));
                }
            }
            foreach(var a in floors)
            foreach(var b in next.Where(n=>Math.Abs(n.B-a.T)<=10))
            {
                double l=Math.Max(a.L,b.L),r=Math.Min(a.R,b.R);
                if(r>l+1)Upper.Add(new Box(l,r,a.T,a.T+lap));
            }
            Upper.Sort((a,b)=>a.L.CompareTo(b.L));
            for(int i=Upper.Count-1;i>0;i--)
            {
                var a=Upper[i-1];var b=Upper[i];
                if(a.R<b.L-0.5)continue;
                if(Math.Abs(b.B-a.B)>1)
                {
                    if(a.R>b.L+0.5)throw new InvalidOperationException("Неоднозначная отметка верха плит.");
                    continue;
                }
                a.R=Math.Max(a.R,b.R); Upper.RemoveAt(i);
            }
            if(Upper.Sum(a=>a.R-a.L)<Bounds.R-Bounds.L-1)
                note("Где продолжение над плитой не подтверждено, действует поле «Выше стены». Проверьте анкеровку.");
        }
    }
}
