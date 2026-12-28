using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace Reinforcement
{
    // Компилируется отдельно от Revit. Запуск из Verification/CheckSpace.ps1.
    internal static class VariatorSpaceChecks
    {
        private static void Close(string name,double a,double b,double tol=1e-7)
        {
            if(!(Math.Abs(a-b)<=tol*Math.Max(Math.Abs(b),1)))
                throw new Exception($"{name} {a:G12} vs {b:G12}");
            Console.WriteLine($"OK {name} {a:G8}");
        }

        private static void CheckEdgeEnds()
        {
            Close("edge lock default",new DjOptions().LockEdgeEnds?1:0,1);
            var contour=new[]{new SlabPoint(0,0),new SlabPoint(6000,0),new SlabPoint(6000,4000),
                new SlabPoint(3500,4000),new SlabPoint(3500,3000),new SlabPoint(0,3000)};
            DjAxis Axis(double x,double y,double u,double v)
            {
                var axis=new DjAxis(new SlabPoint(x,y),new SlabPoint(u,v),250){Pylon=true};
                axis.CheckEdge(contour);
                return axis;
            }
            var start=Axis(950,0,950,1450);
            start.SetLane(-900,2100);
            Close("edge start",start.EdgeEnd,-1);
            var extended=start.Lane.Fit(2100,1000);
            Close("extend inside",extended.At(-1050).Y,0);
            Close("keep transverse coordinate",extended.Center.X,950);
            Close("reject shortening",start.Lane.Fit(1200,0)==null?1:0,1);
            Close("reject beyond lane",start.Lane.Fit(3100,0)==null?1:0,1);
            var end=Axis(2600,1500,2600,3000);
            end.SetLane(-2200,1100);
            Close("edge finish",end.EdgeEnd,1);
            Close("edge finish extended",end.Lane.Fit(2000,-700).At(1000).Y,3000);
            Close("both ends fixed",Axis(2000,0,2000,3000).Fixed?1:0,1);
            Close("parallel near side",Axis(1000,30,2000,30).EdgeEnd,0);
            Close("inner pylon",Axis(2200,800,2200,2150).EdgeEnd,0);
            Close("reentrant corner",Axis(3500,3400,5200,3400).EdgeEnd,-1);
            Close("outer tolerance",Axis(500,50,500,1300).EdgeEnd,-1);
            Close("past tolerance",Axis(500,51,500,1300).EdgeEnd,0);
            Close("oblique crossing",Axis(1000,0,2000,1000).EdgeEnd,0);
            var free=new DjAxis(new SlabPoint(0,0),new SlabPoint(1200,0),250){Pylon=true};
            free.SetLane(-600,2200);
            Close("off permits shortening and shift",free.Lane.Fit(800,500).Center.X,1900);
        }

        private static void CheckRebuild()
        {
            // Две разные расстановки внутренних Дж при одной архитектуре должны дать одинаковый поиск.
            var slab=new SlabRegion{MinX=0,MinY=0,MaxX=9000,MaxY=6000,AreaMm2=54000000};
            var a=new SlabPoint(0,0);var b=new SlabPoint(9000,0);
            var c=new SlabPoint(9000,6000);var d=new SlabPoint(0,6000);
            slab.FaceTriangles.Add(new SlabTriangle2{A=a,B=b,C=c});
            slab.FaceTriangles.Add(new SlabTriangle2{A=c,B=d,C=a});
            var edgeData=new DjInput{Plate=slab,Options=new DjOptions{Mode=DjMode.Replace}};
            DjAxis Edge(double from,double to,double y=0)=>new DjAxis(new SlabPoint(from,y),new SlabPoint(to,y),250);
            edgeData.Replaced.Add(Edge(1200,2600));
            edgeData.PrepareLanes();
            var checker=new DjSearch(edgeData,CancellationToken.None);
            Close("facade within former strip",checker.FitsFootprint(Edge(2500,1400))?1:0,1);
            Close("facade past former strip",checker.FitsFootprint(Edge(1600,2700))?1:0,0);
            Close("facade outward shift",checker.FitsFootprint(Edge(1400,2500,-10))?1:0,0);
            edgeData.Options.ContinueBrick=false;
            Close("facade disabled",checker.FitsFootprint(Edge(1400,2500))?1:0,0);
            edgeData.Options.ContinueBrick=true;
            slab.Openings.Loops.Add(new List<SlabPoint>{new SlabPoint(1800,50),new SlabPoint(2200,50),new SlabPoint(2200,200),new SlabPoint(1800,200)});
            Close("facade opening",checker.FitsFootprint(Edge(1400,2500))?1:0,0);
            slab.Openings.Loops.Clear();
            var cfg=new DjOptions{Mode=DjMode.Replace,LockEdgeEnds=true,ContinueBrick=false,Limit=3,Floors=10,Load=4.5,
                Thicknesses=new[]{220},Lengths=new[]{1000,1200,1600},Stress=7.3,Step=400,SpanFactor=25,
                BottomWidth=300,Concrete="B25",Budget=3000};
            var data=new DjInput{Options=cfg,Plate=slab};
            foreach(int y in new[]{400,5600})
                data.Supports.Add(new DjAxis(new SlabPoint(5500,y),new SlabPoint(8700,y),200){Fixed=true,Id=y});
            var pin=new DjAxis(new SlabPoint(1000,0),new SlabPoint(1000,1200),250){Pylon=true,Id=12};
            pin.CheckEdge(new[]{a,b,c,d});
            pin.SetLane(-600,1800);
            data.Existing.Add(pin);
            data.Rails.Add(new DjAxis(new SlabPoint(700,4900),new SlabPoint(4300,4900),250));
            data.Rails.Add(new DjAxis(new SlabPoint(4000,400),new SlabPoint(4000,4000),250));
            List<DjVariant> RunAt(int y)
            {
                data.Replaced.Clear();
                data.Replaced.Add(new DjAxis(new SlabPoint(2400,y),new SlabPoint(3400,y),250){Id=13,Pylon=true});
                var results=new DjSearch(data,CancellationToken.None).Run(_=>{});
                var original=results.Single(x=>x.Baseline);
                Close("reference retains interior "+y,original.Layout.Single(p=>p.Id==13).Center.Y,y);
                var trials=results.Where(x=>!x.Baseline).ToList();
                if(trials.Count==0 || !trials.Any(x=>x.Layout.Any(p=>p.Id==0)))throw new Exception("No generated interior");
                foreach(var trial in trials)
                {
                    if(trial.Layout.Any(p=>p.Id==13) || trial.Layout.Count(p=>p.Id==0)>cfg.Limit ||
                        trial.Layout.Count(p=>!p.Pylon)!=2)throw new Exception("Invalid replacement");
                    var kept=trial.Layout.Single(p=>p.Id==12);
                    if(kept.Length<1199.99 || Math.Abs(kept.At(-kept.Length/2).Y)>.01) throw new Exception("Moved edge");
                }
                return trials;
            }
            var first=RunAt(1600);
            var second=RunAt(3600);
            Close("same alternatives",second.Count,first.Count);
            for(int i=0;i<first.Count;i++)
            {
                Close("independent rank "+i,first[i].Cost,second[i].Cost);
                if(!first[i].Layout.Zip(second[i].Layout,DjChanges.Same).All(x=>x)
                    || first[i].Layout.Count!=second[i].Layout.Count)throw new Exception("Old interior affected search");
            }
        }

        private static void CheckBrick()
        {
            DjAxis Segment(double a,double b,double y=0,double w=250) =>
                new DjAxis(new SlabPoint(a,y),new SlabPoint(b,y),w);
            DjInput Sample(bool use)
            {
                var model=new DjInput {Options=new DjOptions{Mode=DjMode.Replace,ContinueBrick=use}};
                model.Rails.AddRange(new[]{Segment(5000,3000),Segment(0,1000),Segment(1900,2400),Segment(0,5000,300)});
                model.Replaced.AddRange(new[]{Segment(1000,1900),Segment(3000,2400),Segment(5000,6000,0,200)});
                return model;
            }
            var on=Sample(true);
            on.PrepareLanes();
            Close("connected across two pylons",on.Rails.Count,2);
            Close("full continuous run",on.Rails.Single(p=>p.Center.Y==0).Length,5000);
            Close("skip other width",on.Infill.Count,2);
            Close("no starting supports",on.Existing.Count+on.Supports.Count,0);
            Close("cross old boundary",on.Rails.Single(p=>p.Center.Y==0).Fit(2100,0).Length,2100);
            var off=Sample(false);
            off.PrepareLanes();
            Close("brick disabled",off.Rails.Count,4);
            Close("no inferred strips",off.Infill.Count,0);
            var door=Sample(true);
            door.Blocked.Add(Segment(1200,1750));
            door.PrepareLanes();
            Close("door breaks run",door.Rails.Count,3);
            Close("clear opening",door.Rails.Count(a=>a.Center.Y==0 && a.Distance2(new SlabPoint(1500,0))<1),0);
            var blocked=Sample(true);
            blocked.Blocked.AddRange(blocked.Replaced);
            blocked.PrepareLanes();
            Close("inserts exclude occupancy",blocked.Infill.Count,0);
        }

        public static void Main()
        {
            CheckEdgeEnds();
            CheckRebuild();
            CheckBrick();
            var defaults=new DjOptions().Rigidity;
            Close("default plate",defaults.PlateFactor,.30);
            Close("default vertical",new DjSpaceInput().Rigidity.VerticalFactor,.48);
            double BaseFor(string title)=>DjRigidity.Preset(DjRigidity.Identify(title)).BaseKnMm;
            Close("general",BaseFor("КР_Другой дом"),0);
            Close("Shakhterov",BaseFor("КР_Шахтёров_Корпус 3_отсоединено"),32000);
            Close("Shakhterov short",BaseFor("Шахтеров 3"),32000);
            Close("Solar",BaseFor("КР_Солнечный ДСК_Дом 5_1_отсоединено"),8000);
            Close("Solar dot",BaseFor("Солнечный 5.1"),8000);
            Close("other Solar",BaseFor("КР_Солнечный ДСК_Дом 5_10"),0);
            Close("other Shakhterov",BaseFor("Шахтеров 3.1"),0);
            Close("ambiguous",BaseFor("Шахтеров 3 и Солнечный 5.1"),0);
            Close("nominal",DjRigidity.Preset(DjProfile.Nominal).VerticalFactor,1);
            const int n=10;
            var mesh=new SlabFeMesh{MaxX=3000,MaxY=3000,DxMm=300,DyMm=300};
            for(int j=0;j<=n;j++)for(int i=0;i<=n;i++)
            {
                int k=j*(n+1)+i;
                mesh.Nodes.Add(new SlabFeNode{I=i,J=j,Index=k,X=i*300,Y=j*300});
                if(i<n && j<n)mesh.Elements.Add(new SlabFeQuad{Index=mesh.Elements.Count,Nodes=new[]{k,k+1,k+n+2,k+n+1}});
            }
            var center=mesh.Nodes.Count/2;
            var contact=Enumerable.Repeat(-1,mesh.Nodes.Count).ToArray();
            contact[center]=0;
            var supports=new SlabSupportSet{Rigid=new bool[contact.Length],Hinged=new bool[contact.Length],RigidNodeCount=1,IsStable=true};
            supports.Rigid[center]=true;
            var layout=new List<DjAxis>{new DjAxis(new SlabPoint(1000,1500),new SlabPoint(2000,1500),250){Pylon=true}};
            var opt=new DjSpaceInput{Rigidity=DjRigidity.Preset(DjProfile.Nominal),Floors=1,Level=1,H=3000,E=30000,Direction=0,BottomWidth=250,Pressure=1};
            var plate=new SlabArmOptions{LoadKnPerM2=0,IncludeSelfWeight=false};
            var concrete=SlabMaterialTable.Get("B25");
            var steel=SlabRebarTable.Get("A500C");
            SlabArmResult Run(out DjSpace frame)
            {
                frame=new DjSpace(mesh,layout,contact,opt,CancellationToken.None);
                var r=SlabPlateSolver.Solve(mesh,supports,plate,opt.Rigidity.Plate(concrete),steel,spatialSolve:frame.Solve);
                if(!r.Success || !r.IsSpatial)throw new Exception(r.Message);
                return r;
            }
            var result=Run(out var x);
            double h=opt.H,A=250000,E=opt.E,I=A*1e6/12,G=E/2.4,F=4500;
            double rot=F*h*h/(2*E*I);
            Close("cantilever X",x.Levels[1][0],F*h*h*h/(3*E*I)+F*h/(5.0/6*G*A));
            Close("slope X",x.Levels[1][4],rot*1000);
            Close("rigid tilt",result.W[n]-result.W[0],rot*3000);
            Close("zero bending",result.MaxMx,0,1e-5);
            Close("wind force",x.Lateral,9);
            Close("wind moment",x.Overturn,13.5);
            opt.FlexibleJoint=true;
            var tilt=Run(out var flex);
            Close("joint tilt",tilt.W[n]-tilt.W[0],rot*3000);
            Close("joint no parasitic bending",tilt.MaxMx,0,1e-5);
            Close("joint wind equilibrium",flex.Balance,0,1e-6);
            opt.FlexibleJoint=false;
            opt.Direction=3;
            Run(out var y);
            Close("cantilever -Y",y.Levels[1][1],-F*h*h*h/(3*E*I/16)-F*h/(5.0/6*G*A));
            opt.Offset=1.2;
            Run(out var twist);
            Close("torque",twist.Torque,-10.8);
            if(!(twist.Levels[1][2]<0))throw new Exception("torsion sign");
            opt.Pressure=0;opt.Floors=8;opt.Level=5;opt.BottomWidth=300;
            plate.LoadKnPerM2=3;
            result=Run(out var z);
            double expected=27000*h/E*(8.0/300000+(7+6+5+4)/A);
            Close("shortening",result.W[center],expected);
            Close("bottom reaction",z.Forces[1][0],216);
            Close("storey 5 reaction",z.Forces[5][0],108);
            Close("symmetry",z.Levels[5][0],0);
            var direct=SlabPlateSolver.Solve(mesh,supports,plate,concrete,steel);
            if(!direct.Success)throw new Exception(direct.Message);
            Close("condensed vs full Q4",result.W.Zip(direct.W,(a,b)=>Math.Abs(a-b-expected)).Max(),0);
            Close("moments vs full Q4",result.Mx.Zip(direct.Mx,(a,b)=>Math.Abs(a-b)).Max(),0,.0001);
            opt.FlexibleJoint=true;
            var linked=Run(out var elastic);
            Close("contact compression",linked.W[center]-expected,27000/(E*1000));
            Close("contact reaction",elastic.Forces[1][0],216);
            var refined=DjSpatialMesh.Refine(mesh,layout,DjRefinement.Pylons);
            if(refined.Elements.Count<=100 || !SlabSupportBuilder.IsConnected(refined))
                throw new Exception("no local refinement");
            Close("source unchanged",mesh.Nodes.Count,121);
            Close("refined area",refined.Elements.Sum(el=>refined.Area(el.Index)),9e6);
            var edges=new Dictionary<(int,int),int>();
            foreach(var el in refined.Elements)
            for(int side=0;side<4;side++)
            {
                int i=el.Nodes[side],j=el.Nodes[(side+1)%4];
                var edge=i<j?(i,j):(j,i);
                edges.TryGetValue(edge,out int hits);
                edges[edge]=hits+1;
            }
            foreach(var edge in edges)
            {
                var a=refined.Nodes[edge.Key.Item1];var b=refined.Nodes[edge.Key.Item2];
                bool boundary=(a.X==b.X && (a.X==0 || a.X==3000)) || (a.Y==b.Y && (a.Y==0 || a.Y==3000));
                if(edge.Value!=(boundary?1:2))throw new Exception("unmatched edge");
            }
            var refinedSupports=DjSpatialMesh.Contact(refined,layout,new DjOptions(),out var attached);
            var house=new DjSpace(refined,layout,attached,opt,CancellationToken.None);
            var refinedPlate=SlabPlateSolver.Solve(refined,refinedSupports,plate,concrete,steel,spatialSolve:house.Solve);
            if(!refinedPlate.Success)throw new Exception(refinedPlate.Message);
            Close("refined equilibrium",house.Forces[1][0],216);
            opt.FlexibleJoint=false;
            var windPlate=new SlabArmOptions{LoadKnPerM2=3,IncludeSelfWeight=true,BarDiameterMm=8};
            var braces=new List<DjAxis>{
                new DjAxis(new SlabPoint(300,600),new SlabPoint(1200,600),250){Pylon=true},
                new DjAxis(new SlabPoint(2400,1500),new SlabPoint(2400,2700),250){Pylon=true}};
            var set8=DjSpatialMesh.Contact(mesh,braces,new DjOptions(),out var tags8);
            var cfg8=new DjSpaceInput{Floors=5,Level=3,H=3200,E=30000,MemberWeight=true,FlexibleJoint=true,JoinWalls=true,
                Rigidity=new DjRigidity(.3,.48,8000),BottomWidth=300,
                Sweep=Enumerable.Range(0,4).Select(i=>new DjSpaceInput.WindDirection{Force=18+2*i,Center=.55+i*.01,Eccentricity=.12*i}).ToArray()};
            var plate8=cfg8.Rigidity.Plate(concrete);
            var machine=new DjSpace(mesh,braces,tags8,cfg8,CancellationToken.None);
            var envelope=machine.Envelope(set8,windPlate,plate8,steel,null);
            if(!envelope.Success)throw new Exception(envelope.Message);
            double errAs=0,errM=0;
            var actual=envelope.Wind.Before.Select(vals=>(double[])vals.Clone()).ToArray();
            for(int d=0;d<4;d++)
            {
                var other=new DjSpace(mesh,braces,tags8,cfg8.ForDirection(d,cfg8.Sweep[d]),CancellationToken.None);
                var check8=SlabPlateSolver.Solve(mesh,set8,windPlate,plate8,steel,spatialSolve:other.Solve);
                if(!check8.Success)throw new Exception(check8.Message);
                for(int el=0;el<mesh.Elements.Count;el++)
                {
                    errM=Math.Max(errM,Math.Abs(envelope.Wind.Cases[d].Moments[0][el]-check8.Mx[el]));
                    for(int j=0;j<4;j++)actual[j][el]=Math.Max(actual[j][el],check8.Areas(j)[el]);
                }
            }
            for(int j=0;j<4;j++)for(int el=0;el<mesh.Elements.Count;el++)
                errAs=Math.Max(errAs,Math.Abs(actual[j][el]-envelope.Areas(j)[el]));
            Close("five cases As",errAs,0); Close("reuse condensed plate",errM,0,.00001);
            opt.MemberWeight=true;
            Run(out var weight);
            Close("member weight",weight.Forces[1][0],216+25*3*(.30+7*.25));
            Close("equilibrium",weight.Balance,0);
            opt.Rigidity=new DjRigidity(.5,.6,100);
            var soft=Run(out var spring);
            Close("material unchanged",concrete.Eb,30000);
            Close("strength unchanged",opt.Rigidity.Plate(concrete).Rb,concrete.Rb);
            Close("base reaction",spring.Forces[1][0],weight.Forces[1][0]);
            double settlement=weight.Forces[1][0]/100;
            Close("base settlement with member weight",spring.Levels[0][3],settlement);
            Close("series shortening",soft.W[center],settlement+weight.Levels[5][3]/.6);
            Close("plate flexibility",soft.W[0]-soft.W[center],2*(result.W[0]-result.W[center]));
            Close("spring equilibrium",spring.Balance,0);
            var simple=new DjOptions{Rigidity=opt.Rigidity,Level=5,Floors=8,BottomWidth=300,StoreyMm=h,ModulusMpa=E};
            Close("equivalent support",27000/DjSupportModel.Stiffness(simple,layout[0],300000),expected/.6+216.0/100);
            Close("area share",opt.Rigidity.Foot(layout[0],300,750000),40000);
            opt.BottomWidth=250;
            opt.MemberWeight=false;
            var uniform=Run(out var constant);
            Close("same width, spring only once",uniform.W[center],216.0/100+27000*h/(E*.6*A)*(8+7+6+5+4));
            bool invalid=false;
            try{new DjRigidity(1,1,-1);}catch(ArgumentException){invalid=true;}
            if(!invalid)throw new Exception("negative stiffness");
            Console.WriteLine("OK invalid stiffness");
            // Неравные высоты, распределённая нагрузка и равнодействующая.
            opt.HeightsMm=DjSpaceInput.ParseHeights("3200 2*3000 2050",4);
            opt.Floors=4;opt.Level=2;opt.ForceKn=100;opt.Direction=1;opt.Offset=1.1;
            opt.MemberWeight=true;
            opt.CenterRatio=DjSpaceInput.ParseCenter("59%",opt.TotalHeight);
            Run(out var profiled);
            Close("total height",opt.TotalHeight,11.25);
            Close("center in metres",DjSpaceInput.ParseCenter("6,6375",opt.TotalHeight),.59);
            Close("wind nodal sum",profiled.WindNodesN.Sum(),-100000);
            Close("base torque",profiled.Torque,110);
            Close("resultant moment",profiled.Overturn,-663.75);
            double arm=0,windMoment=0;
            for(int j=1;j<=4;j++)
            {
                arm+=opt.Height(j)/1000;
                windMoment+=arm*profiled.WindNodesN[j]/1000;
            }
            Close("wind first moment",windMoment,profiled.Overturn);
            Close("weight varying heights",profiled.Vertical,4*27+25*.25*11.25);
            Close("variable balance",profiled.Balance,0);
            opt.ForceKn=0;opt.Pressure=100/(3*opt.TotalHeight);
            Run(out var distributed);
            Close("pressure vs force",distributed.Levels[4][0],profiled.Levels[4][0]);
            opt.CenterRatio=.5;
            Run(out var uniformWind);
            Close("uniform profile base",uniformWind.WindNodesN[0],-100000*1.6/11.25);
            bool Reject(Action input)
            {
                try{input();return false;}catch(ArgumentException){return true;}
            }
            if(!Reject(()=>DjSpaceInput.ParseHeights("1*3000",2)) ||
               !Reject(()=>DjSpaceInput.ParseHeights("0*3000",1)) ||
               !Reject(()=>DjSpaceInput.ParseCenter("75%",20)))
                throw new Exception("wind validation");
            Console.WriteLine("OK wind validation");
            var walls=new List<DjAxis>{
                new DjAxis(new SlabPoint(600,900),new SlabPoint(2400,900),200),
                new DjAxis(new SlabPoint(600,1000),new SlabPoint(600,2400),200)};
            int[] tags=Enumerable.Repeat(-1,mesh.Nodes.Count).ToArray();
            tags[3*11+5]=0;tags[6*11+2]=1;
            DjSpace Paired(bool coupled)
            {
                opt.JoinWalls=coupled;
                var frame=new DjSpace(mesh,walls,tags,opt,CancellationToken.None);
                var set=new SlabSupportSet{Rigid=tags.Select(i=>i>=0).ToArray(),Hinged=new bool[tags.Length],RigidNodeCount=2,IsStable=true};
                var r=SlabPlateSolver.Solve(mesh,set,plate,opt.Rigidity.Plate(concrete),steel,spatialSolve:frame.Solve);
                if(frame.Levels==null)throw new Exception(r.Message);
                return frame;
            }
            var split=Paired(false);
            var joined=Paired(true);
            Close("wall joint",joined.JointCount,1);
            Close("same weight",split.Vertical,joined.Vertical);
            Close("coupled balance",joined.Balance,0);
            double Gap(DjSpace frame)
            {
                var u=frame.Levels[2];
                return Math.Abs(u[3]-.9*u[4]-u[6]+.8*u[8]);
            }
            if(!(Gap(joined)<Gap(split)))throw new Exception("wall gap");
            Console.WriteLine("OK reduced slip");
            walls[1].Pylon=true;
            Close("exclude pylon",new DjSpace(mesh,walls,tags,opt,CancellationToken.None).JointCount,0);
            walls[1]=new DjAxis(new SlabPoint(600,1050),new SlabPoint(600,2400),200);
            Close("opening not bridged",new DjSpace(mesh,walls,tags,opt,CancellationToken.None).JointCount,0);
            opt.JoinWalls=false;
            bool cancelled=false;
            try
            {
                var c=new DjSpace(mesh,layout,contact,opt,new CancellationToken(true));
                SlabPlateSolver.Solve(mesh,supports,plate,concrete,steel,spatialSolve:c.Solve);
            }
            catch(OperationCanceledException){cancelled=true;}
            if(!cancelled)throw new Exception("cancellation");
            Console.WriteLine("OK cancellation");
            var geometry=new DjInput();
            DjAxis Dj(long id,double start,double end)=>new DjAxis(
                new SlabPoint(start,500),new SlabPoint(end,500),250){Id=id,Pylon=true};
            geometry.Existing.AddRange(new[]{Dj(1,0,1200),Dj(2,2000,3000),Dj(3,4000,5500)});
            var trial=new DjVariant{Layout=new List<DjAxis>{Dj(1,1200,0),Dj(2,2400,3400),Dj(0,6000,7200)}};
            var changes=new DjChanges(geometry,trial);
            Close("old locations",changes.Removed.Count,2);
            Close("new locations",changes.Proposed.Count,2);
            geometry.Replaced.AddRange(geometry.Existing);
            geometry.Existing.Clear();
            trial.Layout[0].Id=0;
            changes=new DjChanges(geometry,trial);
            Close("unchanged footprint in replace mode",changes.Removed.Count,2);
            Close("coincident new kept",changes.Proposed.Count,2);
            trial.Layout[0]=Dj(0,0,1400);
            changes=new DjChanges(geometry,trial);
            Close("length change",changes.Proposed.Count,3);
        }
    }
}
