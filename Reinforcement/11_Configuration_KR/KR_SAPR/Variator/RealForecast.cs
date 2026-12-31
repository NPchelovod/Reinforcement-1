using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
namespace Reinforcement {
 internal static class RealForecast {
    internal static void Attach(RealMesh m,long id,HouseField field){
        if(field==null)return;
        var bins=new Dictionary<(int,int),List<int>>();
        var n=field.Input;
        int Bin(double u)=>(int)Math.Floor(u/1000);
        for(int i=0;i<field.Values.Length;i++){
            var pts=field.Values[i].Take(4).Select(j=>n[(int)j]).ToArray();
            for(int x=Bin(pts.Min(p=>p[0]));x<=Bin(pts.Max(p=>p[0]));x++)
            for(int y=Bin(pts.Min(p=>p[1]));y<=Bin(pts.Max(p=>p[1]));y++){
                var key=(x,y);
                if(!bins.ContainsKey(key))bins.Add(key,new List<int>());
                bins[key].Add(i);
            }
        }
        foreach(var c in m.cells.Where(a=>a.id==id)){
            double x=c.n.Average(j=>m.points[j-1][0])*1000,y=c.n.Average(j=>m.points[j-1][1])*1000;
            if(!bins.TryGetValue((Bin(x),Bin(y)),out var hits))continue;
            foreach(var i in hits){
                bool inside=false;var cell=field.Values[i];
                for(int j=0;j<4;j++){
                    var a=n[(int)cell[j]];var b=n[(int)cell[(j+1)%4]];
                    if((a[1]>y)!=(b[1]>y)&&x<a[0]+(b[0]-a[0])*(y-a[1])/(b[1]-a[1]))inside=!inside;
                }
                if(!inside)continue;
                c.fast=field.Estimate[i];break;
            }
        }
    }
    internal static string Compare(RealMesh m,string folder){
        if(!m.cells.Any(c=>c.fast!=null&&c.steel!=null))return "";
        double miss=0,extra=0,total=0,mae=0,area=0;
        using(var w=new StreamWriter(Path.Combine(folder,m.job+"-прогноз.csv"),false,Encoding.UTF8)){
            w.WriteLine("ID;КЭ;Слой;Быстрая As;Уточнённая As;ΔAs;Пропуск;Источник;Максимум двух оценок см²/м");
            for(int i=0;i<m.cells.Count;i++){
                var c=m.cells[i];
                if(c.fast==null||c.steel==null)continue;
                for(int k=0;k<4;k++){
                    double a=c.fast[k],b=c.steel[k],cut=.8*Math.PI;
                    if(b<0){
                        w.WriteLine(string.Join(";",c.id,i+1,PlateSection.LayerName(k,false),a,b,"","предел",m.resultType,""));
                        continue;
                    }
                    bool lost=b>cut&&a<=cut;
                    if(lost)miss+=c.area;
                    if(b>cut)total+=c.area;
                    if(b<=cut&&a>cut)extra+=c.area;
                    area+=c.area;mae+=Math.Abs(b-a)*c.area;
                    w.WriteLine(string.Join(";",c.id,i+1,PlateSection.LayerName(k,false),a,b,b-a,lost?1:0,m.resultType,Math.Max(a,b)));
                }
            }
        }
        return area>0?$" По совпавшим центрам выбранной плиты · пропущено {miss:0.00} из {total:0.00} м² слоёв, лишних {extra:0.00} м², MAE {mae/area:0.00} см²/м. Проверьте сопоставимость нагрузок.":"";
    }
 }
}

