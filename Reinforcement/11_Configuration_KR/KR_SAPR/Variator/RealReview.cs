using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
namespace Reinforcement {
 internal static class RealReview {
    internal static string Compare(RealMesh a,RealMesh b,string dir){
        if(a.cfg.step!=b.cfg.step||a.cfg.q!=b.cfg.q||a.cfg.fixedBase!=b.cfg.fixedBase||a.cfg.mergeDrops!=b.cfg.mergeDrops||a.cfg.kPile!=b.cfg.kPile||
           a.cfg.Ep!=b.cfg.Ep||a.cfg.Ew!=b.cfg.Ew||a.project!=b.project||a.resultType!=b.resultType)
            throw new InvalidOperationException("Нужна одинаковая постановка расчёта.");
        string Key(RealMesh m,RealCell c)=>string.Join("/",m.points[c.n[0]-1].Select(RealMesh.Num));
        var basis=a.cells.Where(c=>c.steel!=null).ToDictionary(c=>Key(a,c));
        double pos=0,neg=0,hot=0,delta=0,area=0;int count=0,bad=0;
        using(var w=new StreamWriter(Path.Combine(dir,b.job+"-сравнение.csv"),false,Encoding.UTF8)){
            w.WriteLine("ID;X0/Y0/Z м;Слой;Исходная As;Вариант As;Изменение;Новое превышение");
            foreach(var c in b.cells.Where(t=>t.steel!=null)){
                string key=Key(b,c);
                if(!basis.TryGetValue(key,out var prev)||prev.id!=c.id||prev.t!=c.t)continue;
                count++;area+=c.area;c.before=prev.steel;
                for(int j=0;j<4;j++){
                    double x=prev.steel[j],y=c.steel[j];
                    if(x<0||y<0){bad++;continue;}
                    double diff=y-x;delta+=diff*c.area;
                    bool exceeded=y>Math.PI*.8&&x<=Math.PI*.8;
                    if(exceeded)pos+=c.area;
                    if(x>Math.PI*.8&&y<=Math.PI*.8)neg+=c.area;
                    if(y>Math.PI*.8)hot+=c.area;
                    if(Math.Abs(diff)>.01||exceeded)w.WriteLine(string.Join(";",c.id,key,PlateSection.LayerName(j,false),x.ToString("0.###"),y.ToString("0.###"),diff.ToString("0.###"),exceeded?1:0));
                }
            }
        }
        if(count!=basis.Count||count!=b.cells.Count(c=>c.steel!=null)||count==0)throw new InvalidDataException("Плиты не совпадают. Ранжирование отключено.");
        double Def(RealMesh m)=>m.dz.Max(z=>Math.Abs(z));
        var text=$"{a.job} → {b.job}. Плиты {area:0.0} м². Новые превышения Ø8/200 {pos:0.00} м² слоёв, исчезли {neg:0.00}. Сумма ΔAs·S {delta:0.0} см²·м. |Uz|max {Def(a):0.00} → {Def(b):0.00} мм. Вне предела {bad}. "+
            (bad>0||b.overlap>0||a.overlap>0||b.unsupported>0||b.missing>0||a.unsupported>0||a.missing>0?"Есть исключения. Вывод о предпочтительности заблокирован.":"Проверьте новые пики, продавливание и реакции. Сравнение не разрешает изменение КР.");
        RealView.Write(b,Path.Combine(dir,b.job+"-разница.html"));
        File.WriteAllText(Path.Combine(dir,b.job+"-разница.txt"),text,Encoding.UTF8);return text;
    }
    internal static async Task<string> Calculate(RealMesh m,string folder,Action<string> report,CancellationToken token,bool learn=false){
        string prefix=Path.Combine(folder,m.job);
        if(!m.Ready)throw new InvalidOperationException("Задайте основание.");
        if(File.Exists(Path.Combine(RealResults.Root,"Data",m.job+".txt")))throw new IOException("Задача с этим именем уже существует.");
        report("ЛИРА · "+m.job+" · импорт");
        token.ThrowIfCancellationRequested();
        RealResults.Open(prefix+".txt",true);
        string log=Path.Combine(RealResults.Root,"Work",m.job+"_01."+m.job);
        for(int i=0;i<3600;i++){
            await Task.Delay(2000,token);
            if(!File.Exists(log))continue;
            string s;
            try{s=File.ReadAllText(log);}catch(IOException){continue;}
            report(m.job+" · "+s.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault());
            if(s.Contains("Расчет успешно завершен")){
                await Task.Delay(1800,token);
                return await Task.Run(()=>Receive(m,folder,false,learn),token);
            }
            if(s.Contains("Расчет завершен")||s.Contains("Расчет прерван")||s.Contains("Расчет завершен с ошибками")||s.Contains("Геометрически изменяемая"))throw new InvalidOperationException("ЛИРА · проверьте протокол "+log);
        }
        throw new TimeoutException("Ожидание остановлено. Результаты можно прочитать позже.");
    }
    internal static string Receive(RealMesh m,string folder,bool design,bool learn=false){
        RealResults.Read(m,RealResults.Root,design);
        var info=RealResults.Report(m,folder)+RealForecast.Compare(m,folder);
        RealView.Write(m,Path.Combine(folder,m.job+(design?"-подбор":"-расчёт")+".html"));
        if(learn)info+=RealLearning.Learn(m,folder,RealLearning.Home,design);
        return info;
    }
 }
}