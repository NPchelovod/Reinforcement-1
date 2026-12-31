using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using Kind=Reinforcement.WallScheme.Kind;
using Item=Reinforcement.WallScheme.Item;

namespace Reinforcement
{
    internal static class WallSchemePlacement
    {
        private static Parameter P(FamilyInstance f,string name)=>f.LookupParameter(name);
        private static double Length(FamilyInstance f,string name)
        {
            var p=P(f,name);
            return p?.StorageType==StorageType.Double && p.Definition.GetDataType()==SpecTypeId.Length?p.AsDouble()*304.8:0;
        }
        internal static bool Accept(FamilyInstance f,Kind k)
        {
            if(f==null || !SlabBarPlacement.IsSample(f) || f.SuperComponent!=null)return false;
            var line=WallStraightPlacement.Axis(f);
            double z=Math.Abs(line.Direction.Z);
            if(k==Kind.Bend)return z<1e-6 && SlabBarPlacement.IsStapleSample(f) &&
                P(f,"• СчитатьГшки")?.AsInteger()==1 && P(f,"• СчитатьПшки")?.AsInteger()==0;
            if(k==Kind.Background)return z>0.999999 && P(f,"Длина стержней")!=null && !SlabBarPlacement.IsStapleSample(f);
            if(k==Kind.Field)return z<1e-6 && f.GetTransform().BasisY.Z< -0.999999 && P(f,"Длина стержней")!=null && !SlabBarPlacement.IsStapleSample(f);
            if(k==Kind.Bar)return z>0.999999 && f.Symbol.FamilyName.IndexOf("Прямая",StringComparison.OrdinalIgnoreCase)>=0 && P(f,"Длина стержней")==null && !SlabBarPlacement.IsStapleSample(f)
                && P(f,"• Диаметр")!=null;
            return (k==Kind.Side?z>0.999999:z<1e-6) && SlabBarPlacement.IsStapleSample(f)
                && P(f,"• СчитатьПшки")?.AsInteger()!=0 && P(f,"• СчитатьГшки")?.AsInteger()!=1;
        }
        private sealed class Filter:ISelectionFilter
        {
            internal Kind Role;
            public bool AllowElement(Element e)=>Accept(e as FamilyInstance,Role);
            public bool AllowReference(Reference r,XYZ p)=>false;
        }
        internal static (string Id,string Label,double Lap,string Mark) Pick(UIDocument ui,Kind role)
        {
            var selection=ui.Selection;
            var saved=selection.GetElementIds();
            try
            {
                if(!WallStraightPlacement.IsSideView(ui.ActiveView))throw new InvalidOperationException("Откройте разрез с образцами.");
                var r=selection.PickObject(ObjectType.Element,new Filter{Role=role},"Укажите линейный образец на разрезе. Esc — отменить.");
                var f=(FamilyInstance)ui.Document.GetElement(r);
                string mark=P(f,"• Марка элемента")?.AsString()??"";
                return (f.UniqueId,$"{f.Symbol.FamilyName} · {mark} · {P(f,"• Диаметр")?.AsValueString()} · ID {f.Id}",Length(f,"Длина нахлестки"),mark);
            }
            catch(Autodesk.Revit.Exceptions.OperationCanceledException){return default;}
            finally{if(!new HashSet<ElementId>(saved).SetEquals(selection.GetElementIds()))selection.SetElementIds(saved);}
        }
        private static void SetLength(FamilyInstance f,string name,double mm,bool required=true)
        {
            var p=P(f,name);
            if(p==null && !required)return;
            if(p==null || p.StorageType!=StorageType.Double || p.Definition.GetDataType()!=SpecTypeId.Length)
                throw new InvalidOperationException($"У {f.Symbol.FamilyName} нет длины «{name}».");
            if(Math.Abs(Length(f,name)-mm)<0.01)return;
            if(p.IsReadOnly || !p.Set(mm/304.8))throw new InvalidOperationException("Нельзя изменить "+name);
        }
        private static void SetName(FamilyInstance f,string name,string value)
        {
            var p=P(f,name);
            if(string.IsNullOrWhiteSpace(value) || p?.AsString()==value)return;
            if(p==null || p.IsReadOnly || !p.Set(value))throw new InvalidOperationException("Проверьте параметр "+name);
        }

