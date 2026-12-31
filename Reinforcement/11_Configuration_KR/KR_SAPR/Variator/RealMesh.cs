using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;

namespace Reinforcement {
 internal class RealConfig {
    public double step=.5,q=4.5,Ep=9000,Ew=14400,kPile=0;
    public bool fixedBase,mergeDrops;
    public string note="";
    public long omit;
    public List<RealPart> additions=new List<RealPart>();
    public List<long> removed=new List<long>();
 }
 internal sealed class RealCell {
    public int[] n;
    public long id;
    public string kind;
    public double t,area;
    public long? dropId;
    public double[] steel,fast,before;
    [JsonIgnore] public double[] analog;
    [JsonIgnore] public bool recalc;
    public double[] m;
    public double nz;
 }
 internal sealed class RealMesh {
    public string project,job;
    public RealConfig cfg;
    public List<double[]> points=new List<double[]>();
    public List<RealCell> cells=new List<RealCell>();
    public List<string> warnings=new List<string>();
    public Dictionary<long,string> ids=new Dictionary<long,string>();
    public Dictionary<long,string> names=new Dictionary<long,string>();
    public List<int> feet=new List<int>();
    public List<long> piles=new List<long>();
    public double weight;
    public int detached,overlap,missing,unsupported;
    public double lostArea,addedArea;
    public string status;
    public double[] dz;
    public string resultType;
    internal static string Num(double x)=>x.ToString("0.##########",CultureInfo.InvariantCulture);
    internal static bool Base(RealPart p)=>p.kind=="raft"||p.kind=="foot"||p.name.ToLowerInvariant().Contains("фундаментная плит");
    internal static bool Wall(RealPart p)=>p.kind=="wall"&&p.line?.Length==6&&p.width>=.12&&(p.dj||p.usage!="NonBearing"||p.name.ToLowerInvariant().Contains("бетон"));
    static bool InvalidDepth(RealPart p)=>p.box!=null&&p.width>p.box[5]-p.box[2]+.02;
    internal static bool Plate(RealPart p)=>!InvalidDepth(p)&&!p.name.ToLowerInvariant().Contains("утеплит")&&!p.name.ToLowerInvariant().Contains("подготов")&&p.faces.Count>0&&(p.kind=="slab"||Base(p))&&p.width>=.09;
    static double Sq(double x)=>x*x;
    static bool Inside(double x,double y,double[] t){
        double D(int a,int b)=>(t[b]-t[a])*(y-t[a+1])-(t[b+1]-t[a+1])*(x-t[a]);
        double p=D(0,3),q=D(3,6),r=D(6,0);
        return Math.Abs(p+q+r)>1e-9 && (Math.Min(p,Math.Min(q,r))>=-1e-8||Math.Max(p,Math.Max(q,r))<=1e-8);
    }
    static double Size(double[] t)=>Math.Abs((t[3]-t[0])*(t[7]-t[1])-(t[6]-t[0])*(t[4]-t[1]))/2;
    public static RealMesh Build(RealHouse house,RealConfig cfg,string job){
        var res=new RealMesh{cfg=cfg,project=house.project,job=job};
        if(!(cfg.step>=.2&&cfg.step<=1.5&&cfg.Ep>=1000&&cfg.Ew>=1000&&cfg.q>=0&&cfg.q<=100&&cfg.kPile>=0))throw new ArgumentException("Проверьте шаг, жёсткости и q.");
        double h=cfg.step;
        var parts=house.parts.Where(a=>a.id!=cfg.omit&&!cfg.removed.Contains(a.id)).Concat(cfg.additions).ToList();
        foreach(var p in parts){res.ids[p.id]=p.uid;res.names[p.id]=p.name;}
        foreach(var p in parts.Where(p=>(p.kind=="slab"||Base(p))&&InvalidDepth(p))){
            res.missing++;res.warnings.Add($"Некорректная толщина V/S {p.width:0.###} м больше высоты элемента {p.id}. Исключён, проверьте уклон.");
        }
        var slabs=parts.Where(Plate).OrderByDescending(p=>p.width).ToList();
        var walls=parts.Where(Wall).ToList();
        var columns=parts.Where(a=>a.kind=="column"&&a.line?.Length==3&&a.box[5]-a.box[2]>.5&&Math.Max(a.box[3]-a.box[0],a.box[4]-a.box[1])<=2.5).ToList();
        int excluded=parts.Count(a=>a.kind=="column")-columns.Count;
        if(excluded>0)res.warnings.Add("Нет подтверждения геометрии колонны для "+excluded+" семейств, исключены.");
        foreach(var a in walls)if(!a.dj&&a.width>=.18&&a.width<=.35){
            double l=Math.Sqrt(Sq(a.line[3]-a.line[0])+Sq(a.line[4]-a.line[1]));
            if(l>=.8&&l<=2.5&&a.holes.Count==0)a.dj=true;
        }
        res.warnings.Add("Короткие стены 0,8–2,5 м без проёмов отмечены как возможные Дж по геометрии.");
        var piles=parts.Where(a=>a.kind=="pile").ToList();
        res.warnings.AddRange(house.warnings);
        if(slabs.Count==0)throw new InvalidOperationException("Не найдены горизонтальные плиты.");
        // Реальные высоты основных граней. Ступени в пределах 8 см объединяем.
        var gs=slabs.GroupBy(a=>Math.Round(a.faces.OrderByDescending(Size).First()[2],3)).OrderBy(g=>g.Key).ToList();
        var levels=new List<double>();
        var zmap=new Dictionary<long,double>();
        foreach(var g in gs){
            if(levels.Count==0||g.Key-levels.Last()>.08)levels.Add(g.Key);
            foreach(var p in g)zmap[p.id]=levels.Last();
        }
        var replace=slabs.GroupBy(p=>zmap[p.id]).ToDictionary(g=>g.Key,g=>Math.Round(g.OrderByDescending(a=>a.faces.Sum(Size)).First().faces.OrderByDescending(Size).First()[2],3));
        foreach(var p in slabs)zmap[p.id]=replace[zmap[p.id]];
        levels=levels.Select(z=>replace[z]).ToList();
        var levelArea=slabs.GroupBy(p=>zmap[p.id]).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.faces.Sum(Size)));
        var main=levels.Where(z=>levelArea[z]>=Math.Min(30,levelArea.Values.Max()*.1)).ToList();
        if(main.Count==0)throw new InvalidOperationException("Нет опорных отметок.");
        double baseZ=slabs.Where(Base).Select(p=>zmap[p.id]).DefaultIfEmpty(main.First()).Min();
        if(!slabs.Any(Base))res.warnings.Add("Фундаментная плита не распознана. Низ модели на отметке "+Num(baseZ));
        int I(double x)=>(int)Math.Round(x/h);
        var nodes=new Dictionary<(int,int,double),int>();
        int N(int x,int y,double z){
            var k=(x,y,Math.Round(z,5));
            if(!nodes.TryGetValue(k,out int id)){
                if(nodes.Count>900000)throw new InvalidOperationException("Более 900 тыс. узлов. Увеличьте шаг.");
                nodes[k]=id=nodes.Count+1;res.points.Add(new[]{Math.Round(x*h,5),Math.Round(y*h,5),k.Item3});
            }return id;
        }
        var plateCells=new HashSet<(int,int,double)>();
        var slabNodes=new HashSet<int>();
        foreach(var p in slabs){
            var fill=new HashSet<(int,int)>();double z=zmap[p.id];
            foreach(var t in p.faces){
                if(Math.Abs(t[2]-z)>.09)continue;
                int x0=I(Math.Min(t[0],Math.Min(t[3],t[6])))-1,x1=I(Math.Max(t[0],Math.Max(t[3],t[6])))+1;
                int y0=I(Math.Min(t[1],Math.Min(t[4],t[7])))-1,y1=I(Math.Max(t[1],Math.Max(t[4],t[7])))+1;
                for(int x=x0;x<x1;x++)for(int y=y0;y<y1;y++)
                    if(Inside((x+.5)*h,(y+.5)*h,t))fill.Add((x,y));
            }
            double delta=fill.Count*h*h-p.faces.Sum(Size);
            if(delta>0)res.addedArea+=delta;else res.lostArea-=delta;
            if(fill.Count==0){res.warnings.Add("Плита вне сетки "+p.id);continue;}
            foreach(var xy in fill.OrderBy(a=>a.Item1).ThenBy(a=>a.Item2)){
                int x=xy.Item1,y=xy.Item2;
                if(!plateCells.Add((x,y,z))){res.overlap++;continue;}
                var a=new[]{N(x,y,z),N(x+1,y,z),N(x,y+1,z),N(x+1,y+1,z)};
                slabNodes.UnionWith(a);
                res.cells.Add(new RealCell{id=p.id,kind=Base(p)?"raft":"slab",n=a,t=p.width,area=h*h});
            }
        }
        // Проверка совпадения верхней грани нижней детали и низа основной плиты.
        var byXY=res.cells.Where(c=>c.kind=="slab").ToLookup(c=>{var pt=res.points[c.n[0]-1];return (I(pt[0]),I(pt[1]));});
        var stacked=new Dictionary<RealCell,RealCell>();
        foreach(var g in byXY)foreach(var d in g){
            var z=zmap[d.id];
            var up=g.Where(c=>zmap[c.id]>z&&Math.Abs(zmap[c.id]-c.t-z)<.01).ToList();
            if(up.Count==1)stacked[d]=up[0];
        }
        var drops=new HashSet<RealCell>();
        if(stacked.Count>0){
            var upper=new HashSet<RealCell>(stacked.Values);
            foreach(var group in res.cells.Where(c=>c.kind=="slab").GroupBy(c=>c.id)){
                var contact=group.Where(stacked.ContainsKey).ToList();
                if(contact.Count==0)continue;
                if(!cfg.mergeDrops||contact.Count!=group.Count()||contact.Any(d=>upper.Contains(d)||stacked.ContainsKey(stacked[d]))){
                    res.warnings.Add($"Плиты в контакте, проверьте совместную работу. Низ {group.Key}, ячеек {contact.Count} из {group.Count()}.");
                    res.missing++;continue;
                }
                foreach(var d in contact){
                    var c=stacked[d];c.t=Math.Round(c.t+d.t,5);c.dropId=d.id;drops.Add(d);
                    var pt=res.points[d.n[0]-1];plateCells.Remove((I(pt[0]),I(pt[1]),pt[2]));
                }
                res.warnings.Add($"Утолщение {group.Key} объединено с плитой, ячеек {contact.Count}. Проверить монолитность.");
            }
        }
        if(drops.Count>0){
            res.cells.RemoveAll(drops.Contains);
            slabNodes.Clear();slabNodes.UnionWith(res.cells.SelectMany(c=>c.n));
            levels=levels.Where(z=>res.cells.Any(c=>zmap[c.id]==z)).ToList();
        }
        var used=new HashSet<(int,int)>();

