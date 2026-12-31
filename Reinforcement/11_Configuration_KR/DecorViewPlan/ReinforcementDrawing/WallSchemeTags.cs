using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Item=Reinforcement.WallScheme.Item;
using Kind=Reinforcement.WallScheme.Kind;
using Box=Reinforcement.WallScheme.Box;

namespace Reinforcement
{
    // Координаты поиска свободного места в миллиметрах на листе.
    internal static class WallSchemeTags
    {
        internal static HashSet<ElementId> Tagged(Document doc, View view) =>
            new HashSet<ElementId>(new FilteredElementCollector(doc,view.Id).OfClass(typeof(IndependentTag))
                .Cast<IndependentTag>().Where(t=>!t.IsOrphaned).SelectMany(t=>t.GetTaggedLocalElementIds()));

        private static string TypeName(FamilyInstance f,Kind k)
        {
            bool metres=f.LookupParameter("• В погонных метрах")?.AsInteger()==1;
            bool multiple=f.LookupParameter("◦ Количество сборок")?.AsInteger()>1;
            string count=multiple?"n*Кол-во":"Кол-во";
            if(metres)return "1.6.ПозицияДиаметр_п.м_Шаг_"+count;
            if(k==Kind.Bar)return "2.4.ПозицияПрямой_Кол-во";
            if(k==Kind.Field || k==Kind.Background)return "2.2.ПозицияПрямой_Шаг_"+count;
            return "3.2.ПозицияГнутый_Шаг_"+count;
        }

        internal struct Stroke
        {
            internal double X,Y,U,V;
            internal Stroke(double x,double y,double u,double v){X=x;Y=y;U=u;V=v;}
            private double Cross(double x,double y)=>(U-X)*(y-Y)-(V-Y)*(x-X);
            internal bool Hits(Stroke s)
            {
                if(Math.Max(X,U)<Math.Min(s.X,s.U) || Math.Max(s.X,s.U)<Math.Min(X,U) ||
                    Math.Max(Y,V)<Math.Min(s.Y,s.V) || Math.Max(s.Y,s.V)<Math.Min(Y,V))return false;
                return Cross(s.X,s.Y)*Cross(s.U,s.V)<=0 && s.Cross(X,Y)*s.Cross(U,V)<=0;
            }
            internal bool Hits(Box b) =>
                (X>=b.L && X<=b.R && Y>=b.B && Y<=b.T) ||
                Hits(new Stroke(b.L,b.B,b.R,b.B)) || Hits(new Stroke(b.L,b.T,b.R,b.T)) ||
                Hits(new Stroke(b.L,b.B,b.L,b.T)) || Hits(new Stroke(b.R,b.B,b.R,b.T));
        }

