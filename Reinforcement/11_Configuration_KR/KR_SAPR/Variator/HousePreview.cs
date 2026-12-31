using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace Reinforcement
{
    internal sealed class HouseGrids
    {
        internal SlabFeMesh Main,Fine;
        internal SlabGridLoads Loads,FineLoads;
        internal string Audit="";
    }

    // Числовой снимок. Ни Revit API, ни выбор WPF не участвуют в расчёте.
    internal sealed class HousePreview
    {
        internal readonly SlabFeMesh Mesh;
        internal readonly SlabArmResult Slab;
        internal readonly DjSpace Solver;
        internal readonly DjSpaceInput Config;
        internal readonly DjVariant Item;
        internal readonly DjInput Source;

        private readonly HouseGrids grids;
        internal HouseField Field;
        internal static double FineStep(DjInput s)=>Math.Max(100,25*Math.Round(s.Options.Step*.72/25));
        internal static SlabFeMesh Grid(DjInput source,DjVariant item,DjSpaceInput cfg,double? step=null)
        {
            var grid=SlabAssembly.BuildMesh(new[]{source.Plate},step??source.Options.Step,16000,DjSupportModel.Walls(item.Layout));
            return DjSpatialMesh.Refine(grid,item.Layout,cfg.Refinement);
        }
        internal HousePreview(DjInput source, DjVariant item, DjSpaceInput cfg, CancellationToken token, double? step=null,HouseGrids grids=null)
        {
            if (item == null || item.Failed || item.Layout.Count == 0)
                throw new InvalidOperationException("Выберите схему с опорами без статуса «Отклонён».");
            Source=source; Item=item; Config=cfg;
            var options=source.Options;
            token.ThrowIfCancellationRequested();
            this.grids=grids;
            Mesh=(step.HasValue?grids?.Fine:grids?.Main)??Grid(source,item,cfg,step);
            var loads=step.HasValue?grids?.FineLoads:grids?.Loads;
            if(grids?.Loads!=null && loads==null)throw new InvalidOperationException("Нет карты стен для второй сетки.");
            if(Mesh.Elements.Count==0 || !SlabSupportBuilder.IsConnected(Mesh))
                throw new InvalidOperationException("Сетка разорвана. Проверьте проёмы и шаг.");
            token.ThrowIfCancellationRequested();
            int[] owners;
            var supports=cfg.FlexibleJoint
                ? DjSpatialMesh.Contact(Mesh,item.Layout,options,out owners)
                : DjSupportModel.Build(Mesh,item.Layout,options,false,out owners);
            if(supports==null)throw new InvalidOperationException("Нет контакта с одной из опор. Уменьшите шаг.");
            Solver=new DjSpace(Mesh,item.Layout,owners,cfg,token);
            if(Solver.Isolated!=0)throw new InvalidOperationException("Есть опоры без пути к плите. Проверьте связность.");
            Slab=SlabPlateSolver.Solve(Mesh,supports,
                new SlabArmOptions{ThicknessMm=item.Thickness,LoadKnPerM2=cfg.WindOnly?0:options.Load,IncludeSelfWeight=!cfg.WindOnly},
                cfg.Rigidity.Plate(SlabMaterialTable.Get(options.Concrete)),SlabRebarTable.Get("A500C"),
                wallNodeLoadsKn:loads?.Forces,cancellation:token,spatialSolve:Solver.Solve);
            token.ThrowIfCancellationRequested();
            if(!Slab.Success || Solver.Levels==null || Solver.Forces==null)
                throw new InvalidOperationException(Slab.Message);
            if(Enumerable.Range(1,cfg.Floors).Any(z=>Solver.Forces[z].Length!=item.Layout.Count ||
                Solver.Forces[z].Any(x=>!PlateSection.Finite(x))) ||
                Enumerable.Range(0,4).Any(i=>Slab.Areas(i).Length!=Mesh.Elements.Count ||
                Slab.Areas(i).Any(x=>!PlateSection.Finite(x))))
                throw new InvalidOperationException("Некорректные значения N или As. Экспорт остановлен.");
        }

        private string comparison="Контрольная сетка не рассчитана.";
        private string Warning => comparison+
            (Solver.Indirect>0?$" Через стык без прямого контакта: {Solver.Indirect}.":"")+
            (Slab.LimitRatio.Max()>100?" Превышен предел сечения. Значения As в этих зонах неприменимы.":"");

        internal void Compare(CancellationToken token)
        {
            var step=FineStep(Source);
            try
            {
                var second=new HousePreview(Source,Item,Config,token,step,grids);
                double Delta(double x,double y)=>100*Math.Abs(x-y)/Math.Max(1e-6,Math.Abs(x));
                double Change(int i)=>Delta(Slab.Areas(i).Max(),second.Slab.Areas(i).Max());
                var peak=Enumerable.Range(0,4).Max(i=>Change(i));
                var n=Delta(Solver.Forces[1].Sum(),second.Solver.Forces[1].Sum());
                comparison=$"Шаг {Source.Options.Step:0} → {step:0} мм. Изменение ΣN {n:0.00}%, пиков As по слоям "+
                    string.Join(" / ",Enumerable.Range(0,4).Select(i=>Change(i).ToString("0.0")+"%"))+
                    $". Косвенных контактов на второй сетке {second.Solver.Indirect}. "+
                    (peak>10?"Пики чувствительны к сетке. ":"")+
                    (second.Slab.LimitRatio.Max()>100?"На второй сетке превышен предел сечения. ":"")+
                    (second.Solver.Forces[1].Any(x=>x<=0)?"На второй сетке есть N ≤ 0 в основании. ":"")+
                    "МКЭ по первой сетке.";
                if(Config.HasWind || step==Source.Options.Step || Slab.LimitRatio.Max()>100 || second.Slab.LimitRatio.Max()>100)
                    comparison+=" Прогноз отключён. Нужны разные сетки без ветра и превышений предела сечения.";
                else Predict(second);
            }
            catch(InvalidOperationException e){comparison="Вторая сетка не рассчитана. "+e.Message;}
            catch(ArgumentException e){comparison="Ошибка второй сетки. "+e.Message;}
        }

        void Predict(HousePreview fine)
        {
            double R(double n)=>Math.Round(n,3);
            double[][] Nodes(SlabFeMesh m)=>m.Nodes.Select(n=>new[]{R(n.X),R(n.Y)}).ToArray();
            var rb=SlabMaterialTable.Get(Source.Options.Concrete).Rb;
            var rs=SlabRebarTable.Get("A500C").Rs;
            // Только признак для регрессии, исходный минимум решателя остаётся прежним.
            double Signal(int i,int k)=>R(PlateSection.Required(
                PlateSection.DesignMoment(Slab.Mx[i],Slab.My[i],Slab.Mxy[i],k),
                (k%2==0?Slab.H0X:Slab.H0Y),rb,rs,.5*Item.Thickness)/100);
            var t=new HouseField{
                CoarseNodes=Nodes(Mesh),Input=Nodes(fine.Mesh),Thickness=Item.Thickness,
                Axes=Item.Layout.Select(a=>new[]{R(a.Center.X),R(a.Center.Y),Math.Atan2(a.V,a.U),R(a.Length+(a.Column?a.Width:0))}).ToArray(),
                CoarseCells=Mesh.Elements.Select((e,i)=>e.Nodes.Select(k=>(double)k).Concat(Enumerable.Range(0,4).Select(k=>Signal(i,k))).ToArray()).ToArray(),
                Values=fine.Mesh.Elements.Select((e,i)=>e.Nodes.Select(k=>(double)k).Concat(Enumerable.Range(0,4).Select(k=>R(fine.Slab.Areas(k)[i]/100))).ToArray()).ToArray()
            };
            using(var stream=typeof(HousePreview).Assembly.GetManifestResourceStream("Reinforcement.HouseModel.json")){
                if(stream==null)throw new InvalidOperationException("Не найдена модель прогноза.");
                using(var reader=new StreamReader(stream)){
                    t.Compute(); t.Apply(Newtonsoft.Json.Linq.JObject.Parse(reader.ReadToEnd()));
                }
            }
            Field=t;
            int extra=Enumerable.Range(0,t.Score.Length).Sum(i=>Enumerable.Range(0,4).Count(k=>t.Score[i][k]>=.4 && t.Estimate[i][k]<=t.Threshold));
            comparison+=$" Прогноз по трём плитам. Дополнительно проверить {extra} пар КЭ/слой в HTML. Индекс ≥ 0,40. Ориентир Ø8/200. Без назначения арматуры.";
            if(Item.Thickness!=200 && Item.Thickness!=250 || Source.Options.Step!=350 || FineStep(Source)!=250)
                comparison+=" Вне проверенных толщин 200/250 мм или шагов 350 → 250 мм.";
        }

        internal string Report()
        {
            var c=Config;
            string title=c.WindOnly?"Только ветер. Карта As отключена.":
                $"Ярус {c.Level} · As, см²/м · X низ / Y низ / X верх / Y верх: "+
                string.Join(" / ",Enumerable.Range(0,4).Select(i=>(Slab.Areas(i).Max()/100).ToString("0.00")))+
                $"\n{Item.Thickness} мм, {Source.Options.Concrete}, A500C, Ø12, слой 30 мм, q с плитой {Slab.QTotalKnPerM2:0.###} кПа.";
            return title+"\n"+Warning+"\nПовторяемый план. Множители полной нагрузки плит снизу: "+(Config.PlateScale==null?"1":string.Join(" / ",Config.PlateScale))+"\n"+grids?.Audit+" "+grids?.Loads?.Summary+"\n Сверьте опоры, баланс и сечения.\n"+Solver.Report(Slab);
        }

        internal object Model(string title)
        {
            if(Config.WindOnly)throw new InvalidOperationException("Отключите режим сверки.");
            var cfg=Config; var o=Source.Options;
            double R(double x)=>Math.Round(x,3);
            double[] XY(SlabPoint p)=>new[]{R(p.X),R(p.Y)};
            var changes=new DjChanges(Source,Item);
            var ids=Item.Layout.Select((a,i)=>new {
                id=a.Id!=0?a.Id.ToString():"новая "+(i+1),x=R(a.Center.X),y=R(a.Center.Y),
                angle=Math.Atan2(a.V,a.U),l=R(a.Length+(a.Column?a.Width:0)),w=R(a.Width),
                dj=a.Pylon,added=!Item.Baseline && a.Pylon && changes.Proposed.Contains(a),widths=Enumerable.Range(1,cfg.Floors).Select(z=>cfg.Width(a,i,z)),baseW=cfg.Width(a,i,1),limit=a.Pylon?(double?)o.LimitFor(a):null,
                grade=a.Pylon?o.Grade(a.Id):null
            });
            return new {
                title,level=cfg.Level,thickness=Item.Thickness,heights=Enumerable.Range(1,cfg.Floors).Select(cfg.Height),
                outline=Source.Outline.Select(XY),holes=Source.Plate.Openings.Loops.Select(loop=>loop.Select(XY)),
                forecast=Field==null?null:new {nodes=Field.Input,cells=Field.Values,estimate=Field.Estimate,score=Field.Score,edge=Field.Edge,end=Field.End,support=Field.Support},
                axes=ids,forces=Enumerable.Range(1,cfg.Floors).Select(z=>Solver.Forces[z].Select(R)),
                nodes=Mesh.Nodes.Select(n=>new[]{R(n.X),R(n.Y)}),
                cells=Mesh.Elements.Select((e,i)=>e.Nodes.Select(k=>(double)k)
                    .Concat(Enumerable.Range(0,4).Select(j=>R(Slab.Areas(j)[i]/100)))),
                note=$"МКЭ · {Mesh.Elements.Count} элементов · {o.Concrete} · A500C · q с плитой {Slab.QTotalKnPerM2:0.###} кПа · "+
                    (cfg.HasWind?"одно направление ветра":"без ветра")+(cfg.MemberWeight?" · с весом опор":" · без веса опор"),
                warning=Warning+" "+grids?.Audit,report=Report(), source=Item.Caption+" · результат 3D по выбранной геометрии"
            };
        }

        internal void Save(string file,string title)
        {
            var assembly=typeof(HousePreview).Assembly;
            using(var stream=assembly.GetManifestResourceStream("Reinforcement.HousePreview.html"))
            {
                if(stream==null)throw new InvalidOperationException("Не найден шаблон HTML.");
                using(var reader=new StreamReader(stream))
                {
                    var json=JsonConvert.SerializeObject(new[]{Model(title)},new JsonSerializerSettings{StringEscapeHandling=StringEscapeHandling.EscapeHtml});
                    File.WriteAllText(file,reader.ReadToEnd().Replace("__MODELS__",json),new UTF8Encoding(false));
                }
            }
        }
    }
}