        // Направление графики определяем по фактической вложенной точке.
        // Даже при одинаковом BasisY у двух зеркальных образцов знак бывает разным.
        private static int CapGraphicSign(FamilyInstance f)
        {
            var axis=WallStraightPlacement.Axis(f);
            if(axis==null)return 0;
            double z=axis.GetEndPoint(0).Z;
            var offsets=f.GetSubComponentIds().Select(f.Document.GetElement).OfType<FamilyInstance>()
                .Where(q=>q.Symbol.FamilyName=="Точка" && q.Location is LocationPoint)
                .Select(q=>((LocationPoint)q.Location).Point.Z-z).Where(d=>Math.Abs(d)>0.001)
                .Select(d=>Math.Sign(d)).Distinct().ToList();
            return offsets.Count==1?offsets[0]:0;
        }

        // Сначала считываем геометрию всех семейств, затем меняем параметры
        // только у новых экземпляров. На всю корректировку одна регенерация.
        private static void RefineGraphics(Document doc,View view,List<(Item Bar,string Mark,long Id)> jobs,
            List<(FamilyInstance F,Item Bar)> placed,List<(FamilyInstance F,Item Bar)> matched,List<string> notes)
        {
            var right=view.RightDirection;
            var editable=new HashSet<Item>(placed.Select(p=>p.Bar));
            var anchors=new List<(FamilyInstance Point,long Id,bool New)>();
            var offsets=new List<(FamilyInstance F,Item Bar,bool Increasing)>();
            foreach(var p in placed.Concat(matched))
            {
                var i=p.Bar;
                if(i.Role==Kind.Bar)continue;
                var f=p.F;
                var points=f.GetSubComponentIds().Select(doc.GetElement).OfType<FamilyInstance>()
                    .Where(q=>q.Symbol.FamilyName=="Точка" && q.Location is LocationPoint)
                    .Take(2).ToList();
                if(points.Count!=1)
                {
                    i.FixedAlong=i.Start+i.DisplayOffset(true,true);
                    continue;
                }
                anchors.Add((points[0],f.Id.Value,editable.Contains(i)));
                var point=((LocationPoint)points[0].Location).Point;
                double x=point.DotProduct(right)*304.8,y=point.Z*304.8;
                double along=i.Vertical?y:x,across=i.Vertical?x:y;
                bool? increasing=i.OffsetIncreases(along,Length(f,"Отступ стержня"));
                if(!editable.Contains(i) || !i.CanShift || !increasing.HasValue ||
                    P(f,"Отступ стержня")?.IsReadOnly!=false)i.FixedAlong=along;
                i.AllowAnnotationShift=editable.Contains(i) && i.Length>=500 && P(f,"Отступ аннотации")?.IsReadOnly==false &&
                    Math.Abs((i.Vertical?i.X:i.Y)-i.TextOffset(true)-across)<0.5;
                if(!i.AllowAnnotationShift)i.MeasuredAcross=across;
                if(!i.FixedAlong.HasValue || i.AllowAnnotationShift)offsets.Add((f,i,increasing.GetValueOrDefault()));
            }
            foreach(var wall in jobs.GroupBy(j=>j.Id))
                WallScheme.ArrangeSymbols(wall.Select(j=>j.Bar).ToList(),view.Scale);
            bool updated=false;
            foreach(var p in offsets)
            {
                var i=p.Bar;
                double value=i.DisplayOffset(true,p.Increasing);
                if(!i.FixedAlong.HasValue && Math.Abs(Length(p.F,"Отступ стержня")-value)>=0.01)
                {
                    SetLength(p.F,"Отступ стержня",value);
                    updated=true;
                }
                if(i.AllowAnnotationShift && Math.Abs(Length(p.F,"Отступ аннотации")-i.TextOffset(true))>=0.01)
                {
                    SetLength(p.F,"Отступ аннотации",i.TextOffset(true));
                    updated=true;
                }
            }
            if(updated)doc.Regenerate();
            // Проверяем фактические точки, в том числе на границе соседних стен.
            var actual=anchors.Where(a=>a.Point.IsValidObject && a.Point.Location is LocationPoint)
                .Select(a=>(a.Id,a.New,P:((LocationPoint)a.Point.Location).Point))
                .Select(a=>(a.Id,a.New,X:a.P.DotProduct(right)*304.8,Y:a.P.Z*304.8)).OrderBy(a=>a.X).ToList();
            var close=new List<string>();
            for(int n=0;n<actual.Count;n++)
            {
                var a=actual[n];
                for(int k=n+1;k<actual.Count && actual[k].X-a.X<200;k++)
                {
                    var b=actual[k];
                    if(!a.New && !b.New)continue;
                    double dx=b.X-a.X,dy=b.Y-a.Y;
                    double dist=Math.Sqrt(dx*dx+dy*dy);
                    if(dist<199.9)close.Add($"{a.Id} и {b.Id} ({dist:0.#} мм)");
                }
            }
            if(close.Count>0)notes.Insert(0,$"Проверьте близкие обозначения, пар ближе 200 мм — {close.Count}. ID: "+
                string.Join(", ",close.Take(12))+(close.Count>12?"…":"."));
        }

