using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Одна связная по сторонам компонента одного диапазона. Первый контур внешний.
    internal sealed class PlateRegion
    {
        public int Band;
        public List<PlatePatch> Parts;
        public List<SlabPoint[]> Loops;
        // Для знаковых величин сохраняем знак экстремума с наибольшим модулем.
        public double LabelValue => Parts.Aggregate((p,q)=>Math.Abs(q.DisplayValue)>Math.Abs(p.DisplayValue)?q:p).DisplayValue;

        // Кандидаты внутри четырёхугольников и в центре общего габарита. По всем
        // границам (включая отверстия) ищем место с запасом для вытянутой надписи.
        internal SlabPoint LabelPoint(double aspect=1,double ux=1,double uy=0)
        {
            var outer=Loops[0];
            var mid=new SlabPoint((outer.Min(p=>p.X)+outer.Max(p=>p.X))/2,
                (outer.Min(p=>p.Y)+outer.Max(p=>p.Y))/2);
            double best=-1, tie=double.PositiveInfinity;
            SlabPoint pick=default(SlabPoint);
            void Consider(SlabPoint q)
            {
                bool inside=false;
                double gap=double.PositiveInfinity;
                foreach(var loop in Loops)
                {
                    SlabPoint a=loop[loop.Length-1];
                    foreach(var b in loop)
                    {
                        if((a.Y>q.Y)!=(b.Y>q.Y) && q.X<a.X+(b.X-a.X)*(q.Y-a.Y)/(b.Y-a.Y))
                            inside=!inside;
                        double x=((q.X-a.X)*ux+(q.Y-a.Y)*uy)/aspect, y=(q.Y-a.Y)*ux-(q.X-a.X)*uy;
                        double dx=((b.X-a.X)*ux+(b.Y-a.Y)*uy)/aspect,dy=(b.Y-a.Y)*ux-(b.X-a.X)*uy;
                        double t=Math.Max(0,Math.Min(1,(x*dx+y*dy)/(dx*dx+dy*dy)));
                        gap=Math.Min(gap,(x-dx*t)*(x-dx*t)+(y-dy*t)*(y-dy*t));
                        if(gap<best-1e-8)return;
                        a=b;
                    }
                }
                double d=(mid.X-q.X)*(mid.X-q.X)+(mid.Y-q.Y)*(mid.Y-q.Y);
                if(!inside || gap<=0 || (Math.Abs(gap-best)<1e-8 && d>=tie))return;
                best=gap;tie=d;pick=q;
            }
            Consider(mid);
            foreach(var part in Parts)
                Consider(new SlabPoint(part.Corners.Average(p=>p.X),part.Corners.Average(p=>p.Y)));
            if(best<0)throw new InvalidOperationException("Не найдена внутренняя точка подписи изополя.");
            return pick;
        }
    }

    internal static class PlateRegions
    {
        private const double Eps = 1e-5; // мм, только для совпадающих вершин после интерполяции
        public static IEnumerable<PlateRegion> Build(SlabFeMesh mesh, SlabField field)
        {
            var cells = new List<PlatePatch>();
            int n = Math.Min(mesh.Elements.Count, field.Values.Length);
            for(int e=0;e<n;e++)
            foreach(var p in PlatePatch.ForCell(mesh,field,e,field.Band(e)))
                cells.Add(new PlatePatch { Corners=p.Corners, Band=p.Band,
                    DisplayValue=field.Discrete ? p.Band : field.Values[e] });
            return Merge(cells, field.SplitCells != null && field.SplitCells.Count>0,
                Math.Max(1,mesh.CharacteristicSizeMm));
        }

        // Допуск коротких кривых относится только к эскизу Revit. Обе стороны
        // общей границы получают одну точку. Исходные части КЭ и площади шкалы не меняются.
        internal static List<PlateRegion> ForDrawing(SlabFeMesh mesh,SlabField field,double tolerance)
        {
            var regions=Build(mesh,field).ToList();
            if(tolerance<=0)return regions;
            var nodes=new HashSet<(long,long)>(mesh.Nodes.Select(p=>Key(new SlabPoint(p.X,p.Y))));
            var snap=new Dictionary<(long,long),SlabPoint>();
            (long,long) Key(SlabPoint p)=>((long)Math.Round(p.X/Eps),(long)Math.Round(p.Y/Eps));
            double Dist(SlabPoint a,SlabPoint b)=>(b.X-a.X)*(b.X-a.X)+(b.Y-a.Y)*(b.Y-a.Y);
            SlabPoint Get(SlabPoint p) => snap.TryGetValue(Key(p),out var q)?q:p;
            double tol=tolerance*tolerance;
            foreach(var region in regions)
            foreach(var loop in region.Loops)
            for(int i=0;i<loop.Length;i++)
            {
                var a=loop[i];var b=loop[(i+1)%loop.Length];
                if(Dist(a,b)>tol)continue;
                bool baseA=nodes.Contains(Key(a)), baseB=nodes.Contains(Key(b));
                if(baseA && baseB)continue;
                var p=baseA?a:baseB?b:new SlabPoint((a.X+b.X)/2,(a.Y+b.Y)/2);
                snap[Key(a)]=snap[Key(b)]=p;
            }
            if(snap.Count==0)return regions;
            foreach(var region in regions)
            {
                var revised=new List<SlabPoint[]>();
                foreach(var loop in region.Loops)
                {
                    var line=new List<SlabPoint>();
                    foreach(var v in loop)
                    {
                        var q=Get(v);
                        if(line.Count==0 || Dist(line.Last(),q)>Eps*Eps)line.Add(q);
                    }
                    if(line.Count>1 && Dist(line[0],line.Last())<=Eps*Eps)line.RemoveAt(line.Count-1);
                    var outline=line.ToArray();
                    if(outline.Length<3 || SignedArea(outline)*SignedArea(loop)<=0)
                        throw new InvalidOperationException("Отдельное пятно меньше допуска Revit. Измените шаг сетки или уточните нахлёстку.");
                    revised.Add(outline);
                }
                region.Loops=revised;
            }
            return regions;
        }

        private sealed class Edge
        {
            public int From,To,Owner;
        }

        private static IEnumerable<PlateRegion> Merge(List<PlatePatch> cells, bool split, double pitch)
        {
            // У частей КЭ с нахлёсткой на общей стороне бывают разные точки разбиения.
            // Перед исключением встречных рёбер делим их по всем совпадающим вершинам.
            var points = new List<SlabPoint>();
            var ids = new Dictionary<(long,long),int>();
            var buckets = new Dictionary<(long,long),List<int>>();
            long Bin(double x) => (long)Math.Floor(x/pitch);
            int Vertex(SlabPoint p)
            {
                var key=((long)Math.Round(p.X/Eps),(long)Math.Round(p.Y/Eps));
                if(ids.TryGetValue(key,out int index)) return index;
                ids[key]=index=points.Count;
                points.Add(p);
                if(split)
                {
                    var code=(Bin(p.X),Bin(p.Y));
                    if(!buckets.TryGetValue(code,out var bin))buckets[code]=bin=new List<int>();
                    bin.Add(index);
                }
                return index;
            }

            int[][] corners=cells.Select(c=>c.Corners.Select(Vertex).ToArray()).ToArray();
            var parent=Enumerable.Range(0,cells.Count).ToArray();
            int Root(int i)
            {
                while(parent[i]!=i){ parent[i]=parent[parent[i]]; i=parent[i]; }
                return i;
            }
            var edges=new Dictionary<(int,int,int),Edge>();
            void Add(int i,int a,int b)
            {
                if(a==b)return;
                int band=cells[i].Band;
                if(edges.TryGetValue((band,b,a),out var other))
                {
                    parent[Root(i)]=Root(other.Owner);
                    edges.Remove((band,b,a));
                }
                else edges.Add((band,a,b),new Edge{From=a,To=b,Owner=i});
            }
            var cuts=new List<(double t,int id)>();
            for(int i=0;i<cells.Count;i++)
            for(int k=0;k<4;k++)
            {
                int a=corners[i][k],b=corners[i][(k+1)%4];
                if(!split || a==b){Add(i,a,b);continue;}
                var p=points[a];var q=points[b];
                double dx=q.X-p.X,dy=q.Y-p.Y, length=Math.Sqrt(dx*dx+dy*dy);
                cuts.Clear();
                for(long x=Bin(Math.Min(p.X,q.X)-Eps);x<=Bin(Math.Max(p.X,q.X)+Eps);x++)
                for(long y=Bin(Math.Min(p.Y,q.Y)-Eps);y<=Bin(Math.Max(p.Y,q.Y)+Eps);y++)
                {
                    if(!buckets.TryGetValue((x,y),out var bin))continue;
                    foreach(int v in bin)
                    {
                        if(v==a||v==b)continue;
                        double u=points[v].X-p.X,w=points[v].Y-p.Y;
                        if(Math.Abs(u*dy-w*dx)>Eps*length)continue;
                        double t=(u*dx+w*dy)/length;
                        if(t>Eps && t<length-Eps)cuts.Add((t,v));
                    }
                }
                cuts.Sort();
                int last=a;
                foreach(var c in cuts){Add(i,last,c.id);last=c.id;}
                Add(i,last,b);
            }
            var borders=edges.Values.ToLookup(e=>Root(e.Owner));
            foreach(var group in Enumerable.Range(0,cells.Count).GroupBy(Root))
            {
                var parts=group.Select(i=>cells[i]).ToList();
                var loops=Trace(borders[group.Key],points,parts.Sum(p=>p.AreaMm2));
                if(loops!=null)
                {
                    yield return new PlateRegion{Band=parts[0].Band,Parts=parts,Loops=loops};
                    continue;
                }
                // Если отверстие касается контура в точке, Revit отвергает такой эскиз.
                // Делим только затронутую компоненту, без срезания углов и изменения площади.
                if(parts.Count==1)throw new InvalidOperationException("Вырожденный контур ячейки изополя.");
                foreach(var r in Divide(parts,pitch))yield return r;
            }
        }

        internal static IEnumerable<PlateRegion> Divide(List<PlatePatch> parts,double pitch)
        {
            var p=parts.SelectMany(c=>c.Corners).ToArray();
            bool x=p.Max(v=>v.X)-p.Min(v=>v.X)>=p.Max(v=>v.Y)-p.Min(v=>v.Y);
            var sorted=parts.OrderBy(c=>c.Corners.Average(v=>x?v.X:v.Y)).ToList();
            int n=sorted.Count/2;
            foreach(var half in new[]{sorted.GetRange(0,n),sorted.GetRange(n,sorted.Count-n)})
                foreach(var region in Merge(half,true,Math.Max(1,pitch))) yield return region;
        }

        internal static double SignedArea(SlabPoint[] p)
        {
            double area=0;
            for(int i=2;i<p.Length;i++)
                area+=(p[i-1].X-p[0].X)*(p[i].Y-p[0].Y)-(p[i].X-p[0].X)*(p[i-1].Y-p[0].Y);
            return area/2;
        }

        private static List<SlabPoint[]> Trace(IEnumerable<Edge> edges,List<SlabPoint> points,double expected)
        {
            var next=new Dictionary<int,int>();
            foreach(var e in edges)
            {
                if(next.ContainsKey(e.From))return null;
                next.Add(e.From,e.To);
            }
            var loops=new List<SlabPoint[]>();
            foreach(int start in next.Keys.ToArray())
            {
                if(!next.ContainsKey(start))continue;
                int current=start;
                var line=new List<SlabPoint>();
                do
                {
                    if(!next.TryGetValue(current,out int to))return null;
                    line.Add(points[current]);next.Remove(current);current=to;
                }while(current!=start);
                var simplified=new List<SlabPoint>();
                for(int j=0;j<line.Count;j++)
                {
                    var a=line[(j+line.Count-1)%line.Count];var b=line[j];var c=line[(j+1)%line.Count];
                    double dx=b.X-a.X,dy=b.Y-a.Y,u=c.X-b.X,v=c.Y-b.Y;
                    if(dx*u+dy*v>0 && Math.Abs(dx*v-dy*u)<Eps*Math.Sqrt(dx*dx+dy*dy))continue;
                    simplified.Add(b);
                }
                if(simplified.Count<3)return null;
                loops.Add(simplified.ToArray());
            }
            if(loops.Count(p=>SignedArea(p)>0)!=1 ||
                Math.Abs(loops.Sum(SignedArea)-expected)>Math.Max(.001,expected*1e-9))return null;
            return loops.OrderByDescending(SignedArea).ToList();
        }
    }
}
