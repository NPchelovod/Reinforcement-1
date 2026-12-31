using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Reinforcement
{
    internal enum DjRefinement { None, Pylons, AllEnds }

    internal static class DjSpatialMesh
    {
        // Исключаем захват узлов за торцом. Если сечение не разрешается
        // хотя бы двумя узлами, сохраняем исходную полосу на этой опоре.
        internal static SlabSupportSet Contact(SlabFeMesh mesh,List<DjAxis> layout,DjOptions opt,out int[] owners)
        {
            var sp=DjSupportModel.Build(mesh,layout,opt,false,out owners);
            if(sp==null)return null;
            var inside=new bool[owners.Length];
            var counts=new int[layout.Count];
            for(int i=0;i<owners.Length;i++)
            {
                int k=owners[i];
                if(k<0)continue;
                var a=layout[k];
                var p=new SlabPoint(mesh.Nodes[i].X,mesh.Nodes[i].Y);
                if(a.Column || (Math.Abs(a.Along(p))<=a.Length*.5+.01 && Math.Abs(a.Across(p))<=a.Width*.5+.01))
                {
                    inside[i]=true;
                    counts[k]++;
                }
            }
            for(int i=0;i<owners.Length;i++)
            {
                if(owners[i]<0 || inside[i] || counts[owners[i]]<2)continue;
                owners[i]=-1;
                sp.Hinged[i]=false;
                sp.HingedNodeCount--;
            }
            return sp;
        }

        // Согласованное деление Q4 у торцов. Отмечаем только вершины одной чётности.
        // Общие рёбра делятся с обеих сторон, без висячих узлов. Один отмеченный
        // угол даёт три четырёхугольника, два противоположных — четыре.
        internal static SlabFeMesh Refine(SlabFeMesh src,List<DjAxis> layout,DjRefinement mode)
        {
            int count=src.Nodes.Count;
            double h=src.CharacteristicSizeMm;
            if(mode==DjRefinement.None || count>=22000 || h<100 || src.Nodes.Any(n=>n.I<0 || n.J<0))return src;
            var ends=layout.Where(a=>!a.Column && (mode==DjRefinement.AllEnds || a.Pylon)).SelectMany(a=>new[]{a.At(-a.Length/2),a.At(a.Length/2)}).ToArray();
            var marked=new bool[count];
            var near=new List<(int id,double d)>();
            foreach(var n in src.Nodes)
            {
                if(((n.I+n.J)&1)!=0)continue;
                double best=double.MaxValue;
                foreach(var p in ends)
                {
                    double dx=n.X-p.X,dy=n.Y-p.Y;
                    best=Math.Min(best,dx*dx+dy*dy);
                }
                if(best<=h*h*1.44)near.Add((n.Index,best));
            }
            // Не более четырёх середин рёбер и четырёх внутренних узлов на вершину.
            foreach(var a in near.OrderBy(p=>p.d).Take(Math.Min(count/32,(22000-count)/8)))marked[a.id]=true;
            var grid=new SlabFeMesh{MinX=src.MinX,MinY=src.MinY,MaxX=src.MaxX,MaxY=src.MaxY,
                TopZmm=src.TopZmm,DxMm=src.DxMm,DyMm=src.DyMm,SmallOpenings=src.SmallOpenings,OpeningInfo=src.OpeningInfo};
            var mid=new Dictionary<(int,int),int>();
            int Insert(double x,double y)
            {
                int id=grid.Nodes.Count;
                grid.Nodes.Add(new SlabFeNode{Index=id,X=x,Y=y,Moved=true});
                return id;
            }
            int Half(int i,int j)
            {
                var key=i<j?(i,j):(j,i);
                if(!mid.TryGetValue(key,out int id))
                {
                    var a=src.Nodes[i];var b=src.Nodes[j];
                    mid[key]=id=Insert((a.X+b.X)*.5,(a.Y+b.Y)*.5);
                }
                return id;
            }
            bool Good(int[] ids)
            {
                for(int i=0;i<4;i++)
                {
                    var a=grid.Nodes[ids[i]];var b=grid.Nodes[ids[(i+1)%4]];var c=grid.Nodes[ids[(i+3)%4]];
                    double x=b.X-a.X,y=b.Y-a.Y,u=c.X-a.X,v=c.Y-a.Y;
                    if(x*v-y*u<Math.Max(.018*src.DxMm*src.DyMm,.10*(x*x+y*y+u*u+v*v)))return false;
                }
                return true;
            }
            // Отказываемся от всего узла деления при плохом якобиане в любой из его ячеек.
            for(int pass=0;pass<6;pass++)
            {
                if(!marked.Any(x=>x))return src;
                grid.Nodes.Clear(); grid.Nodes.AddRange(src.Nodes);
                grid.Elements.Clear(); mid.Clear();
                bool retry=false;
                foreach(var e in src.Elements)
                {
                    var v=e.Nodes;
                    int k=Array.FindIndex(v,i=>marked[i]);
                    if(k<0){grid.Elements.Add(new SlabFeQuad{Index=grid.Elements.Count,Nodes=v});continue;}
                    int a=v[k],b=v[(k+1)%4],c=v[(k+2)%4],d=v[(k+3)%4];
                    int ab=Half(a,b),da=Half(d,a);
                    var p=src.Nodes[a]; var q=src.Nodes[b]; var r=src.Nodes[c]; var s=src.Nodes[d];
                    bool four=marked[c];
                    double t=four ? .5 : .4, u=1-t;
                    int g=Insert(u*u*p.X+t*u*(q.X+s.X)+t*t*r.X,u*u*p.Y+t*u*(q.Y+s.Y)+t*t*r.Y);
                    void Add(int i0,int i1,int i2,int i3,int corner)
                    {
                        int[] cell=new int[4];
                        int start=(k+corner)&3;
                        cell[start]=i0;cell[(start+1)&3]=i1;cell[(start+2)&3]=i2;cell[(start+3)&3]=i3;
                        if(!Good(cell)){marked[a]=marked[c]=false;retry=true;}
                        grid.Elements.Add(new SlabFeQuad{Index=grid.Elements.Count,Nodes=cell});
                    }
                    Add(a,ab,g,da,0);
                    if(four)
                    {
                        int bc=Half(b,c),cd=Half(c,d);
                        Add(b,bc,g,ab,1); Add(c,cd,g,bc,2); Add(d,da,g,cd,3);
                    }
                    else
                    {
                        Add(b,c,g,ab,1);Add(d,da,g,c,3);
                    }
                }
                if(retry)continue;
                double area=src.Elements.Sum(e=>src.Area(e.Index));
                if(Math.Abs(grid.Elements.Sum(e=>grid.Area(e.Index))-area)>1e-8*area ||
                   !SlabSupportBuilder.IsConnected(grid))return src;
                grid.OpeningInfo+=$"\nСгущение у торцов · КЭ {src.Elements.Count} → {grid.Elements.Count}.";
                return grid;
            }
            return src;
        }
    }

    // Н, мм. Угловые неизвестные умножены на 1000. Z направлена вверх, w вниз.
    // В каждом уровне U, V, кручение диска, затем по опорам w, dU/dz и dV/dz.
    internal sealed class DjSpaceInput
    {
        public int Floors, Level, BottomWidth, Direction;
        public DjRigidity Rigidity=new DjRigidity();
        public double H, E, Pressure, Offset;
        public bool MemberWeight;
        // Высоты от низа. Без списка все ярусы имеют высоту H.
        public double[] HeightsMm;
        // Только в режиме дома. Масштаб относится ко всей нагрузке плиты включая её вес.
        internal double[] PlateScale;
        internal double[][] PylonWidths;
        internal double Scale(int z)=>PlateScale==null?1:PlateScale[z-1];
        internal double Width(DjAxis a,int i,int z)=>PylonWidths!=null && PylonWidths[z-1][i]>0
            ? PylonWidths[z-1][i] : z==1 && a.Pylon && BottomWidth==300 ? Math.Max(300,a.Width) : a.Width;
        public double CenterRatio=.5, ForceKn;
        public bool JoinWalls, WindOnly, FlexibleJoint;
        internal sealed class WindDirection
        {
            public double Force, Center, Eccentricity;
        }
        internal WindDirection[] Sweep;
        internal DjSpaceInput ForDirection(int i, WindDirection w)
        {
            if(w==null || !(w.Force>0))throw new ArgumentException("Задайте силы для обоих направлений.");
            var c=(DjSpaceInput)MemberwiseClone();
            c.Sweep=null;
            c.Direction=i; c.ForceKn=w.Force; c.Pressure=0;
            c.CenterRatio=w.Center; c.Offset=w.Eccentricity;
            return c;
        }
        public DjRefinement Refinement;
        internal double TotalHeight => (HeightsMm==null?Floors*H:HeightsMm.Sum())/1000;
        internal double Height(int z) => HeightsMm==null ? H : HeightsMm[z-1];
        internal bool HasWind => Pressure>0 || ForceKn>0;
        internal static double[] ParseHeights(string text,int count)
        {
            if(string.IsNullOrWhiteSpace(text)) return null;
            var values=new List<double>();
            foreach(string entry in text.Split(new[]{' ',';',',','\t'},StringSplitOptions.RemoveEmptyEntries))
            {
                var pair=entry.Replace('×','*').Replace('х','*').Replace('x','*').Split('*');
                int repeats=1;
                if(pair.Length>2 || pair.Length==2 && !int.TryParse(pair[0],out repeats) ||
                   repeats<1 || repeats>count-values.Count || !int.TryParse(pair.Last(),out int height) ||
                   height<500 || height>15000)
                    throw new ArgumentException("Высоты ярусов в мм от 500 до 15000. Пример для 4 этажей — 3200 2*3000 2050.");
                for(int i=0;i<repeats;i++) values.Add(height);
            }
            if(values.Count!=count) throw new ArgumentException($"Введено высот {values.Count}, требуется {count}. Порядок снизу вверх.");
            return values.ToArray();
        }
        internal static double ParseCenter(string text,double heightM)
        {
            string s=(text??"").Trim().Replace(',','.');
            bool percent=s.EndsWith("%",StringComparison.Ordinal);
            if(percent)s=s.Substring(0,s.Length-1).Trim();
            if(!double.TryParse(s,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double value))
                throw new ArgumentException("Задайте центр ветра от основания в метрах или процентах высоты, например 59%.");
            double ratio=value/(percent?100:heightM);
            if(!(ratio>=1.0/3 && ratio<=2.0/3))
                throw new ArgumentException($"Центр ветра для линейного профиля от {heightM/3:0.###} до {2*heightM/3:0.###} м. 50% — равномерный ветер.");
            return ratio;
        }
        public string Case => !HasWind ? "Вертикальные нагрузки" :
            (WindOnly?"Только ветер ":"Вертикаль и ветер ") + $"{new[]{"+X","−X","+Y","−Y"}[Direction]} " +
            (ForceKn>0 ? $"{ForceKn:0.###} кН" : $"{Pressure:0.###} кПа в среднем")+
            $", центр {TotalHeight*CenterRatio:0.###} м от низа, e {Offset:0.####} м";
    }

    internal sealed class DjSpace
    {
        private const double S=1000;
        private readonly DjSpaceInput o;
        private readonly List<DjAxis> layout;
        private readonly SlabFeMesh mesh;
        private readonly int[] owners;
        private readonly CancellationToken stop;
        private readonly int m;
        private readonly double cx,cy;
        private double[][] displacement, axial;
        private double vertical, lateral, overturn, torque, balance;
        private readonly int noContact;
        internal int Indirect => noContact-Isolated;
        internal int Isolated => Detached.Length;
        internal readonly int[] Detached;
        private readonly int[] attached;
        internal double[][] Levels => displacement;
        internal double[][] Forces => axial;
        internal double Balance => balance;
        internal double Vertical => vertical;
        internal double Lateral => lateral;
        internal double Overturn => overturn;
        internal double Torque => torque;
        internal double[] WindNodesN {get; private set;}
        internal DjSpace(SlabFeMesh grid,List<DjAxis> axes,int[] contact,DjSpaceInput options,CancellationToken cancellation)
        {
            o=options; mesh=grid; layout=axes; owners=contact; stop=cancellation;
            m=3+3*layout.Count;
            if (o.Floors<1 || o.Floors>150 || o.Level<1 || o.Level>o.Floors ||
                !(o.H>=500 && o.H<=15000 && o.E>=100 && o.E<=100000 && o.Pressure>=0 && o.Pressure<=20 &&
                Math.Abs(o.Offset)<=200) || o.Direction<0 || o.Direction>3)
                throw new ArgumentException("Проверьте этаж, высоту, модуль и параметры ветра.");
            if(o.HeightsMm!=null && (o.HeightsMm.Length!=o.Floors || o.HeightsMm.Any(h=>!(h>=500 && h<=15000))))
                throw new ArgumentException("Проверьте высоты ярусов и число этажей.");
            if(!(o.ForceKn>=0 && o.ForceKn<=1e6 && o.CenterRatio>=1.0/3 && o.CenterRatio<=2.0/3)
                || o.Pressure>0 && o.ForceKn>0)
                throw new ArgumentException("Задайте одну нагрузку. Центр линейного профиля должен лежать от 1/3 до 2/3 высоты.");
            if (axes.Count==0 || contact==null || contact.Length!=grid.Nodes.Count || contact.Any(i=>i< -1 || i>=axes.Count))
                throw new ArgumentException("Проверьте привязку опор к плите.");
            if (m>510 || (long)m*m*o.Floors>21000000 || mesh.Nodes.Count>22000)
                throw new InvalidOperationException("Превышен объём опытной 3D-схемы. Укрупните сетку или выделите секцию.");
            var linked=new HashSet<int>(contact);
            attached=Enumerable.Range(0,axes.Count).Where(linked.Contains).ToArray();
            if (attached.Length==0) throw new InvalidOperationException("На плите нет узлов опирания.");
            noContact=axes.Count-attached.Length;
            if(o.JoinWalls) FindJoints();
            // Граф тех же упругих стыков, что вошли в матрицу дома.
            // Отличаем участки у шахт с передачей сдвига от потерянных опор.
            var reached=new HashSet<int>(attached);
            bool changed;
            do
            {
                changed=false;
                foreach(var j in joints)
                {
                    if(reached.Contains(j.A))changed|=reached.Add(j.B);
                    if(reached.Contains(j.B))changed|=reached.Add(j.A);
                }
            }while(changed);
            Detached=Enumerable.Range(0,axes.Count).Where(i=>!reached.Contains(i)).ToArray();
            if(Enumerable.Range(0,axes.Count).Any(i=>!linked.Contains(i) && (axes[i].Pylon||axes[i].Column)))
                throw new InvalidOperationException("Сетка не захватила один из пилонов или колонну.");
            cx=(mesh.MinX+mesh.MaxX)/2; cy=(mesh.MinY+mesh.MaxY)/2;
        }

        // Совместная работа вертикальных стен через сдвиг по линии сопряжения.
        // Это оценка связи только в уровнях плит, без моделирования проёмов стен.
        private sealed class Joint
        {
            internal Term[] Gap;
            internal int A,B;
            internal SlabPoint Point;
            internal double StiffnessPerMm;
        }
        private readonly List<Joint> joints=new List<Joint>();
        internal int JointCount => joints.Count;

        private void FindJoints()
        {
            for(int i=0;i<layout.Count;i++) for(int j=i+1;j<layout.Count;j++)
            {
                var a=layout[i]; var b=layout[j];
                if(a.Pylon || b.Pylon || a.Column || b.Column) continue;
                double det=a.U*b.V-a.V*b.U;
                SlabPoint p;
                if(Math.Abs(det)<1e-6)
                {
                    // Только стык в торец, исключаем параллельные соседние стены и дубликаты.
                    double u=a.Along(b.Center);
                    if(Math.Abs(a.Across(b.Center))>1 || Math.Abs(Math.Abs(u)-(a.Length+b.Length)/2)>1)continue;
                    p=a.At(Math.Sign(u)*a.Length/2);
                }
                else
                {
                    p=a.At(b.Across(a.Center)/det);
                    // Пересечение осей либо торец, доведённый до грани другой стены.
                    double da=Math.Abs(a.Along(p))-a.Length/2, db=Math.Abs(b.Along(p))-b.Length/2;
                    if((da>1 && db>1) || da>b.Width/2+1 || db>a.Width/2+1)continue;
                }
                int k=3+3*i,l=3+3*j;
                double shear=o.E*o.Rigidity.VerticalFactor/2.4;
                double runA=Math.Max(Math.Abs(a.Along(p)),a.Width/2);
                double runB=Math.Max(Math.Abs(b.Along(p)),b.Width/2);
                // Податливости двух участков от центров стен до стыка складываются.
                joints.Add(new Joint{A=i,B=j,Point=p,StiffnessPerMm=(5.0/6)*shear/(runA/a.Width+runB/b.Width),
                    Gap=new[]{new Term(k,1),new Term(k+1,(p.X-a.Center.X)/S),new Term(k+2,(p.Y-a.Center.Y)/S),
                              new Term(l,-1),new Term(l+1,(b.Center.X-p.X)/S),new Term(l+2,(b.Center.Y-p.Y)/S)}});
            }
        }

        private void Couple(double[][] block,double heightMm)
        {
            foreach(var link in joints)
            {
                double k=link.StiffnessPerMm*heightMm;
                foreach(var a in link.Gap)foreach(var b in link.Gap)block[a.I][b.I]+=k*a.V*b.V;
            }
        }

        private struct Term
        {
            internal int I;
            internal double V;
            internal Term(int i,double v){I=i; V=v;}
        }
        private static double[][] Mat(int rows,int cols)
        {
            var a=new double[rows][];
            for(int i=0;i<rows;i++) a[i]=new double[cols];
            return a;
        }

        private bool Independent(int i) => owners[i]<0 || (o.FlexibleJoint && !layout[owners[i]].Column);

        // Вложенные сечения графа КЭ уменьшают заполнение при исключении внутренних узлов.
        private int[] Ordering()
        {
            int count=mesh.Nodes.Count;
            var order=new int[count];
            var graph=new List<int>[count];
            for(int i=0;i<count;i++) graph[i]=new List<int>();
            foreach(var el in mesh.Elements)
                foreach(int i in el.Nodes) foreach(int j in el.Nodes)
                    if(i!=j) graph[i].Add(j);
            var mark=new bool[count];
            int next=0;
            void Divide(List<int> ids)
            {
                if(ids.Count<=24){foreach(int id in ids) order[id]=next++; return;}
                bool X=ids.Max(i=>mesh.Nodes[i].X)-ids.Min(i=>mesh.Nodes[i].X)>
                    ids.Max(i=>mesh.Nodes[i].Y)-ids.Min(i=>mesh.Nodes[i].Y);
                double Key(int i)=>X?mesh.Nodes[i].X:mesh.Nodes[i].Y;
                ids.Sort((a,b)=>Key(a).CompareTo(Key(b)));
                int mid=ids.Count/2;
                var left=ids.GetRange(0,mid);
                foreach(int i in left) mark[i]=true;
                var split=new List<int>(); var right=new List<int>();
                for(int i=mid;i<ids.Count;i++)
                {
                    int b=ids[i];
                    (graph[b].Any(j=>mark[j])?split:right).Add(b);
                }
                foreach(int i in left) mark[i]=false;
                Divide(left); Divide(right);
                foreach(int i in split) order[i]=next++;
            }
            Divide(Enumerable.Range(0,count).Where(Independent).ToList());
            return order;
        }

        // Преобразование кинематики жёсткого пятна. Для MITC4 gamma = grad(w) + theta.
        private Term[][] Transform(int inner,int[] order)
        {
            var t=new Term[owners.Length*3][];
            for(int i=0;i<owners.Length;i++)
            {
                int k=owners[i];
                if(Independent(i))
                {
                    for(int j=0;j<3;j++) t[3*i+j]=new[]{new Term(3*order[i]+j,j==0?1:1/S)};
                    continue;
                }
                int a=inner+3+3*k;
                var c=layout[k].Center; var p=mesh.Nodes[i];
                t[3*i]=new[]{new Term(a,1),new Term(a+1,(p.X-c.X)/S),new Term(a+2,(p.Y-c.Y)/S)};
                t[3*i+1]=new[]{new Term(a+1,-1/S)};
                t[3*i+2]=new[]{new Term(a+2,-1/S)};
            }
            return t;
        }

        // Конденсация Q4 общая, меняется только правая часть дома.
        // Проверка сечения в SlabPlateSolver обязательна для каждого направления.
        internal SlabArmResult Envelope(SlabSupportSet supports,SlabArmOptions options,
            SlabConcreteClass concrete,SlabRebarClass steel,double[] wallKn)
        {
            if(o.Sweep==null || o.Sweep.Length!=4 || o.WindOnly || o.HasWind)
                throw new ArgumentException("Для огибающей нужны вертикаль и четыре направления.");
            var batch=o.Sweep.Select((item,i)=>
            {
                var input=o.ForDirection(i,item);
                return new DjSpace(mesh,layout,owners,input,stop);
            }).ToArray();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var solutions=new List<double[]>();
            SlabArmResult Run(Func<double[][],double[],double[]> solve) =>
                SlabPlateSolver.Solve(mesh,supports,options,concrete,steel,wallNodeLoadsKn:wallKn,
                    cancellation:stop,spatialSolve:solve);
            var result=Run((ke,f)=>Condense(ke,f,batch,solutions));
            if(!result.Success){result.Message="Вертикаль. "+result.Message; return result;}
            var wind=new SlabWindResult
            {
                Before=Enumerable.Range(0,4).Select(j=>(double[])result.Areas(j).Clone()).ToArray(),
                Governing=Enumerable.Range(0,4).Select(j=>Enumerable.Repeat(-1,result.ElementCount).ToArray()).ToArray()
            };
            for(int i=0;i<batch.Length;i++)
            {
                var current=Run((ke,f)=>solutions[i]);
                if(!current.Success){current.Message=batch[i].o.Case+". "+current.Message;return current;}
                var name=new[]{"+X","−X","+Y","−Y"}[i];
                wind.Cases.Add(new SlabWindCase{Name=name,Force=batch[i].Lateral,Error=batch[i].Balance,
                    Moments=new[]{current.Mx,current.My,current.Mxy}});
                for(int e=0;e<result.ElementCount;e++)
                {
                    result.LimitRatio[e]=Math.Max(result.LimitRatio[e],current.LimitRatio[e]);
                    for(int j=0;j<4;j++)
                        if(current.Areas(j)[e]>result.Areas(j)[e])
                        {
                            result.Areas(j)[e]=current.Areas(j)[e];
                            wind.Governing[j][e]=i;
                        }
                }
            }
            result.MaxAsXBottom=result.AsXBottom.Max();result.MaxAsYBottom=result.AsYBottom.Max();
            result.MaxAsXTop=result.AsXTop.Max();result.MaxAsYTop=result.AsYTop.Max();
            wind.Summary="Огибающая As и M/Mlim по пяти случаям. Карты перемещений, моментов и напряжений — вертикаль без ветра. "+
                "Ветровая добавка по изгибу от перекоса, без мембранных усилий и автоматического расчёта пульсации.\n"+
                string.Join("\n",batch.Select(b=>b.o.Case+$" · невязка {b.Balance:E1}"));
            result.Wind=wind;
            result.SolveMs=watch.Elapsed.TotalMilliseconds;
            return result;
        }

        // Разреженное LDLᵀ только для внутренних степеней. Граничный блок и нагрузка
        // образуют дополнение Шура. Столбцы L сохраняются для обратного хода по одной плите.
        internal double[] Solve(double[][] ke,double[] forces) => Condense(ke,forces,null,null);

        private double[] Condense(double[][] ke,double[] forces,DjSpace[] batch,List<double[]> solutions)
        {
            int n=3*Enumerable.Range(0,owners.Length).Count(Independent), size=n+m;
            var order=Ordering();
            var t=Transform(n,order);
            var rows=new Dictionary<int,double>[size];
            var rhs=new double[size];
            for(int i=0;i<size;i++) rows[i]=new Dictionary<int,double>();
            for(int i=0;i<t.Length;i++) foreach(var a in t[i]) rhs[a.I]+=a.V*forces[i];
            for(int e=0;e<ke.Length;e++)
            {
                if((e&127)==0) stop.ThrowIfCancellationRequested();
                var nodes=mesh.Elements[e].Nodes;
                for(int i=0;i<12;i++) foreach(var a in t[3*nodes[i/3]+i%3])
                {
                    var row=rows[a.I];
                    for(int j=0;j<12;j++) foreach(var b in t[3*nodes[j/3]+j%3])
                    {
                        if(b.I>a.I) continue;
                        row.TryGetValue(b.I,out double value);
                        row[b.I]=value+a.V*b.V*ke[e][12*i+j];
                    }
                }
            }
            if(o.FlexibleJoint)AddJoints(rows,n,order);
            var plate=Mat(m,m);
            var col=new List<Term>[n];
            var diag=new double[n]; var y=new double[size];
            var parent=Enumerable.Repeat(-1,n).ToArray();
            var mark=Enumerable.Repeat(-1,n).ToArray();
            var reach=new List<int>();
            long stored=0;
            for(int i=0;i<size;i++)
            {
                if((i&63)==0) stop.ThrowIfCancellationRequested();
                reach.Clear();
                foreach(var pair in rows[i])
                {
                    int j=pair.Key;
                    y[j]=pair.Value;
                    while(j<i && j<n && mark[j]!=i)
                    {
                        reach.Add(j); mark[j]=i;
                        if(parent[j]<0) parent[j]=i;
                        j=parent[j];
                    }
                }
                rows[i]=null;
                reach.Sort();
                stored+=reach.Count;
                if(stored>14000000) throw new InvalidOperationException("Недостаточно памяти для матрицы. Укрупните сетку.");
                foreach(int j in reach)
                {
                    double v=y[j]; y[j]=0;
                    var c=col[j];
                    for(int p=0;p<c.Count;p++){var a=c[p]; y[a.I]-=a.V*v;}
                    double lij=v/diag[j];
                    y[i]-=lij*v;
                    rhs[i]-=lij*rhs[j];
                    c.Add(new Term(i,lij));
                }
                if(i<n)
                {
                    diag[i]=y[i]; y[i]=0; col[i]=new List<Term>();
                    Pivot(diag[i],"плиты");
                }
                else for(int j=n;j<=i;j++)
                {
                    plate[i-n][j-n]=plate[j-n][i-n]=y[j]; y[j]=0;
                }
            }
            var condensed=new double[m];
            Array.Copy(rhs,n,condensed,0,m);
            double total=0;
            for(int i=0;i<forces.Length;i+=3)total+=forces[i];
            if(Math.Abs(Enumerable.Range(0,layout.Count).Sum(k=>condensed[3+k*3])-total)>1e-6*Math.Max(1,total))
                throw new InvalidOperationException("Нарушен баланс при конденсации плиты.");
            Stack(plate,condensed,total);
            if(batch!=null)
                foreach(var house in batch)
                {
                    house.Stack(plate,condensed,total);
                    solutions.Add(Recover((double[])rhs.Clone(),house.displacement[o.Level]));
                }
            return Recover(rhs,displacement[o.Level]);

            double[] Recover(double[] x,double[] boundary)
            {
                Array.Copy(boundary,0,x,n,m);
                for(int j=n-1;j>=0;j--)
                {
                    double v=x[j]/diag[j];
                    foreach(var a in col[j]) v-=a.V*x[a.I];
                    x[j]=v;
                }
                var output=new double[t.Length];
                for(int i=0;i<t.Length;i++) foreach(var a in t[i]) output[i]+=a.V*x[a.I];
                return output;
            }
        }

        // Упругий стык на участке высотой в одну толщину стены. Для каждой полосы
        // Kz = EA/b, Kφ = EI/b. Относительный ход включает наклон жёсткого сечения.
        // Углы плиты и уклоны сечения в этой системе имеют противоположные знаки.
        private void AddJoints(Dictionary<int,double>[] rows,int inner,int[] order)
        {
            var weights=new double[mesh.Nodes.Count];
            var total=new double[layout.Count];
            foreach(var e in mesh.Elements)
            {
                double area=mesh.Area(e.Index)/4;
                foreach(int i in e.Nodes)
                    if(owners[i]>=0)
                    {
                        weights[i]+=area;
                        total[owners[i]]+=area;
                    }
            }
            for(int i=0;i<owners.Length;i++)
            {
                int k=owners[i];
                if(k<0 || layout[k].Column)continue;
                var wall=layout[k];
                var p=mesh.Nodes[i];
                int local=3*order[i], global=inner+3+3*k;
                double b=wall.Width;
                double strip=wall.Length*weights[i]/total[k];
                double axialK=o.E*o.Rigidity.VerticalFactor*strip;
                double bendingK=axialK*b*b/(12*S*S);
                Spring(axialK,new Term(local,1),new Term(global,-1),
                    new Term(global+1,(wall.Center.X-p.X)/S),new Term(global+2,(wall.Center.Y-p.Y)/S));
                Spring(bendingK,new Term(local+1,1),new Term(global+1,1));
                Spring(bendingK,new Term(local+2,1),new Term(global+2,1));
            }
            void Spring(double k,params Term[] gap)
            {
                foreach(var a in gap)
                foreach(var b in gap)
                {
                    if(b.I>a.I)continue;
                    rows[a.I].TryGetValue(b.I,out double old);
                    rows[a.I][b.I]=old+k*a.V*b.V;
                }
            }
        }

        private static void Pivot(double d,string part)
        {
            if(!(d>1e-9) || !PlateSection.Finite(d))
                throw new InvalidOperationException("Вырожденная матрица "+part+". Проверьте опоры, связи и геометрию.");
        }

        private sealed class Tier
        {
            // K = [A B; Bᵀ C], сначала нижний уровень.
            internal double[][] A,B,C;
            internal double[] Kz,Half,ToTop,Foot;
        }

        private Tier Members(bool bottom, double height,int storey)
        {
            var t=new Tier{A=Mat(m,m),B=Mat(m,m),C=Mat(m,m),Kz=new double[layout.Count],Half=new double[layout.Count]};
            t.ToTop=new double[layout.Count];
            t.Foot=new double[layout.Count];
            double baseArea=layout.Select((a,i)=>a.Column?a.SectionMm2:a.Length*o.Width(a,i,1)).Sum();
            double h=height, E=o.E*o.Rigidity.VerticalFactor, G=E/2.4;
            void Add(Term[] a,Term[] b,double value)
            {
                foreach(var u in a) foreach(var v in b)
                {
                    if(u.I<m && v.I<m) t.A[u.I][v.I]+=u.V*v.V*value;
                    if(u.I<m && v.I>=m)t.B[u.I][v.I-m]+=u.V*v.V*value;
                    if(u.I>=m && v.I>=m)t.C[u.I-m][v.I-m]+=u.V*v.V*value;
                }
            }
            for(int i=0;i<layout.Count;i++)
            {
                var a=layout[i]; int k=3+3*i;
                double b=o.Width(a,i,storey);
                double l=a.Column?a.SectionMm2/b:a.Length;
                double area=b*l;
                if(!(area>0 && l>0 && b>0))throw new InvalidOperationException("Не определено сечение опоры "+a.Id);
                double dx=(a.Center.X-cx)/S, dy=(a.Center.Y-cy)/S;
                var z=new[]{new Term(k,-1),new Term(m+k,1)};
                // Исключение вертикального перемещения подошвы. Половину веса у
                // основания конденсируем тем же преобразованием, что и жёсткость.
                double column=t.Kz[i]=E*area/h;
                double effective=column;
                if(bottom && o.Rigidity.BaseKnMm>0)
                {
                    double foot=t.Foot[i]=1000*o.Rigidity.BaseKnMm*area/baseArea;
                    t.ToTop[i]=column/(column+foot);
                    effective=column*foot/(column+foot);
                }
                Add(z,z,effective);
                t.Half[i]=o.MemberWeight ? area*h*25e-6*.5 : 0;
                // Собственное кручение прямоугольного сечения каждой стены.
                double d=Math.Min(l,b), L=Math.Max(l,b), ratio=d/L;
                double J=L*d*d*d*(1.0/3-.21*ratio*(1-Math.Pow(ratio,4)/12));
                var twist=new[]{new Term(2,-1/S),new Term(m+2,1/S)};
                Add(twist,twist,G*J/h);

                void Bending(double x,double y,double depth)
                {
                    double EI=E*area*depth*depth/12;
                    // Стержень Тимошенко. Учитываем деформацию сдвига у широких стен.
                    double phi=12*EI/((5.0/6)*G*area*h*h);
                    double c=EI/(h*(1+phi));
                    Term[] U(int j)=>new[]{new Term(j,x),new Term(j+1,y),new Term(j+2,dx*y-dy*x)};
                    Term[] R(int j)=>new[]{new Term(j+k+1,x/S),new Term(j+k+2,y/S)};
                    var q=new[]{U(0),R(0),U(m),R(m)};
                    double s=12*c/(h*h), r=6*c/h, f=(4+phi)*c, g=(2-phi)*c;
                    double[,] local={{s,r,-s,r},{r,f,-r,g},{-s,-r,s,-r},{r,g,-r,f}};
                    for(int u=0;u<4;u++)for(int v=0;v<4;v++)Add(q[u],q[v],local[u,v]);
                }
                Bending(a.U,a.V,l);
                Bending(-a.V,a.U,b);
            }
            return t;
        }

        private static double Dot(double[] a,double[] b,int n)
        {
            double v=0;
            for(int i=0;i<n;i++)v+=a[i]*b[i];
            return v;
        }

        // Блочный ход Холецкого по этажам. В памяти остаётся только один блок
        // коэффициентов обратного хода на этаж, размер не зависит от числа внутренних КЭ.
        private void Stack(double[][] plate,double[] f,double plateWeight)
        {
            int n=o.Floors;
            var hh=Enumerable.Range(0,n+1).Select(i=>i==0 ? 0 : o.Height(i)/1000).ToArray();
            if(o.PlateScale!=null && (o.PlateScale.Length!=n||o.PlateScale.Any(v=>!(v>0 && v<=10))||o.Scale(o.Level)!=1))
                throw new ArgumentException("Коэффициенты q должны соответствовать ярусам, для выбранного яруса задайте 1.");
            var first=Members(true,o.Height(1),1);
            var below=first;
            var half=new double[n+1][];
            var axialK=new double[n+1][];
            var ht=o.TotalHeight;
            var back=new double[n+1][][];
            var u=displacement=Mat(n+1,m);
            axial=Mat(n+1,layout.Count);
            bool alongY=o.Direction>=2;
            double breadth=alongY?mesh.MaxX-mesh.MinX:mesh.MaxY-mesh.MinY;
            double sign=o.Direction%2==1?-1:1;
            double ecc=(alongY?1:-1)*o.Offset;
            int axis=alongY?1:0;
            lateral=sign*(o.ForceKn>0?o.ForceKn:o.Pressure*breadth*ht/1000);
            double center=o.CenterRatio*ht;
            overturn=lateral*center;
            // z от низа. Линейная эпюра сохраняет заданные V и M = V × центр.
            double slope=6*(o.CenterRatio-.5);
            double[] pz=WindNodesN=new double[n+1]; double cur=0;
            double q(double z)=>1000*lateral/ht*(1+slope*(2*z/ht-1));
            for(int j=1;j<=n;j++){
                double lo=q(cur); cur+=hh[j]; double hi=q(cur);
                pz[j-1]+=hh[j]*(2*lo+hi)/6;
                pz[j]+=hh[j]*(lo+2*hi)/6;
            }
            torque=lateral*ecc; vertical=0;
            for(int z=1;z<=n;z++)
            {
                stop.ThrowIfCancellationRequested();
                var above=z==n ? null : z>1 && hh[z]==hh[z+1] && (o.PylonWidths==null || o.PylonWidths[z-1].SequenceEqual(o.PylonWidths[z])) ? below : Members(false,o.Height(z+1),z+1);
                half[z]=below.Half;
                axialK[z]=below.Kz;
                var a=Mat(m,m); var v=u[z];
                Array.Copy(f,v,m);
                if(o.PlateScale!=null) for(int ix=0;ix<m;ix++) v[ix]*=o.Scale(z);
                // Часть нагрузки нижней полосы передаётся непосредственно в основание.
                double F=pz[z];
                v[axis]+=F; v[2]+=F*ecc;
                for(int k=0;k<layout.Count;k++)
                    v[3+3*k]+=below.Half[k]*(1+below.ToTop[k])+(above==null?0:above.Half[k]);
                vertical+=(plateWeight*o.Scale(z)+2*below.Half.Sum())/1000;
                var b=back[z]=above==null?null:Mat(m,m);
                for(int i=0;i<m;i++)
                {
                    for(int j=0;j<m;j++)
                    {
                        a[i][j]=plate[i][j]+below.C[i][j]+(above==null?0:above.A[i][j]);
                        if(b!=null) b[i][j]=above.B[i][j];
                    }
                    if(z==1)continue;
                    for(int k=0;k<m;k++)
                    {
                        double coef=below.B[k][i];
                        if(coef==0)continue;
                        v[i]-=coef*u[z-1][k];
                        var row=back[z-1][k];
                        for(int j=0;j<m;j++) a[i][j]-=coef*row[j];
                    }
                }
                Couple(a,(o.Height(z)+(z==n?0:o.Height(z+1)))/2);
                below=above;
                for(int i=0;i<m;i++)
                {
                    var ai=a[i];
                    for(int j=0;j<i;j++)
                        ai[j]=(ai[j]-Dot(ai,a[j],j))/a[j][j];
                    double d=ai[i]-Dot(ai,ai,i);
                    Pivot(d,"дома на этаже "+z);
                    ai[i]=Math.Sqrt(d);
                    v[i]=(v[i]-Dot(ai,v,i))/ai[i];
                    if(b==null)continue;
                    var bi=b[i];
                    for(int j=0;j<i;j++)
                    {
                        var bj=b[j]; double coef=ai[j];
                        for(int k=0;k<m;k++)bi[k]-=coef*bj[k];
                    }
                    for(int k=0;k<m;k++) bi[k]/=ai[i];
                }
                for(int i=m-1;i>=0;i--)
                {
                    v[i]/=a[i][i];
                    if(b!=null)for(int k=0;k<m;k++) b[i][k]/=a[i][i];
                    for(int j=0;j<i;j++)
                    {
                        double coef=a[i][j];
                        v[j]-=coef*v[i];
                        if(b==null)continue;
                        var bj=b[j];var bi=b[i];
                        for(int k=0;k<m;k++)bj[k]-=coef*bi[k];
                    }
                }
            }
            for(int z=n-1;z>=1;z--)
                for(int i=0;i<m;i++)u[z][i]-=Dot(back[z][i],u[z+1],m);
            for(int k=0;k<layout.Count;k++)
                if(first.Foot[k]>0)
                    u[0][3+3*k]=(first.Kz[k]*u[1][3+3*k]+first.Half[k])/(first.Kz[k]+first.Foot[k]);
            for(int z=1;z<=n;z++)
            {
                for(int k=0;k<layout.Count;k++)
                    axial[z][k]=z==1 && first.Foot[k]>0 ? first.Foot[k]*u[0][3+3*k]/1000 :
                        (axialK[z][k]*(u[z][3+3*k]-u[z-1][3+3*k])+half[z][k])/1000;
            }
            // Контроль по нижним реакциям, включая половины веса и ветра в заделке.
            double Base(int i)=>-Dot(first.B[i],u[1],m)/1000;
            double ex=0,ey=0;
            for(int k=0;k<layout.Count;k++)
            {
                var p=layout[k].Center;
                ex+=Base(4+3*k)+(p.X-cx)/S*axial[1][k];
                ey+=Base(5+3*k)+(p.Y-cy)/S*axial[1][k];
            }
            double mx=0,my=0;
            for(int i=0;i<layout.Count;i++)
            {
                double weight=(2*half.Skip(1).Sum(row=>row[i]))/1000;
                mx+=weight*(layout[i].Center.X-cx)/S;
                my+=weight*(layout[i].Center.Y-cy)/S;
            }
            // Сумма нагрузок суперэлемента в трёх жёстких модах пластины.
            for(int k=0;k<layout.Count;k++)
            {
                mx+=(o.PlateScale?.Sum()??n)*(f[4+3*k]+f[3+3*k]*(layout[k].Center.X-cx)/S)/1000;
                my+=(o.PlateScale?.Sum()??n)*(f[5+3*k]+f[3+3*k]*(layout[k].Center.Y-cy)/S)/1000;
            }
            double scale=Math.Max(1,vertical+Math.Abs(lateral));
            double arm=Math.Max(1,Math.Max(ht*1000,breadth)/S);
            double absWind=Math.Max(1,Math.Abs(lateral));
            balance=new[]{
                Math.Abs(axial[1].Sum()-vertical)/scale,
                Math.Abs(Base(axis)+pz[0]/1000-lateral)/absWind, Math.Abs(Base(1-axis))/absWind,
                Math.Abs(Base(2)+pz[0]*ecc/1000-torque)/(absWind*arm),
                Math.Abs(ex-mx-(alongY?0:overturn))/(scale*arm),
                Math.Abs(ey-my-(alongY?overturn:0))/(scale*arm)
            }.Max();
            if(!PlateSection.Finite(balance) || balance>1e-5)
                throw new InvalidOperationException($"Нарушен баланс сил или моментов дома ({balance:E2}). Проверьте сетку.");
        }

        internal string Summary()
        {
            var u=displacement[o.Level];
            var w=attached.Select(i=>u[3+i*3]).ToArray();
            var w0=Enumerable.Range(0,layout.Count).Select(i=>displacement[0][3+3*i]).ToArray();
            return $"Дом 3D · этаж {o.Level}/{o.Floors} · {o.Case}\n"+
                (o.FlexibleJoint?"Упругий стык плиты со стенами и Дж · опытная модель. ":"Жёсткая привязка к сечению. ")+
                (o.Refinement==DjRefinement.None?"Базовая сетка.\n":
                    mesh.Nodes.Any(n=>n.I<0)?"Локальное сгущение.\n":"Сгущение не выполнено. Проверьте шаг и число узлов.\n")+
                $"Высота {o.TotalHeight:0.###} м · стыки стен {(o.JoinWalls?joints.Count.ToString():"выкл.")}\n"+
                $"{o.Rigidity.Describe(true)} · E вертикалей с k {o.E*o.Rigidity.VerticalFactor/1000:0.###} ГПа\n"+
                (o.Rigidity.BaseKnMm>0?$"Осадка подошв {w0.Min():0.###}…{w0.Max():0.###} мм · перепад {w0.Max()-w0.Min():0.###} мм\n":"")+
                $"U, V в центре габарита {u[0]:0.###}, {u[1]:0.###} мм · φ {u[2]:0.####}, Δφ {u[2]-displacement[o.Level-1][2]:0.#####} мрад · разброс w у контактов {w.Max()-w.Min():0.###} мм\n"+
                $"В основании ΣN {vertical:0.0} кН · V {lateral:0.0} кН · M по направлению ветра {overturn:0.0} кН·м · Mz {torque:0.0} кН·м. Невязка {balance:E1}.\n"+
                (noContact==0?"":$"Без прямого контакта {noContact}, в том числе через стык стен {Indirect}, без пути передачи {Isolated}. Исключены из диапазона w. ")+
                $"Вес опор {(o.MemberWeight?"включён":"исключён")}. "+
                (axial.Skip(1).Any(row=>row.Any(x=>x<-.01))?"Есть растяжение. Проверьте контакт. ":"")+
                "Карта w включает укорочение. Учитывается изгиб плиты от перекоса. Мембранные усилия диска не определялись.";
        }

        internal string Report(SlabArmResult plate)
        {
            var b=new StringBuilder(Summary());
            b.AppendLine().Append(mesh.OpeningInfo);
            b.AppendLine().AppendLine($"КЭ плиты {mesh.Elements.Count}. После конденсации {m} неизвестных на этаж. Одна матрица для {o.Floors} плит.");
            if(o.JoinWalls)
            {
                b.AppendLine("Упругие связи по вертикальному сдвигу. Проверьте непрерывность стен по высоте и проёмы.");
                string Wall(int i)=>layout[i].Id>0 ? "ID "+layout[i].Id : "№"+(i+1);
                foreach(var j in joints)
                    b.AppendLine($"{Wall(j.A)} ↔ {Wall(j.B)}   X {j.Point.X:0.#}   Y {j.Point.Y:0.#} мм");
            }
            if(o.HasWind)
            {
                double width=(o.Direction>=2?mesh.MaxX-mesh.MinX:mesh.MaxY-mesh.MinY)/1000;
                double avg=Math.Abs(lateral)/(width*o.TotalHeight), inc=6*(o.CenterRatio-.5);
                b.AppendLine($"Линейный ветер · низ {avg*(1-inc):0.###}, верх {avg*(1+inc):0.###} кПа. Высота от низа и сила на диск по оси, включая долю у основания.");
                double h=0;
                for(int i=0;i<=o.Floors;i++)
                {
                    if(i>0)h+=o.Height(i)/1000;
                    b.AppendLine($"{i,3}   {h,8:0.###} м   {WindNodesN[i]/1000,10:0.###} кН");
                }
            }
            if(o.WindOnly)
                b.AppendLine("Диагностика перемещений. Для расчёта армирования нужны вертикальные нагрузки.");
            else if(plate.Success)
                b.AppendLine($"Плита {o.Level} · |Mx| {plate.MaxMx/1000:0.##}, |My| {plate.MaxMy/1000:0.##} кН·м/м · полная As по максимумам Xн, Yн, Xв, Yв, см²/м " +
                    string.Join("   ",Enumerable.Range(0,4).Select(j=>(plate.Areas(j).Max()/100).ToString("0.##"))));
            else b.AppendLine(plate.Message);
            b.AppendLine("Перемещения в мм в центре габарита. Δxy и Δφ — сдвиг центра и поворот относительно нижнего яруса.");
            b.AppendLine(" Эт.      U        V     Δxy   φ, мрад  Δφ, мрад     w мин   w макс       ΣN, кН   N Дж макс");
            for(int z=o.Floors;z>=1;z--)
            {
                var v=displacement[z]; var prev=displacement[z-1];
                double drift=Math.Sqrt(Math.Pow(v[0]-prev[0],2)+Math.Pow(v[1]-prev[1],2));
                var ws=attached.Select(i=>v[3+3*i]);
                double max=axial[z].Where((val,i)=>layout[i].Pylon).DefaultIfEmpty().Max();
                b.AppendLine($"{(z==o.Level?"→":" ")}{z,3} {v[0],8:0.##} {v[1],8:0.##} {drift,6:0.##} {v[2],8:0.####} {v[2]-prev[2],9:0.#####} {ws.Min(),9:0.###} {ws.Max(),8:0.###} {axial[z].Sum(),12:0.0} {max,10:0.0}");
            }
            b.AppendLine($"Узлы опор плиты {o.Level}. w вниз, N сжатие у низа яруса. * без собственного узла контакта с плитой.");
            b.AppendLine(" Опора и центр, мм                    U        V         w    βx, мрад   βy, мрад     N, кН   N осн., кН   w осн., мм");
            var u=displacement[o.Level];
            var has=new HashSet<int>(owners);
            for(int i=0;i<layout.Count;i++)
            {
                var a=layout[i]; int k=3+3*i;
                string name=(has.Contains(i)?"":"*")+(a.Pylon?"Дж":a.Column?"Кол.":"Ст.")+
                    (a.Id==0?" №"+(i+1):" "+a.Id)+$" ({a.Center.X:0}, {a.Center.Y:0})";
                double x=u[0]-(a.Center.Y-cy)*u[2]/S,y=u[1]+(a.Center.X-cx)*u[2]/S;
                b.AppendLine($"{name,-32} {x,8:0.###} {y,8:0.###} {u[k],9:0.###} {u[k+1],9:0.####} {u[k+2],10:0.####} {axial[o.Level][i],10:0.##} {axial[1][i],10:0.##} {displacement[0][k],10:0.###}");
            }
            b.AppendLine("Одинаковые плиты, жёсткий в плане диск, линейные стержни. В основании закреплены повороты и сдвиги в плане.");
            b.AppendLine("Нет взаимовлияния подошв, трещин, ползучести, стадий, динамики, P–Δ и оболочечной модели ядра. Одна гипотеза нагружения без РСУ.");
            return b.ToString();
        }
    }
}