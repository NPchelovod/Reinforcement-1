using System;
using System.Collections.Generic;
using System.Linq;
using static Reinforcement.CubeDimensionLayout;

// Отдельный консольный тест. Компилируется вместе с CubeDimensionLayout.cs без Revit API.
internal static class CubeDimensionLayoutTests
{
    private static int _checks;
    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Failed check " + (_checks+1));
        _checks++;
    }
    private static Mark M(long id, double x, double y, string system = null, double half = 100)
        => new Mark { Id=id, Along=x, Across=y, Selected=true, SystemType=system, HalfAcross=half };
    private static List<Chain> Run(params Mark[] data)
    {
        var result = Build(data.ToList(), 100, 100);
        Separate(result,100);
        return result;
    }
    public static void Main()
    {
        var rows = Run(M(2,-1225,10190,"вк "), M(8,-525,10165,"ВК"), M(23,-1975,10215,"ОВ"));
        Check(rows.Count == 2);
        var chain = rows.Single(c=>c.Points.Count==3);
        Check(chain.Points.Select(m=>m.Id).SequenceEqual(new long[]{2,8,100}));
        Check(chain.Points[1].Along-chain.Points[0].Along == 700 && chain.Points[2].Along-chain.Points[1].Along == 525);
        Check(Run(M(1,525,0,""),M(2,1225,25,"  ")).Count==1);
        Check(Run(M(1,525,0,null),M(2,1225,25,"")).Count==1);
        Check(Run(M(1,525,0),M(2,1225,25,"ОВ")).Count==2);
        Check(Run(M(1,525,0,"<варианты>"),M(2,1225,25,"<варианты>")).Count==2);
        Check(Run(M(1,525,0,"ВК"),M(2,525,500,"ОВ")).Count==2);
        Check(Run(M(1,525,0),M(2,1225,100)).Count==1);
        Check(Run(M(1,525,0),M(2,1225,101)).Count==2);
        Check(Run(M(1,525,0),M(2,1225,70,null,50)).Count==2);
        Check(Run(M(1,525,0),M(2,725,50)).Count==2);
        Check(Run(M(1,525,0),M(2,1225,70),M(3,1925,140)).Count==2);
        Check(Run(M(1,525,0),M(2,2026,0)).Count==2);
        Check(Build(new List<Mark>{M(1,525,0),M(2,1225,60)},100,50).Count==2);
        var a=M(1,320,10470); var b=M(2,320,10970,null,200);
        var common=Run(a,b).Single();
        Check(common.Points.Count==2 && a.SharedIds.Length==2);
        Check(common.WitnessMm==14 && common.Offset+common.WitnessMm*100==11170);
        a.Measured=true;
        a.Coverage=new List<(double,double)>{(9770,10570)};
        Check(Run(a,b).Count==1);
        a.Coverage=new List<(double,double)>{(9770,11170)};
        Check(Run(a,b).Count==0);
        b.SystemType="ВК";
        Check(Run(a,b).Count==1);
        Check(Run(M(1,0,520)).Count==0);
        var near=M(1,320,10470); var far=M(2,320,10970,null,200);
        var pair=new List<Mark>{near,far};
        var shortLine=Build(pair,100,100,true).Single();
        Check(shortLine.Points.Count==2 && shortLine.Points.Last().Id==2);
        Check(far.SharedIds.SequenceEqual(new long[]{1,2}));
        far.Measured=true;
        far.Coverage=new List<(double,double)>{(9770,10970)};
        Check(Build(pair,100,100,true).Count==0);
        near.SystemType="ОВ";
        Check(Build(pair,100,100,true).Count==1);
        var offsetPair=Build(new List<Mark>{M(2,1810,9975,"ВК"), M(8,1835,10675,"ВК",275),
            M(23,1785,9225,"ОВ")},100,100,true);
        Separate(offsetPair,100);
        Check(offsetPair.Count==2);
        var offset=offsetPair.Single(c=>c.OffsetPair);
        Check(offset.Points.Select(m=>m.Id).SequenceEqual(new long[]{100,2,8}));
        Check(offset.Points[1].Along==1810 && offset.Points[2].Along-offset.Points[1].Along==25);
        Check(offset.Offset==9725);
        Check(Run(M(1,-1810,0),M(2,-1835,700)).Single().OffsetPair);
        Check(Run(M(1,1810,0),M(2,1812,700)).Count==2);
        Check(Run(M(1,1810,0),M(2,1835,1501)).Count==2);
        Check(Run(M(1,1810,0),M(2,1911,700)).Count==2);
        Check(Run(M(1,1810,0,"ВК"),M(2,1835,700,"ОВ")).Count==2);
        Check(Run(M(1,1810,0),M(2,1835,700,"ОВ")).Count==2);
        Check(Run(M(1,250,0),M(2,275,700)).Count==2);
        Check(Run(M(1,1810,0),M(2,-1835,700)).Count==2);
        Check(Run(M(1,1810,0),M(2,1835,700),M(3,1850,1300)).Count==2);
        Check(Run(M(1,1810,0),M(2,1835,700),M(3,2200,700)).All(c=>!c.OffsetPair));
        var reversed=Run(M(8,1835,10675," ВК ",275),M(2,1810,9975,"вк")).Single();
        Check(reversed.Points.Select(m=>m.Id).SequenceEqual(new long[]{100,2,8}));
        Check(Run(M(1,1810,0,null),M(2,1835,700,"  ")).Single().OffsetPair);
        Check(Run(M(1,1810,0),M(2,1835,195)).Count==2);
        Check(Run(M(1,1810,0),M(2,1835,700),M(3,1810,-200)).All(c=>!c.OffsetPair));
        var prior=M(2,1810,9975,"ВК");
        prior.Measured=true;
        Check(Run(prior,M(8,1835,10675,"ВК")).Single().Points.Count==2);
        prior.Measured=false;
        prior.Selected=false;
        Check(Run(prior,M(8,1835,10675,"ВК")).Single().Points.Count==2);
        Check(Build(new List<Mark>{M(1,1810,0),M(2,1835,700)},100,200,true).Count==2);
        Check(Build(new List<Mark>{M(1,1810,0),M(2,1835,700)},100,50,true).Single().OffsetPair);
        var random=new Random(27);
        for(int i=0;i<80;i++)
        {
            var points=Enumerable.Range(1,40).Select(n=>M(n,random.Next(-40,41)*100,
                random.Next(-20,21)*20,new[]{null,"ВК","ОВ"}[random.Next(3)])).ToArray();
            var all=Run(points);
            var included=new List<long>();
            foreach(var row in all)
            {
                var marks=row.Points.Where(m=>m.Id!=100).ToArray();
                Check(marks.Select(m=>SystemKey(m.SystemType)).Distinct().Count()==1);
                if(row.OffsetPair) Check(marks.Length==2 && Math.Abs(marks[0].Along-marks[1].Along)<=100);
                else Check(marks.Max(m=>m.Across)-marks.Min(m=>m.Across)<=100);
                Check(row.Points.Zip(row.Points.Skip(1),(x,y)=>x.Along<y.Along).All(v=>v));
                Check(Math.Abs(row.Offset+row.WitnessMm*100-row.FarEdge)<0.001);
                foreach(var m in marks) included.AddRange(m.SharedIds);
            }
            Check(included.OrderBy(n=>n).SequenceEqual(points.Where(p=>p.Along!=0).Select(p=>p.Id)));
        }
        Console.WriteLine(_checks+" checks OK");
    }
}
