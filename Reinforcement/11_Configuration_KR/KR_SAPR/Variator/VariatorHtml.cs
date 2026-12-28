using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace Reinforcement
{
    // Снимок подбора. Чтения Revit API из немодального окна здесь нет.
    internal static class DjHtml
    {
        internal static void Save(string path,string title,DjInput data,DjVariant selected,DjVariant basis)
        {
            var o=data.Options;
            var diff=new DjChanges(data,selected);
            var design=data.Supports.Concat(diff.Before).ToList();
            bool measured=basis!=null && basis.Baseline && basis.Thickness==selected.Thickness;
            var original=measured ? basis.Layout : design;
            var ids=new Dictionary<DjAxis,long>();
            long next=0;
            foreach(var a in selected.Layout)
            {
                long id=a.Id;
                if(a.Pylon && id==0)
                {
                    var match=diff.Before.FirstOrDefault(b=>DjChanges.Same(a,b));
                    id=match==null?--next:match.Id;
                }
                ids[a]=id;
            }
            var change=diff.Removed.Select(p=>p.Id).Concat(diff.Proposed.Select(p=>ids[p])).Distinct().ToArray();
            double Stress(DjAxis a)=>a.N*1000/(a.Length*Math.Max(a.Width,o.BottomWidth));
            double[] Segment(DjAxis a)
            {
                var u=a.At(-a.Length/2);var v=a.At(a.Length/2);
                return new[]{u.X,u.Y,v.X,v.Y,a.Width};
            }
            object Snapshot(List<DjAxis> layout,DjVariant v,bool after)
            {
                var dj=layout.Where(x=>x.Pylon).ToArray();
                return new {
                    rank=after?selected.Rank:0,
                    p=layout.Select(a=>new object[]{after?ids[a]:a.Id,a.Center.X,a.Center.Y,
                        a.Length+(a.Column?a.Width:0),a.Width,a.U,a.V,a.Pylon?1:0,
                        v==null?(double?)null:a.N,v==null || !a.Pylon?(double?)null:Stress(a)}),
                    d=new double?[]{v?.W,v?.M,v?.As,dj.Length==0||v==null?(double?)null:dj.Max(Stress),
                        dj.Sum(a=>a.Length)/1000,dj.Length,v?.Span/1000},
                    change=after?change:Array.Empty<long>()
                };
            }
            var model=new {
                revit=true,name=title,n=o.Floors,floor=o.Level,t=selected.Thickness,load=o.Load,
                origin=new[]{0,0},stress=o.Stress,spanFactor=o.SpanFactor,pick=1,
                pins=data.Existing.Where(a=>a.EdgeEnd!=0).ToDictionary(a=>a.Id.ToString(),a=>a.EdgeEnd),
                info=data.Info+(o.Mode!=DjMode.Replace?"":o.LockEdgeEnds?" Оставлены только торцевые Дж, остальные подобраны заново.":" Все Дж подобраны заново."),rig=o.Rigidity.Describe(o.Elastic),elastic=o.Elastic,existing=selected.Baseline,step=o.Step,
                triangles=data.Plate.FaceTriangles.Select(f=>new[]{f.A.X,f.A.Y,f.B.X,f.B.Y,f.C.X,f.C.Y}),
                H=data.Plate.Openings.Loops.Select(l=>l.SelectMany(a=>new[]{a.X,a.Y})),
                I=data.Infill.Select(Segment),R=data.Rails.Select(Segment),P=data.Partitions.Select(Segment),
                r=new[]{Snapshot(original,measured?basis:null,false),Snapshot(selected.Layout,selected,true)}
            };
            string json=JsonConvert.SerializeObject(new[]{model},new JsonSerializerSettings{StringEscapeHandling=StringEscapeHandling.EscapeHtml});
            string template;
            using(var stream=typeof(DjHtml).Assembly.GetManifestResourceStream("Reinforcement.VariatorMap.html"))
            {
                if(stream==null)throw new InvalidOperationException("Не найден шаблон сравнения Дж.");
                using(var reader=new StreamReader(stream,Encoding.UTF8))template=reader.ReadToEnd();
            }
            File.WriteAllText(path,template.Replace("__PLANS__",json),new UTF8Encoding(false));
        }
    }
}
