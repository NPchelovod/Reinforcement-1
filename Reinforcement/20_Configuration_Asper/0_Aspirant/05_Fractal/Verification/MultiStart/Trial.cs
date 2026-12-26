using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Globalization;
using System.Diagnostics;
using System.Collections.Generic;
using Reinforcement.Aspirant;
class Grid {
 public static (double Area,double Inertia)[] Cat;
 static Dictionary<(double,double),string> labels = new Dictionary<(double,double),string>();
 static void Main(string[] args) {
  CultureInfo.DefaultThreadCurrentCulture=CultureInfo.InvariantCulture;
  foreach(string t in File.ReadLines("square.txt")) {
   var v=t.Split(' ').Select(double.Parse).ToArray();
   for(int i=2;i<v.Length;i+=2) labels.Add((v[i]*100,v[i+1]*10000),v[0]+"x"+(v[1]+(i-2)*.25));
  }
  Cat=labels.Keys.OrderBy(o=>o.Item1).ToArray();
  if(Cat.Length!=155)throw new Exception("catalog "+Cat.Length);
  var methods=new[]{AspSolverKind.HybridGraph,AspSolverKind.AdaptiveGraph,AspSolverKind.Adjoint};
  if(args.Length>1)Console.WriteLine("case;id;kg;failures;verified");else Console.WriteLine("case;limit;rep;method;kg;calls;seconds;active;passed;exact;eta;uz;peak");
  foreach(var line in File.ReadLines(args[0])) {
   var tok=line.Split(' ');string tag=tok[0];int lim=int.Parse(tok[1]),count=int.Parse(tok[2]),num=int.Parse(tok[3]);
   if(args.Length>1){Run(tag,lim,0,methods[0],args[1]); continue;}
   for(int rep=0;rep<count;rep++)for(int j=0;j<num;j++) Run(tag,lim,rep,methods[(j+rep)%num],null);
  }
 }
 static void Run(string tag,int lim,int rep,AspSolverKind method,string results) {
  var s=new AspFractalSettings{TrussMode=true,TrussCheckSp16=true,TrussUseCatalog=true,TrussPipeTypesPerLevel=1,
   IntactOnly=false,Solver=method,SeparateCombinations=true,IncludeSelfWeight=true,ExhaustiveWorkers=1,
   ExhaustiveSeconds=0,ExhaustiveRemoveOtherBars=false,ExhaustiveUseFractalSeed=false,SolveLimit=lim};
  FModel m;
  if(tag.StartsWith("X")){
   var v=tag.Substring(1).Split('_');
   m=Frame(v[0],int.Parse(v[1]),int.Parse(v[2]),int.Parse(v[3]),lim,method,out s);
  }else if(tag.StartsWith("R")){
   var cut=tag.Substring(1).Split('x').Select(int.Parse).ToArray();
   int w=cut[0]*1000,h=cut[1]*1000;
   s.Depth=cut[2];s.IntactOnly=cut[3]==0;s.ExhaustiveRemoveOtherBars=s.Depth>0;
   s.FailureSpanMm=w;s.TrussPipeTypesPerLevel=s.Depth==0?1:3;
   if(s.Depth==0)s.AllowedTrussPipes="89x3 114x4 159x4 219x5 325x6 426x9";
   var p=new[]{new FVec3(0,0,0),new FVec3(w,0,0),new FVec3(w,h,0),new FVec3(0,h,0)};
   m=FractalGridBuilder.Build(p,p,s).Model;
  }else if(tag.StartsWith("H")) {
   s.Depth=tag=="H1"?1:2; if(tag=="H6K") s.TrussPipeTypesPerLevel=3;
   s.VariableLoadSector=4;s.FailureSpanMm=12000*Math.Sqrt(3);
   s.AllowedTrussPipes="83x2.5 89x2.5 102x3 108x3 114x3 133x3 159x4 193.7x4 219x5 244.5x5 273x6 325x6 377x8 426x9";
   var hex=Enumerable.Range(0,6).Select(i=>new FVec3(12000*Math.Cos(i*Math.PI/3),12000*Math.Sin(i*Math.PI/3),0)).ToArray();
   m=FractalGridBuilder.Build(hex,hex,s).Model;
   if(m.Bars.Count!=(s.Depth==2?685:187)||s.GetTrussPipes().Length!=14) throw new Exception("H6 "+m.Bars.Count+" "+s.GetTrussPipes().Length);
  }else{
   int n=tag=="P5"?6:10; int h=n==6?2100:2120;
   s.StructuralDepthMm=h;s.SnowLoad=true;s.PermanentLoadKPa=.1817/1.05;s.ServiceQ=.5;s.PermanentGamma=1.05;
   s.FailureSpanMm=30000d-30000d/n;s.TrussDisplacementMm=s.FailureSpanMm/262.5;s.TrussResistanceMPa=240;s.AllowedTrussPipes="SQ";
   m=Plate(s,n,h);
  }
  var loads=m.GetLoadVector();AspTrussOptimization.ApplyWeight(m,s,loads,-1);
  var pipes=s.GetTrussPipes();
  var paired=new HashSet<int>();
  foreach(var pair in AspTrussOptimization.FindCrossedDiagonals(m)){paired.Add(pair.First);paired.Add(pair.Second);}
  var optional=new HashSet<int>(m.Bars.Where(b=>s.ExhaustiveRemoveOtherBars && b.PlanCrossing==0 && !paired.Contains(b.Index) && !AspTrussOptimization.IsPerimeterFrameBar(m,b)).Select(b=>b.Index));
  if(tag.StartsWith("X"))optional=new HashSet<int>(m.Bars.Where(b=>tag.StartsWith("XMR")&&b.Level!=0).Select(b=>b.Index));
  if(rep==0&&method==AspSolverKind.HybridGraph)File.WriteAllLines(tag+".optional",optional.OrderBy(x=>x).Select(x=>x.ToString()));
  if(results=="prepare")return;
  if(results!=null){
   foreach(string row in File.ReadLines(Path.Combine(results,"refined.csv")).Skip(1)){
    var v=row.Split(';');if(v[0]!=tag)continue;
    var active=new HashSet<int>();
    foreach(var b in m.Bars)b.Disabled=true;
    foreach(var line in File.ReadLines(Path.Combine(results,v[1]+".bars"))){
     var z=line.Split(' ').Select(double.Parse).ToArray(); var b=m.Bars[(int)z[0]];
     if(!active.Add(b.Index)||b.NodeA!=z[1]||b.NodeB!=z[2]||b.Level!=z[3]||(int)b.Role!=z[6])throw new Exception("geometry");
     var pipe=pipes.Single(q=>Math.Abs(q.Area-z[4])<1e-5&&Math.Abs(q.Inertia-z[5])<1e-3);
     b.Disabled=false;AspTrussOptimization.SetPipe(b,s,pipe);
    }
    var seed=new HashSet<int>(File.ReadLines(tag+"_"+v[5]+".bars").Select(x=>int.Parse(x.Split(' ')[0])));
    if(m.Bars.Where(b=>!b.Disabled).GroupBy(b=>b.Level).Any(g=>g.Select(b=>new {b.A,b.Iy}).Distinct().Count()>s.TrussPipeTypesPerLevel))throw new Exception("type cap");
    if(!active.IsSubsetOf(seed)||seed.Except(active).Any(x=>!optional.Contains(x)))throw new Exception("Forbidden topology");
    AspTrussOptimization.RestoreLoads(m,s,loads);
    if(Math.Abs(m.GetMassKg()-double.Parse(v[4]))>0.00001||!GraphComparison.Recheck(m,s))throw new Exception("invalid "+row);
    Console.WriteLine($"{tag};{v[1]};{m.GetMassKg():F6};{(s.IntactOnly?0:active.Count)};True");
   }
   return;
  }
  var sw=Stopwatch.StartNew();
  var run=AspTrussMethods.Get(method).Solve(m,s,-1,false,null,CancellationToken.None);
  sw.Stop();
  string id=tag+"_"+method;
  if(!run.Baseline.Converged){Console.WriteLine($"{tag};{lim};{rep};{method};;{run.SolverCalls};{sw.Elapsed.TotalSeconds:F7};;False;{run.SearchCompleted};;;");return;}
  AspTrussOptimization.RestoreLoads(m,s,loads);
  var bars=m.Bars.Where(b=>!b.Disabled).ToList();
  var env=new AspTrussEnvelope(m,run.Baseline,run.Scenarios,s);
  bool pass=GraphComparison.Recheck(m,s)&&run.Scenarios.Count==(s.IntactOnly?0:bars.Count)&&(lim==0||run.SolverCalls<=lim);
  double peak=run.Scenarios.Select(c=>c.Solution.MaxVerticalDisplacement).DefaultIfEmpty().Max();
  Console.WriteLine($"{tag};{lim};{rep};{method};{m.GetMassKg():F7};{run.SolverCalls};{sw.Elapsed.TotalSeconds:F7};{bars.Count};{pass};{run.SearchCompleted};{env.Importance.Max():F8};{run.Baseline.Service.MaxVerticalDisplacement:F6};{peak:F6}");
  if(!pass) throw new Exception(id+" failed");
  if(rep==0&&tag!="R5x5x0x0") {
   File.WriteAllLines(tag+".cat",pipes.Select(t=>$"{t.Area:R} {t.Inertia:R}"));
   File.WriteAllLines(id+".nodes",m.Nodes.Select(b=>$"{b.Index} {b.X:R} {b.Y:R} {b.Z:R} {(b.Fixed?1:0)} {loads[6*b.Index+2]:R} {b.ShortZ:R}"));
   File.WriteAllLines(id+".bars",bars.Select(b=>$"{b.Index} {b.NodeA} {b.NodeB} {b.Level} {b.A:R} {b.Iy:R} {(int)b.Role}"));
  }
 }
 static FModel Plate(AspFractalSettings s,int n,int h) {
  var m=new FModel();var faces=new List<AspLoadFace>();
  void bar(int a,int b,int g){var t=m.AddBar(a,b,g);t.Role=g==0?FBarRole.UpperChord:g==1?FBarRole.LowerChord:FBarRole.Diagonal;
   s.GetSection(out double A,out double I,out _,out _);s.SetBarSectionAndStiffness(t,A,I);}
  for(int l=0;l<2;l++){int N=n+1-l;
   for(int j=0;j<N;j++)for(int i=0;i<N;i++){var o=m.AddNode((i+l*.5)*30000/n,(j+l*.5)*30000/n,h*(1-l));int k=o.Index;
    o.Fixed=l==1&&(i==0||i==n-1||j==0||j==n-1);
    if(i>0)bar(k-1,k,l);if(j>0)bar(k-N,k,l);
    if(l==1){int r=j*(n+1)+i;foreach(var u in new[]{r,r+1,r+n+1,r+n+2})bar(k,u,2);faces.Add(new AspLoadFace{A=r,B=r+1,C=r+n+2,D=r+n+1});}
   }}
  foreach(var line in File.ReadAllLines("extra"+n+"_3.txt")){var v=line.Split(' ').Select(int.Parse).ToArray();bar(v[0],v[1],v[2]);}
  FractalGridBuilder.AssignLoads(m,faces,s,new FractalBuildResult{Model=m});
  return m;
 }
 static FModel Frame(string g,int n,int k,int failure,int limit,AspSolverKind method,out AspFractalSettings settings){
  bool own=g.StartsWith("F"); int step=3000, height=2120, span=n*step;
  int offset=(n==10)?6000:0;
  var s=new AspFractalSettings{TrussMode=true,TrussCheckSp16=true,TrussUseCatalog=true,TrussPipeTypesPerLevel=k,
   IntactOnly=failure==0,Solver=method,SeparateCombinations=true,IncludeSelfWeight=true,ExhaustiveWorkers=1,
   ExhaustiveSeconds=0,ExhaustiveRemoveOtherBars=own&&g!="FC"&&g!="FR"&&g!="FP",ExhaustiveUseFractalSeed=false,SolveLimit=limit,
   StructuralDepthMm=height,SnowLoad=true,PermanentLoadKPa=.1817/1.05,ServiceQ=.5,PermanentGamma=1.05,AreaLoadKPa=1.5,
   FailureSpanMm=18000,TrussDisplacementMm=18000/262.5,TrussResistanceMPa=240,BuildDownward=true,
   AllowedTrussPipes="60x3 70x3 76x3 83x2.5 89x2.5 102x3 108x3 114x3 133x3 159x4 193.7x4 219x5 244.5x5 273x6 325x6 377x8 426x9"};
  FModel m;
  bool support(double x,double y)=>(x==offset||x==span-offset)&&(y==offset||y==span-offset);
  if(own){
   s.Depth=g=="FD"?2:1;
   var ring=new[]{new FVec3(0,0,0),new FVec3(span,0,0),new FVec3(span,span,0),new FVec3(0,span,0)};
   var cuts=g=="FD"?ring:Enumerable.Range(0,n/2+1).Select(i=>new FVec3(i*6000,i*6000,0)).ToArray();
   var built=FractalGridBuilder.Build(ring,cuts,s);m=built.Model;
   foreach(var node in m.Nodes) node.Fixed=node.Z==0&&support(node.X,node.Y);
   foreach(var b in m.Bars)b.Level=b.Role==FBarRole.UpperChord?0:b.Role==FBarRole.LowerChord?1:2;
   if(g=="FR"||g=="FO"||(g=="FS"||g=="FT")){
    foreach(var b in m.Bars){
     var u=m.Nodes[b.NodeA];var v=m.Nodes[b.NodeB];
     if(b.PlanCrossing!=0){
      int col=(int)Math.Min(u.X,v.X)/step,row=(int)Math.Min(u.Y,v.Y)/step;
      if((g=="FS"||g=="FT")?b.PlanCrossing<0:(b.PlanCrossing>0)!=((row+col)%2==0))b.Disabled=true;
      b.PlanCrossing=0;
     }
     if(b.Role==FBarRole.Diagonal){
      var a=u.Z<v.Z?u:v;var e=u.Z<v.Z?v:u;
      bool keep=a.Y==e.Y?(e.X>a.X)==(a.Y!=span):a.X==e.X?(e.Y>a.Y)==(a.X!=0):e.X>a.X;
      if((g=="FS"||g=="FT")&&(a.X==0||a.X==span)&&(a.Y==0||a.Y==span))keep=true;
      if((g=="FS"||g=="FT")&&(e.X==0||e.X==span)&&(e.Y==0||e.Y==span))keep=false;
      if(g=="FT"&&a.Y==span-step&&a.X==span&&e.Y==span-step&&e.X==span-step)keep=true;
      if(g=="FT"&&a.Y==span-step&&a.X==span-step&&e.Y==span-step&&e.X==span)keep=false;
      if(!keep)b.Disabled=true;
     }
     b.CrossesAnother=false;
    }
   }
   if(g=="FP"){
    var chosen=new HashSet<int>(File.ReadLines(g+n+".keep").Select(int.Parse));
    foreach(var b in m.Bars){b.Disabled=!chosen.Contains(b.Index);b.PlanCrossing=0;b.CrossesAnother=false;}
    foreach(string line in File.ReadLines(g+n+".add")){
     var x=line.Split(' ').Select(int.Parse).ToArray();
     var b=m.Bars.FirstOrDefault(t=>(t.NodeA==x[0]&&t.NodeB==x[1])||(t.NodeA==x[1]&&t.NodeB==x[0]))??m.AddBar(x[0],x[1],2);
     b.Disabled=false;b.Role=FBarRole.Diagonal;
     s.GetSection(out double A,out double I,out _,out _);s.SetBarSectionAndStiffness(b,A,I);
    }
   }
   FractalGridBuilder.AssignLoads(m,built.LoadFaces,s,new FractalBuildResult{Model=m});
  }else{
   m=new FModel(); var faces=new List<AspLoadFace>();
   void bar(int a,int b,int group){
    var t=m.AddBar(a,b,group);t.Role=group==0?FBarRole.UpperChord:group==1?FBarRole.LowerChord:FBarRole.Diagonal;
    s.GetSection(out double A,out double I,out _,out _);s.SetBarSectionAndStiffness(t,A,I);}
   for(int j=0;j<=n;j++)for(int i=0;i<=n;i++){
    var node=m.AddNode(i*step,j*step,0);node.Fixed=support(node.X,node.Y);int a=node.Index;
    if(i>0)bar(a-1,a,0);if(j>0)bar(a-n-1,a,0);
    if(i<n&&j<n)faces.Add(new AspLoadFace{A=a,B=a+1,C=a+n+2,D=a+n+1});
   }
   bool alt=g.StartsWith("A");int[,] btm=new int[n,n];
   for(int j=0;j<n;j++)for(int i=0;i<n;i++){
    bool edge=i==0||j==0||i==n-1||j==n-1;
    if(alt&&!edge&&(i+j)%2==0)continue;
    int z=btm[i,j]=m.AddNode((i+.5)*step,(j+.5)*step,-height).Index;
    if(i>0&&(!alt||j==0||j==n-1))bar(z,btm[i-1,j],1);
    if(j>0&&(!alt||i==0||i==n-1))bar(z,btm[i,j-1],1);
    if(alt&&j>0&&(i+j)%2==1){
     if(i>0)bar(z,btm[i-1,j-1],1);
     if(i+1<n)bar(z,btm[i+1,j-1],1);
    }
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
   if(g.EndsWith("P")){
    foreach(string line in File.ReadLines(g+n+".add")){
     var x=line.Split(' ').Select(int.Parse).ToArray();bar(x[0],x[1],x[2]);
    }
   }
   FractalGridBuilder.AssignLoads(m,faces,s,new FractalBuildResult{Model=m});
  }
  if(m.Nodes.Count(b=>b.Fixed)!=4||m.Bars.Any(b=>b.NodeA==b.NodeB))throw new Exception("geometry");
  settings=s;return m;
 }
}
