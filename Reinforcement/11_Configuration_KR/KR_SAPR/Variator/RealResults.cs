using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
namespace Reinforcement {
 internal static class RealResults {
    static readonly CultureInfo inv=CultureInfo.InvariantCulture;
    internal static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),"LIRA SAPR","LIRA SAPR 2024");
    internal static string Open(string txt,bool solve){
        var type=Type.GetTypeFromProgID("LiraSapr.Application.2024");
        if(type==null)throw new InvalidOperationException("COM ЛИРА-САПР 2024 недоступен.");
        string lir=Path.ChangeExtension(txt,".lir");
        if(File.Exists(lir))throw new IOException("Требуется новое имя задачи.");
        var app=Activator.CreateInstance(type);
        object Invoke(object o,string method,params object[] args)=>o.GetType().InvokeMember(method,BindingFlags.InvokeMethod,null,o,args);
        var doc=Invoke(app,"ImportFile",txt,"");
        if(doc==null)throw new InvalidOperationException("ЛИРА не приняла TXT.");
        Invoke(doc,"SaveAs",lir,false);
        if(!File.Exists(lir))throw new IOException("Не создан LIR.");
        Invoke(doc,"Activate");
        if(solve && !(bool)Invoke(app,"StartAnalysis",lir))throw new InvalidOperationException("Расчёт ЛИРА не запущен.");
        GC.KeepAlive(doc);GC.KeepAlive(app);return lir;
    }
    static string[] Fields(string s)=>s.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
    static IEnumerable<string[]> Rows(string path,int number){
        var start=new Regex(@"^\s*\(\s*"+number+@"\s*/");bool ready=false;string tail="";
        foreach(var line in File.ReadLines(path,Encoding.GetEncoding(1251))){
            string a=line;
            if(!ready){if(!start.IsMatch(a))continue;ready=true;a=start.Replace(a,"");}
            var chunks=(tail+" "+a).Split('/');
            foreach(string r in chunks.Take(chunks.Length-1))if(!string.IsNullOrWhiteSpace(r))yield return Fields(r);
            tail=chunks.Last();
            if(tail.Contains(")"))yield break;
        }
    }
    internal static void Verify(RealMesh m,string file){
        int i=0;
        foreach(var row in Rows(file,4)){
            if(i>=m.points.Count||row.Length<3)throw new InvalidDataException("Изменено число узлов.");
            for(int j=0;j<3;j++)if(!(Math.Abs(double.Parse(row[j],inv)-m.points[i][j])<.0001))
                throw new InvalidDataException("Изменилась геометрия. Узел "+(i+1));
            i++;
        }
        if(i!=m.points.Count)throw new InvalidDataException("Нет соответствия узлов "+i+" / "+m.points.Count);
        i=0;
        var springs=m.cfg.fixedBase?new int[0]:m.feet.Distinct().ToArray();
        foreach(var row in Rows(file,1)){
            if(i<m.cells.Count){
                if(row.Length<6||row[0]!="44"||!m.cells[i].n.SequenceEqual(row.Skip(2).Take(4).Select(int.Parse)))
                    throw new InvalidDataException("Изменён КЭ "+(i+1)+". Повторите экспорт.");
            }else if(i>=m.cells.Count+springs.Length||row[0]!="57"||int.Parse(row[2])!=springs[i-m.cells.Count])throw new InvalidDataException("Изменено основание.");
            i++;
        }
        if(i!=m.cells.Count+springs.Length)throw new InvalidDataException("Нет соответствия КЭ.");
    }
    internal static double[][] Read74(string prefix,int[] elements){
        var b=File.ReadAllBytes(prefix+".f74");var a=File.ReadAllBytes(prefix+".f74a");
        var used=new HashSet<long>();
        var vals=new double[elements.Length][];
        for(int i=0;i<elements.Length;i++){
            int off=4164+8*(elements[i]-1);
            if(off<4164||off+8>a.Length)throw new InvalidDataException("Неполный индекс армирования.");
            long p=BitConverter.ToInt64(a,off);
            if(p<=0||p>b.Length-340||(b.Length-22-p)%340!=0||!used.Add(p))throw new InvalidDataException("Нет надёжного результата подбора КЭ "+elements[i]);
            var x=new[]{0,2,1,3}.Select(k=>(double)BitConverter.ToSingle(b,(int)p+128+4*k)).ToArray();
            if(x.Any(v=>!(v>=0&&v<=5000)))throw new InvalidDataException("Ошибка As.");
            vals[i]=x;
        }
        return vals;
    }
    // Тот же расчёт полосы, что в PlateSection. B25, A500C, Ø12, защитный слой 30 мм.
    static double[] Steel(RealCell c){
        var result=new double[4];
        for(int k=0;k<4;k++){
            double d=c.t*1000-36-12*(k%2);
            double moment=PlateSection.DesignMoment(c.m[0]*1000,c.m[1]*1000,c.m[2]*1000,k);
            result[k]=d<=0||moment>PlateSection.Limit(d,14.5,435)?-1:PlateSection.Required(moment,d,14.5,435,c.t*1000)/100;
        }
        return result;
    }
    public static void Read(RealMesh m,string root,bool design){
        if(!Regex.IsMatch(m.job,@"^ENS[A-Za-z0-9_]+$"))throw new InvalidDataException("Неверное имя.");
        var prefix=Path.Combine(root,"Work",m.job);
        var source=Path.Combine(root,"Data",m.job+".txt");
        string suffix="."+m.job;
        string log=prefix+"_01"+suffix;
        if(!File.Exists(log)||!File.ReadAllText(log).Contains("Расчет успешно завершен"))throw new InvalidOperationException("Расчёт не закончен успешно. Проверьте протокол "+log);
        Verify(m,source);
        var lf=File.GetLastWriteTimeUtc(source);
        string vf=prefix+"#07"+suffix,ff=prefix+"#08"+suffix;
        if(File.GetLastWriteTimeUtc(vf)<lf.AddSeconds(-2)||File.GetLastWriteTimeUtc(ff)<lf.AddSeconds(-2))throw new InvalidDataException("Устаревшие результаты.");
        if(design){
            if(File.GetLastWriteTimeUtc(prefix+".f74")<File.GetLastWriteTimeUtc(ff).AddSeconds(-2)||File.GetLastWriteTimeUtc(prefix+".f74a")<lf.AddSeconds(-2))throw new InvalidDataException("Отсутствует актуальный подбор армирования.");
            int[] ids=m.cells.Select((c,i)=>c.kind=="slab"||c.kind=="raft"?i+1:0).Where(i=>i!=0).ToArray();
            var as4=Read74(prefix,ids);
            for(int j=0;j<ids.Length;j++)m.cells[ids[j]-1].steel=as4[j];
            m.resultType="Подбор ЛИРА · f74 / f74a";m.dz=null;
            return;
        }
        var d=File.ReadAllBytes(vf);
        if(d.Length!=8+48*m.points.Count||BitConverter.ToInt32(d,0)!=1)throw new InvalidDataException("Нужна одна линейная нагрузка, формат 2024 R2.3.");
        var z=m.points.Select((p,i)=>BitConverter.ToDouble(d,24+i*48)*1000).ToArray();
        if(z.Any(t=>!PlateSection.Finite(t)))throw new InvalidDataException("Некорректные перемещения.");
        var data=File.ReadAllBytes(ff);int pos=0;
        for(int i=0;i<m.cells.Count;i++){
            var c=m.cells[i];
            if(pos+56>data.Length||BitConverter.ToInt32(data,pos+8)!=32||BitConverter.ToInt32(data,pos+12)!=65537)throw new InvalidDataException("Изменён формат усилий КЭ "+(i+1));
            double V(int j)=>BitConverter.ToSingle(data,pos+24+4*j)*9.80665;
            c.m=new[]{V(3),V(4),V(5)};c.nz=V(1);
            if(c.m.Any(v=>!PlateSection.Finite(v))||!PlateSection.Finite(c.nz))throw new InvalidDataException("Повреждены усилия.");
            if(c.kind=="slab"||c.kind=="raft")c.steel=Steel(c);
            pos+=56;
        }
        int ns=m.cfg.fixedBase?0:m.feet.Distinct().Count();
        if(data.Length!=pos+48*ns+24)throw new InvalidDataException("Изменилась длина блока усилий.");
        m.dz=z;m.resultType="Оценка по моментам ЛИРА · B25, A500C, одна нагрузка";
    }
    public static string Report(RealMesh m,string folder){
        var groups=m.cells.Select((c,i)=>new{c,i}).GroupBy(x=>x.c.id);
        double peak=0;int over=0;
        using(var w=new StreamWriter(Path.Combine(folder,m.job+(m.dz==null?"-подбор-As.csv":"-As.csv")),false,Encoding.UTF8)){
            w.WriteLine("ID Revit;UniqueId;КЭ;X;Y;Z;X низ;Y низ;X верх;Y верх"+(m.dz==null?"":";Mx;My;Mxy;Uz мм")+";Источник;ID нижнего утолщения");
            for(int i=0;i<m.cells.Count;i++){
                var c=m.cells[i];if(c.steel==null)continue;
                if(c.steel.Min()<0)over++;
                peak=Math.Max(peak,c.steel.Max());
                var values=Enumerable.Range(0,3).Select(j=>c.n.Average(n=>m.points[n-1][j])).Concat(c.steel);
                if(m.dz!=null)values=values.Concat(c.m).Concat(new[]{c.n.Average(n=>m.dz[n-1])});
                w.WriteLine(c.id+";"+m.ids[c.id]+";"+(i+1)+";"+string.Join(";",values.Select(x=>x.ToString("0.#####",CultureInfo.GetCultureInfo("ru-RU"))))+";"+m.resultType+";"+c.dropId);
            }
        }
        if(m.dz==null)return m.resultType+$" · As max {peak:0.##} см²/м";
        using(var w=new StreamWriter(Path.Combine(folder,m.job+"-N.csv"),false,Encoding.UTF8)){
            w.WriteLine("ID Revit;UniqueId;Вид;Z низа;N по нижнему ряду кН;КЭ нижнего ряда;КЭ верхнего ряда");
            foreach(var g in groups.Where(v=>v.First().c.steel==null)){
                var rows=g.GroupBy(t=>m.points[t.c.n[0]-1][2]).OrderBy(t=>t.Key).ToList();
                double force=rows[0].Sum(t=>-t.c.nz*t.c.t*t.c.area/(m.points[t.c.n[2]-1][2]-rows[0].Key));
                w.WriteLine(string.Join(";",g.Key,m.ids[g.Key],g.First().c.kind,rows[0].Key,force,rows[0].Count(),rows.Last().Count()));
            }
        }
        return m.resultType+$" · |Uz|max {m.dz.Max(x=>Math.Abs(x)):0.##} мм · As max {peak:0.##} см²/м · за пределом сечения {over} КЭ (−1).";
    }
 }
}