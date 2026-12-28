using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    // Грузовая полоса фасада одного диска. Внутренние координаты Revit переведены в м.
    internal sealed class SlabWindInput
    {
        public double Ground, Height, Strip, W0, Front, Back, Factor, Fx, Fy;
        public int Terrain, Direction;
        public bool Manual;

        public static double EquivalentHeight(double z, double h, double d)
        {
            if (!(z > 0 && z <= h && h <= 300 && d > 0)) throw new ArgumentException(
                "Для ветра проверьте уровень земли, высоту плиты и здания. Требуется 0 < z ≤ H ≤ 300 м.");
            if (h <= d || z >= h - d) return h;
            return Math.Max(z, d);
        }

        // СП 20.13330.2016, 11.1.5, таблица 11.2. Интерполяция между соседними строками.
        public static double K(double ze, int terrain)
        {
            double[] z = {5,10,20,40,60,80,100,150,200,250,300};
            double[,] values = {
                {.75,1,1.25,1.50,1.70,1.85,2,2.25,2.45,2.65,2.75},
                {.50,.65,.85,1.10,1.30,1.45,1.60,1.90,2.10,2.30,2.50},
                {.40,.40,.55,.80,1,1.15,1.25,1.55,1.80,2,2.20}
            };
            if (!(ze>0 && ze<=300) || terrain<0 || terrain>2) throw new ArgumentOutOfRangeException();
            if (ze<=5) return values[terrain,0];
            int i=1;
            while (z[i]<ze) i++;
            double t=(ze-z[i-1])/(z[i]-z[i-1]);
            return values[terrain,i-1]*(1-t)+values[terrain,i]*t;
        }
    }

    internal sealed class SlabWindCase
    {
        public string Name;
        public double[] Nx, Ny, Nxy; // Н/мм = кН/м. Растяжение положительно.
        public double Force, Error;
        public double[][] Moments; // Для пространственных случаев вместо мембранных усилий.
    }

    internal sealed class SlabWindResult
    {
        public readonly List<SlabWindCase> Cases = new List<SlabWindCase>();
        public double[][] Before;
        public int[][] Governing;
        public string Summary;
        public double Increment(SlabArmResult r, int e, int layer) => r.Areas(layer)[e]-Before[layer][e];
        public string Label(int e, int layer)
        {
            int k=Governing[layer][e];
            return k<0 ? "без добавки" : Cases[k].Name;
        }
    }

    // Линейное плоское напряжённое состояние. Независимые ux,uy на той же сетке Q4.
    // Модель локальной передачи давления фасада к неподвижным в плане пятнам опор.
    internal sealed class SlabDiaphragm
    {
        private readonly SlabFeMesh mesh;
        private readonly bool[] fixedNode;
        private readonly double[][] stiffness, center;
        private readonly double[] diag;
        private const double Nu=.2;

        internal SlabDiaphragm(SlabFeMesh mesh, SlabSupportSet supports, double et)
        {
            this.mesh=mesh;
            fixedNode=mesh.Nodes.Select(n=>supports.Hinged[n.Index] || supports.Rigid[n.Index]).ToArray();
            if (fixedNode.Count(x=>x)<2) throw new InvalidOperationException("Для диска нужны как минимум две разнесённые опорные точки.");
            diag=new double[2*mesh.Nodes.Count];
            stiffness=new double[mesh.Elements.Count][];
            center=new double[mesh.Elements.Count][];
            double g=1/Math.Sqrt(3);
            double[] gauss={-g,g};
            for(int e=0;e<mesh.Elements.Count;e++)
            {
                var ids=mesh.Elements[e].Nodes;
                var vertices=ids.Select(n=>mesh.Nodes[n]).ToArray();
                var ke=stiffness[e]=new double[64];
                foreach (double u in gauss)
                foreach (double v in gauss)
                {
                    var b=Gradient(vertices,u,v,out double jac);
                    var db=Law(b,et);
                    for(int i=0;i<8;i++)
                    for(int j=0;j<8;j++)
                        ke[8*i+j]+=jac*(b[i]*db[j]+b[i+8]*db[j+8]+b[i+16]*db[j+16]);
                }
                center[e]=Law(Gradient(vertices,0,0,out _),et);
                for(int i=0;i<8;i++) diag[2*ids[i/2]+i%2]+=ke[9*i];
            }
            if (diag.Any(q=>!(q>0) || !PlateSection.Finite(q)))
                throw new InvalidOperationException("Есть неработающие узлы диска. Проверьте сетку.");
        }

        private static double[] Gradient(SlabFeNode[] vertices,double u,double v,out double jac)
        {
            // Те же производные изопараметрических функций, что для кривизн пластины.
            var full=SlabPlateSolver.Bending(vertices,u,v,null,out jac);
            var b=new double[24];
            for (int i=0;i<4;i++)
            {
                b[2*i]=b[17+2*i]=full[3*i+1];
                b[9+2*i]=b[16+2*i]=full[14+3*i];
            }
            return b;
        }

        private static double[] Law(double[] b,double et)
        {
            var db=new double[24];
            for(int i=0;i<8;i++)
            {
                db[i]=et/(1-Nu*Nu)*(b[i]+Nu*b[i+8]);
                db[i+8]=et/(1-Nu*Nu)*(b[i+8]+Nu*b[i]);
                db[i+16]=et/(2*(1+Nu))*b[i+16];
            }
            return db;
        }

        // Проекция на поперечную ось. Для каждого интервала берём только две крайние
        // грани, поэтому внутренние отверстия и уступы не получают нагрузку повторно.
        private sealed class Edge
        {
            public int A,B;
            public double Start,End,X,Y;
            public double At(double s) => X+(Y-X)*(s-Start)/(End-Start);
        }

        internal static double[] Facade(SlabFeMesh mesh, int axis, bool reverse,
            double front,double back,double force)
        {
            var boundary=new Dictionary<long,Edge>();
            foreach(var el in mesh.Elements)
            for(int i=0;i<4;i++)
            {
                int a=el.Nodes[i],b=el.Nodes[(i+1)%4];
                long key=((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);
                if(boundary.Remove(key))continue;
                var p=mesh.Nodes[a];var q=mesh.Nodes[b];
                double y1=axis==0?p.Y:p.X,y2=axis==0?q.Y:q.X;
                double x1=axis==0?p.X:p.Y,x2=axis==0?q.X:q.Y;
                boundary[key]=y1<y2 ? new Edge{A=a,B=b,Start=y1,End=y2,X=x1,Y=x2}
                    : new Edge{A=b,B=a,Start=y2,End=y1,X=x2,Y=x1};
            }
            var edges=boundary.Values.Where(a=>a.End-a.Start>1e-7).ToList();
            var cuts=edges.SelectMany(a=>new[]{a.Start,a.End}).Distinct().OrderBy(x=>x).ToArray();
            if(cuts.Length<2 || !(force>0 && front>=0 && back>=0 && front+back>0))
                throw new ArgumentException("Проверьте силу и коэффициенты фасада.");
            var loads=new double[mesh.Nodes.Count*2];
            double span=cuts.Last()-cuts[0];
            for(int i=1;i<cuts.Length;i++)
            {
                double ds=cuts[i]-cuts[i-1];
                if(ds<1e-7) continue;
                double s=cuts[i-1]+ds*.5;
                Edge lo=null,hi=null;
                foreach(var a in edges)
                {
                    if(s<a.Start || s>a.End) continue;
                    if(lo==null || a.At(s)<lo.At(s))lo=a;
                    if(hi==null || a.At(s)>hi.At(s))hi=a;
                }
                if(lo==null || hi==lo)throw new InvalidOperationException("Разрыв силуэта фасада. Проверьте сетку диска.");
                double value=1000*force*(reverse?-1:1)*ds/span/(front+back);
                void Place(Edge edge,double c)
                {
                    double t=(s-edge.Start)/(edge.End-edge.Start);
                    loads[2*edge.A+axis]+=value*c*(1-t);
                    loads[2*edge.B+axis]+=value*c*t;
                }
                Place(lo,reverse?back:front);Place(hi,reverse?front:back);
            }
            if(Math.Abs(Math.Abs(loads.Sum())-1000*force)>1e-6*force)
                throw new InvalidOperationException("Не сошлась равнодействующая по фасаду.");
            return loads;
        }

        private void Multiply(double[] x,double[] y)
        {
            Array.Clear(y,0,y.Length);
            for(int e=0;e<stiffness.Length;e++)
            {
                var nodes=mesh.Elements[e].Nodes;
                var k=stiffness[e];
                for(int i=0;i<8;i++)
                {
                    double sum=0;
                    for(int j=0;j<4;j++)
                    {
                        int n=2*nodes[j],a=8*i+2*j;
                        sum+=k[a]*x[n]+k[a+1]*x[n+1];
                    }
                    y[2*nodes[i/2]+i%2]+=sum;
                }
            }
        }

        internal SlabWindCase Solve(double[] f,string name)
        {
            int n=diag.Length;
            var x=new double[n];var p=new double[n];var ap=new double[n];
            var r=new double[n];double norm=0,rz=0;
            for(int i=0;i<n;i++)
            {
                if(fixedNode[i/2])continue;
                r[i]=f[i]; p[i]=r[i]/diag[i]; norm+=r[i]*r[i]; rz+=r[i]*p[i];
            }
            if(!(norm>0)) throw new InvalidOperationException("Вся нагрузка фасада попала на опоры. Проверьте шаг и закрепления диска.");
            for(int it=0;;it++)
            {
                if(it>=6000)throw new InvalidOperationException("Не сошёлся расчёт диска. Проверьте опоры и сетку.");
                Multiply(p,ap);
                double pap=0;
                for(int i=0;i<n;i++) pap+=p[i]*ap[i];
                if(!(pap>0) || !PlateSection.Finite(pap)) throw new InvalidOperationException("Диск неустойчив.");
                double alpha=rz/pap,next=0,residual=0;
                for(int i=0;i<n;i++)
                {
                    if(fixedNode[i/2])continue;
                    x[i]+=alpha*p[i];r[i]-=alpha*ap[i];
                    next+=r[i]*r[i]/diag[i];residual+=r[i]*r[i];
                }
                if(residual<=norm*1e-18)break;
                double beta=next/rz;rz=next;
                for(int i=0;i<n;i++)p[i]=r[i]/diag[i]+beta*p[i];
            }
            Multiply(x,ap);
            double fx=0,fy=0,mz=0,scale=0;
            foreach(var node in mesh.Nodes)
            {
                int i=node.Index*2;
                double a=fixedNode[node.Index]?ap[i]:f[i], b=fixedNode[node.Index]?ap[i+1]:f[i+1];
                fx+=a;fy+=b;mz+=(node.X-mesh.MinX)*b-(node.Y-mesh.MinY)*a;
                scale+=Math.Abs(f[i])+Math.Abs(f[i+1]);
            }
            double error=(Math.Abs(fx)+Math.Abs(fy)+Math.Abs(mz)/Math.Max(mesh.MaxX-mesh.MinX,mesh.MaxY-mesh.MinY))/scale;
            if(!(error<1e-5))throw new InvalidOperationException("Не сошёлся баланс усилий или момента диска.");
            int m=center.Length;
            var result=new SlabWindCase{Name=name,Nx=new double[m],Ny=new double[m],Nxy=new double[m],Error=error,Force=scale/1000};
            for(int e=0;e<m;e++)
            {
                var nodes=mesh.Elements[e].Nodes;
                for(int j=0;j<8;j++)
                {
                    double d=x[2*nodes[j/2]+j%2];
                    result.Nx[e]+=center[e][j]*d;result.Ny[e]+=center[e][8+j]*d;result.Nxy[e]+=center[e][16+j]*d;
                }
            }
            return result;
        }

        internal static void Apply(SlabArmResult result, SlabWindInput opt)
        {
            if (opt==null)return;
            if (!result.Success || result.Wind!=null)throw new InvalidOperationException("Сначала выполните независимый расчёт изгиба.");
            if (!(opt.Front>=0 && opt.Back>=0 && opt.Front+opt.Back>0) || opt.Direction<0 || opt.Direction>2)
                throw new ArgumentException("Проверьте доли нагрузки на фасады.");
            var mesh=result.Mesh;
            var concrete=SlabMaterialTable.Get(result.ConcreteClass);
            double rs=SlabRebarTable.Get(result.RebarClass).Rs;
            var solver=new SlabDiaphragm(mesh,result.Supports,concrete.Eb*result.ThicknessMm);
            var wind=new SlabWindResult();
            var text=new StringBuilder();
            double z=result.TopZmm/1000-opt.Ground;
            text.AppendLine(opt.Manual?"Диск по заданным силам этажа.":$"Средний ветер · z = {z:0.##} м, H = {opt.Height:0.##} м, полоса {opt.Strip:0.##} м, местность {"ABC"[opt.Terrain]}, w₀ = {opt.W0:0.###} кПа.");
            for(int axis=0;axis<2;axis++)
            {
                if(opt.Direction!=0 && opt.Direction!=axis+1)continue;
                string label=axis==0?"X":"Y";
                double width=(axis==0?mesh.MaxY-mesh.MinY:mesh.MaxX-mesh.MinX)/1000;
                double force=axis==0?opt.Fx:opt.Fy;
                if(!opt.Manual)
                {
                    double ze=SlabWindInput.EquivalentHeight(z,opt.Height,width);
                    double k=SlabWindInput.K(ze,opt.Terrain);
                    double pressure=opt.W0*k*(opt.Front+opt.Back)*opt.Factor;
                    force=pressure*opt.Strip*width;
                    text.Append($"{label} · d {width:0.##} м, zэ {ze:0.##} м, k {k:0.###}, p {pressure:0.###} кПа · ");
                }
                if(!(force>0 && PlateSection.Finite(force)))throw new ArgumentException("Проверьте величину ветровой силы этажа.");
                text.AppendLine($"F{label} = ±{force:0.##} кН");
                foreach(bool reverse in new[]{false,true})
                    wind.Cases.Add(solver.Solve(Facade(mesh,axis,reverse,opt.Front,opt.Back,force),(reverse?"−":"+")+label));
            }

            // Предварительная оценка по двум равным сеткам. Прямое растяжение и
            // диагональные связи от сдвига добавляем к изгибу до применения минимума.
            // Сжатие не используем как резерв и не уменьшаем As от изгиба.
            int n=result.ElementCount;
            wind.Before=Enumerable.Range(0,4).Select(j=>(double[])result.Areas(j).Clone()).ToArray();
            wind.Governing=Enumerable.Range(0,4).Select(j=>Enumerable.Repeat(-1,n).ToArray()).ToArray();
            double peak=0,changed=0;
            for(int e=0;e<n;e++)
            {
                double local=0;
                for(int j=0;j<4;j++)
                {
                    double h0=j%2==0?result.H0X:result.H0Y;
                    double moment=PlateSection.DesignMoment(result.Mx[e],result.My[e],result.Mxy[e],j);
                    double bending=PlateSection.Required(moment,h0,concrete.Rb,rs,0);
                    for(int k=0;k<wind.Cases.Count;k++)
                    {
                        var c=wind.Cases[k];
                        double normal=j%2==0?c.Nx[e]:c.Ny[e];
                        double tension=Math.Max(0,normal)+Math.Abs(c.Nxy[e]);
                        double demand=bending+500*tension/rs;
                        if(!PlateSection.Finite(demand))throw new InvalidOperationException("Недопустимое усилие в диске.");
                        if(demand<=result.Areas(j)[e])continue;
                        result.Areas(j)[e]=demand;
                        wind.Governing[j][e]=k;
                    }
                    local=Math.Max(local,wind.Increment(result,e,j));
                }
                peak=Math.Max(local,peak);
                if(local>1e-6)changed+=mesh.Area(e)/1e6;
            }
            result.MaxAsXBottom=result.AsXBottom.Max(); result.MaxAsYBottom=result.AsYBottom.Max();
            result.MaxAsXTop=result.AsXTop.Max(); result.MaxAsYTop=result.AsYTop.Max();
            text.AppendLine($"Прирост As до {peak/100:0.###} см²/м на {changed:0.##} м² хотя бы в одном слое. Доли фасадов {opt.Front:0.##} / {opt.Back:0.##}.");
            text.Append("Локальная передача через диск. Опоры неподвижны в плане. M, w и M/Mlim относятся к изгибу. Перекос здания и взаимодействие N–M не рассчитаны.");
            if(!opt.Manual)text.Append(" Пульсация не учтена.");
            wind.Summary=text.ToString();
            result.Wind=wind;
        }
    }
}
