using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using System.Globalization;
using System.Reflection;

namespace Reinforcement {
 internal static class HouseLira {
    // Полная пространственная схема повторяемой секции, узлы обшивки общие для стен и перекрытий.
    const double Gravity=9.80665;
    static string F(double v){
        if(double.IsNaN(v)||double.IsInfinity(v))throw new InvalidDataException("Не конечное число в схеме.");
        return v.ToString("0.############",CultureInfo.InvariantCulture);
    }
    internal static string Export(HousePreview view,string path){
        var cfg=view.Config;var mesh=view.Mesh;var axes=view.Item.Layout;
        if(cfg.HasWind||cfg.WindOnly)throw new InvalidOperationException("Экспортируется вертикальный сценарий. Обнулите ветер и пересчитайте схему, затем задайте ветер отдельно в ЛИРА.");
        if(!path.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("Требуется файл .txt");
        var E=cfg.E*cfg.Rigidity.VerticalFactor*1000/Gravity;
        var Ep=cfg.Rigidity.Plate(SlabMaterialTable.Get(view.Source.Options.Concrete)).Eb*1000/Gravity;
        var h=view.Item.Thickness;
        var xyz=new List<string>();var bars=new List<string>();var load=new List<string>();var fix=new List<string>();
        var sections=new Dictionary<string,int>();var mag=new Dictionary<string,int>();
        var notes=new StringBuilder();
        double worst=0,weight=0;
        int Section(string s){if(!sections.ContainsKey(s))sections[s]=sections.Count+1;return sections[s];}
        var coords=mesh.Nodes.Select(n=>new SlabPoint(n.X,n.Y)).ToList();
        int Point(int id,double level){
            var n=coords[id];xyz.Add(F(n.X/1000)+" "+F(n.Y/1000)+" "+F(level/1000));return xyz.Count;
        }
        void Force(int id,int kind,double q){
            if(q==0)return;
            var token=F(q/Gravity);if(!mag.ContainsKey(token))mag[token]=mag.Count+1;
            load.Add(id+" "+kind+" 3 "+mag[token]+" 1");
        }
        string Shell(double e,double mm)=>"GEI "+F(e)+" 0.2 "+F(mm/1000)+" RO 2.5";
        int slab=Section(Shell(Ep,h));
        // Положение вертикалей на узлах контролируем и сохраняем в отчёте.
        var contacts=new List<int[]>();
        var links=new Dictionary<long,int>();int shared=0;
        long Key(int u,int v)=>((long)Math.Min(u,v)<<32)+(uint)Math.Max(u,v);
        var bottoms=new Dictionary<int,double>();
        double step=mesh.CharacteristicSizeMm;
        if(!(step>0))throw new InvalidDataException("Нет шага сетки.");
        for(int i=0;i<axes.Count;i++){
            var a=axes[i];double L=a.Length;
            int[] strip;
            var pts=mesh.Nodes.Select((n,j)=>{
                var p=new SlabPoint(n.X,n.Y);return new{j,u=a.Along(p),v=Math.Abs(a.Across(p))};
            }).Where(t=>Math.Abs(t.u)<=L/2+step*1.6 && t.v<=step*1.6).ToList();
            if(a.Column && pts.Count==0)throw new InvalidOperationException("Опора "+(i+1)+" вне сетки. Нужна более мелкая сетка.");
            if(a.Column){
                if(Math.Abs(a.SectionMm2-a.Width*(L+a.Width))>.05*a.SectionMm2)
                    throw new InvalidOperationException("Для колонны "+(i+1)+" требуется проверка прямоугольного сечения.");
                var p=pts.OrderBy(t=>t.u*t.u+t.v*t.v).First();
                worst=Math.Max(worst,Math.Sqrt(p.u*p.u+p.v*p.v));strip=new[]{p.j};
            }else{
                // Свободный участок диафрагмы в шахте продолжается без узлов плиты.
                var taken=new HashSet<int>();int count=Math.Max(2,(int)Math.Ceiling(L/step*3));
                var candidates=coords.Select((p,j)=>new{j,u=a.Along(p),v=Math.Abs(a.Across(p))})
                    .Where(t=>Math.Abs(t.u)<=L/2+step*.6 && t.v<=step*.58).ToList();
                for(int j=0;j<=count;j++){
                    double t=L*(j/(double)count-.5);
                    var p=candidates.OrderBy(r=>(r.u-t)*(r.u-t)+1.5*r.v*r.v).FirstOrDefault();
                    if(p!=null && Math.Abs(p.u-t)<step*.6)taken.Add(p.j);
                }
                foreach(double t in new[]{-L/2,L/2}){
                    if(!candidates.Any(p=>taken.Contains(p.j)&&Math.Abs(p.u-t)<step*.6)){
                        taken.Add(coords.Count);coords.Add(new SlabPoint(a.Center.X+t*a.U,a.Center.Y+t*a.V));
                    }
                }
                var order=taken.OrderBy(n=>a.Along(coords[n])).ToArray();
                for(int j=1;j<order.Length;j++){
                    double left=a.Along(coords[order[j-1]]),right=a.Along(coords[order[j]]);
                    int div=(int)Math.Ceiling((right-left)/(step*1.45));
                    for(int d=1;d<div;d++){
                        double t=left+(right-left)*d/div;
                        taken.Add(coords.Count);coords.Add(new SlabPoint(a.Center.X+t*a.U,a.Center.Y+t*a.V));
                    }
                }
                var line=taken.Select(j=>new{j,u=a.Along(coords[j]),v=Math.Abs(a.Across(coords[j]))})
                    .OrderBy(p=>p.u).ThenBy(p=>p.v).ToArray();
                if(line.Length<2)throw new InvalidOperationException("Слишком короткая стена "+(i+1)+". Уточните сетку.");
                worst=Math.Max(worst,Math.Max(line.Max(p=>p.v),Math.Max(Math.Abs(line[0].u+.5*L),Math.Abs(line.Last().u-.5*L))));
                strip=line.Select(t=>t.j).ToArray();
                for(int j=1;j<strip.Length;j++){
                    int ll=strip[j-1],rr=strip[j];
                    if(line[j].u-line[j-1].u<.001 || line[j].u-line[j-1].u>2.5*step)
                        throw new InvalidOperationException("Разрыв или наложение узлов у опоры "+(i+1)+". Измените шаг.");
                    long key=Key(ll,rr);
                    if(links.TryGetValue(key,out int owner)){
                        if(Enumerable.Range(1,cfg.Floors).Any(z=>Math.Abs(cfg.Width(a,i,z)-cfg.Width(axes[owner],owner,z))>1))
                            throw new InvalidOperationException("Общий отрезок стен разной толщины "+(i+1)+" и "+(owner+1)+". Уточните сетку.");
                        shared++;
                    }else links.Add(key,i);
                }
            }
            contacts.Add(strip);
            double area=(a.Column?a.SectionMm2:cfg.Width(a,i,1)*L)/strip.Length;
            foreach(int id in strip){bottoms.TryGetValue(id,out double w);bottoms[id]=area+w;}
        }
        if(worst>step*1.05)throw new InvalidOperationException("Смещение оси превышает один шаг. Проверьте вылеты и уменьшите шаг.");
        var attached=new HashSet<int>(Enumerable.Range(0,mesh.Nodes.Count));
        int before;
        do{
            before=attached.Count;
            foreach(var ids in contacts)if(ids.Any(attached.Contains))attached.UnionWith(ids);
        }while(before!=attached.Count);
        if(attached.Count!=coords.Count)throw new InvalidOperationException("Есть стены вне перекрытия без связей с соседями. Проверьте шахты.");
        var bottom=bottoms.Keys.ToArray();
        int[] prev=new int[coords.Count];
        double all=bottoms.Values.Sum(),z0=0;
        foreach(int j in bottom){
            int n=prev[j]=Point(j,0);
            if(cfg.Rigidity.BaseKnMm<=0)fix.Add(n+" 1 2 3 4 5 6");
            else{
                fix.Add(n+" 1 2 4 5 6");
                int s=Section("0 0 "+F(1000*cfg.Rigidity.BaseKnMm*bottoms[j]/all/Gravity)+" 0 0 0");
                bars.Add("57 "+s+" "+n);
            }
        }
        var net=view.Slab.WallNodeLoadsKn;
        for(int z=1;z<=cfg.Floors;z++){
            double H=cfg.Height(z),scale=cfg.Scale(z);
            int div=Math.Max(1,(int)Math.Ceiling(H/Math.Max(200,step*1.5)));
            if((long)xyz.Count+mesh.Nodes.Count+(long)bottom.Length*div>1800000)throw new InvalidOperationException("Более 1,8 млн узлов. Укрупните сетку для экспорта.");
            int[] upper=Enumerable.Range(0,coords.Count).Select(j=>Point(j,z0+H)).ToArray();
            foreach(var e in mesh.Elements){
                var a=e.Nodes;
                bars.Add($"44 {slab} {upper[a[0]]} {upper[a[1]]} {upper[a[3]]} {upper[a[2]]}");
                Force(bars.Count,16,scale*view.Slab.QTotalKnPerM2);
                weight+=mesh.Area(e.Index)/1e6*scale*view.Slab.QTotalKnPerM2;
            }
            if(net!=null)for(int i=0;i<net.Length;i++){Force(upper[i],0,net[i]*scale);weight+=net[i]*scale;}
            var last=prev;
            for(int t=1;t<=div;t++){
                var row=upper;
                if(t!=div){
                    row=new int[coords.Count];
                    foreach(int j in bottom)row[j]=Point(j,z0+H*t/div);
                }
                for(int i=0;i<axes.Count;i++){
                    var a=axes[i];int[] strip=contacts[i];double w=cfg.Width(a,i,z);
                    if(a.Column){
                        int n=strip[0];
                        int id=Section("S0 "+F(E)+" "+F(a.Width/10)+" "+F(a.SectionMm2/a.Width/10));
                        bars.Add($"10 {id} {last[n]} {row[n]}");
                        if(cfg.MemberWeight){
                            double g=25*a.SectionMm2*H/div/1e9;
                            Force(last[n],0,g/2);Force(row[n],0,g/2);weight+=g;
                        }
                        continue;
                    }
                    int s=Section(Shell(E,w));
                    for(int j=1;j<strip.Length;j++){
                        int u=strip[j-1],v=strip[j];if(links[Key(u,v)]!=i)continue;
                        bars.Add($"44 {s} {last[u]} {last[v]} {row[u]} {row[v]}");
                        if(cfg.MemberWeight){
                            var p=coords[u];var q=coords[v];
                            double len=Math.Sqrt(Math.Pow(p.X-q.X,2)+Math.Pow(p.Y-q.Y,2));
                            double g=25*w*len*H/div/1e9;
                            foreach(int id in new[]{last[u],last[v],row[u],row[v]})Force(id,0,g/4);
                            weight+=g;
                        }
                    }
                }
                last=row;
            }
            prev=upper;z0+=H;
        }
        var title="ENS_"+DateTime.Now.ToString("yyyyMMdd_HHmmss");
        using(var writer=new StreamWriter(path,false,Encoding.GetEncoding(1251))){
            writer.WriteLine("( 0/ 1; "+title+" / 2; 5 / 33; M 1 CM 100 T 1 C 1 / 39; 1: Gravity; / )");
            void Doc(int number,IEnumerable<string> rows){
                writer.WriteLine("( "+number+"/");foreach(string s in rows)writer.WriteLine(s+" /");writer.WriteLine(")");
            }
            Doc(1,bars);Doc(3,sections.OrderBy(t=>t.Value).Select(t=>t.Value+" "+t.Key));
            Doc(4,xyz);Doc(5,fix);Doc(6,load);
            Doc(7,mag.OrderBy(t=>t.Value).Select(t=>t.Value+" "+t.Key+" 0 0 0"));
        }
        return $"ЛИРА · {cfg.Floors} ярусов, {xyz.Count} узлов, {bars.Count} КЭ. ΣPz = {weight:0.0} кН ({weight/Gravity:0.00} тс). Объединено отрезков {shared}. Узлов вне плиты на ярус {coords.Count-mesh.Nodes.Count}. Макс. привязка стен к узлам {worst:0} мм. "+
            "Повторяемый план, одно вертикальное загружение с собственным весом плиты. Проверьте привязки, ориентацию колонн, жёсткости, основание и нагрузки. Задайте сочетания и параметры армирования в ЛИРА.";
    }
    internal static string Open(string path){
        var type=Type.GetTypeFromProgID("LiraSapr.Application.2024");
        if(type==null)throw new InvalidOperationException("ЛИРА-САПР 2024 COM не зарегистрирована. Импортируйте TXT вручную.");
        var app=Activator.CreateInstance(type);
        var doc=app.GetType().InvokeMember("ImportFile",BindingFlags.InvokeMethod,null,app,new object[]{path,""});
        if(doc==null)throw new InvalidOperationException("ЛИРА не подтвердила открытие задачи. Проверьте импорт TXT.");
        var model=Path.ChangeExtension(path,".lir");
        if(File.Exists(model))model=Path.Combine(Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path)+"_"+Guid.NewGuid().ToString("N").Substring(0,8)+".lir");
        if(File.Exists(model))throw new IOException("Укажите новое имя файла ЛИРА.");
        doc.GetType().InvokeMember("SaveAs",BindingFlags.InvokeMethod,null,doc,new object[]{model,false});
        if(!File.Exists(model))throw new IOException("Проверьте сохранение LIR в ЛИРА. Файл TXT доступен для ручного импорта.");
        doc.GetType().InvokeMember("Activate",BindingFlags.InvokeMethod,null,doc,new object[0]);
        GC.KeepAlive(app);
        return "Сохранено в ЛИРА · "+model+" · перед расчётом проверьте привязки, загружения и сочетания.";
    }
 }
}