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
        internal static string WriteGuide()
        {
            var assembly=typeof(DjHtml).Assembly;
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Reinforcement","Variator","Help");
            Directory.CreateDirectory(dir);
            string path=Path.Combine(dir,"Variator-"+assembly.ManifestModule.ModuleVersionId.ToString("N")+".html");
            using(var stream=assembly.GetManifestResourceStream("Reinforcement.VariatorGuide.html"))
            {
                if(stream==null)throw new InvalidOperationException("Не найдена встроенная инструкция Вариатора.");
                using(var file=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read))
                    stream.CopyTo(file);
            }
            return path;
        }

        internal static void OpenGuide()
        {
            string path=WriteGuide();
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
            }
            catch(System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("Откройте инструкцию в браузере вручную."+Environment.NewLine+path);
            }
        }

        // Явно перечисляем поля. Ни один объект Revit, ссылка на документ
        // или циклическая связка «полоса — Дж» не попадает в сериализатор.
        internal static void SaveDiagnostics(string path,DjInput data,string state,string journal,
            IEnumerable<DjVariant> results,DjVariant selected,long elapsedMs,string[] stages,
            string spatialReport,DjVariant rejected)
        {
            var o=data.Options;
            if(state=="input")
            {
                var notes=new List<string>();
                o.ResolveGrades(data,notes,new List<string>());
                journal+=Environment.NewLine+string.Join(Environment.NewLine,notes);
            }
            var plate=data.Plate;
            double[] XY(SlabPoint p)=>new[]{p.X,p.Y};
            double[] Segment(DjAxis a)
            {
                var u=a.At(-a.Length/2);var v=a.At(a.Length/2);
                return new[]{u.X,u.Y,v.X,v.Y,a.Width};
            }
            object Axis(DjAxis a,bool measured)=>new {
                a.Id,xyxyWidth=Segment(a),a.Pylon,a.Fixed,a.Column,a.Detected,a.InRoom,a.EdgeEnd,a.SectionMm2,
                lane=a.Lane==null?null:Segment(a.Lane),reactionTimesFloorsKn=measured?(double?)a.N:null,gravityKn=measured?a.Gravity:null,
                stressMpa=measured && a.Pylon?(double?)(a.BottomForce*1000/(a.Length*o.BaseWidth(a))):null,
                bottomGrade=a.Pylon?o.Grade(a.Id):null,gradeSource=a.Pylon?o.SourceFor(a.Id):null,
                limitMpa=a.Pylon?(double?)o.LimitFor(a):null,
                targetMm=measured?(double?)a.Target:null,zoneM2=measured?(double?)a.Zone:null
            };
            object Variant(DjVariant v)=>new {
                v.Baseline,v.Sketch,v.Rank,v.Thickness,v.Caption,v.Comparison,v.Stage,v.GeometryOnly,v.Failed,v.Rejection,
                Area=v.GeometryOnly?null:(double?)v.Area,Total=v.GeometryOnly?null:(double?)v.Total,v.Span,v.Free,
                W=v.GeometryOnly?null:(double?)v.W,M=v.GeometryOnly?null:(double?)v.M,As=v.GeometryOnly?null:(double?)v.As,v.PeakStress,v.CheckStress,v.CheckStep,v.Indirect,v.CheckIndirect,
                selected=ReferenceEquals(v,selected),elements=v.Mesh?.Elements.Count,
                overload=v.GeometryOnly?null:(DjSearch.Overload?)DjSearch.EvaluateLoad(v.Layout,o),
                layout=v.Layout.Select(a=>Axis(a,!v.GeometryOnly))
            };
            var snapshot=new {
                schema="Reinforcement.Variator/3",attempts=data.Attempts,
                overloadRule="First missing compression count, then Count + 10 * sum(relativeExcess) + 20 * max(relativeExcess), relativeExcess=max(0, stress / individualLimit - 1)",
                positionFields=new[]{"xMm","yMm","lengthMm","widthMm","ux","uy","bottomForceKn"},build=typeof(DjHtml).Assembly.ManifestModule.ModuleVersionId,
                savedUtc=DateTime.UtcNow,state,elapsedMs,stages,journal,spatialReport,
                units="Revit internal origin, mm, kN, kPa (load), MPa (stress), m2 (zone), kNm/m (M), cm2/m (As)",
                source=new {data.FloorId,data.FloorLevel,data.ViewName,data.AutoFloor,data.WallSource,
                    above=data.WallCutMm.HasValue?(bool?)data.Above:null,data.WallCutMm,data.Info},
                settings=new {
                    mode=o.Mode.ToString(),lastStep=o.ExistingBuilding?"Existing":o.Sketch?"Sketch":o.Depth.ToString(),o.ExistingBuilding,o.Sketch,o.Budget,o.Limit,o.Lengths,o.Thicknesses,
                    o.AutoDj,o.MinDjLength,o.MaxDjLength,o.MinDjWidth,o.MaxDjWidth,o.AllowRoom,o.SkipSelected,
                    o.LockEdgeEnds,o.ContinueBrick,o.Level,o.Floors,o.Load,o.SpanFactor,o.ConsoleCap,o.Stress,
                    o.CommonLimit,o.BottomGrade,o.NewGrade,o.GradeById,
                    o.Step,o.Elastic,o.Concrete,o.StoreyMm,o.HeightsMm,o.ModulusMpa,o.BottomWidth,
                    o.Rigidity.PlateFactor,o.Rigidity.VerticalFactor,o.Rigidity.BaseKnMm
                },
                plate=new {
                    plate.MinX,plate.MaxX,plate.MinY,plate.MaxY,plate.TopZmm,plate.ThicknessMm,plate.BottomZmm,
                    plate.AreaMm2,outline=data.Outline.Select(XY),holes=plate.Openings.Loops.Select(l=>l.Select(XY)),
                    triangles=plate.FaceTriangles.Select(f=>new[]{f.A.X,f.A.Y,f.B.X,f.B.Y,f.C.X,f.C.Y})
                },
                data.WallTypes,data.WallMaterials,o.DetectedGrades,o.GradeSources,data.Recognition,supports=data.Supports.Select(a=>Axis(a,false)),existing=data.Existing.Select(a=>Axis(a,false)),
                replaced=data.Replaced.Select(a=>Axis(a,false)),rails=data.Rails.Select(Segment),infill=data.Infill.Select(Segment),
                blocked=data.Blocked.Select(Segment),partitions=data.Partitions.Select(Segment),
                roomObstacles=data.RoomObstacles.Select(Segment),results=results.Select(Variant),
                lastRejectedByGravity=rejected==null?null:Variant(rejected)
            };
            string json=JsonConvert.SerializeObject(snapshot,Formatting.Indented);
            File.WriteAllText(path,json,new UTF8Encoding(false));
        }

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
            double Stress(DjAxis a)=>a.BottomForce*1000/(a.Length*o.BaseWidth(a));
            double[] Segment(DjAxis a)
            {
                var u=a.At(-a.Length/2);var v=a.At(a.Length/2);
                return new[]{u.X,u.Y,v.X,v.Y,a.Width};
            }
            object Snapshot(List<DjAxis> layout,DjVariant v,bool after)
            {
                var dj=layout.Where(x=>x.Pylon).ToArray();
                return new {
                    rejected=v?.Rejection,geometry=v?.GeometryOnly??false,stage=v?.Stage,rank=after?selected.Rank:0,gravity=v?.PeakStress,check=v?.CheckStress,indirect=v?.Indirect,free=v?.Free/1000,
                    p=layout.Select(a=>new object[]{after?ids[a]:a.Id,a.Center.X,a.Center.Y,
                        a.Length+(a.Column?a.Width:0),a.Width,a.U,a.V,a.Pylon?1:0,
                        v==null || v.GeometryOnly?(double?)null:a.BottomForce,v==null || v.GeometryOnly || !a.Pylon?(double?)null:Stress(a),a.InRoom,
                        a.Pylon?o.Grade(a.Id):null,a.Pylon?(double?)o.LimitFor(a):null,a.Pylon?o.SourceFor(a.Id):null}),
                    d=new double?[]{v?.GeometryOnly==true?null:v?.W,v?.GeometryOnly==true?null:v?.M,v?.GeometryOnly==true?null:v?.As,dj.Length==0||v==null||v.GeometryOnly?(double?)null:dj.Max(Stress),
                        dj.Sum(a=>a.Length)/1000,dj.Length,v?.Span/1000},
                    change=after?change:Array.Empty<long>()
                };
            }
            var model=new {
                revit=true,name=title,n=o.Floors,floor=o.Level,t=selected.Thickness,load=o.Load,
                origin=new[]{0,0},stress=o.Stress,limitInfo=o.LimitInfo,spanFactor=o.SpanFactor,freeLimit=o.FreeLimit(selected.Thickness)/1000,pick=1,
                pins=data.Existing.Where(a=>a.EdgeEnd!=0).ToDictionary(a=>a.Id.ToString(),a=>a.EdgeEnd),
                info=(selected.Sketch?"Эскиз без контроля дома 3D. ":"")+data.Info+(o.Mode!=DjMode.Replace?"":o.LockEdgeEnds?" Оставлены только торцевые Дж, остальные подобраны заново.":" Все Дж подобраны заново."),rig=o.Rigidity.Describe(o.Elastic),elastic=o.Elastic,existing=selected.Baseline,step=selected.Mesh?.CharacteristicSizeMm??o.Step,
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
