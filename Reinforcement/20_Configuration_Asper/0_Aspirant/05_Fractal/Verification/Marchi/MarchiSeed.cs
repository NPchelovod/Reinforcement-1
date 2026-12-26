using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using Reinforcement.Aspirant;
class MarchiSeed {
 static void Main(string[] args){
  CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture;
  Console.WriteLine(args.Length>1?"id;bars;kg;losses;verified":"case;kg;seconds;calls;first;active;uz;peak;eta;pipes;checks");
  foreach(string cmd in File.ReadLines(args[0])) {
   if(cmd.Length==0||cmd.StartsWith("#"))continue;
   string[] t=cmd.Split(' ');
   Test(t[0],int.Parse(t[1]),int.Parse(t[2]),int.Parse(t[3]),int.Parse(t[4]),args.Length>1?args[1]:null);
  }
 }
 static void Test(string g,int n,int k,int failure,int limit,string dir){
  const string method="H";
  if ((n!=6&&n!=10)||g!=(failure==0?"M":"MR")||k!=3)throw new ArgumentException("Expect M or MR, 6 or 10 cells per side, K=3");
  string id=$"{g}_{n}_{k}_{failure}_{limit}_{method}";
  int step=3000, height=2120, span=n*step;
  int offset=(n==10)?6000:0;
  var s=new AspFractalSettings{TrussMode=true,TrussCheckSp16=true,TrussUseCatalog=true,TrussPipeTypesPerLevel=k,
   IntactOnly=failure==0,Solver=AspSolverKind.HybridGraph,SeparateCombinations=true,IncludeSelfWeight=true,ExhaustiveWorkers=1,
   ExhaustiveSeconds=0,ExhaustiveRemoveOtherBars=false,ExhaustiveUseFractalSeed=false,SolveLimit=limit,
   StructuralDepthMm=height,SnowLoad=true,PermanentLoadKPa=.1817/1.05,ServiceQ=.5,PermanentGamma=1.05,AreaLoadKPa=1.5,
   FailureSpanMm=18000,TrussDisplacementMm=18000/262.5,TrussResistanceMPa=240,BuildDownward=true,
   AllowedTrussPipes="60x3 70x3 76x3 83x2.5 89x2.5 102x3 108x3 114x3 133x3 159x4 193.7x4 219x5 244.5x5 273x6 325x6 377x8 426x9"};
  FModel m;
  bool support(double x,double y)=>(x==offset||x==span-offset)&&(y==offset||y==span-offset);
  {
   m=new FModel(); var faces=new List<AspLoadFace>();
   void bar(int a,int b,int group){
    var t=m.AddBar(a,b,group);t.Role=group==0?FBarRole.UpperChord:group==1?FBarRole.LowerChord:FBarRole.Diagonal;
    s.GetSection(out double A,out double I,out _,out _);s.SetBarSectionAndStiffness(t,A,I);}
   for(int j=0;j<=n;j++)for(int i=0;i<=n;i++){
    var node=m.AddNode(i*step,j*step,0);node.Fixed=support(node.X,node.Y);int a=node.Index;
    if(i>0)bar(a-1,a,0);if(j>0)bar(a-n-1,a,0);
    if(i<n&&j<n)faces.Add(new AspLoadFace{A=a,B=a+1,C=a+n+2,D=a+n+1});
   }
   int[,] btm=new int[n,n];
   for(int j=0;j<n;j++)for(int i=0;i<n;i++){


    int z=btm[i,j]=m.AddNode((i+.5)*step,(j+.5)*step,-height).Index;
    if(i>0)bar(z,btm[i-1,j],1);
    if(j>0)bar(z,btm[i,j-1],1);
    int r=j*(n+1)+i;
    foreach(int a in new[]{r,r+1,r+n+1,r+n+2})bar(z,a,2);
   }
   if(g.EndsWith("R")){
    for(int side=0;side<4;side++){
     int v(int i,int j){
      for(int tt=0;tt<side;tt++){int z=i;i=n-j;j=z;}
      return j*(n+1)+i;
     }
     for(int i=1;i<n;i++)bar(v(i,0),v(i+1,1),0);
     if(n==10){
      var corner=m.Nodes[v(0,0)];
      int lower=m.Nodes.Where(o=>o.Z<0).OrderBy(o=>(o.Position-corner.Position).Length).First().Index;
      int t=m.AddNode(corner.X,corner.Y,-height).Index;
      bar(t,v(0,0),2);bar(t,v(1,0),2);bar(t,v(0,1),2);bar(t,lower,1);
     }
    }
   }
   FractalGridBuilder.AssignLoads(m,faces,s,new FractalBuildResult{Model=m});
  }
  if(m.Nodes.Count(b=>b.Fixed)!=4||m.Bars.Any(b=>b.NodeA==b.NodeB))throw new Exception("geometry");
  var loads=m.GetLoadVector();AspTrussOptimization.ApplyWeight(m,s,loads,-1);
  if (dir != null) {
   var catalog=s.GetTrussPipes();
   if(catalog.Length!=17)throw new Exception("Catalogue");
   foreach(var line in File.ReadLines(Path.Combine(dir,"summary.csv")).Skip(1)){
    var t=line.Split(';');
    if(t[1]!=id) continue;
    var file=Path.Combine(dir,t[0]);
    var active=new HashSet<int>();
    var nodes=File.ReadAllLines(file+".nodes");
    if(nodes.Length!=m.Nodes.Count)throw new Exception("Node count");
    foreach(var o in m.Nodes) {
     var v=nodes[o.Index].Split(' ').Select(double.Parse).ToArray();
     if(v[0]!=o.Index || v[1]!=o.X || v[2]!=o.Y || v[3]!=o.Z || v[4]!=(o.Fixed?1:0)
        || Math.Abs(v[5]-loads[o.Index*6+2])>1e-6 || Math.Abs(v[6]-o.ShortZ)>1e-6)
        throw new Exception("Geometry or load mismatch "+t[0]);
    }
    foreach(var bar in m.Bars)bar.Disabled=true;
    foreach(var row in File.ReadLines(file+".bars")){
     var v=row.Split(' ').Select(double.Parse).ToArray();
     var bar=m.Bars[(int)v[0]];
     if(!active.Add(bar.Index)||bar.NodeA!=v[1]||bar.NodeB!=v[2]||bar.Level!=v[3]||(int)bar.Role!=v[6])
        throw new Exception("Unrecognized member "+t[0]);
     var pipe=catalog.Single(z=>Math.Abs(z.Area-v[4])<1e-5&&Math.Abs(z.Inertia-v[5])<1e-3);
     bar.Disabled=false;
     AspTrussOptimization.SetPipe(bar,s,pipe);
    }
    AspTrussOptimization.RestoreLoads(m,s,loads);
    bool verified=active.Count==int.Parse(t[5])&&Math.Abs(m.GetMassKg()-double.Parse(t[6]))<.00001&&GraphComparison.Recheck(m,s);
    Console.WriteLine($"{t[0]};{active.Count};{m.GetMassKg():F6};{(s.IntactOnly?0:active.Count)};{verified}");
    if(!verified)throw new Exception("Verification failed "+t[0]);
   }
   return;
  }

  void save(string f){
   File.WriteAllLines(f+".nodes",m.Nodes.Select(b=>$"{b.Index} {b.X:R} {b.Y:R} {b.Z:R} {(b.Fixed?1:0)} {loads[6*b.Index+2]:R} {b.ShortZ:R}"));
   File.WriteAllLines(f+".bars",m.Bars.Where(b=>!b.Disabled).Select(b=>$"{b.Index} {b.NodeA} {b.NodeB} {b.Level} {b.A:R} {b.Iy:R} {(int)b.Role}"));}
  save(g+n+"_base");
  if(limit==0)return;
  var sw=Stopwatch.StartNew();
  var run=AspTrussMethods.Get(s.Solver).Solve(m,s,-1,false,null,CancellationToken.None);
  sw.Stop();
  File.WriteAllText(id+".log",run.Summary);
  if(!run.Baseline.Converged){Console.WriteLine($"{id};;{sw.Elapsed.TotalSeconds:F6};{run.SolverCalls};;;;;;;False");return;}
  AspTrussOptimization.RestoreLoads(m,s,loads);
  var bars=m.Bars.Where(b=>!b.Disabled).ToList();
  var env=new AspTrussEnvelope(m,run.Baseline,run.Scenarios,s);
  bool pass=GraphComparison.Recheck(m,s)&&run.Scenarios.Count==(s.IntactOnly?0:bars.Count)&&run.SolverCalls<=limit;
  var pipes=string.Join("/",bars.GroupBy(b=>b.Level).OrderBy(b=>b.Key).Select(q=>string.Join("+",q.Select(b=>s.DisplayPipe(b).ToString()).Distinct())));
  double peak=run.Scenarios.Select(c=>c.Solution.MaxVerticalDisplacement).DefaultIfEmpty().Max();
  Console.WriteLine($"{id};{m.GetMassKg():F6};{sw.Elapsed.TotalSeconds:F6};{run.SolverCalls};{run.FirstFeasibleCall};{bars.Count};{run.Baseline.Service.MaxVerticalDisplacement:F6};{peak:F6};{env.Importance.Max():F8};{pipes};{pass}");
  if(!pass)throw new Exception(id+" failed");
  save(id);
 }
}