        internal static string Place(Document doc,View view,List<(FamilyInstance F,Item Bar)> targets)
        {
            var types=new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(t=>t.FamilyName=="ЕС_А_Выноска_Диаметр_2,5мм").ToDictionary(t=>t.Name);
            double scale=view.Scale,unit=304.8/scale;
            var right=view.RightDirection;
            var up=view.UpDirection;
            double X(XYZ p)=>p.DotProduct(right)*unit;
            double Y(XYZ p)=>p.Z*unit;
            Box Outline(BoundingBoxXYZ bb)
            {
                var a=bb.Transform.OfPoint(bb.Min);var b=bb.Transform.OfPoint(bb.Max);
                return new Box(Math.Min(X(a),X(b))-0.8,Math.Max(X(a),X(b))+0.8,
                    Math.Min(Y(a),Y(b))-0.8,Math.Max(Y(a),Y(b))+0.8);
            }
            var blocks=new List<Box>();
            var leaders=new List<Stroke>();
            var graphics=new List<Stroke>();
            foreach(var target in targets)
            {
                var i=target.Bar;
                if(i.Role==Kind.Bar)graphics.Add(new Stroke(i.X/scale,i.Y/scale,i.X2/scale,i.Y2/scale));
            }
            var filter=new ElementMulticlassFilter(new List<Type>{typeof(IndependentTag),typeof(TextNote),typeof(Dimension)});
            foreach(var f in new FilteredElementCollector(doc,view.Id).WherePasses(filter))
            {
                var b=f.get_BoundingBox(view);
                if(b!=null)blocks.Add(Outline(b));
                if(f is IndependentTag existing)
                {
                    double cx=X(existing.TagHeadPosition),cy=Y(existing.TagHeadPosition);
                    blocks.Add(new Box(cx-11,cx+11,cy-5,cy+5));
                }
            }
            // Не перемежаем создание марок с чтением геометрии Revit. Определяем
            // точки и отбрасываем занятые места до первого IndependentTag.Create.
            var specs=new List<(FamilyInstance F,Item Bar,XYZ End,XYZ Origin,Line Axis,Box Rect)>();
            var symbols=new Dictionary<ElementId,FamilySymbol>();
            var missing=new HashSet<string>();
            foreach(var target in targets.Take(400))
            {
                var i=target.Bar;
                var f=target.F;
                string name=TypeName(f,i.Role);
                if(!types.TryGetValue(name,out var type)){missing.Add(name);continue;}

                var end=WallStraightPlacement.Axis(f).Evaluate(0.5,true);
                if(i.Length>0)end+=f.GetTransform().BasisY*(i.Length/609.6);
                if(i.Role!=Kind.Bar)
                {
                    var pts=f.GetSubComponentIds().Select(doc.GetElement).OfType<FamilyInstance>()
                        .Where(c=>c.Symbol.FamilyName=="Точка" && c.Location is LocationPoint)
                        .Select(c=>((LocationPoint)c.Location).Point).OrderBy(p=>p.DistanceTo(end)).ToList();
                    if(pts.Count>0)end=pts[0];
                }
                if(symbols.ContainsKey(f.Id))continue;
                symbols.Add(f.Id,type);
                var axis=WallStraightPlacement.Axis(f);
                double x=X(end),y=Y(end);
                specs.Add((f,i,end,end,axis,new Box(x,x,y,y)));
                if(i.Role==Kind.Background)graphics.Add(new Stroke(i.X/scale,y,(i.X-i.Length)/scale,y));
                if(i.Role==Kind.Field)graphics.Add(new Stroke(x,i.Y/scale,x,(i.Y-i.Length)/scale));
                if(i.Role!=Kind.Bar)graphics.Add(i.Vertical
                    ?new Stroke(x,i.Y/scale,x,i.Y2/scale)
                    :new Stroke(i.X/scale,y,i.X2/scale,y));
            }

            int fixedCount=blocks.Count;
            Dictionary<ElementId,(XYZ Head,XYZ End,XYZ Elbow,FamilyInstance F)> Layout()
            {
                var best=new Dictionary<ElementId,(XYZ Head,XYZ End,XYZ Elbow,FamilyInstance F)>();
                for(int pass=0;pass<(specs.Count<=60?8:2);pass++)
                {
                    var trial=new Dictionary<ElementId,(XYZ Head,XYZ End,XYZ Elbow,FamilyInstance F)>();
                    blocks.RemoveRange(fixedCount,blocks.Count-fixedCount);
                    leaders.Clear();
                    int priority(Kind k)=>k==Kind.Bend?0:k==Kind.Field?1:k==Kind.Background?2:k==Kind.Bar?4:3;
                    foreach(var m in specs.OrderBy(m=>pass<4?priority(m.Bar.Role):m.Bar.Role==Kind.Bar?1:0)
                        .ThenBy(m=>pass%4==0?X(m.End):pass%4==1?-X(m.End):pass%4==2?Y(m.End):-Y(m.End)))
                    {
                        var tag=m.F.Id;
                        bool TryPlace()
                        {
                            var rect=m.Rect;
                            var origin=m.Origin;

                            // У двухстрочных выносок ЕС графика может выступать за
                            // габарит без выноски. Резервируем полку и обе строки.
                            double half=m.Bar.Role==Kind.Bar?6.5:11.8;
                            rect.L=Math.Min(rect.L,X(origin)-half);rect.R=Math.Max(rect.R,X(origin)+half);
                            rect.B=Math.Min(rect.B,Y(origin)-5.1);rect.T=Math.Max(rect.T,Y(origin)+5.1);
                            XYZ Pt(double x,double y)=>origin+right*((x-X(origin))/unit)+up*((y-Y(origin))/unit);
                            foreach(double delta in new[]{0.0,0.25,-0.25,0.4,-0.4})
                            {
                                if(delta!=0 && m.Bar.Role!=Kind.Bar)break;
                                var anchor=delta==0?m.End:m.Axis.Evaluate(0.5+delta,true);
                                double x=X(anchor),y=Y(anchor);
                                foreach(double distance in new[]{4.0,6,8,10,13,16,20,24,30,38,46,55,66})
                                foreach(int side in new[]{1,-1})
                                foreach(double slope in new[]{0.7,-0.7,1.5,-1.5,0.35,-0.35,1.0,-1.0,0.0,2.4,-2.4,4.0,-4.0})
                                {
                                    double u=x+side*distance,v=y+slope*distance;
                                    if(Math.Abs(v-y)>54)continue;
                                    double dx=u-(side==1?rect.L:rect.R)+side*0.4,dy=v-Y(origin);
                                    var head=new Box(rect.L+dx,rect.R+dx,rect.B+dy,rect.T+dy);
                                    var line=new Stroke(x,y,u,v);
                                    if(blocks.Any(b=>head.Overlaps(b)||line.Hits(b)) ||
                                       leaders.Any(a=>a.Hits(head)||a.Hits(line)) || graphics.Any(a=>a.Hits(head)))continue;
                                    trial.Add(tag,(Pt(X(origin)+dx,v),anchor,slope!=0?Pt(u,v):null,m.F));
                                    blocks.Add(head);leaders.Add(line);
                                    return true;
                                }
                            }
                            return false;
                        }
                        TryPlace();
                    }
                    if(trial.Count>best.Count)best=trial;
                    if(best.Count==specs.Count)break;
                }
                return best;
            }

            var provisional=Layout();
            var tags=new Dictionary<ElementId,IndependentTag>();
            var original=specs;
            foreach(var symbol in symbols.Values.Distinct())
                if(!symbol.IsActive)symbol.Activate();
            var viewId=view.Id;
            foreach(var m in original)
            {
                var id=m.F.Id;
                if(!provisional.ContainsKey(id))continue;
                tags.Add(id,IndependentTag.Create(doc,symbols[id].Id,viewId,new Reference(m.F),
                    false,TagOrientation.Horizontal,m.End));
            }
            // Сверяем габарит каждой реальной марки без выноски, затем переставляем
            // только эти марки. В ходе перебора новых объектов в Revit не создаём.
            specs=new List<(FamilyInstance F,Item Bar,XYZ End,XYZ Origin,Line Axis,Box Rect)>();
            if(tags.Count>0)doc.Regenerate();
            foreach(var m in original)
            {
                if(!tags.TryGetValue(m.F.Id,out var tag))continue;
                var bb=tag.get_BoundingBox(view);
                if(bb==null || string.IsNullOrWhiteSpace(tag.TagText) || tag.TagText.Contains("?"))continue;
                specs.Add((m.F,m.Bar,m.End,tag.TagHeadPosition,m.Axis,Outline(bb)));
            }
            var accepted=Layout();
            var skipped=new List<long>();
            var unused=new List<ElementId>();
            foreach(var m in original)
            {
                if(!accepted.TryGetValue(m.F.Id,out var pos))
                {
                    skipped.Add(m.F.Id.Value);
                    if(tags.TryGetValue(m.F.Id,out var failed))unused.Add(failed.Id);
                    continue;
                }
                var tag=tags[m.F.Id];
                var reference=new Reference(pos.F);
                tag.TagHeadPosition=pos.Head;
                tag.HasLeader=true;
                tag.LeaderEndCondition=LeaderEndCondition.Free;
                tag.SetLeaderEnd(reference,pos.End);
                if(pos.Elbow!=null)tag.SetLeaderElbow(reference,pos.Elbow);
            }
            if(unused.Count>0)doc.Delete(unused);
            var result=$"Марок создано {accepted.Count} из {targets.Count}.";
            if(skipped.Count>0)result+=" Нет свободного места или текста, ID элементов: "+string.Join(", ",skipped)+".";
            if(missing.Count>0)result+=" Не загружены типы: "+string.Join(", ",missing)+".";
            if(targets.Count>400)result+=" Предел 400 за запуск. Повторите для оставшихся позиций.";
            return result;
        }
    }
}