        private const string UpperSymbol="Обозначение гнутых стержней сверху";
        private const string LowerSymbol="Обозначение гнутых стержней снизу";
        private const string AssemblyCount="◦ Количество сборок";
        private const string GraphicLength="Длина линии стержня";

        private static bool BothSymbols(FamilyInstance f) =>
            P(f,UpperSymbol)?.AsInteger()==1 && P(f,LowerSymbol)?.AsInteger()==1;

        private static bool CanPair(FamilyInstance f)
        {
            bool CanSet(string name,int value)
            {
                var p=P(f,name);
                return p?.StorageType==StorageType.Integer && (!p.IsReadOnly || p.AsInteger()==value);
            }
            var line=P(f,GraphicLength);
            var anchor=P(f,"Отступ аннотации");
            return CanSet(UpperSymbol,1) && CanSet(LowerSymbol,1) && CanSet(AssemblyCount,2) &&
                line?.StorageType==StorageType.Double && !line.IsReadOnly &&
                anchor?.StorageType==StorageType.Double && !anchor.IsReadOnly;
        }

        private static void SetPaired(FamilyInstance f,Item i)
        {
            void Write(string name,int value)
            {
                var p=P(f,name);
                if(p?.StorageType!=StorageType.Integer || (p.AsInteger()!=value && (p.IsReadOnly || !p.Set(value))))
                    throw new InvalidOperationException("Парные скобы. Не удалось задать «"+name+"».");
            }
            Write(UpperSymbol,1);
            Write(LowerSymbol,1);
            Write(AssemblyCount,2);
            // Длина графики между гранями не меняет расчётную длину П-стержня.
            SetLength(f,"Отступ аннотации",i.PairStroke/2);
            SetLength(f,GraphicLength,i.PairStroke);
        }

        private static bool AcceptExisting(FamilyInstance f,Item i)
        {
            if(i.Role==Kind.Side || i.Role==Kind.Cap)
            {
                if(BothSymbols(f)!=i.Paired)return false;
                if(i.Paired && (P(f,AssemblyCount)?.AsInteger()!=2 || Math.Abs(Length(f,GraphicLength)-i.PairStroke)>0.1))return false;
            }
            if(i.Count>0 && P(f,"• Количество")?.AsInteger()!=i.Count)return false;
            if(i.Role==Kind.Bar)return true;
            if(i.RowsAcross>0 && (P(f,"◦ Количество сборок")?.AsInteger()!=i.RowsAcross ||
                P(f,"Кратно шагу")?.AsInteger()!=1 || P(f,"Отступ сбоку")==null ||
                Math.Abs(Length(f,"Отступ сбоку")-i.Step/2)>0.1))return false;
            if(Math.Abs(Length(f,"• Шаг")-i.Step)>0.1)return false;
            if(i.Role==Kind.Field || i.Role==Kind.Background)return Math.Abs(Length(f,"Длина стержней")-i.Length)<0.1;
            return Accept(f,i.Role) && P(f,"• Марка элемента")?.AsString()==i.Mark;
        }

