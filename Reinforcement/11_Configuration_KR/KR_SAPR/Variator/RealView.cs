using System;
using System.Linq;
using System.IO;
using Newtonsoft.Json;
using System.Text;
namespace Reinforcement {
 internal static class RealView {
    internal static void Write(RealMesh m,string path){
        using(var reader=new StreamReader(typeof(RealView).Assembly.GetManifestResourceStream("Reinforcement.RealView.html")))
        using(var writer=new StreamWriter(path,false,new UTF8Encoding(false))){
            var s=reader.ReadToEnd().Split(new[]{"__DATA__"},StringSplitOptions.None);
            writer.Write(s[0]);
            double R(double v)=>Math.Round(v,4);
            bool forecast=m.resultType==null&&m.cells.Any(c=>c.analog!=null||c.recalc);
            var obj=new{forecast,editZ=m.cfg.additions.FirstOrDefault()?.box?[2],m.project,m.status,m.resultType,m.job,m.names,m.weight,m.warnings,m.feet,m.piles,m.cfg.step,m.cfg.q,m.cfg.fixedBase,m.cfg.kPile,m.cfg.note,
                p=m.points,z=m.dz?.Select(R),e=m.cells.Select(c=>new object[]{c.id,c.kind,c.n[0]-1,c.n[1]-1,c.n[3]-1,c.n[2]-1,R(c.t),(forecast?c.analog:c.steel)?.Select(R),c.m?.Select(R),R(c.nz),c.fast?.Select(R),c.before?.Select(R),c.dropId,forecast&&c.recalc})};
            new JsonSerializer{StringEscapeHandling=StringEscapeHandling.EscapeHtml}.Serialize(writer,obj);
            writer.Write(s[1]);
        }
    }
 }
}