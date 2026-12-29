using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement.Heat
{
    public sealed class Layer
    {
        public string Name, Source;
        public double Mm, Lambda, Permeability, Density;
        public double SpecificHeat = 840; // Дж/(кг·К), также для старых файлов без этого поля
        public double R => Mm / 1000 / Lambda;
        public double Mass => Mm / 1000 * Density;
        public double Z => Mm / 1000 / Permeability;

        public Layer Copy() => (Layer)MemberwiseClone();
    }

    internal static class Materials
    {
        private static Layer Make(string name, double mm, double lambda, double vapor, double density, int row = 0, double c = 840)
        {
            return new Layer { Name = name, Mm = mm, Lambda = lambda, Permeability = vapor, Density = density, SpecificHeat = c,
                Source = row == 0 ? "Ориентировочно" : "СП 50, Б, поз. " + row };
        }

        internal static readonly Layer[] All =
        {
            Make("Цементно-песчаный раствор", 15, .93, .09, 1800, 218),
            Make("Железобетон", 180, 2.04, .03, 2500, 216),
            Make("Минеральная вата", 150, .042, .3, 100),
            Make("Кирпич полнотелый", 250, .81, .11, 1800, 197),
            Make("Кирпич пустотелый", 250, .58, .16, 1400, 205),
            Make("Газобетон D500", 300, .16, .2, 500, c: 1000),
            Make("Бетон тяжёлый", 200, 1.86, .03, 2400, 217),
            Make("XPS", 100, .034, .005, 35, c: 1340),
            Make("Пенополистирол", 100, .04, .05, 25, c: 1340),
            Make("Древесина поперёк волокон", 30, .18, .06, 500, c: 2300),
            Make("Гипсокартон", 12.5, .21, .075, 800, c: 1000),
            Make("Стяжка ЦПС", 60, .93, .09, 1800, 218),
            Make("Пароизоляция (пример)", .2, .33, .000002, 920, c: 1900),
            Make("Свой материал", 100, .5, .1, 1000)
        };

        internal static Layer Guess(string name)
        {
            string s = name.ToLowerInvariant().Replace("ё","е");
            int i = s.Contains("газоб") || s.Contains("газосил") || s.Contains("ячеист") ? 5 :
                s.Contains("xps") || s.Contains("эппс") || s.Contains("экстру") || s.Contains("пеноплэкс") ? 7 :
                s.Contains("пенополист") || s.Contains("пенопласт") ? 8 :
                s.Contains("минват") || s.Contains("минер") || s.Contains("вата") || s.Contains("утепл") || s.Contains("insulation") ? 2 :
                s.Contains("железоб") || s.Contains("жб") || s.Contains("ж/б") || s.Contains("монолит") ? 1 :
                s.Contains("бетон") || s.Contains("concrete") ? 6 :
                s.Contains("кирп") || s.Contains("brick") ? (s.Contains("пустот") ? 4 : 3) :
                s.Contains("стяж") ? 11 : s.Contains("штукат") || s.Contains("раствор") ? 0 :
                s.Contains("древ") || s.Contains("дерев") || s.Contains("wood") ? 9 :
                s.Contains("гкл") || s.Contains("гипсок") ? 10 : All.Length - 1;
            var value = All[i].Copy();
            value.Source = i == All.Length - 1 ? "Нет совпадения, проверить" : "По имени ≈ " + value.Name;
            value.Name = name;
            return value;
        }

        internal static List<Layer> Example(bool slab)
        {
            return (slab ? new[] { 11, 1, 7 } : new[] { 0, 1, 2, 0 }).Select(i => All[i].Copy()).ToList();
        }
    }

    public enum Boundary { Basement, OpenBasement, Attic, Passage, Roof, Below, Above }
    public enum WindowSide { Left, Right, Both }
    internal enum HeaterLayout { Left, Center, Right, Both, None }

    // Only input data is stored. Revit objects and computed results never cross this boundary.
    public sealed class HeatProject
    {
        public List<Layer> Wall, Slab;
        public RoomEnvelope ImportedRoom;
        public bool UseImportedRoom;
        public double Inside = 22, Outside = -20, Humidity = 55, OutdoorHumidity = 80;
        public double DegreeDays = 5000, AddedLambda = .042, Adjacent = 5, AdjacentHumidity = 70;
        public Boundary Boundary;
        public int Chambers = 2, Gas = 1;
        public double GlassMm = 4, GapMm = 14, FramePercent = 25, FrameU = 1.5, WindowOverride;
        public bool LowE = true, UseSlab, SoundSlab = true;
        public double Length = 5, Width = 4, Height = 2.8, WindowArea = 3, AirChanges = .5,
            Recovery, Bridges, HeaterWatts = 1000, ExtraWatts, Tariff = 6, Reserve = 15;
        public int LongWalls = 1, ShortWalls, HeaterCount = 1;
        public double SoundK = 1, ImpactReduction, TestedRw, TestedLn;
        public int SoundIndex = 1;
        public int BeeMass = 2, HiveSlice = 5, LowerEntrance = 60, UpperEntrance = 5;
        public double HiveOutside = -10, HiveHumidity = 80, FrontInsulation = 100, BackInsulation = 100;
        public double HivePressure, HiveExchange = .01, HiveWater = 1;
        public bool OpenFloor;
        public int HeaterPosition, FlowMinutes = 5;
        public bool WindowOffSection;
        public WindowSide FlowWindows;
        public double ImportedSectionLength;
        public int RightHeaterCount = 1;
        public double RightHeaterWatts = 1000, FloorWattsPerM2 = 60;
        public bool FloorHeating, FlowFullPower;
        // Числовое поле HeaterPosition сохраняет совместимость с прежними *.heat.xml.
        internal HeaterLayout Radiators => (HeaterLayout)HeaterPosition;
        public double SillHeight = .85, GlassHeight = 1.45, ExtraWindowLoss;

        public bool CustomFlowStart, FlowSteady;
        public double FlowStart = 12;
        internal double InitialAir => CustomFlowStart ? FlowStart : Inside;

        internal HeatProject FlowSnapshot()
        {
            var copy = (HeatProject)MemberwiseClone();
            copy.Wall = Wall.Select(l => l.Copy()).ToList();
            copy.Slab = Slab.Select(l => l.Copy()).ToList();
            return copy;
        }

        public static HeatProject Example() => new HeatProject { Wall = Materials.Example(false), Slab = Materials.Example(true) };
        public bool SlabOutside => Boundary == Boundary.Passage || Boundary == Boundary.Roof;
        public bool Upward => Boundary == Boundary.Attic || Boundary == Boundary.Roof || Boundary == Boundary.Above;
        public double SlabTemperature => SlabOutside ? Outside : Adjacent;
    }

    internal sealed class Sample
    {
        internal double X, Temperature, Dew, RH;
        internal int Layer;
    }

    internal sealed class Section
    {
        internal double R, Flux, Surface, SurfaceRH, Dew, LimitRH, Thickness, Target, AlphaOut, ExtraMm;
        internal double U => 1 / R;
        internal readonly List<Sample> Profile = new List<Sample>();
        internal readonly List<Sample> Ends = new List<Sample>();
        internal readonly List<int> RiskLayers = new List<int>();
    }

    internal sealed class Glazing
    {
        internal double Ug, Uw, Surface, GapR, LimitRH;
    }

    internal sealed class Balance
    {
        internal double NetWall, Area, Volume, Wall, Windows, Slab, Air, Bridges, Available, Required, Design, Energy;
        internal double WindowArea, DoorArea, Doors, Floor, Ceiling;
        internal double WallU, SlabU, SlabAlphaOut;
        internal double LeftHeat, CenterHeat, RightHeat, FloorHeat;
        internal readonly List<PartLoss> Parts = new List<PartLoss>();
    }

    internal sealed class Acoustics
    {
        internal double? Rw, Bare, Ln;
        internal bool Dense, Suitable;

        internal Acoustics(HeatProject p)
        {
            var layer = (p.SoundSlab ? p.Slab : p.Wall)[p.SoundIndex];
            Dense = layer.Density >= 1800;
            Suitable = layer.Density >= 600 && layer.Mm >= 40 && (Dense || p.SoundK != 1);
            if (p.TestedRw > 0) Rw = p.TestedRw;
            else if (Suitable) Rw = Physics.Airborne(layer.Mass, Dense ? 1 : p.SoundK);
            if (!p.SoundSlab) return;
            if (Dense) Bare = Physics.BareImpact(layer.Mass);
            Ln = p.TestedLn > 0 ? (double?)p.TestedLn : Bare - p.ImpactReduction;
        }
    }

    internal static class Physics
    {
        // Saturation over water / ice, Pa. Below zero the inverse gives the frost point.
        internal static double Saturation(double t) => 610.5 * Math.Exp(t >= 0
            ? 17.269 * t / (237.3 + t) : 21.875 * t / (265.5 + t));

        internal static double Dew(double pressure)
        {
            double a = Math.Log(pressure / 610.5);
            return a >= 0 ? 237.3 * a / (17.269 - a) : 265.5 * a / (21.875 - a);
        }

        internal static Section Calculate(HeatProject p, bool slab)
        {
            var layers = slab ? p.Slab : p.Wall;
            var s = new Section();
            double outside = slab ? p.SlabTemperature : p.Outside;
            double humidity = slab && !p.SlabOutside ? p.AdjacentHumidity : p.OutdoorHumidity;
            double pi = Saturation(p.Inside) * p.Humidity / 100;
            double pe = Saturation(outside) * humidity / 100;
            s.Dew = Dew(pi);
            // СП 50.13330.2024, таблицы 3, 4, 6. Жильё, плоский однородный участок.
            s.AlphaOut = 23;
            if (slab)
            {
                switch (p.Boundary)
                {
                    case Boundary.Basement: s.AlphaOut = 6; break;
                    case Boundary.OpenBasement: s.AlphaOut = 17; break;
                    case Boundary.Attic: s.AlphaOut = 12; break;
                    case Boundary.Above:
                    case Boundary.Below: s.AlphaOut = 8.7; break;
                }
            }
            s.Target = !slab ? 1.4 + .00035 * p.DegreeDays :
                p.SlabOutside ? 2.2 + .0005 * p.DegreeDays :
                s.AlphaOut == 8.7 ? 0 : 1.9 + .00045 * p.DegreeDays;
            s.R = 1 / 8.7 + layers.Sum(l => l.R) + 1 / s.AlphaOut;
            s.ExtraMm = Math.Ceiling(Math.Max(0, s.Target - s.R) * p.AddedLambda * 1000);
            s.Flux = (p.Inside - outside) / s.R;
            s.Surface = p.Inside - s.Flux / 8.7;
            s.SurfaceRH = 100 * pi / Saturation(s.Surface);
            s.LimitRH = 100 * Saturation(s.Surface) / Saturation(p.Inside);
            s.Thickness = layers.Sum(l => l.Mm);
            double zTotal = layers.Sum(l => l.Z);
            double x = 0, z = 0, temp = s.Surface;
            for (int i = 0; i < layers.Count; i++)
            {
                var l = layers[i];
                bool risk = false;
                // Sample within each layer too. Saturation pressure is nonlinear in temperature.
                for (int j = 0; j <= 100; j++)
                {
                    double f = j / 100.0;
                    double t = temp - f * s.Flux * l.R;
                    double pressure = pi + (pe - pi) * ((z + f * l.Z) / zTotal);
                    var point = new Sample { X = x + f * l.Mm, Layer = i, Temperature = t,
                        Dew = Dew(pressure), RH = 100 * pressure / Saturation(t) };
                    s.Profile.Add(point);
                    if (point.RH > 100.000001) risk = true;
                    if (j == 100) s.Ends.Add(point);
                }
                if (risk) s.RiskLayers.Add(i + 1);
                temp -= s.Flux * l.R;
                z += l.Z;
                x += l.Mm;
            }
            return s;
        }

        internal static Glazing Window(HeatProject p)
        {
            // Identical vertical cavities. Gas properties fixed near 10 °C, radiation at mean temperature.
            bool argon = p.Gas == 1;
            double k = argon ? .01684 : .02496, rho = argon ? 1.699 : 1.247;
            double viscosity = argon ? .00002164 : .00001761, cp = argon ? 519 : 1008;
            double d = p.GapMm / 1000, glass = p.GlassMm / 1000;
            double fixedR = 1.0 / 8 + 1.0 / 23 + (p.Chambers + 1) * glass;
            double gapR = 0, dt = p.Inside - p.Outside;
            if (p.Chambers > 0)
            {
                double tm = 273.15 + (p.Inside + p.Outside) / 2;
                double emissivity = p.LowE ? .04 : .837;
                double hr = 4 * 5.67e-8 * Math.Pow(tm, 3) / (1 / .837 + 1 / emissivity - 1);
                gapR = 1 / (hr + k / d);
                for (int i = 0; i < 30; i++)
                {
                    double drop = Math.Abs(dt) * gapR / (fixedR + p.Chambers * gapR);
                    double ra = 9.81 * d * d * d * drop * rho * rho * cp / (tm * viscosity * k);
                    double nu = Math.Max(1, .035 * Math.Pow(ra, .38));
                    gapR = 1 / (hr + nu * k / d);
                }
            }
            double ug = 1 / (fixedR + p.Chambers * gapR);
            double surface = p.Inside - dt * ug / 8;
            return new Glazing { Ug = ug, GapR = gapR, Surface = surface,
                LimitRH = 100 * Saturation(surface) / Saturation(p.Inside),
                Uw = p.WindowOverride > 0 ? p.WindowOverride : ug + (p.FrameU - ug) * p.FramePercent / 100 };
        }

        internal static Balance Room(HeatProject p, Section wall, Section slab, Glazing g)
        {
            var b = new Balance { Area = p.Length * p.Width, WallU = wall.U, SlabU = slab.U, SlabAlphaOut = slab.AlphaOut };
            double dt = p.Inside - p.Outside;
            if (p.UseImportedRoom)
            {
                if (p.ImportedRoom == null) throw new ArgumentException("Нет данных помещения.");
                p.ImportedRoom.Accumulate(p, b, wall, slab, g);
            }
            else
            {
                b.Volume = b.Area * p.Height;
                b.WindowArea = p.WindowArea;
                b.NetWall = (p.LongWalls * p.Length + p.ShortWalls * p.Width) * p.Height - p.WindowArea;
                if (b.NetWall < -1e-8) throw new ArgumentException("Окна больше наружных стен. Проверьте площади и число сторон.");
                b.NetWall = Math.Max(0, b.NetWall);
                b.Wall = b.NetWall * wall.U * dt;
                b.Windows = p.WindowArea * g.Uw * dt;
                b.Slab = p.UseSlab ? b.Area * slab.U * (p.Inside - p.SlabTemperature) : 0;
            }
            b.Air = .33 * b.Volume * p.AirChanges * (1 - p.Recovery / 100) * dt;
            b.Bridges = p.Bridges * dt;
            b.Required = Math.Max(0, b.Wall + b.Windows + b.Doors + b.Air + b.Slab + b.Bridges);
            b.Design = b.Required * (1 + p.Reserve / 100);
            double primary = p.HeaterCount * p.HeaterWatts;
            switch (p.Radiators)
            {
                case HeaterLayout.Left: b.LeftHeat = primary; break;
                case HeaterLayout.Center: b.CenterHeat = primary; break;
                case HeaterLayout.Right: b.RightHeat = primary; break;
                case HeaterLayout.Both:
                    b.LeftHeat = primary;
                    b.RightHeat = p.RightHeaterCount * p.RightHeaterWatts;
                    break;
                case HeaterLayout.None: break;
                default: throw new ArgumentException("Неизвестное расположение радиаторов.");
            }
            b.FloorHeat = p.FloorHeating ? b.Area * p.FloorWattsPerM2 : 0;
            b.Available = b.LeftHeat + b.CenterHeat + b.RightHeat + b.FloorHeat + p.ExtraWatts;
            b.Energy = Math.Min(b.Required, b.Available) * 24 * 30 / 1000;
            return b;
        }

        // СП 275.1325800.2016, п. 9.13 (26) и табл. 19. Только сплошная основа.
        internal static double Airborne(double mass, double k) => 37 * Math.Log10(mass) + 55 * Math.Log10(k) - 43;

        internal static double? BareImpact(double mass)
        {
            if (mass < 150 || mass > 600) return null;
            double[] levels = { 86, 84, 82, 80, 78, 77, 76, 75, 74, 73 };
            double index = (mass - 150) / 50;
            int i = Math.Min(8, (int)index);
            return levels[i] + (index - i) * (levels[i + 1] - levels[i]);
        }
    }
}