        int Index(RealPart a,double z,bool up){
            var b=a.box;int x=I((b[0]+b[3])/2),y=I((b[1]+b[4])/2);
            double Cost(double t){
                double dz=Math.Abs(z-t);
                if(dz>.85)return 3+dz;
                bool at=false;
                for(int j=-1;j<=0;j++)for(int k=-1;k<=0;k++)if(plateCells.Contains((x+j,y+k,t)))at=true;
                return dz+(at?0:.72)+(up&&t<z-.04?.25:0);
            }
            return levels.IndexOf(levels.OrderBy(Cost).First());
        }
        foreach(var a in walls.Concat(columns)){
            var b=a.box;
            if(b[5]-b[2]<.4)continue;
            int lo=Index(a,b[2],false),hi=Index(a,b[5],true);
            if(lo>=hi||Math.Abs(levels[lo]-b[2])>1.6||Math.Abs(levels[hi]-b[5])>1.6){
                res.missing++;res.warnings.Add("Не совпали отметки опоры "+a.id);continue;
            }
            bool col=a.kind=="column";
            double x0=col?(b[0]+b[3])/2:a.line[0],y0=col?(b[1]+b[4])/2:a.line[1];
            double dx=col?b[3]-b[0]:a.line[3]-x0,dy=col?b[4]-b[1]:a.line[4]-y0;
            if(col){x0-=dx/2;dy=0;}
            double len=Math.Sqrt(dx*dx+dy*dy);if(len<.01)continue;
            int xa=I(x0),ya=I(y0),xb=I(x0+dx),yb=I(y0+dy);
            int count=Math.Max(Math.Abs(xa-xb),Math.Abs(ya-yb));
            if(count==0&&col){xb=xa+1;count=1;}
            if(count<1){res.missing++;res.warnings.Add("Укрупнённая сетка потеряла опору "+a.id);continue;}
            var faces=a.faces.Select(t=>{
                var tri=new double[9];for(int j=0;j<9;j+=3){tri[j]=((t[j]-x0)*dx+(t[j+1]-y0)*dy)/len;tri[j+1]=t[j+2];}return tri;
            }).ToArray();
            int count0=res.cells.Count;
            var tops=new HashSet<int>();var bots=new HashSet<int>();
            for(int k=lo;k<hi;k++){
                double za=levels[k],zb=levels[k+1];
                int div=Math.Max(1,(int)Math.Ceiling((zb-za)/(h*1.45)));
                for(int i=0;i<count;i++){
                    int X(int j)=>(int)Math.Round(xa+(xb-xa)*(double)j/count);
                    int Y(int j)=>(int)Math.Round(ya+(yb-ya)*(double)j/count);
                    int x=X(i),y=Y(i),u=X(i+1),v=Y(i+1);
                    double width=h*Math.Sqrt(Sq(x-u)+Sq(y-v));
                    if(width<1e-8)continue;
                    for(int j=0;j<div;j++){
                        double z=za+(zb-za)*j/div,z1=za+(zb-za)*(j+1)/div;
                        double mid=Math.Min(b[5]-.025,Math.Max(b[2]+.025,(z+z1)/2));
                        if(faces.Length>0&&!faces.Any(t=>Inside(len*(i+.5)/count,mid,t)))continue;
                        int n1=N(x,y,z),n2=N(u,v,z),n3=N(x,y,z1),n4=N(u,v,z1);
                        if(!used.Add((Math.Min(n1,n2),Math.Max(n1,n2)))){res.overlap++;continue;}
                        double thickness=col?(b[4]-b[1])*len/(count*width):a.width;
                        res.cells.Add(new RealCell{id=a.id,kind=col?"column":a.dj?"dj":"wall",n=new[]{n1,n2,n3,n4},t=thickness,area=width*(z1-z)});
                        if(k==lo&&j==0){bots.Add(n1);bots.Add(n2);}
                        if(k==hi-1&&j==div-1){tops.Add(n3);tops.Add(n4);}
                    }
                }
            }
            if(res.cells.Count==count0||!tops.Any(slabNodes.Contains)||!bots.Any(slabNodes.Contains)){
                res.missing++;res.warnings.Add("Проверить контакт с плитой "+a.id);
            }
        }
        // Головы свай только на узлах фундаментной плиты, без подстановки грунта.
        var footNodes=new HashSet<int>(res.cells.Where(c=>c.kind=="raft").SelectMany(c=>c.n));
        if(footNodes.Count==0)footNodes.UnionWith(slabNodes.Where(n=>Math.Abs(res.points[n-1][2]-baseZ)<.01));
        foreach(var a in piles){
            var b=a.box;double x=(b[0]+b[3])/2,y=(b[1]+b[4])/2;
            var best=footNodes.Where(n=>Math.Abs(res.points[n-1][2]-b[5])<=2.6).Select(n=>new{n,r=Sq(res.points[n-1][0]-x)+Sq(res.points[n-1][1]-y)}).OrderBy(q=>q.r).FirstOrDefault();
            if(best==null||best.r>h*h){res.warnings.Add("Свая вне сетки "+a.id);continue;}
            res.feet.Add(best.n);res.piles.Add(a.id);
        }
        if(res.feet.Count==0&&cfg.fixedBase){
            res.feet.AddRange(footNodes);res.warnings.Add("Условное закрепление узлов нижней плиты. Проверка чувствительности.");
        }
        if(res.feet.Count<3 || (!cfg.fixedBase&&cfg.kPile<=0))res.warnings.Add("Не задано основание. Укажите K сваи либо явно выберите закрепление.");
        if(colsOrBeams(parts))res.warnings.Add("Колонны заменены эквивалентными полосами по площади. Балки в сетку не включены.");
        if(res.feet.Count<piles.Count)res.warnings.Add("Не попало на узлы голов свай "+(piles.Count-res.feet.Count)+" из "+piles.Count+".");
        if(res.feet.Count>res.feet.Distinct().Count())res.warnings.Add("Объединены на одном узле "+(res.feet.Count-res.feet.Distinct().Count())+" голов свай. Уточните сетку.");
        res.Clean();
        return res;
    }
    static bool colsOrBeams(IEnumerable<RealPart> parts)=>parts.Any(p=>p.kind=="beam"||p.kind=="column");
    internal void Clean(){
        int[] par=Enumerable.Range(0,points.Count+1).ToArray();
        int Root(int n){while(par[n]!=n){par[n]=par[par[n]];n=par[n];}return n;}
        foreach(var c in cells)foreach(int i in c.n)par[Root(i)]=Root(c.n[0]);
        var anchor=new HashSet<int>(feet.Select(Root));
        unsupported=cells.Count(c=>!anchor.Contains(Root(c.n[0])));
        if(anchor.Count>0){
            var bad=cells.Where(c=>!anchor.Contains(Root(c.n[0]))).ToList();
            if(bad.Count>0){
                warnings.Add("Вне пути к основанию "+bad.Count+" КЭ, исключены. ID "+string.Join(", ",bad.Select(c=>c.id).Distinct().Take(30)));
                cells.RemoveAll(c=>!anchor.Contains(Root(c.n[0])));
            }
        }
        var compact=new Dictionary<int,int>();var nn=new List<double[]>();
        int Map(int i){if(!compact.ContainsKey(i)){nn.Add(points[i-1]);compact[i]=nn.Count;}return compact[i];}
        foreach(var c in cells)c.n=c.n.Select(Map).ToArray();
        feet=feet.Select(Map).ToList();points=nn;
        status=$"{cells.Count} КЭ · {points.Count} узлов · {feet.Count} опор основания · проверить контакты {missing} · {(feet.Count==0?"без проверки пути":"исключено КЭ")} {unsupported} · совпадений сетки {overlap}";
    }
    internal bool Ready=>feet.Distinct().Count()>=3&&(cfg.fixedBase||cfg.kPile>0)&&cells.Count>0;
    public void Write(string folder){
        Directory.CreateDirectory(folder);
        string stem=Path.Combine(folder,job);
        if(File.Exists(stem+".ens.json")||File.Exists(stem+".txt"))throw new IOException("Имя задачи уже занято.");
        if(Ready){
            var sections=new Dictionary<string,int>();var loads=new Dictionary<string,int>();
            int Id(Dictionary<string,int> d,string token){if(!d.ContainsKey(token))d[token]=d.Count+1;return d[token];}
            const double g=9.80665;
            var force=new double[points.Count];var press=new List<string>();
            using(var sw=new StreamWriter(stem+".txt",false,Encoding.GetEncoding(1251))){
                sw.WriteLine("( 0/ 1; "+job+" / 2; 5 / 33; M 1 CM 100 T 1 C 1 / 39; 1: Gravity; / )");
                sw.WriteLine("( 1/");
                weight=0;
                for(int i=0;i<cells.Count;i++){
                    var a=cells[i];bool flat=a.kind=="slab"||a.kind=="raft";
                    int sec=Id(sections,"GEI "+Num((flat?cfg.Ep:cfg.Ew)*1000/g)+" 0.2 "+Num(a.t)+" RO 2.5");
                    sw.WriteLine("44 "+sec+" "+string.Join(" ",a.n)+" /");
                    double q=25*a.t+(a.kind=="slab"?cfg.q:0);
                    if(flat)press.Add((i+1)+" 16 3 "+Id(loads,Num(q/g))+" 1 /");
                    else foreach(int j in a.n)force[j-1]+=q*a.area/4;
                    weight+=q*a.area;
                }
                if(!cfg.fixedBase)foreach(var group in feet.GroupBy(n=>n)){
                    int sid=Id(sections,"0 0 "+Num(cfg.kPile*1000*group.Count()/g)+" 0 0 0");
                    sw.WriteLine("57 "+sid+" "+group.Key+" /");
                }
                sw.WriteLine(")\r\n( 3/");
                foreach(var r in sections.OrderBy(t=>t.Value))sw.WriteLine(r.Value+" "+r.Key+" /");
                sw.WriteLine(")\r\n( 4/");
                foreach(var p in points)sw.WriteLine(string.Join(" ",p.Select(Num))+" /");
                sw.WriteLine(")\r\n( 5/");
                foreach(int j in feet.Distinct())sw.WriteLine(j+(cfg.fixedBase?" 1 2 3 4 5 6 /":" 1 2 4 5 6 /"));
                sw.WriteLine(")\r\n( 6/");
                foreach(string line in press)sw.WriteLine(line);
                for(int j=0;j<force.Length;j++)if(force[j]>0)sw.WriteLine((j+1)+" 0 3 "+Id(loads,Num(force[j]/g))+" 1 /");
                sw.WriteLine(")\r\n( 7/");
                foreach(var row in loads.OrderBy(t=>t.Value))sw.WriteLine(row.Value+" "+row.Key+" 0 0 0 /");
                sw.WriteLine(")");
            }
        }
        Save(stem+".ens.json",this);
        File.WriteAllLines(stem+".log",new[]{project,status,"Pz кН "+Num(weight),"TXT "+(Ready?"создан":"отключён до задания основания"),"Площадь растеризации +"+Num(addedArea)+" / −"+Num(lostArea)}.Concat(warnings),Encoding.UTF8);
    }
    internal static void Save(string path,object obj){
        using(var w=new StreamWriter(path,false,new UTF8Encoding(false)))new JsonSerializer{NullValueHandling=NullValueHandling.Ignore}.Serialize(w,obj);
    }
    internal static T Read<T>(string path){using(var r=new StreamReader(path))return (T)new JsonSerializer().Deserialize(r,typeof(T));}
 }
}