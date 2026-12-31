using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
namespace Reinforcement
{
    // Признаки рассчитываются на сетке вариатора. Для обучения и Revit используется один код.
    internal sealed class HouseField
    {
        internal double[][] Input, CoarseNodes, CoarseCells;
        internal double[][] Values;
        internal double[][] Axes;
        internal double Thickness;
        internal double[][][] Features;
        internal double[][] Estimate,Score;
        internal double[] Edge,End,Support;
        internal double[] Area;
        internal double Threshold=2.51327412287;
        internal void Compute()
        {
            int n=Values.Length;
            var count=new Dictionary<long,int>();
            var bins=new Dictionary<long,List<int>>();
            long Key(int ix,int iy)=>((long)ix<<32)+(uint)iy;
            long Pair(int a,int b)=>Key(Math.Min(a,b),Math.Max(a,b));
            var x=new double[n];var y=new double[n];Area=new double[n];
            double Sq(double u)=>u*u;
            for(int i=0;i<n;i++)
            {
                var e=Values[i];
                for(int j=0;j<4;j++){
                    int a=(int)e[j],b=(int)e[(j+1)%4];
                    x[i]+=Input[a][0]/4000;y[i]+=Input[a][1]/4000;
                    Area[i]+=(Input[a][0]-Input[(int)e[0]][0])*(Input[b][1]-Input[(int)e[0]][1])-(Input[a][1]-Input[(int)e[0]][1])*(Input[b][0]-Input[(int)e[0]][0]);
                    long key=Pair(a,b);count.TryGetValue(key,out int v);count[key]=v+1;
                }
                Area[i]=Math.Abs(Area[i])/2e6;
                long h=Key((int)Math.Floor(x[i]),(int)Math.Floor(y[i]));
                if(!bins.ContainsKey(h))bins[h]=new List<int>();bins[h].Add(i);
            }
            var edges=count.Where(t=>t.Value==1).Select(t=>{
                var a=Input[(int)(t.Key>>32)];var b=Input[(int)t.Key];
                return new[]{a[0]/1000,a[1]/1000,(b[0]-a[0])/1000,(b[1]-a[1])/1000};
            }).ToArray();
            End=new double[n];Edge=new double[n];Support=new double[n];Features=new double[n][][];
            double floor=Thickness*.005;
            var grid=new Dictionary<long,List<int>>();
            for(int i=0;i<CoarseCells.Length;i++){
                var e=CoarseCells[i];
                var pp=e.Take(4).Select(q=>CoarseNodes[(int)q]).ToArray();
                for(int xi=(int)Math.Floor(pp.Min(q=>q[0])/1000);xi<=Math.Floor(pp.Max(q=>q[0])/1000);xi++)
                for(int yi=(int)Math.Floor(pp.Min(q=>q[1])/1000);yi<=Math.Floor(pp.Max(q=>q[1])/1000);yi++){
                    long key=Key(xi,yi);if(!grid.ContainsKey(key))grid[key]=new List<int>();grid[key].Add(i);
                }
            }
            var fields=new double[n][];
            for(int i=0;i<n;i++){
                double X=x[i]*1000,Y=y[i]*1000,dist=double.PositiveInfinity;
                int cell=-1; int iu=(int)Math.Floor(x[i]),iv=(int)Math.Floor(y[i]);
                for(int g=-1;g<=1;g++)for(int h=-1;h<=1;h++){
                    if(!grid.TryGetValue(Key(iu+g,iv+h),out var ids))continue;
                    foreach(int j in ids){
                        var e=CoarseCells[j];bool inside=false;double cx=0,cy=0;
                        for(int t=0;t<4;t++){
                            var a=CoarseNodes[(int)e[t]];var b=CoarseNodes[(int)e[(t+1)%4]];
                            if((a[1]>Y)!=(b[1]>Y) && X<a[0]+(Y-a[1])*(b[0]-a[0])/(b[1]-a[1]))inside=!inside;
                            cx+=a[0]/4;cy+=a[1]/4;
                        }
                        double r=inside?-1:Sq(cx-X)+Sq(cy-Y);if(r<dist){cell=j;dist=r;}
                    }
                }
                fields[i]=cell>=0?CoarseCells[cell]:Values[i];
            }
            for(int i=0;i<n;i++){
                double X=x[i],Y=y[i],end=20,edge=20;var near=new[]{20d,20d};
                foreach(var e in edges){
                    double u=X-e[0],v=Y-e[1],t=Math.Max(0,Math.Min(1,(u*e[2]+v*e[3])/Math.Max(1e-12,Sq(e[2])+Sq(e[3]))));
                    edge=Math.Min(edge,Math.Sqrt(Sq(u-t*e[2])+Sq(v-t*e[3])));
                }
                foreach(var a in Axes){
                    double u=X-a[0]/1000,v=Y-a[1]/1000,c=Math.Cos(a[2]),s=Math.Sin(a[2]);
                    double t=Math.Abs(u*c+v*s)-a[3]/2000,h=u*s-v*c;
                    int k=Math.Abs(c)>=Math.Abs(s)?0:1;
                    near[k]=Math.Min(near[k],Math.Sqrt(Sq(Math.Max(0,t))+Sq(h)));
                    end=Math.Min(end,Math.Sqrt(Sq(t)+Sq(h)));
                }
                Edge[i]=edge;End[i]=end;Support[i]=Math.Min(near[0],near[1]);
                int bx=(int)Math.Floor(X),by=(int)Math.Floor(Y);
                var max=new double[4];var avg=new double[4];var local=new double[4];double sum=0;
                for(int u=bx-1;u<=bx+1;u++)for(int v=by-1;v<=by+1;v++){
                    if(!bins.TryGetValue(Key(u,v),out var ids))continue;
                    foreach(int j in ids){
                        double d=Math.Sqrt(Sq(x[j]-X)+Sq(y[j]-Y));if(d>=.85)continue;
                        double w=Area[j]*(1-d/.85);sum+=w;
                        for(int k=0;k<4;k++){
                            double f=Math.Max(0,fields[j][k+4]-floor);
                            max[k]=Math.Max(max[k],f);avg[k]+=f*w;
                            local[k]=Math.Max(local[k],f*(1-d));
                        }
                    }
                }
                Features[i]=new double[4][];
                for(int k=0;k<4;k++){
                    double V(int d)=>Math.Max(0,fields[i][4+(k^d)]-floor);
                    Features[i][k]=new[]{V(0),V(1),V(2),V(3),max[k],avg[k]/sum,max[k^1],avg[k^1]/sum,local[k],max[k^2],near[k%2],near[1-k%2],end,Support[i],(double)(k/2),max[k]-V(0),edge,local[k^1],avg[k^2]/sum,Math.Max(0,Values[i][4+k]-2*floor),Math.Max(0,Values[i][4+(k^1)]-2*floor),Math.Max(0,Values[i][4+(k^2)]-2*floor)};
                }
            }
        }
        // Разбираем деревья один раз. В цикле по КЭ работаем без преобразований JSON.
        sealed class Branch
        {
            readonly int index=-1;
            readonly double value;
            readonly Branch left,right;
            internal Branch(JToken t){
                if(t is JArray){
                    index=(int)t[0];value=(double)t[1];
                    left=new Branch(t[2]);right=new Branch(t[3]);
                }else value=(double)t;
            }
            internal double Eval(double[] h){
                var n=this;
                while(n.index>=0)n=h[n.index]<=n.value?n.left:n.right;
                return n.value;
            }
        }
        internal void Apply(JObject model)
        {
            if((int)model["schema"]!=1)throw new InvalidDataException("Версия модели прогноза не поддерживается.");
            Estimate=new double[Values.Length][];Score=new double[Values.Length][];
            var reg=model["reg"].Select(t=>new Branch(t)).ToArray();
            var risk=model["risk"].Select(t=>new Branch(t)).ToArray();
            double Predict(Branch[] trees,double[] h){
                double p=0;
                foreach(var root in trees)p+=root.Eval(h);
                return p;
            }
            for(int i=0;i<Values.Length;i++){
                Estimate[i]=new double[4];Score[i]=new double[4];
                for(int k=0;k<4;k++){
                    Estimate[i][k]=Math.Max(0,Predict(reg,Features[i][k]))+Thickness*.005;
                    Score[i][k]=Math.Max(0,Math.Min(1,Predict(risk,Features[i][k])));
                }
            }
        }
    }
}