using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    internal static class GroundChecks
    {
        private static void Check(bool ok,string name)
        {
            if (!ok) throw new Exception(name);
            Console.WriteLine("OK " + name);
        }

        private static void Reject(Action action,string name)
        {
            try { action(); }
            catch (ArgumentException) { Check(true,name); return; }
            catch (InvalidOperationException) { Check(true,name); return; }
            throw new Exception(name);
        }

        private static bool Near(double a,double b,double tol = 1e-6) => Math.Abs(a-b) < tol;

        private static InitialDataFundament Make(double earth = 0)
        {
            return new InitialDataFundament
            {
                A=20, B=10, PitA=20, PitB=10, MassHouse=4000, Piles=80, Length=6, Side=0.3,
                Earth=earth, Pit=earth-2, AllowEstimate=true, AddPileMass=false,
                Layers=new List<SoilLayer> { new SoilLayer(1,2,30,earth) { Saturated=2.1 } }
            };
        }

        public static void Main()
        {
            Check(Near(GroundInput.Number("1,25",""),1.25) && Near(GroundInput.Number("1.25",""),1.25),"decimal point and comma");
            Reject(() => GroundInput.Number("NaN",""),"finite inputs");
            Check(Near(DepthZ.GetExtrapol(0,1),1) && Near(DepthZ.GetExtrapol(2,1),0.336),"table 5.8");
            Check(Near(DepthZ.GetExtrapol(2,1.2),0.375),"interpolation");
            Check(Near(DepthZ.GetExtrapol(2,100),0.55) && DepthZ.GetExtrapol(200,1)>0,"strip and tail");
            var f = Make();
            var r = CalculateDepth.Depth(f);
            Check(Near(r.Pressure,20*9.80665) && Near(r.Removed,4*9.80665),"gross pressure and excavation separate");
            Check(!r.Total.HasValue && Near(r.Minimum,5),"soil only");
            Check(Near(r.Rows.Last().Applied,0.5*r.Rows.Last().Effective,1e-5),"root");
            Check(Near(r.Rows.Sum(x=>x.Thickness),r.Depth) && Near(r.Rows.Sum(x=>x.Increment),r.Soil),"row balance");
            Check(Near(r.Rows.Last().ZAbs,f.Toe-r.Depth),"lower elevation");
            Check(Near(CalculateDepth.Depth(Make(134.75)).Soil,r.Soil),"elevation datum");
            f.WaterLevel = -1;
            var wet = CalculateDepth.Depth(f);
            Check(Near(wet.Removed,3.1*9.80665),"water above excavation");
            Check(Near(wet.Rows.First().Pore,7.1*9.80665) &&
                Near(wet.Rows.First().Effective,(2+7.1*1.1)*9.80665),"effective stress from surface");
            Check(wet.Depth > r.Depth,"water changes Hc");
            f.PressureReadings = "-1;0\n-8.055;69.18591575\n-35;333.4261";
            var measured = CalculateDepth.Depth(f);
            Check(Near(measured.Rows[0].ZAbs,-8.055) && Near(measured.Rows[0].Pore,69.18591575), "split at pressure reading");
            f.WaterLevel = null;
            f.PressureReadings = "-1;0\n-35;333.4261";
            Check(Near(CalculateDepth.Depth(f).Soil,wet.Soil), "measured hydrostatic profile");
            f.PressureReadings = "-1;0\n-9;76";
            Reject(() => CalculateDepth.Depth(f),"no pressure extrapolation");
            f.PressureReadings = "-1;0\n-9;300\n-40;500";
            Reject(() => CalculateDepth.Depth(f),"decreasing effective stress");
            f.PressureReadings = null;
            f.WaterLevel = -8.053;
            f.Layers.Add(new SoilLayer(2,1.85,15,-8.078) { Saturated=2.05 });
            var split = CalculateDepth.Depth(f);
            Check(Near(split.Rows[0].Thickness,0.053) && Near(split.Rows[1].Thickness,0.025) &&
                split.Rows[2].NumLayer == 2 && split.Rows[2].Mpa == 15,"split at water and geology");
            f.Step = 0.025;
            Check(Math.Abs(CalculateDepth.Depth(f).Soil/split.Soil-1)<0.001,"step refinement");
            f = Make();
            f.MassHouse = 300;
            f.Layers[0].Reload = 90;
            r = CalculateDepth.Depth(f);
            Check(Near(r.Depth,r.Minimum) && r.Rows[0].PrimaryMm == 0,"reloading only near toe");
            f.Pit = 0;
            f.AllowEstimate = false;
            f.Layers[0].Reload = null;
            r = CalculateDepth.Depth(f);
            Check(Near(r.Rows[0].Increment,0.8*r.Pressure*(1+r.Rows[0].A)/2*0.1/30) &&
                r.Rows.All(x => x.SecondaryMm == 0),"no excavation and mm conversion");
            f = Make();
            f.Layers.Add(new SoilLayer(2,2,7,f.Toe-5));
            f.Layers.Add(new SoilLayer(3,2,25,f.Toe-8));
            r = CalculateDepth.Depth(f);
            Check(Near(r.Depth,8) && r.Stop.Contains("слоя"),"weak layer base");
            f.Layers.RemoveAt(2);
            r = CalculateDepth.Depth(f);
            Check(Near(r.Rows.Last().Applied,0.2*r.Rows.Last().Effective,1e-5),"weak ground 0.2");
            f.BoreholeBottom = -15;
            Reject(() => CalculateDepth.Depth(f),"borehole inside weak layer");
            f = Make();
            f.BoreholeBottom = -10;
            Reject(() => CalculateDepth.Depth(f),"insufficient borehole");
            f = Make();
            f.AllowEstimate = false;
            Reject(() => CalculateDepth.Depth(f),"missing Ee");
            f = Make();
            f.Layers.Add(f.Layers[0].Copy());
            Reject(() => CalculateDepth.Depth(f),"duplicate elevation");
            f = Make();
            f.Regular = true; f.RowsA = 10; f.RowsB = 8; f.Spacing = 1.2; f.PileGPa=30; f.Poisson=0.3;
            r = CalculateDepth.Depth(f);
            Check(Near(r.Length,11.7) && Near(r.Width,9.3),"pile row offsets");
            Check(Near(r.Punching.Value,Math.PI*0.91*r.Pressure*(1.2-0.45)/(4*30)),"E1=E2 punching");
            Check(Near(r.Shortening.Value,r.Pressure*1.44*4.8/(30000*0.09)) &&
                Near(r.Total.Value,r.Soil+r.Punching.Value+r.Shortening.Value),"shaft and total");
            f.RowsA = f.RowsB = 5;
            f.Piles = 25;
            Check(CalculateDepth.Depth(f).Notes.Any(x => x.Contains("7.4.1")),"small group warning");
            Check(Near(GruntBuildingWeight.Calculate(20,30,40).Total,0.7199*24000-504.73) &&
                GruntBuildingWeight.Calculate(1,1,1).Total == 40,"original building mass");
        }
    }
}
