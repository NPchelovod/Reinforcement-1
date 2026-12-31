using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Координаты в мм: X вправо на разрезе, Y вверх от проектного нуля.
    internal static class WallScheme
    {
        internal enum Kind { Bar, Field, Side, Cap, Background, Bend }
        internal sealed class Settings
        {
            internal bool UseReleases, Background, Bends, Tags;
            internal bool Stagger=true, PairStaples=true;
            internal double SkipBelow=400,PairBelow=1300;
            internal string PairSideMark="",PairCapMark="";
            internal double BackgroundStep, BendStep, BendRise;
            internal string BendMark;
            internal bool Bars, Fields, Staples, Doors, Holes, Ends, Continue;
            internal double StartClear, EndClear, Overhang, SideExtra, CapExtra, TopExtra;
            internal double Step, Dense, Edge, Extension, Limit, Lap, EndStep, SideStep, CapStep;
            internal int Rows;
            internal string SideMark, CapMark;
            internal string Check()
            {
                if (!Bars && !Staples && !Background && !Bends) return "Выберите хотя бы один вид армирования.";
                if (!Doors && !Holes && !Ends && Staples) return "Выберите участки расстановки скоб.";
                bool Invalid(double n) => !(n >= 1 && n <= 100000);
                if(Staples && PairStaples && (Doors||Holes) && (Invalid(SkipBelow) || Invalid(PairBelow) || SkipBelow>=PairBelow))
                    return "Проверьте зазоры между вырезами. Порог пропуска должен быть меньше порога парных скоб.";
                if (Background && (Invalid(BackgroundStep) || BackgroundStep < 10)) return "Проверьте шаг горизонтального фона.";
                if (Bends && (Invalid(BendStep) || BendStep < 10 || !(BendRise>=0 && BendRise<=2000) ||
                    string.IsNullOrWhiteSpace(BendMark))) return "Проверьте шаг, отметку и марку Г-стержней.";
                if (Invalid(Edge) || Edge > 1000) return "Проверьте отступ от грани.";
                if (Bars && (Invalid(Step) || Step < 10 || (Fields && (Invalid(Limit) || Limit < Step))))
                    return "Проверьте основной шаг и минимальную длину распределения.";
                if (Bars && (Doors || Holes) && (Rows < 1 || Rows > 20 || Invalid(Dense) || Dense < 10 ||
                    Dense > Step || Invalid(Extension))) return "Проверьте шаг учащения, число рядов и продление.";
                if (Bars && Continue && (Invalid(Lap) || Lap > 10000)) return "Проверьте длину нахлёстки.";
                if (Staples && (string.IsNullOrWhiteSpace(SideMark) || (Ends && Invalid(EndStep)) ||
                    ((Doors || Holes) && (string.IsNullOrWhiteSpace(CapMark) || Invalid(SideStep) || Invalid(CapStep)))))
                    return "Проверьте марки и шаги скоб.";
                bool Bad(double n)=>!(n>=0 && n<=2000);
                if(Bad(StartClear) || Bars && (Bad(EndClear) || Bad(TopExtra) || (!UseReleases && Fields && Bad(Overhang))) || Staples && (Doors||Holes) && (Bad(SideExtra) || Bad(CapExtra)))return "Проверьте дополнительные отступы и продления.";
                return null;
            }
        }

        internal sealed class Box
        {
            internal double L, R, B, T;
            internal Box(double l, double r, double b, double t) { L=l; R=r; B=b; T=t; }
            internal bool InsideX(double x) => x > L + 0.1 && x < R - 0.1;
            internal bool Overlaps(Box a) => Math.Min(R,a.R) > Math.Max(L,a.L)+0.1 && Math.Min(T,a.T) > Math.Max(B,a.B)+0.1;
        }

        internal sealed class Item
        {
            internal Kind Role;
            internal double X, Y, X2, Y2, Step, Length;
            internal int Direction, Count, RowsAcross;
            internal string Mark;
            internal double PairStroke;
            internal bool Paired => PairStroke>0;
            internal double? DisplayPosition;
            internal double? AnnotationPosition,FixedAlong=null,MeasuredAcross=null;
            internal bool AllowAnnotationShift=true;
            internal double Start => Vertical?Math.Min(Y,Y2):Math.Min(X,X2);
            private double Along => FixedAlong??(Start+DisplayOffset(true,true));
            private double Across => MeasuredAcross??((Vertical?X:Y)-TextOffset(true));
            internal double PointX => Vertical?Across:Along;
            internal double PointY => Vertical?Along:Across;

            // У «Дополнительной» параметр часто отсчитывается от конца линии.
            // Определяем знак из фактической точки после регенерации семейства.
            internal bool? OffsetIncreases(double coordinate,double parameter)
            {
                double fromMin=coordinate-Start;
                double direct=Math.Abs(fromMin-parameter);
                double reverse=Math.Abs(Span-fromMin-parameter);
                if(Math.Min(direct,reverse)>0.5 || Math.Abs(direct-reverse)<0.01)return null;
                return direct<reverse;
            }

            // Линия семейства и открытый кружок могут быть разделены длиной
            // графического стержня. Сохраняем заданный отступ именно у кружка.
            internal void LocateSideLine(double displayLength)
            {
                if(Paired || Role!=Kind.Side || displayLength<=0)return;
                X+=Direction*displayLength;
                X2=X;
            }
            // Отступ вдоль линии задаётся от первого конца, но направление
            // смещения на чертеже одно и то же для зеркальных образцов.
            internal bool CanShift => Span >= (Role==Kind.Cap ? 240 : 300);
            internal double DisplayOffset(bool stagger,bool increasing)
            {
                if(!stagger || !CanShift)return Span/2;
                if(DisplayPosition.HasValue)return increasing?DisplayPosition.Value:Span-DisplayPosition.Value;
                double value=PreferredDisplay();
                return increasing?value:Span-value;
            }
            internal double PreferredDisplay()
            {
                double part=Role==Kind.Field?-0.15:Role==Kind.Bend?0.17:
                    Role==Kind.Background?0.115:Role==Kind.Side?-Direction*0.17:
                    Role==Kind.Cap?Direction*0.18:0;
                double shift=Math.Sign(part)*Math.Min(Math.Abs(part)*Span,Math.Min(850,Span/2-95));
                return Span/2+shift;
            }

            internal double TextOffset(bool stagger)
            {
                if(!stagger || Length<500)return Length/2;
                return AnnotationPosition??PreferredText();
            }
            internal double PreferredText()
            {
                // У фона ось от правого края влево, у прямых от верха вниз.
                return Length/2+(Role==Kind.Background?-1:1)*Math.Min(0.12*Length,650);
            }
            internal bool Vertical => Math.Abs(X-X2)<0.1;
            internal double Span => Math.Abs(X-X2)+Math.Abs(Y-Y2);
            internal bool Matches(double x, double y, double u, double v) =>
                (Near(X,x) && Near(Y,y) && Near(X2,u) && Near(Y2,v)) ||
                (Near(X,u) && Near(Y,v) && Near(X2,x) && Near(Y2,y));
            private static bool Near(double a,double b) => Math.Abs(a-b)<0.5;
        }

        // В координатах разреза: горизонтальная линия распределения сдвигает
        // обозначение по X, вертикальная — по Y. Для пересекающихся направлений
        // учитываем обе координаты точки, к которой присоединяется марка.
        internal static void ArrangeSymbols(List<Item> items,int scale)
        {
            double gap=Math.Max(400,4.0*scale);
            var ordered=items.OrderBy(i=>i.Span).ThenBy(i=>i.Role).ThenBy(i=>i.Y).ThenBy(i=>i.X).ToList();
            foreach(var i in ordered)
            {
                i.DisplayPosition=null;
                i.AnnotationPosition=null;
            }
            var placed=new List<Item>();
            foreach(var i in ordered.Where(j=>j.Role==Kind.Bar || !j.CanShift || j.FixedAlong.HasValue))
                placed.Add(i);
            var movable=ordered.Where(j=>j.Role!=Kind.Bar && j.CanShift && !j.FixedAlong.HasValue).ToList();
            foreach(var i in movable)
            {
                Choose(i,false);
                placed.Add(i);
            }
            // Второй проход учитывает и те распределения, которые были длиннее
            // и потому размещались позже. В узком простенке меняем также точку выноски.
            foreach(var i in ordered.Where(j=>j.Role!=Kind.Bar))
            {
                if(i.CanShift && !i.FixedAlong.HasValue)Choose(i,false);
                if(i.Length>=500 && i.AllowAnnotationShift && !i.MeasuredAcross.HasValue)Choose(i,true);
            }

            void Choose(Item i,bool annotation)
            {
                bool y=i.Vertical!=annotation;
                double length=annotation?i.Length:i.Span;
                double preferred=annotation?i.PreferredText():i.PreferredDisplay();
                double margin=annotation?Math.Max(100,length*0.2):95;
                double lo=margin,hi=length-margin;
                if(!annotation && i.Role==Kind.Cap && !i.Paired)
                {
                    double move=Math.Min(gap/2,length/2-margin);
                    // Если вторая скоба уже смещена к краю, используем оставшееся
                    // место в своей половине, сохраняя расстояние между скобами.
                    if(i.DisplayPosition.HasValue)
                    {
                        var mate=placed.Where(o=>o.Role==Kind.Cap && !o.Paired && o.Direction==-i.Direction &&
                                Math.Abs(o.Start-i.Start)<0.1 && Math.Abs(o.Span-length)<0.1 &&
                                (i.Y-o.Y)*i.Direction>0)
                            .OrderBy(o=>Math.Abs(o.Y-i.Y)).FirstOrDefault();
                        if(mate!=null)
                        {
                            double available=Math.Min(gap,length-2*margin);
                            double used=(length/2+i.Start-mate.PointX)*i.Direction;
                            move=Math.Min(move,Math.Max(0.05*length,available-used));
                        }
                    }
                    if(i.Direction>0)lo=length/2+move;
                    else hi=length/2-move;
                }
                double start=annotation?(y?i.Y:i.X):i.Start;
                double across=y?i.PointX:i.PointY;
                double best=double.MaxValue,chosen=preferred;
                var obstacles=new List<(double Position,double Weight)>();
                foreach(var other in placed)
                {
                    if(other==i)continue;
                    double pos=y?other.PointY:other.PointX;
                    double d=Math.Abs(across-(y?other.PointX:other.PointY));
                    bool parallel=other.Vertical==y;
                    if(other.Role==Kind.Bar)
                    {
                        if(parallel)continue;
                        parallel=true;
                        d=Math.Max(0,d-other.Span/2);
                    }
                    // Слабее учитываем дальние параллельные линии. У близких
                    // перпендикулярных точек оставляем зазор по обеим осям.
                    bool crossing=(i.Role==Kind.Field && other.Role==Kind.Background ||
                        i.Role==Kind.Background && other.Role==Kind.Field);
                    if(!parallel && !crossing && d>gap*2)continue;
                    double offset=annotation?start-pos:pos-start;
                    if(offset<lo-gap || offset>hi+gap)continue;
                    double weight=other.Role==Kind.Bar?0.6:d<200?32:d<gap?12:crossing?5:d<gap*2?3:1;
                    obstacles.Add((offset,weight));
                }
                void Try(double value)
                {
                    value=Math.Max(lo,Math.Min(hi,value));
                    double cost=Math.Abs(preferred-value)/length;
                    foreach(var o in obstacles)
                    {
                        double distance=Math.Abs(value-o.Position);
                        if(distance>=gap)continue;
                        cost+=o.Weight*((gap-distance)/gap+Math.Max(0,200-distance)/50);
                        if(cost>=best)return;
                    }
                    if(cost<best){best=cost;chosen=value;}
                }
                Try(preferred);
                if(best>1e-8)
                {
                    Try(lo); Try(hi);
                    Try(annotation?i.TextOffset(true):i.DisplayOffset(true,true));
                    // Проверяем границы свободных интервалов без перебора каждого мм.
                    if(obstacles.Count<=48)
                    {
                        foreach(var o in obstacles)
                        {
                            Try(o.Position-gap);Try(o.Position+gap);
                            Try(o.Position-200);Try(o.Position+200);
                        }
                    }
                    else for(int n=1;n<40;n++)Try(lo+(hi-lo)*n/40);
                }
                if(annotation)i.AnnotationPosition=chosen;
                else i.DisplayPosition=chosen;
            }
        }

        // Проекция точечных выпусков на плоскость вертикального вида, без пересчёта шага.
        internal static List<(double X,int N)> Stations(Box wall, double width,
            IEnumerable<(double Along,double Depth)> points, Action<string> note)
        {
            var result=new List<(double X,int N)>();
            var row=new List<double>();
            int duplicates=0;
            foreach(var p in points.Where(p=>wall.InsideX(p.Along) && Math.Abs(p.Depth)<width/2)
                .OrderBy(p=>p.Along).ThenBy(p=>p.Depth))
            {
                if(result.Count==0 || p.Along-result.Last().X>=0.5)
                {
                    result.Add((p.Along,0));
                    row.Clear();
                }
                if(row.Any(d=>Math.Abs(d-p.Depth)<0.5)){duplicates++;continue;}
                row.Add(p.Depth);
                result[result.Count-1]=(result.Last().X,row.Count);
            }
            if(duplicates>0)note("Совпадающих точек плана пропущено: "+duplicates+".");
            if(result.Any(i=>i.N!=2))note("Есть позиции с числом выпусков по толщине, отличным от двух. Проверьте углы и примыкания.");
            return result;
        }

        // Разбиваем проекции вырезов по границам соседей. В каждой полосе
        // видны только ближайшие встречные грани, в том числе у трёх вырезов в ряд.
        private static void FrameCuts(Box wall,List<Box> holes,Settings s,Action<Item> add,Action<string> note)
        {
            bool Door(Box h)=>h.B<=wall.B+1;
            bool Enabled(Box h)=>Door(h)?s.Doors:s.Holes;
            int skipped=0;
            foreach(bool side in new[]{false,true})
            {
                double Start(Box h)=>side?h.B:h.L;
                double End(Box h)=>side?h.T:h.R;
                double Low(Box h)=>side?h.L:h.B;
                double High(Box h)=>side?h.R:h.T;
                double extra=side?s.SideExtra:s.CapExtra;
                double inset=side?s.Edge:s.StartClear;
                double step=side?s.SideStep:s.CapStep;
                var ranges=new List<(Box Owner,Box Mate,int Sign,double A,double B)>();
                void Record(Box owner,Box mate,int sign,double a,double b)
                {
                    if(!Enabled(owner) || (!side && sign<0 && Door(owner)))return;
                    if(mate!=null && s.PairStaples && !(Door(owner)&&Door(mate)))
                    {
                        double gap=sign>0?Low(mate)-High(owner):Low(owner)-High(mate);
                        if(gap<s.SkipBelow-0.001)
                        {
                            skipped++;
                            return;
                        }
                        if(gap<s.PairBelow-0.001 && Enabled(mate))
                        {
                            // Одно обозначение на две обращённые друг к другу грани.
                            // Линия на правом краю левого выреза либо под верхним вырезом.
                            if(sign!=(side?1:-1))return;
                        }
                        else mate=null;
                    }
                    else mate=null;
                    for(int k=ranges.Count-1;k>=0;k--)
                    {
                        var p=ranges[k];
                        if(p.Owner!=owner || p.Sign!=sign || p.Mate!=mate)continue;
                        if(Math.Abs(p.B-a)<0.001){ranges[k]=(owner,mate,sign,p.A,b);return;}
                        break;
                    }
                    ranges.Add((owner,mate,sign,a,b));
                }
                var edges=holes.SelectMany(h=>new[]{Start(h),End(h)}).Distinct().OrderBy(q=>q).ToArray();
                for(int k=1;k<edges.Length;k++)
                {
                    double a=edges[k-1],b=edges[k];
                    if(b-a<0.001)continue;
                    var row=holes.Where(h=>Start(h)<b && End(h)>a).OrderBy(Low).ToArray();
                    for(int n=0;n<row.Length;n++)
                    {
                        Record(row[n],n==0?null:row[n-1],-1,a,b);
                        Record(row[n],n+1==row.Length?null:row[n+1],1,a,b);
                    }
                }
                foreach(var r in ranges)
                {
                    bool pair=r.Mate!=null;
                    double boundary=r.Sign>0?High(r.Owner):Low(r.Owner);
                    if((r.Sign>0?High(wall)-boundary:boundary-Low(wall))<0.5)continue;
                    double axis=boundary+r.Sign*inset;
                    double stroke=0;
                    if(pair)
                    {
                        stroke=(side?Low(r.Mate)-boundary:boundary-High(r.Mate))-2*inset;
                        if(stroke<1){note("Парная скоба не помещается с заданными отступами.");continue;}
                    }
                    // Продлеваем только свободные концы, чтобы при частичном
                    // перекрытии проекций не заходить на соседнее распределение.
                    bool freeA=Math.Abs(r.A-Start(r.Owner))<0.001 && (!pair || Math.Abs(r.A-Start(r.Mate))<0.001);
                    bool freeB=Math.Abs(r.B-End(r.Owner))<0.001 && (!pair || Math.Abs(r.B-End(r.Mate))<0.001);
                    double a=Math.Max(Start(wall),r.A-(freeA?extra:0));
                    double b=Math.Min(End(wall),r.B+(freeB?extra:0));
                    if(axis<=Low(wall) || axis>=High(wall) ||
                        holes.Any(h=>Low(h)<axis-0.001 && High(h)>axis+0.001 && Start(h)<b && End(h)>a))
                    {note("Скоба пересекает край стены или другой вырез. Проверьте узел.");continue;}
                    string mark=side?s.SideMark:s.CapMark;
                    string pairedMark=side?s.PairSideMark:s.PairCapMark;
                    if(pair && !string.IsNullOrWhiteSpace(pairedMark))mark=pairedMark;
                    add(new Item{Role=side?Kind.Side:Kind.Cap,X=side?axis:a,X2=side?axis:b,
                        Y=side?a:axis,Y2=side?b:axis,Step=step,Direction=pair?-1:r.Sign,
                        Mark=mark,PairStroke=stroke});
                }
            }
            if(skipped>0)note($"Зазоры меньше {s.SkipBelow:0.##} мм оставлены без встречных скоб.");
        }

        internal static List<Item> Build(Box wall, List<Box> holes, List<Box> upper, Settings s, Action<string> note, List<(double X,int N)> releases=null)
        {
            string issue=s.Check();
            if(issue!=null) throw new InvalidOperationException(issue);
            var items=new List<Item>();
            double e=s.Edge;
            if(wall.R-wall.L<=2*e || wall.T-wall.B<=2*e) throw new InvalidOperationException("Отступ превышает габариты стены.");
            bool Door(Box h)=>h.B<=wall.B+1;
            bool Frame(Box h)=>Door(h)?s.Doors:s.Holes;
            void Add(Item item)
            {
                if(item.Span<1) return;
                if(item.Role!=Kind.Bar && item.Span+0.1<item.Step)
                { note("Участок короче шага распределения. Проверьте вручную."); return; }
                if(items.Any(p=>p.Role==item.Role && p.Matches(item.X,item.Y,item.X2,item.Y2)))return;
                if(items.Count>=3000) throw new InvalidOperationException("Более 3000 позиций для одной стены. Проверьте шаг.");
                items.Add(item);
            }
            void Side(double x,double b,double t,int direction,double step)
            {
                if(x<wall.L || x>wall.R || holes.Any(h=>h.InsideX(x) && h.B<t && h.T>b))
                { note("Боковая скоба не помещается у края или соседнего выреза."); return; }
                Add(new Item{Role=Kind.Side,X=x,X2=x,Y=b,Y2=t,Direction=direction,Step=step,Mark=s.SideMark});
            }
            if(s.Staples && s.Ends)
            {
                void End(double x,int direction)
                {
                    double b=wall.B;
                    foreach(var cut in holes.Where(h=>h.InsideX(x)).OrderBy(h=>h.B))
                    {
                        if(cut.B>b)Side(x,b,cut.B,direction,s.EndStep);
                        b=Math.Max(b,cut.T);
                    }
                    if(wall.T>b)Side(x,b,wall.T,direction,s.EndStep);
                }
                End(wall.L+e,1);
                End(wall.R-e,-1);
            }
            if(s.Staples && (s.Doors || s.Holes))FrameCuts(wall,holes,s,Add,note);
            var dense=new List<double>();
            foreach(var h in holes.Where(Frame))
            {
                if(s.Bars && !s.UseReleases)
                    for(int n=0;n<s.Rows;n++)
                        foreach(double x in new[]{h.L-e-n*s.Dense,h.R+e+n*s.Dense})
                            if(x>=wall.L+e-0.1 && x<=wall.R-e+0.1 && !holes.Any(a=>a.InsideX(x)))dense.Add(x);
                            else note("Учащение у края или соседнего выреза не помещается.");
                foreach(int sign in Door(h)?new[]{1}:new[]{1,-1})
                {
                    double z=sign==1?h.T:h.B;
                    for(int n=0;n<(s.Bars?s.Rows:1);n++)
                    {
                        double y=z+sign*(e+(n==0?0:n*s.Dense));
                        if(y>=wall.T || y<=wall.B){note("Недостаточно места по высоте для обрамления.");break;}
                        bool Hits(double a,double b)=>holes.Any(k=>k.B<y && k.T>y && k.L<b && k.R>a);
                        if(!s.Bars)continue;
                        double l=h.L-s.Extension,r=h.R+s.Extension;
                        if(l<wall.L || r>wall.R || Hits(l,r)){note("Продление горизонтального стержня не помещается. Проверьте узел.");continue;}
                        Add(new Item{Role=Kind.Bar,X=l,X2=r,Y=y,Y2=y,Step=s.Dense});
                    }
                }
            }
            if(s.Background)
            {
                // Вертикальная линия распределения справа. Ряды в соседних полосах
                // приходятся на одни и те же отметки с единым шагом от низа.
                var bands=new List<(double L,double R,double B,double T)>();
                double pitch=s.BackgroundStep;
                int n=(int)Math.Floor((wall.T-wall.B-2*e+0.01)/pitch);
                if(n>3000)throw new InvalidOperationException("Слишком много рядов горизонтального фона.");
                double firstY=(wall.B+wall.T-n*pitch)/2;
                for(int k=0;k<=n;k++)
                {
                    double y=firstY+k*pitch;
                    void Span(double l,double r)
                    {
                        if(r-l<1)return;
                        int index=bands.FindLastIndex(b=>Math.Abs(b.L-l)<0.1 && Math.Abs(b.R-r)<0.1 && Math.Abs(b.T+pitch-y)<0.1);
                        if(index<0)bands.Add((l,r,y,y));
                        else bands[index]=(l,r,bands[index].B,y);
                    }
                    double start=wall.L+e;
                    foreach(var h in holes.Where(h=>y>h.B-e+0.01 && y<h.T+e-0.01).OrderBy(h=>h.L))
                    {
                        Span(start,h.L-e);
                        start=Math.Max(start,h.R+e);
                    }
                    Span(start,wall.R-e);
                }
                foreach(var b in bands)
                    Add(new Item{Role=Kind.Background,X=b.R,X2=b.R,Y=b.B-pitch/2,Y2=b.T+pitch/2,
                        Step=pitch,Length=b.R-b.L,Direction=-1,Count=1+(int)Math.Round((b.T-b.B)/pitch)});
            }
            if(s.Bends)
            {
                double y=wall.T+s.BendRise;
                void Bend(double a,double b)
                {
                    if(b-a<=0.1)return;
                    Add(new Item{Role=Kind.Bend,X=b,X2=a,Y=y,Y2=y,Direction=1,Step=s.BendStep,Mark=s.BendMark});
                }
                double start=wall.L+e;
                foreach(var span in upper.OrderBy(u=>u.L))
                {
                    Bend(start,Math.Min(wall.R-e,span.L));
                    start=Math.Max(start,span.R);
                }
                Bend(start,wall.R-e);
            }
            if(!s.Bars)return items;
            if(!s.Continue && s.Bends)upper=new List<Box>();

            // Делим поле по проёмам и фактическим границам продолжения стены сверху.
            double Top(double x)
            {
                var up=s.Continue?upper.FirstOrDefault(a=>a.L<=x && a.R>=x):null;
                return up==null?wall.T+s.TopExtra:up.B+s.Lap;
            }
            IEnumerable<(double Bottom,double Top)> Runs(double x)
            {
                double from=wall.B;
                foreach(var h in holes.Where(a=>x>a.L-0.05 && x<a.R+0.05).OrderBy(a=>a.B))
                {
                    if(h.B-s.EndClear>from+1)yield return (from,h.B-s.EndClear);
                    from=Math.Max(from,h.T+s.StartClear);
                }
                if(from<wall.T-1)yield return (from,Top(x));
            }
            void Bar(double x,double step)
            {
                foreach(var v in Runs(x))
                    Add(new Item{Role=Kind.Bar,X=x,X2=x,Y=v.Bottom,Y2=v.Top,Step=step});
            }
            if(s.UseReleases)
            {
                if(releases==null || releases.Count==0)
                    throw new InvalidOperationException("В границах стены нет выпусков. Автоматический шаг не применён.");
                int large=releases.Zip(releases.Skip(1),(a,b)=>b.X-a.X).Count(x=>x>s.Step+0.5);
                for(int k=0;k<releases.Count;)
                {
                    var q=releases[k];
                    var runs=Runs(q.X).ToArray();
                    int end=k+1;
                    // Не округляем шаг, не сдвигаем остаток. Сводим в поле только
                    // парные точки одного шага с одинаковыми отметками по всей длине.
                    if(s.Fields && q.N==2)
                    {
                        while(end<releases.Count)
                        {
                            var next=releases[end];
                            if(next.N!=2 || Math.Abs(next.X-q.X-(end-k)*s.Step)>0.05 ||
                                holes.Concat(upper).Any(h=>h.L>q.X && h.L<=next.X || h.R>=q.X && h.R<next.X))break;
                            var other=Runs(next.X).ToArray();
                            if(other.Length!=runs.Length || other.Where((v,i)=>Math.Abs(v.Top-runs[i].Top)>0.05 ||
                                Math.Abs(v.Bottom-runs[i].Bottom)>0.05).Any())break;
                            end++;
                        }
                    }
                    if(end-k>=3 && (end-k)*s.Step>=s.Limit-0.05)
                    {
                        foreach(var v in runs)
                            Add(new Item{Role=Kind.Field,X=q.X+(end-k-0.5)*s.Step,X2=q.X-s.Step/2,Y=v.Top,Y2=v.Top,
                                Step=s.Step,Count=end-k,RowsAcross=q.N,Length=v.Top-v.Bottom});
                        k=end;
                    }
                    else
                    {
                        foreach(var v in runs)
                            Add(new Item{Role=Kind.Bar,X=q.X,X2=q.X,Y=v.Bottom,Y2=v.Top,Step=s.Step,Count=q.N});
                        k++;
                    }
                }
                note($"Выпусков {releases.Sum(x=>x.N)}, осей {releases.Count}. От левого края, мм: "+
                    string.Join(", ",releases.Take(30).Select(x=>(x.X-wall.L).ToString("0.##")))+(releases.Count>30?"…":"."));
                if(large>0)note($"Интервалов больше {s.Step} мм: {large}. Дополнительные вертикали не создавались.");
                if(holes.Any(Door))note("Проверьте участки над дверями без выпусков. Вертикали ставятся только по точкам.");
                return items;
            }
            var occupied=new List<double>();
            foreach(double x in dense.OrderBy(k=>k))
            {
                if(occupied.Any(a=>Math.Abs(a-x)<0.5)) continue;
                if(occupied.Any(a=>Math.Abs(a-x)<s.Dense-0.5)) {note("Зоны учащения пересеклись. Проверьте простенок.");continue;}
                Bar(x,s.Dense);occupied.Add(x);
            }
            var cuts=new SortedSet<double>{wall.L,wall.R};
            foreach(var h in holes.Concat(upper))
                foreach(var x in new[]{h.L,h.R})if(wall.InsideX(x))cuts.Add(x);
            var limits=cuts.ToArray();
            for(int i=1;i<limits.Length;i++)
            {
                double a=limits[i-1], b=limits[i], mid=(a+b)/2;
                double left=a+e,right=b-e;
                bool aboveHole=holes.Any(h=>h.InsideX(mid));
                var inside=occupied.Where(x=>x>=a && x<=b).ToList();
                // В узком простенке разбиваем только свободные интервалы между
                // уже поставленными рядами. Остаток у торца не превращаем в пару с шагом 20–30 мм.
                double first=inside.Where(x=>x<mid).DefaultIfEmpty(double.NaN).Max();
                double last=inside.Where(x=>x>=mid).DefaultIfEmpty(double.NaN).Min();
                if(!double.IsNaN(first))left=first+s.Step;
                if(!double.IsNaN(last))right=last-s.Step;
                var runs=Runs(mid).ToList();
                if(runs.Count==0)continue;
                double fieldLeft=left,fieldRight=right;
                if(aboveHole)
                {
                    bool AtEdge(double x)=>holes.Any(h=>Math.Abs(h.L-x)<0.1 || Math.Abs(h.R-x)<0.1);
                    fieldLeft=AtEdge(a)?Math.Max(wall.L,a-s.Overhang):a;
                    fieldRight=AtEdge(b)?Math.Min(wall.R,b+s.Overhang):b;
                }
                if(s.Fields && fieldRight-fieldLeft>=s.Limit && !occupied.Any(x=>x>=left && x<=right))
                {
                    foreach(var v in runs)
                        Add(new Item{Role=Kind.Field,X=fieldRight,X2=fieldLeft,Y=v.Top,Y2=v.Top,Length=v.Top-v.Bottom,Step=s.Step});
                    continue;
                }
                if(!double.IsNaN(first))left=first;
                if(!double.IsNaN(last))right=last;
                if(right<left-0.1)continue;
                if(right-left<s.Dense && inside.Count>0)continue;
                int count=(int)Math.Ceiling((right-left)/s.Step-1e-8);
                if(count>3000) throw new InvalidOperationException("Проверьте шаг прямых.");
                for(int j=0;j<=count;j++)
                {
                    double x=count==0?(left+right)/2:left+(right-left)*j/count;
                    if(!occupied.Any(q=>Math.Abs(q-x)<0.5))Bar(x,s.Step);
                }
            }
            return items;
        }
    }
}
