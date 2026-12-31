using System;
using System.Linq;
using System.Collections.Generic;
using static Reinforcement.WallScheme;
// Отдельная проверка геометрии без Revit. Скомпилировать с WallScheme.cs.
internal static class WallSchemeTests
{
    static int checks;
    static void Check(bool ok,string label){ if(!ok)throw new Exception(label);checks++; }
    public static void Main()
    {
        var s=new Settings{ Bars=true,Fields=true,Staples=true,Doors=true,Holes=true,Ends=true,Continue=true,
            Step=200,Dense=100,Rows=3,Edge=50,Extension=500,Limit=800,Lap=600,SideStep=100,EndStep=200,
            CapStep=200,SideMark="Ск1",CapMark="Ск2",StartClear=20,EndClear=40,SideExtra=70,CapExtra=30,Overhang=50,TopExtra=200 };
        var wall=new Box(-17900,-12120,-4750,-400);
        var cut=new Box(-13550,-12650,-3250,-2750);
        var holes=new List<Box>{cut};
        var up=new List<Box>();
        List<Item> Run()=>Build(wall,holes,up,s,msg=>{});
        var items=Run();
        Check(items.Count(i=>i.Role==Kind.Side)==4,"Ends and sides");
        Check(items.Count(i=>i.Role==Kind.Side && i.Step==100 && i.Span==640)==2,"Sk1");
        Check(items.Count(i=>i.Role==Kind.Cap && i.Span==960)==2,"Sk2");
        Check(items.Single(i=>i.Role==Kind.Cap && i.Y>cut.T).Direction==1,"Upper staple points up");
        Check(items.Single(i=>i.Role==Kind.Cap && i.Y<cut.B).Direction==-1,"Lower staple points down");
        Check(items.Count(i=>i.Role==Kind.Field && i.Span==1000 && i.Length==1460)==1,"Below hole");
        Check(items.Count(i=>i.Role==Kind.Field && i.Length==2530)==1,"Above hole");
        Check(items.All(i=>i.Role!=Kind.Bar || !i.Vertical || !cut.InsideX(i.X) || i.Y2<=cut.B || i.Y>=cut.T),"No vertical through hole");
        cut.B=wall.B;
        Check(Run().Count(i=>i.Role==Kind.Cap)==1,"No cap below door");
        s.Doors=false;
        Check(!Run().Any(i=>i.Role==Kind.Cap || (i.Role==Kind.Side && i.Step==100)),"Door disabled");
        s.Doors=true;s.Ends=false;s.Bars=false;
        Check(Run().Count==3,"Staples only");
        s.Bars=true;s.Staples=false;holes.Clear();s.TopExtra=0;
        up.Add(new Box(-17900,-15500,-180,420));
        items=Run();
        Check(items.Count==2 && items.All(i=>i.Role==Kind.Field),"Split at change of upper wall");
        Check(items.Any(i=>i.Y==420 && i.Length==5170),"Top of slab plus lap");
        Check(items.Any(i=>i.Y==-400 && i.Length==4350),"No wall above");
        s.Continue=false;up.Clear();s.Fields=false;
        Check(Run().All(i=>i.Role==Kind.Bar && i.Vertical && i.Y2==-400),"Individual");
        s.Step=0;Check(s.Check()!=null,"Invalid step");
        s.Step=200;s.Fields=true;s.UseReleases=true;
        var rows=Enumerable.Range(0,29).SelectMany(k=>new[]{(wall.L+90+k*200,-60.0),(wall.L+90+k*200,60.0)}).ToList();
        rows.Add(rows[0]);rows.Add((wall.L+1000,126));rows.Add((wall.R+10,10));
        var stations=Stations(wall,250,rows,msg=>{});
        Check(stations.Count==29 && stations.All(p=>p.N==2),"Both faces, duplicate and outside");
        holes.Add(new Box(-13550,-12650,-3250,-2750));
        List<Item> Loaded()=>Build(wall,holes,up,s,msg=>{},stations);
        items=Loaded();
        var field=items.Where(i=>i.Role==Kind.Field).ToList();
        Check(field.Count==3 && field.Sum(i=>i.Count)==30,"22 + 4 + 4");
        var xs=field.SelectMany(i=>Enumerable.Range(0,i.Count).Select(k=>i.X2+(k+0.5)*i.Step))
            .Concat(items.Where(i=>i.Role==Kind.Bar && i.Vertical).Select(i=>i.X)).Distinct().OrderBy(x=>x);
        Check(xs.SequenceEqual(stations.Select(p=>p.X)),"All release coordinates preserved");
        s.Fields=false;
        Check(Loaded().Count(i=>i.Role==Kind.Bar && i.Vertical && i.Count==2)==33,"Individual with opening");
        holes.Clear();s.Fields=true;
        stations=new List<(double X,int N)>{(wall.L+65,1),(wall.L+165,2),(wall.L+386,2)};
        Check(Loaded().Select(a=>a.X).SequenceEqual(stations.Select(p=>p.X)),"Irregular spacing");
        bool failed=false;
        try{Run();}catch(InvalidOperationException){failed=true;}
        Check(failed,"No silent fallback");
        s.UseReleases=false;s.Background=true;s.Bends=true;s.Tags=true;s.Bars=false;
        s.BendStep=100;s.BendRise=195;s.BendMark="М1";s.BackgroundStep=200;
        up.Add(new Box(wall.L,wall.L+2500,0,600));
        holes.Add(new Box(-13550,-12650,-3250,-2750));
        items=Run();
        var bend=items.Single(i=>i.Role==Kind.Bend);
        Check(bend.X2==wall.L+2500 && bend.Y==-205 && bend.Mark=="М1","G outside upper only");
        var bg=items.Where(i=>i.Role==Kind.Background).ToList();
        Check(bg.Count==4 && bg.All(i=>i.Direction==-1 && i.Vertical),"Background zones");
        var opening=holes[0];
        Check(bg.All(i=>Enumerable.Range(0,i.Count).All(k=>{
            var z=i.Y+(k+0.5)*i.Step;
            return z<=opening.B-s.Edge || z>=opening.T+s.Edge || i.X<=opening.L-s.Edge || i.X-i.Length>=opening.R+s.Edge;
        })),"No rows inside cut");
        up.Clear();up.Add(new Box(wall.L,wall.R,0,600));
        Check(Run().All(i=>i.Role!=Kind.Bend),"Upper wall spans whole wall");
        s.BackgroundStep=0;Check(s.Check()!=null,"Invalid background step");
        s.Background=false;s.Bends=false;s.Staples=true;s.Ends=true;s.Bars=false;
        holes.Clear();up.Clear();
        holes.Add(new Box(wall.L,wall.L+900,-3250,-2750));
        var sides=Run().Where(i=>i.Role==Kind.Side).ToList();
        Check(sides.Count==4 && sides.Count(i=>i.X==wall.L+50)==2,"Split side at edge cut");
        Check(sides.All(i=>i.X!=wall.L+50 || i.Y2<=-3250 || i.Y>=-2750),"No side across void");
        foreach(var i in sides)
        {
            double target=i.X;
            i.LocateSideLine(500);
            Check(i.X==i.X2 && i.X-i.Direction*500==target,"Circle at target on both sides");
        }
        var row=new Item{Role=Kind.Field,X=0,X2=3600,Length=4550};
        var top=new Item{Role=Kind.Bend,X=0,X2=3600};
        Check(row.DisplayOffset(true,true)<1800 && top.DisplayOffset(true,true)>1800,"Field left, bend right");
        Check(row.DisplayOffset(true,true)+row.DisplayOffset(true,false)==3600,"Reversed axis");
        Check(row.DisplayOffset(false,true)==1800 && row.TextOffset(false)==2275,"Centered option");
        Check(row.TextOffset(true)>2275 && row.TextOffset(true)<4550,"Anchor goes below middle");
        var cap=new Item{Role=Kind.Cap,X=0,X2=960,Direction=1};
        var topCap=cap.DisplayOffset(true,true);
        cap.Direction=-1;
        Check(topCap>480 && cap.DisplayOffset(true,true)<480,"Stagger caps");
        cap.X2=260;
        var upperCap=new Item{Role=Kind.Cap,X=260,X2=0,Y=240,Y2=240,Direction=1};
        ArrangeSymbols(new List<Item>{upperCap,cap},50);
        Check(cap.DisplayOffset(true,true)==95 && upperCap.DisplayOffset(true,true)==165,"Short pair on Stm1");
        cap.X2=220;
        Check(cap.DisplayOffset(true,true)==110,"Short spans remain centered");
        var others=new List<Item>{row,top,new Item{Role=Kind.Bar,X=1260,X2=1260,Y=-4000,Y2=0}};
        ArrangeSymbols(others,50);
        Check(Math.Abs(row.DisplayOffset(true,true)-1260)>=200,"Avoid existing bar");
        Check(row.DisplayOffset(true,true)<1800 && top.DisplayOffset(true,true)>1800,"Stay opposite");
        Check(row.X==0 && row.X2==3600 && row.Length==4550,"Only graphics move");
        Check(row.DisplayOffset(false,true)==1800,"Uncheck after arranging");
        double saved=row.DisplayOffset(true,true);
        ArrangeSymbols(others,50);
        Check(row.DisplayOffset(true,true)==saved,"Deterministic arrangement");
        var left=new Item{Role=Kind.Side,X=0,X2=0,Y=0,Y2=4350,Direction=1};
        var right=new Item{Role=Kind.Side,X=4000,X2=4000,Y=0,Y2=4350,Direction=-1};
        var horizontal=new Item{Role=Kind.Background,X=4000,X2=4000,Y=0,Y2=4350,Length=4000};
        ArrangeSymbols(new List<Item>{left,right,horizontal},50);
        Check(left.DisplayOffset(true,true)<horizontal.DisplayOffset(true,true) &&
            right.DisplayOffset(true,true)>horizontal.DisplayOffset(true,true),"Stagger on both ends");
        var bgStm=new Item{Role=Kind.Background,X=-4460,X2=-4460,Y=-4775,Y2=-375,Length=3520};
        var fieldStm=new Item{Role=Kind.Field,X=-4410,X2=-8010,Y=-200,Y2=-200,Length=4550};
        Check(bgStm.OffsetIncreases(-3081,2706)==false,"Background measured from upper end");
        Check(fieldStm.OffsetIncreases(-5670,2340)==true,"Field measured from left end");
        Check(fieldStm.OffsetIncreases(-6210,1800)==null,"Ambiguous center");
        ArrangeSymbols(new List<Item>{bgStm,fieldStm},50);
        Check(Math.Abs(fieldStm.PointX-bgStm.PointX)>=400 && Math.Abs(fieldStm.PointY-bgStm.PointY)>=400,"Crossing markers on Stm1");
        Check(bgStm.Y2-bgStm.DisplayOffset(true,false)==bgStm.PointY,"Reversed background parameter");
        Check(fieldStm.TextOffset(false)==2275 && bgStm.DisplayOffset(false,false)==2200,"Disable both offsets");
        var narrow=new Item{Role=Kind.Background,X=4000,X2=4000,Y=0,Y2=200,Length=2200,FixedAlong=100};
        var locked=new Item{Role=Kind.Side,X=3200,X2=3200,Y=0,Y2=200,FixedAlong=100,MeasuredAcross=3164};
        ArrangeSymbols(new List<Item>{narrow,locked},50);
        Check(narrow.PointY==100 && Math.Abs(narrow.PointX-locked.PointX)>=400,"Move annotation on short distribution");
        Check(locked.PointX==3164 && locked.PointY==100,"Respect existing points");
        foreach(double width in new[]{260.0,310,450,590,930,960})
        {
            var a1=new Item{Role=Kind.Cap,X=0,X2=width,Y=400,Y2=400,Direction=1};
            var a2=new Item{Role=Kind.Cap,X=0,X2=width,Y=0,Y2=0,Direction=-1};
            ArrangeSymbols(new List<Item>{a1,a2},50);
            Check(a1.PointX-a2.PointX>=Math.Min(400,width-190)-0.01,"Cap horizontal gap "+width);
        }
        var sheet=new Box(0,8000,0,6500);
        s.Ends=false;s.Doors=true;s.Holes=true;s.Staples=true;s.SideStep=100;s.CapStep=200;
        s.PairSideMark="Ск8";s.PairCapMark="Ск6";
        List<Item> Frames(params Box[] cuts)=>Build(sheet,cuts.ToList(),new List<Box>(),s,m=>{});
        var lower=new Box(1000,2000,1000,2000);
        Box Above(double gap)=>new Box(1000,2000,2000+gap,3000+gap);
        Box Beside(double gap)=>new Box(2000+gap,3000+gap,1000,2000);
        foreach(var gap in new[]{100.0,399.99,400,740,1299.9,1300,1850})
        {
            int expected=gap<400?2:gap<1300?3:4;
            var v=Frames(lower,Above(gap));
            var h=Frames(Beside(gap),lower);
            Check(v.Count(i=>i.Role==Kind.Cap)==expected && v.Count(i=>i.Role==Kind.Side)==4,"Stack gap "+gap);
            Check(h.Count(i=>i.Role==Kind.Side)==expected && h.Count(i=>i.Role==Kind.Cap)==4,"Pier gap "+gap);
            if(expected==3)
            {
                var cv=v.Single(i=>i.Paired);var ch=h.Single(i=>i.Paired);
                Check(cv.Mark=="Ск6" && cv.Y==2000+gap-20 && Math.Abs(cv.PairStroke-(gap-40))<0.01,"Pair cap stroke");
                ch.LocateSideLine(500);
                Check(ch.Mark=="Ск8" && ch.X==2050 && Math.Abs(ch.PairStroke-(gap-100))<0.01,"Pair side stroke");
            }
        }
        var door=new Box(1000,2000,0,2000);
        Check(Frames(door,Above(399)).Count(i=>i.Role==Kind.Cap)==1,"Door to hole under 400");
        Check(Frames(door,Above(400)).Single(i=>i.Paired).Role==Kind.Cap,"Door to hole from 400");
        Check(!Frames(door,new Box(2300,3300,0,2000)).Any(i=>i.Paired),"Two doors unaffected");
        var triple=Frames(Above(500),lower,new Box(1000,2000,3950,4950));
        Check(triple.Count(i=>i.Paired)==2 && triple.Count(i=>i.Role==Kind.Cap)==4,"Only nearest neighbor");
        var partial=Frames(lower,new Box(1500,2500,2600,3600));
        var common=partial.Single(i=>i.Paired);
        Check(common.X==1500 && common.X2==2000 && partial.Count(i=>i.Role==Kind.Cap)==5,"Only shared range paired");
        Check(!Frames(lower,new Box(2000,3000,2200,3200)).Any(i=>i.Paired),"Diagonal corner");
        s.Doors=false;
        Check(!Frames(door,Above(500)).Any(i=>i.Paired),"No pairing with disabled door");
        s.Doors=true;s.PairStaples=false;
        Check(Frames(lower,Above(250)).Count(i=>i.Role==Kind.Cap)==4 && !Frames(lower,Above(500)).Any(i=>i.Paired),"Switch off");
        s.PairStaples=true;s.SkipBelow=1300;
        Check(s.Check()!=null,"Invalid gap range");
        s.SkipBelow=400;
        var real=Frames(new Box(1000,1800,1000,1800),new Box(1100,1800,2540,2980),new Box(1000,1800,3180,3980));
        Check(real.Count(i=>i.Role==Kind.Cap)==3 && real.Single(i=>i.Paired).PairStroke==700,"Stm1, 740 and 200 mm gaps");
        Console.WriteLine(checks+" tests OK");
    }
}