// Локальное обучение только на результатах одной постановки.
// Источник меток, сетка, основание и идентификаторы плит разделены.
namespace Reinforcement {
 internal static class RealLearning {
    static string N(double x)=>RealMesh.Num(x);
    static readonly object Gate=new object();
    static string Hash(string s){
        using(var sha=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-","").Substring(0,32);
    }
    public static string Home=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ENSBIM","Variator");
    static string Bank(RealMesh m,string dir,bool design){
        var q=m.cfg;
        string group=m.project+"|"+N(q.step)+"|"+N(q.q)+"|"+N(q.Ep)+"|"+N(q.Ew)+"|"+N(q.kPile)+"|"+q.fixedBase+"|"+q.mergeDrops+"|"+
            string.Join(";",m.cells.Where(c=>c.kind=="slab"||c.kind=="raft").Select(c=>c.id).Distinct().OrderBy(i=>i).Select(i=>m.ids[i]));
        return Path.Combine(dir,"Обучение-v1",Hash(group),design?"подбор":"линейная");
    }
    static string Shape(RealMesh m){
        var sb=new StringBuilder();
        foreach(var p in m.points)sb.Append(N(p[0])).Append(',').Append(N(p[1])).Append(',').Append(N(p[2])).Append(';');
        foreach(var c in m.cells)sb.Append(c.kind).Append('/').Append(N(c.t)).Append('/').Append(string.Join(",",c.n)).Append(';');
        sb.Append(string.Join(",",m.feet));
        return Hash(sb.ToString());
    }
    static void Commit(string path,object data){
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N").Substring(0,16)+".tmp");
        RealMesh.Save(tmp,data);
        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
    }
    sealed class Sample {
        public int index;
        public double level;
        public string key;
        public double[] y;
    }
    sealed class Mean {
        public double[] sum=new double[4];
        public int count;
        public void Add(double[] y){count++;for(int k=0;k<4;k++)sum[k]+=y[k];}
    }
    sealed class Batch {
        public string job;
        public bool diagnostic;
        public Dictionary<string,Mean> bins=new Dictionary<string,Mean>();
    }
    static bool Diagnostic(RealMesh m)=>m.missing+m.unsupported+m.overlap>0||m.cfg.fixedBase||m.warnings.Any(w=>w.StartsWith("Свая вне")||w.StartsWith("Фундаментная"));
    // Уровень исключается целиком при контроле. В признаках нет усилий или ответов ЛИРЫ.
    static IEnumerable<Sample> Rows(RealMesh m){
        var top=new HashSet<int>();var bot=new HashSet<int>();
        var plates=new HashSet<(int,int,double)>();
        int I(double x)=>(int)Math.Round(x/m.cfg.step);
        foreach(var c in m.cells){
            var p=m.points[c.n[0]-1];
            if(c.kind=="slab")plates.Add((I(p[0]),I(p[1]),p[2]));
            else if(c.kind!="raft"){bot.Add(c.n[0]);bot.Add(c.n[1]);top.Add(c.n[2]);top.Add(c.n[3]);}
        }
        var at=new Dictionary<(int,int,double),int>();
        foreach(var j in top.Concat(bot).Distinct()){
            var p=m.points[j-1];at[(I(p[0]),I(p[1]),p[2])]=(top.Contains(j)?1:0)+(bot.Contains(j)?2:0);
        }
        for(int k=0;k<m.cells.Count;k++){
            var c=m.cells[k];if(c.kind!="slab")continue;
            var p=m.points[c.n[0]-1];int x=I(p[0]),y=I(p[1]);double z=p[2];
            var sb=new StringBuilder().Append(x).Append('/').Append(y).Append('/').Append(N(c.t)).Append('/');
            for(int i=-2;i<=3;i++)for(int j=-2;j<=3;j++){
                at.TryGetValue((x+i,y+j,z),out int state);
                sb.Append((char)('0'+state+(plates.Contains((x+i,y+j,z))?4:0)));
            }
            yield return new Sample{index=k,key=sb.ToString(),level=z,y=c.steel};
        }
    }
    static bool Valid(double[] x)=>x!=null&&x.Length==4&&x.All(v=>v>=0&&v<5000);
    static string SaveLabels(RealMesh m,string dir,string root,bool design){
        if(m.cells.Any(c=>c.steel!=null&&!Valid(c.steel)))return " Обучение отключено · выход за предел сечения.";
        var data=Rows(m).Where(r=>Valid(r.y)).ToList();
        if(data.Count==0)return " Нет пригодных меток.";
        var batch=new Batch{job=m.job,diagnostic=Diagnostic(m)};
        double err=0,den=0,lost=0,extra=0,hot=0;int matches=0;
        var layers=new HashSet<double>();
        using(var w=new StreamWriter(Path.Combine(dir,m.job+(design?"-подбор":"")+"-контроль.csv"),false,Encoding.UTF8)){
            w.WriteLine("КЭ;Z;ID;Слой;Прогноз без этажа;Ответ;Других этажей;Пропуск");
            foreach(var g in data.GroupBy(r=>r.key)){
                var stat=new Mean();batch.bins[g.Key]=stat;
                foreach(var r in g)stat.Add(r.y);
                if(stat.count<3)continue;
                foreach(var r in g){
                    matches++;layers.Add(r.level);
                    for(int k=0;k<4;k++){
                        // На одной отметке только одна ячейка в заданной точке XY.
                        double f=(stat.sum[k]-r.y[k])/(stat.count-1),y=r.y[k],cut=.8*Math.PI;
                        bool miss=y>cut&&f<=cut;
                        if(miss)lost++;if(y>cut)hot++;if(f>cut&&y<=cut)extra++;
                        den++;err+=Math.Abs(f-y);
                        w.WriteLine(string.Join(";",r.index+1,r.level,m.cells[r.index].id,k+1,Math.Round(f,4),Math.Round(y,4),stat.count-1,miss?1:0));
                    }
                }
            }
        }
        string bank=Bank(m,root,design);
        var key=Shape(m);
        string path=Path.Combine(bank,key+".as.json");
        bool repeat=File.Exists(path);
        if(matches>0)Commit(path,batch);
        var msg=matches==0?"Нет повторяющихся участков.":$"Контроль без своего этажа · {matches} из {data.Count} ячеек, {layers.Count} отметок. MAE {err/den:0.###} см²/м, пропущено {lost} из {hot} пар КЭ/слой, лишних {extra}. "+(repeat?"Схема обновлена без удвоения.":"Новая схема.");
        msg+=" Только аналогичные зоны того же дома. Оценка экспериментальная.";
        File.WriteAllText(Path.Combine(dir,m.job+(design?"-подбор":"")+"-обучение.txt"),msg,Encoding.UTF8);
        return " "+msg;
    }
    internal static string Learn(RealMesh m,string dir,string root,bool design){
        try{lock(Gate){return SaveLabels(m,dir,root,design);}}
        catch(Exception e){return " Не удалось обновить локальную модель. "+e.Message;}
    }
    // После переноса не заполнять окрестность старой и новой опоры усреднённой As.
    // 2 м — экспериментальный фильтр сопоставления по Ачинску, не расчётная граница.
    static HashSet<(int,int)> ChangedZone(RealMesh m,RealMesh basis){
        var cells=new HashSet<(int,int)>();double h=m.cfg.step;
        var ids=new HashSet<long>(m.cfg.removed.Concat(m.cfg.additions.Select(x=>x.id)));
        if(ids.Count==0)return cells;
        int span=(int)Math.Ceiling(2/h)+2;
        var heads=new HashSet<(int,int)>();
        foreach(var model in new[]{basis,m}.Where(x=>x!=null))
            foreach(var c in model.cells.Where(x=>ids.Contains(x.id)))
                foreach(int n in c.n){
                    var p=model.points[n-1];heads.Add(((int)Math.Round(p[0]/h),(int)Math.Round(p[1]/h)));
                }
        for(int i=-span;i<=span;i++)for(int j=-span;j<=span;j++)
            if(Math.Sqrt((i+.5)*(i+.5)+(j+.5)*(j+.5))*h<=2+h)
                foreach(var p in heads)cells.Add((p.Item1+i,p.Item2+j));
        return cells;
    }
    internal static string Predict(RealMesh m,string dir,string root,bool design=false,RealMesh basis=null){
        try{
            var bank=Bank(m,root,design);
            if(!Directory.Exists(bank))return "";
            var self=Shape(m);
            var files=Directory.GetFiles(bank,"*.as.json").Where(f=>!Path.GetFileName(f).StartsWith(self,StringComparison.Ordinal))
                .OrderByDescending(File.GetLastWriteTimeUtc).Take(8).ToArray();
            if(files.Length==0)return " Нет других схем для независимого прогноза.";
            var all=new Dictionary<string,Mean>();
            foreach(var f in files){
                var batch=RealMesh.Read<Batch>(f);
                if(batch.diagnostic!=Diagnostic(m))continue;
                foreach(var r in batch.bins){
                    if(r.Value.count<2||!Valid(r.Value.sum.Select(x=>x/r.Value.count).ToArray()))continue;
                    if(!all.TryGetValue(r.Key,out var mean))all.Add(r.Key,mean=new Mean());
                    mean.Add(r.Value.sum.Select(x=>x/r.Value.count).ToArray());
                }
            }
            var zone=ChangedZone(m,basis);
            int count=0,total=0,guard=0;
            using(var w=new StreamWriter(Path.Combine(dir,m.job+(design?"-подбор":"")+"-аналоги.csv"),false,Encoding.UTF8)){
                w.WriteLine("КЭ;ID;Z;Схем;X низ;Y низ;X верх;Y верх;Статус");
                foreach(var r in Rows(m)){
                    total++;
                    var corner=m.points[m.cells[r.index].n[0]-1];
                    if(zone.Contains(((int)Math.Round(corner[0]/m.cfg.step),(int)Math.Round(corner[1]/m.cfg.step)))){
                        guard++;m.cells[r.index].recalc=true;w.WriteLine($"{r.index+1};{m.cells[r.index].id};{r.level};0;;;;;изменена опора · пересчёт");continue;
                    }
                    if(!all.TryGetValue(r.key,out var mean)){w.WriteLine($"{r.index+1};{m.cells[r.index].id};{r.level};0;;;;;нет аналога");continue;}
                    count++;
                    if(!design)m.cells[r.index].analog=mean.sum.Select(v=>v/mean.count).ToArray();
                    w.WriteLine($"{r.index+1};{m.cells[r.index].id};{r.level};{mean.count};"+string.Join(";",mean.sum.Select(v=>Math.Round(v/mean.count,4)))+";эксперимент");
                }
            }
            return $" Аналоги других схем · {count} из {total} ячеек. У изменённых опор на пересчёт {guard}. См. CSV. Без назначения As.";
        }catch(Exception e){return " Прогноз недоступен. "+e.Message;}
    }
    sealed class Pair {
        public string job,shape;
        public string[] edits;
        public double hot,peak,uz;
        public bool diagnostic;
    }
    static HashSet<string> Supports(RealMesh m){
        var set=new HashSet<string>();
        foreach(var c in m.cells.Where(c=>c.kind!="slab"&&c.kind!="raft")){
            var a=m.points[c.n[0]-1];var b=m.points[c.n[3]-1];
            set.Add(N(a[0]+b[0])+"/"+N(a[1]+b[1])+"/"+N(a[2]+b[2])+"/"+N(c.t)+"/"+N(Math.Sign((a[0]-b[0])*(a[1]-b[1])))+"/"+N(Math.Abs(a[0]-b[0])));
        }
        return set;
    }
    internal static string Pylons(RealMesh a,RealMesh b,string dir,string root,bool learn){
        try{lock(Gate){
            if(Bank(a,root,false)!=Bank(b,root,false))return " Разные постановки, обучение Дж пропущено.";
            string bank=Path.Combine(Bank(a,root,false),"Дж",Shape(a)),key=Shape(b);
            var left=Supports(a);var right=Supports(b);
            var edit=new HashSet<string>(left.Except(right).Select(s=>"-"+s).Concat(right.Except(left).Select(s=>"+"+s)));
            if(edit.Count==0)return " Изменение Дж на сетке не найдено.";
            bool bad=Diagnostic(a)||Diagnostic(b);
            if(learn){
                if(a.dz==null||b.dz==null||a.cells.Concat(b.cells).Any(c=>c.steel!=null&&!Valid(c.steel)))return " Неполные результаты. Пара исключена.";
                double Hot(RealMesh m)=>m.cells.Where(c=>c.steel!=null).Sum(c=>c.area*c.steel.Count(x=>x>Math.PI*.8));
                double Peak(RealMesh m)=>m.cells.Where(c=>c.steel!=null).Max(c=>c.steel.Max());
                var record=new Pair{shape=key,job=b.job,edits=edit.ToArray(),diagnostic=bad,
                    hot=Hot(b)-Hot(a),peak=Peak(b)-Peak(a),uz=b.dz.Max(x=>Math.Abs(x))-a.dz.Max(x=>Math.Abs(x))};
                Commit(Path.Combine(bank,key+".pair.json"),record);
            }
            // Разность центров добавленных и убранных участков КЭ. Координаты в ключе удвоены.
            double Distance(IEnumerable<string> change){
                var plus=change.Where(s=>s.StartsWith("+")).ToArray();
                var minus=change.Where(s=>s.StartsWith("-")).ToArray();
                if(plus.Length==0||plus.Length!=minus.Length)return -1;
                double Z(string s,int j)=>double.Parse(s.Substring(1).Split('/')[j],System.Globalization.CultureInfo.InvariantCulture)*.5;
                double D(int j)=>plus.Average(s=>Z(s,j))-minus.Average(s=>Z(s,j));
                return Math.Sqrt(D(0)*D(0)+D(1)*D(1));
            }
            var distance=Distance(edit);
            var list=(Directory.Exists(bank)?Directory.GetFiles(bank,"*.pair.json"):new string[0])
                .Select(f=>RealMesh.Read<Pair>(f)).Where(p=>p.diagnostic==bad)
                .Select(p=>{
                    int n=p.edits.Count(edit.Contains);double d=Distance(p.edits);
                    double gap=distance<0||d<0?(distance==d?0:double.PositiveInfinity):Math.Abs(distance-d)/a.cfg.step;
                    double sim=n/(double)(edit.Count+p.edits.Length-n);
                    return new{p,sim,gap,weight=sim*sim/Math.Pow(1+gap,4)};
                })
                .OrderByDescending(r=>r.sim).ToList();
            string note=bad?" Только диагностика, есть допущения.":" Проверить расчётом.";
            var near=list.Where(x=>x.p.shape!=key&&x.sim>=.2&&x.weight>0).OrderByDescending(x=>x.weight).Take(5).ToList();
            string msg=$"Пары Дж · {list.Count}. ";
            if(!learn&&list.Any(x=>x.p.shape==key)){
                var p=list.First(x=>x.p.shape==key).p;
                msg+=$"Повтор ранее проверенной схемы {p.job}. ΔS {p.hot:0.##} м² слоёв, ΔAs max {p.peak:0.##}, Δ|Uz| {p.uz:0.##} мм.";
            }else if(near.Count>=3&&near.Any(r=>r.gap<=.25)){
                double Average(Func<Pair,double> f)=>near.Sum(r=>f(r.p)*r.weight)/near.Sum(r=>r.weight);
                msg+=$"Прогноз по {near.Count} близким изменениям опор · ΔS {Average(p=>p.hot):0.##} м² слоёв, ΔAs max {Average(p=>p.peak):0.##} см²/м, Δ|Uz| {Average(p=>p.uz):0.##} мм.";
            }else msg+="Для прогноза нужны три других близких варианта, включая сопоставимый сдвиг.";
            if(learn){
                using(var w=new StreamWriter(Path.Combine(dir,b.job+"-пилоны.csv"),false,Encoding.UTF8)){
                    w.WriteLine("Вариант;ΔS слоёв м²;ΔAs max см²/м;Δ|Uz| мм;Сходство;Диагностика");
                    foreach(var r in list.OrderBy(r=>r.p.hot).ThenBy(r=>r.p.peak))
                        w.WriteLine(string.Join(";",r.p.job,r.p.hot,r.p.peak,r.p.uz,r.sim,r.p.diagnostic));
                }
            }else File.WriteAllText(Path.Combine(dir,b.job+"-прогноз-Дж.txt"),msg+note,Encoding.UTF8);
            return msg+note;
        }}catch(Exception e){return " Пары Дж недоступны. "+e.Message;}
    }
    internal static RealConfig Shift(RealHouse house,RealConfig cfg,long id,double dx,double dy){
        var p=house.parts.SingleOrDefault(t=>t.id==id);
        if(p==null||!RealMesh.Wall(p)||p.holes.Count>0||p.box[5]-p.box[2]>5||p.box[5]-p.box[2]<1.5||
            Math.Sqrt(Math.Pow(p.line[3]-p.line[0],2)+Math.Pow(p.line[4]-p.line[1],2))>2.5)
            throw new InvalidOperationException("Для пробы укажите ID короткой стены без проёмов в одном ярусе.");
        if(!(Math.Abs(dx)+Math.Abs(dy)>0&&Math.Abs(dx)<=2&&Math.Abs(dy)<=2))throw new ArgumentException("Укажите смещение до 2000 мм.");
        var trial=Newtonsoft.Json.JsonConvert.DeserializeObject<RealConfig>(Newtonsoft.Json.JsonConvert.SerializeObject(cfg));
        var copy=Newtonsoft.Json.JsonConvert.DeserializeObject<RealPart>(Newtonsoft.Json.JsonConvert.SerializeObject(p));
        foreach(var pts in copy.faces.Concat(new[]{copy.line,copy.box}))
            for(int j=0;j<pts.Length;j+=3){pts[j]+=dx;pts[j+1]+=dy;}
        trial.removed.Add(id);trial.additions.Add(copy);
        trial.note+=$" Проба {id}, ΔX {dx:0.###}, ΔY {dy:0.###} м. Проверить АР и опоры смежных этажей.";
        return trial;
    }
 }
}