        internal static string Run(Document doc,View view,List<Element> selected,WallScheme.Settings s,
            Dictionary<Kind,string> samples,bool preview,Func<string,bool> ignore,WallReleases releases=null)
        {
            if(!WallStraightPlacement.IsSideView(view) || view.UpDirection.Z<0.999999)
                return "Откройте вертикальный разрез или фасад.";
            string invalid=s.Check();
            if(invalid!=null)return invalid;
            var visible=new HashSet<ElementId>(new FilteredElementCollector(doc,view.Id).OfClass(typeof(Wall)).ToElementIds());
            var walls=selected.OfType<Wall>().Where(w=>visible.Contains(w.Id)).ToList();
            if(walls.Count==0)return "Выделите видимые стены. При необходимости добавьте к выделению обозначения ЕС_ЭУ_Проем.";
            var symbols=selected.OfType<FamilyInstance>().Where(f=>f.OwnerViewId==view.Id && f.Symbol.FamilyName=="ЕС_ЭУ_Проем").ToList();
            var jobs=new List<(Item Bar,string Mark,long Id)>();
            var notes=new List<string>();
            List<(double Along,double Depth,double D)> points=null;
            double diameter=0;
            if(s.Bars && s.UseReleases)
            {
                if(releases==null)return "Сначала загрузите выпуски из плана.";
                if(!samples.TryGetValue(Kind.Bar,out var key) || !(doc.GetElement(key) is FamilyInstance bar) || !Accept(bar,Kind.Bar))
                    return "Выберите вертикальную прямую нужного диаметра.";
                diameter=WallReleases.Diameter(bar);
                if(diameter<=0)return "Не удалось определить диаметр образца прямой.";
                points=releases.Read(view);
                notes.Add($"Вертикали только по выпускам Ø{diameter:0.##}. Проверяйте план, этаж и область выделения.");
            }
            foreach(var wall in walls)
            {
                string mark=ReinforcementDrawingCommand.WallMark(wall);
                void Note(string text)=>notes.Add($"Стена {wall.Id} · {text}");
                if(ignore(mark)){Note("исключена по марке.");continue;}
                if(string.IsNullOrWhiteSpace(mark)){Note("не заполнена марка стены. Пропущена.");continue;}
                try
                {
                    var p=new WallSectionProfile(wall,view,symbols,s,Note);
                    List<(double X,int N)> stations=null;
                    if(points!=null)
                    {
                        var inside=points.Where(q=>p.Bounds.InsideX(q.Along) && Math.Abs(q.Depth-p.DepthMm)<wall.Width*152.4).ToList();
                        int other=inside.Count(q=>Math.Abs(q.D-diameter)>0.05);
                        if(other>0)Note($"Выпуски иных диаметров пропущены: {other}. Выберите соответствующий образец отдельно.");
                        stations=WallScheme.Stations(p.Bounds,wall.Width*304.8,inside.Where(q=>Math.Abs(q.D-diameter)<=0.05)
                            .Select(q=>(q.Along,q.Depth-p.DepthMm)),Note);
                    }
                    var items=WallScheme.Build(p.Bounds,p.Cuts,p.Upper,s,Note,stations);
                    Note($"{mark} · контуров {p.Cuts.Count}, участков с нахлёсткой {p.Upper.Count}, позиций {items.Count}.");
                    jobs.AddRange(items.Select(i=>(i,mark,wall.Id.Value)));
                }
                catch(InvalidOperationException ex){Note(ex.Message);}
                catch(Autodesk.Revit.Exceptions.ApplicationException ex){Note(ex.Message);}
            }
            string Summary(string status)=>status+Environment.NewLine+string.Join(Environment.NewLine,notes.Distinct());
            if(jobs.Count==0)return Summary("Нет позиций для размещения.");
            var source=new Dictionary<Kind,FamilyInstance>();
            var missing=new List<string>();
            string Name(Kind k)=>k==Kind.Bar?"прямые":k==Kind.Field?"распределения":k==Kind.Background?"горизонтальный фон":k==Kind.Bend?"Г-стержни":k==Kind.Side?"боковые скобы":"верхние и нижние скобы";
            foreach(var k in jobs.Select(j=>j.Bar.Role).Distinct())
            {
                if(!samples.TryGetValue(k,out string uid) || string.IsNullOrEmpty(uid) ||
                    !(doc.GetElement(uid) is FamilyInstance f) || !Accept(f,k) ||
                    !(doc.GetElement(f.OwnerViewId) is View src) || src.RightDirection.DotProduct(view.RightDirection)<0.999999)
                {missing.Add(Name(k));continue;}
                source.Add(k,f);
            }
            var totals=string.Join(", ",jobs.GroupBy(j=>j.Bar.Role).Select(g=>Name(g.Key)+" — "+g.Count()));
            if(missing.Count>0)return Summary(totals+". Выберите образцы на этом или сонаправленном виде — "+string.Join(", ",missing)+".");
            int pairCount=jobs.Count(j=>j.Bar.Paired);
            if(pairCount>0)
            {
                totals+=$", из них парных распределений — {pairCount}";
                foreach(var role in jobs.Where(j=>j.Bar.Paired).Select(j=>j.Bar.Role).Distinct())
                    if(!CanPair(source[role]))return Summary("Образец «"+Name(role)+"» не поддерживает оба обозначения, две сборки или длину графики. Выберите другой образец или выключите парные скобы.");
                notes.Add("Парные скобы — две сборки. Проверьте марки, длины П-стержней и диаметры по образцам.");
            }
            foreach(var role in jobs.Where(j=>!j.Bar.Paired && (j.Bar.Role==Kind.Side || j.Bar.Role==Kind.Cap)).Select(j=>j.Bar.Role).Distinct())
                if(BothSymbols(source[role]))return Summary("Выберите одиночный образец для «"+Name(role)+"». Парные обозначения включатся автоматически.");
            if(jobs.Any(j=>j.Bar.RowsAcross>0) && (P(source[Kind.Field],"◦ Количество сборок")?.AsInteger()!=2 ||
                P(source[Kind.Field],"Кратно шагу")?.AsInteger()!=1 || P(source[Kind.Field],"КорректировкаКоличСтержней")?.AsInteger()!=0))
                return "Для выпусков выберите распределение на 2 сборки с кратным шагом без корректировки количества или отключите распределения.";
            foreach(var sample in source.Values)
            {
                var name=sample.Symbol.FamilyName;
                if(P(sample,"• Учет в спецификации")?.AsInteger()==1) notes.Add("Образцы с учётом в спецификации — "+name+".");
            }
            if(source.ContainsKey(Kind.Field) && source.ContainsKey(Kind.Bar) &&
                Math.Abs(Length(source[Kind.Field],"• Диаметр")-Length(source[Kind.Bar],"• Диаметр"))>0.1)
                return "Диаметры прямой и распределения отличаются. Проверьте образцы.";
            // У ЕС_А-01 с верхним знаком П-стержня кружок лежит снаружи
            // от линии размещения, а не в точке присоединения выноски.
            if(source.TryGetValue(Kind.Side,out var sideSample) &&
                sideSample.Symbol.FamilyName.StartsWith("ЕС_А-01_Распределение по прямой_П",StringComparison.OrdinalIgnoreCase) &&
                P(sideSample,"Обозначение гнутых стержней сверху")?.AsInteger()==1)
            {
                double stroke=Length(sideSample,"Длина линии стержня");
                foreach(var job in jobs)job.Bar.LocateSideLine(stroke);
            }
            int capFactor=-1;
            if(source.TryGetValue(Kind.Cap,out var capSample))
            {
                int sign=CapGraphicSign(capSample);
                if(sign!=0 && Math.Abs(capSample.GetTransform().BasisY.Z)>0.99)
                    capFactor=sign*Math.Sign(capSample.GetTransform().BasisY.Z);
            }
            var right=view.RightDirection;
            var up=view.UpDirection;
            var existing=new List<(Kind Role,double X,double Y,double U,double V,FamilyInstance Instance)>();
            foreach(var f in new FilteredElementCollector(doc,view.Id).OfCategory(BuiltInCategory.OST_DetailComponents)
                .OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                if(f.SuperComponent!=null || !(WallStraightPlacement.Axis(f) is Line axis))continue;
                var a=axis.GetEndPoint(0);var b=axis.GetEndPoint(1);
                foreach(var kv in source.Where(kv=>kv.Value.Symbol.Family.Id==f.Symbol.Family.Id))
                    existing.Add((kv.Key,a.DotProduct(right)*304.8,a.Z*304.8,b.DotProduct(right)*304.8,b.Z*304.8,f));
            }
            var matched=new List<(FamilyInstance F,Item Bar)>();
            var forTags=new List<(FamilyInstance F,Item Bar)>();
            var known=s.Tags?WallSchemeTags.Tagged(doc,view):null;
            var pending=jobs.Where(j=>{
                var i=j.Bar;
                var match=existing.FirstOrDefault(p=>p.Role==i.Role && i.Matches(p.X,p.Y,p.U,p.V));
                if(match.Instance!=null)
                {
                    var f=match.Instance;
                    if(s.Stagger)matched.Add((f,i));
                    bool conflict=!AcceptExisting(f,i) || P(f,"◦ Марка конструкции")?.AsString()!=j.Mark ||
                        Math.Abs(WallReleases.Diameter(f)-WallReleases.Diameter(source[i.Role]))>0.05;
                    if(conflict)notes.Add($"У совпадающего отрезка {f.Id} другие параметры. Проверьте вручную.");
                    else if(s.Tags && known.Add(f.Id))forTags.Add((f,i));
                    return false;
                }
                if(existing.Any(p=>p.Instance==null && p.Role==i.Role && i.Matches(p.X,p.Y,p.U,p.V)))return false;
                existing.Add((i.Role,i.X,i.Y,i.X2,i.Y2,null));
                return true;
            }).ToList();
            string summary=totals+$". Создать {pending.Count}, совпало {jobs.Count-pending.Count}.";
            if(s.Tags)summary+=$" Для маркировки {pending.Count+forTags.Count}.";
            if(preview || (pending.Count==0 && forTags.Count==0))return Summary(summary);
            if(pending.Count>3000)return "Более 3000 позиций. Уменьшите выборку.";
            var placed=new List<(FamilyInstance F,Item Bar)>();
            using(var tx=new Transaction(doc,RevitAPI.GetTranzactionName("Армирование — схема стены")))
            {
                tx.Start();
                foreach(var job in pending)
                {
                    var i=job.Bar;
                    var f=source[i.Role];
                    var ids=f.OwnerViewId==view.Id?ElementTransformUtils.CopyElement(doc,f.Id,XYZ.Zero):
                        ElementTransformUtils.CopyElements((View)doc.GetElement(f.OwnerViewId),new[]{f.Id},view,Transform.Identity,new CopyPasteOptions());
                    var c=ids.Select(doc.GetElement).OfType<FamilyInstance>().Single(a=>a.SuperComponent==null&&a.GetTypeId()==f.GetTypeId());
                    if(c.Pinned)c.Pinned=false;
                    var axis=WallStraightPlacement.Axis(c);
                    var p=axis.GetEndPoint(0);
                    XYZ Pt(double x,double y)=>p+right*(x/304.8-p.DotProduct(right))+up*(y/304.8-p.Z);
                    var a0=Pt(i.X,i.Y);
                    var b0=Pt(i.X2,i.Y2);
                    var normal=right.CrossProduct(up);
                    double Turn(XYZ to)=>Math.Atan2(normal.DotProduct(axis.Direction.CrossProduct(to)),axis.Direction.DotProduct(to));
                    double angle=Turn((b0-a0).Normalize());
                    // У «Дополнительной» вертикальный стержень идёт вниз от линии распределения.
                    if(i.Role!=Kind.Bar)
                    {
                        var side=Transform.CreateRotation(normal,angle).OfVector(c.GetTransform().BasisY);
                        // У Ск2 учитываем ориентацию графики выбранного образца.
                        var wanted=i.Role==Kind.Field?-up:i.Role==Kind.Cap?up*(capFactor*i.Direction):(i.Vertical?right:up)*i.Direction;
                        if(side.DotProduct(wanted)<0){var swap=a0;a0=b0;b0=swap;angle=Turn((b0-a0).Normalize());}
                    }
                    if(Math.Abs(angle)>1e-8)ElementTransformUtils.RotateElement(doc,c.Id,Line.CreateUnbound(p,normal),angle);
                    SetName(c,"◦ Марка конструкции",job.Mark);
                    SetLength(c,"• Шаг",i.Step,i.Role!=Kind.Bar);
                    if(i.Role==Kind.Bar)
                    {
                        SetLength(c,"ДлинаСтержня",i.Span,false);
                        if(i.Count>0)
                        {
                            var qty=P(c,"• Количество");
                            if(qty?.StorageType!=StorageType.Integer || (qty.AsInteger()!=i.Count && (qty.IsReadOnly || !qty.Set(i.Count))))
                                throw new InvalidOperationException("Нельзя записать количество выпусков в образец прямой.");
                        }
                    }
                    else
                    {
                        if(i.Role==Kind.Field || i.Role==Kind.Background)SetLength(c,"Длина стержней",i.Length);
                        else SetName(c,"• Марка элемента",i.Mark);
                        if(i.Paired)SetPaired(c,i);
                        bool increasing=(b0-a0).DotProduct(i.Vertical?up:right)>0;
                        SetLength(c,"Отступ стержня",i.DisplayOffset(s.Stagger,increasing),false);
                        if(i.Length>0)SetLength(c,"Отступ аннотации",i.TextOffset(s.Stagger),false);
                        var no=P(c,"Без распределения");
                        if(no?.AsInteger()==1 && (no.IsReadOnly || !no.Set(0)))throw new InvalidOperationException("Нельзя включить распределение.");
                    }
                    ((LocationCurve)c.Location).Curve=Line.CreateBound(a0,b0);
                    placed.Add((c,i));
                }
                doc.Regenerate();
                bool flipped=false;
                foreach(var p in placed.Where(a=>a.Bar.Role==Kind.Cap))
                {
                    if(CapGraphicSign(p.F)!=-p.Bar.Direction)continue;
                    var line=WallStraightPlacement.Axis(p.F);
                    var pivot=Line.CreateUnbound(line.Evaluate(0.5,true),view.ViewDirection);
                    bool reversedIncreasing=line.Direction.DotProduct(right)<0;
                    ElementTransformUtils.RotateElement(doc,p.F.Id,pivot,Math.PI);
                    SetLength(p.F,"Отступ стержня",p.Bar.DisplayOffset(s.Stagger,reversedIncreasing),false);
                    flipped=true;
                }
                if(flipped)doc.Regenerate();
                if(s.Stagger && placed.Count>0)RefineGraphics(doc,view,jobs,placed,matched,notes);
                foreach(var p in placed)
                {
                    var l=WallStraightPlacement.Axis(p.F);
                    var a=l.GetEndPoint(0);var b=l.GetEndPoint(1);
                    if(p.Bar.Role==Kind.Cap)
                    {
                        var sign=CapGraphicSign(p.F);
                        if(sign==-p.Bar.Direction)throw new InvalidOperationException("Графика Ск2 направлена внутрь выреза. Проверьте образец.");
                        if(sign==0)notes.Add($"У Ск2 {p.F.Id} нет однозначной точки. Проверьте направление вручную.");
                    }
                    if((p.Bar.Role==Kind.Field && p.F.GetTransform().BasisY.Z> -0.999999) ||
                        (p.Bar.Role==Kind.Background && p.F.GetTransform().BasisY.DotProduct(right)> -0.999999))
                        throw new InvalidOperationException("Неверное направление стержней распределения. Проверьте образец.");
                    if(!p.Bar.Matches(a.DotProduct(right)*304.8,a.Z*304.8,b.DotProduct(right)*304.8,b.Z*304.8) ||
                        !AcceptExisting(p.F,p.Bar) ||
                        (p.Bar.Role!=Kind.Bar && P(p.F,"• Количество")?.AsInteger()<=0))
                        throw new InvalidOperationException($"Проверьте геометрию и количество у {p.F.Symbol.FamilyName}. Размещение отменено.");
                }
                if(s.Tags)
                {
                    forTags.AddRange(placed);
                    using(var group=new SubTransaction(doc))
                    {
                        group.Start();
                        try
                        {
                            string info=WallSchemeTags.Place(doc,view,forTags);
                            group.Commit();notes.Insert(0,info);
                        }
                        catch(Autodesk.Revit.Exceptions.RegenerationFailedException){throw;}
                        catch(Exception ex)
                        {
                            group.RollBack();notes.Insert(0,"Марки не размещены: "+ex.Message);
                        }
                    }
                }
                if(tx.Commit()!=TransactionStatus.Committed)return "Revit отменил создание схемы.";
            }
            return Summary($"Создано {placed.Count}. Совпадений {jobs.Count-pending.Count}. "+totals+".");
        }
    }
}
