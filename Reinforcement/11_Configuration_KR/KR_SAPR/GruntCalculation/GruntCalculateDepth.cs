using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    // Отметки и длины в м. Давления в кПа, модули грунта в МПа, осадки в мм.
    public sealed class InitialDataFundament
    {
        public double A, B, MassHouse, Earth, Pit, Length, Side;
        public int Piles;
        public double PileDensity = 2.6;
        public bool AddPileMass = true;
        public double? WaterLevel, BoreholeBottom;
        public string PressureReadings;
        public double PitA, PitB;
        public double Step = 0.1;
        public double K = 0.5;
        public bool AllowEstimate;
        public int RowsA, RowsB;
        public double Spacing, PileGPa, Poisson;
        public double? ActiveModulus;
        public bool Regular;
        public List<SoilLayer> Layers = new List<SoilLayer>();
        public double Toe => Pit-Length;
        public bool EstimatedMass, EstimatedCount, OutsideCalibration;
    }

    public sealed class GroundResult
    {
        public double Length, Width, Pressure, Removed, PileMass, Minimum, Depth;
        public double E1, E2;
        public double? Punching, Shortening;
        public double Soil => Rows.Last().SettlementMm;
        public double? Total => Soil + Punching + Shortening;
        public string Stop;
        public readonly List<DataLayer> Rows = new List<DataLayer>();
        public readonly List<string> Notes = new List<string>();
        public string Summary;
        public double? WaterDepth;
        public string InputSummary;
        public List<SoilLayer> Profile;
        public string Measurements;
    }

    public static class CalculateDepth
    {
        private const double G = 9.80665;
        private const double Eps = 1e-8;

        // Разрез без усреднения слоёв. Абсолютные отметки убывают вниз.
        private sealed class Profile
        {
            private readonly List<SoilLayer> layers;
            private readonly double? water;
            public readonly double Bottom;
            private readonly double[] overburden;
            private readonly SortedList<double,double> readings = new SortedList<double,double>();
            public bool Measured => readings.Count > 0;
            public bool MeasurementLimit { get; private set; }
            public double? Water => water;
            public bool AssumedDensity;

            public Profile(InitialDataFundament input)
            {
                layers = GroundInput.Profile(input.Layers,input.Earth);
                water = input.WaterLevel;
                Bottom = input.BoreholeBottom ?? Math.Min(input.Toe-500,layers.Last().OtmTop-1);
                if (!GroundInput.Finite(Bottom) || Bottom >= layers.Last().OtmTop || Bottom >= input.Toe)
                    throw new ArgumentException("Забой должен быть ниже кровли последнего слоя и острия свай.");
                if (!string.IsNullOrWhiteSpace(input.PressureReadings))
                {
                    // Ключ — минус отметка, поэтому направление списка совпадает с глубиной.
                    foreach (string line in input.PressureReadings.Split(new[] { '\r','\n' },StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string[] pair = line.Split(';','\t');
                        if (pair.Length != 2) throw new ArgumentException("Поровое давление задаётся парами «отметка;кПа».");
                        double mark = GroundInput.Number(pair[0],"Отметка замера");
                        double value = GroundInput.Number(pair[1],"Поровое давление");
                        if (value < 0 || readings.ContainsKey(-mark))
                            throw new ArgumentException("Недопустимы отрицательное давление и повторные отметки.");
                        readings.Add(-mark,value);
                    }
                    if (water.HasValue && !readings.ContainsKey(-water.Value)) readings.Add(-water.Value,0);
                    if (readings.Count < 2 || readings.Values[0] != 0 ||
                        (water.HasValue && Math.Abs(water.Value+readings.Keys[0]) > Eps))
                        throw new ArgumentException("Задайте УГВ или первую точку с u = 0, а ниже неё — точки измерений.");
                    water = -readings.Keys[0];
                    double last = -readings.Keys[readings.Count-1];
                    if (last > Bottom)
                    {
                        Bottom = last;
                        MeasurementLimit = true;
                    }
                    if (Bottom >= input.Toe) throw new ArgumentException("Замеры давления не достигают острия свай.");
                }
                if (water.HasValue && (!GroundInput.Finite(water.Value) || water.Value > input.Earth))
                    throw new ArgumentException("УГВ задаётся отметкой не выше земли. Напорные воды требуют отдельной схемы.");
                overburden = new double[layers.Count];
                for (int i = 0; i < layers.Count; i++)
                {
                    var layer = layers[i];
                    if (i > 0) overburden[i] = overburden[i-1] + Weight(layers[i-1],layer.OtmTop);
                    if (water > Base(i) && layer.OtmTop > Bottom)
                    {
                        if (!layer.Saturated.HasValue) AssumedDensity = true;
                        if ((layer.Saturated ?? layer.Density) <= 1)
                            throw new ArgumentException("Проверьте насыщенную плотность в слое " + (i+1) + ".");
                    }
                }
            }

            public void ValidatePressure(double earth)
            {
                if (!Measured) return;
                double previous = 0;
                var marks = readings.Keys.Select(x => -x).Concat(layers.Select(l => l.OtmTop)).Concat(new[] { Bottom })
                    .Where(z => z >= Bottom && z <= earth).Distinct().OrderByDescending(z => z);
                foreach (double mark in marks)
                {
                    double stress = Effective(mark);
                    if (stress < previous-Eps)
                        throw new ArgumentException("Профиль с убывающим эффективным напряжением требует отдельной расчётной схемы.");
                    previous = stress;
                }
            }

            public double Base(int i) => i+1 < layers.Count ? layers[i+1].OtmTop : Bottom;

            public SoilLayer At(double level)
            {
                int low = 0, high = layers.Count;
                while (low+1 < high)
                {
                    int mid = (low+high)/2;
                    if (layers[mid].OtmTop >= level-Eps) low = mid;
                    else high = mid;
                }
                return layers[low];
            }

            public double Density(SoilLayer layer, double level)
            {
                return level < water ? layer.Saturated ?? layer.Density : layer.Density;
            }

            private double Weight(SoilLayer layer, double level)
            {
                double h = layer.OtmTop-level;
                double wet = water.HasValue ? Math.Max(0,Math.Min(h,water.Value-level)) : 0;
                return G*((h-wet)*layer.Density + wet*(layer.Saturated ?? layer.Density));
            }

            public double Total(double level)
            {
                SoilLayer layer = At(level);
                return overburden[layer.LayerNumber-1] + Weight(layer,level);
            }

            private int Below(double level)
            {
                int low = 0, high = readings.Count;
                while (low < high)
                {
                    int mid = (low+high)/2;
                    if (readings.Keys[mid] <= -level+Eps) low = mid+1;
                    else high = mid;
                }
                return low;
            }

            public double NextReading(double level)
            {
                int index = Below(level);
                return index < readings.Count ? -readings.Keys[index] : Bottom;
            }

            public double Pore(double level)
            {
                if (!water.HasValue || level >= water.Value) return 0;
                if (!Measured) return G*(water.Value-level);
                int i = Below(level);
                if (i == readings.Count)
                {
                    if (-level > readings.Keys[i-1]+Eps)
                        throw new InvalidOperationException("Нет измерений на расчётной глубине.");
                    return readings.Values[i-1];
                }
                double t = (-level-readings.Keys[i-1])/(readings.Keys[i]-readings.Keys[i-1]);
                return readings.Values[i-1]+t*(readings.Values[i]-readings.Values[i-1]);
            }
            public double Effective(double level) => Total(level)-Pore(level);

            public double AverageModulus(double top, double bottom)
            {
                double sum = 0;
                for (int i = 0; i < layers.Count; i++)
                    sum += layers[i].Elasticity * Math.Max(0,Math.Min(top,layers[i].OtmTop)-Math.Max(bottom,Base(i)));
                return sum/(top-bottom);
            }
        }

        private static bool Positive(double x) => GroundInput.Finite(x) && x > 0;

        private static GroundResult Foundation(InitialDataFundament f)
        {
            if (!GroundInput.Finite(f.Earth) || !GroundInput.Finite(f.Pit) || f.Pit > f.Earth ||
                !GroundInput.Finite(f.Toe) || f.Piles < 1 || !Positive(f.MassHouse) || !Positive(f.Side) ||
                !Positive(f.Length) || !Positive(f.A) || !Positive(f.B) || !Positive(f.PitA) || !Positive(f.PitB) ||
                !Positive(f.K) || f.K > 0.5 || !Positive(f.Step) || (f.AddPileMass && !Positive(f.PileDensity)))
                throw new ArgumentException("Проверьте размеры, нагрузку, отметки, шаг и коэффициент 0 < k ≤ 0,5.");
            var r = new GroundResult();
            if (f.Piles <= 25)
                r.Notes.Add("До 25 свай включительно. Схема большого поля неприменима для расчёта одиночной сваи или малого куста по СП 24, п. 7.4.1.");
            double a = f.A, b = f.B;
            if (f.Regular)
            {
                if (f.RowsA < 2 || f.RowsB < 2 || (long)f.RowsA*f.RowsB != f.Piles ||
                    !Positive(f.Spacing) || f.Spacing <= 1.5*f.Side || f.Spacing >= f.Length ||
                    !Positive(f.PileGPa) || !(f.Poisson > 0 && f.Poisson < 0.5) ||
                    (f.ActiveModulus.HasValue && !Positive(f.ActiveModulus.Value)))
                    throw new ArgumentException("Для регулярного поля нужны минимум 2 ряда по каждой оси, 1,5d < шаг < длины сваи, положительные модули и 0 < ν₂ < 0,5.");
                // СП 24, 7.4.9, наружные оси и два краевых отступа.
                double margin = Math.Min(f.Spacing,3*f.Side);
                a = (f.RowsA-1)*f.Spacing + margin;
                b = (f.RowsB-1)*f.Spacing + margin;
                if (a-margin+f.Side > f.A+Eps || b-margin+f.Side > f.B+Eps)
                    throw new ArgumentException("Крайние сваи выходят за габариты ростверка. Проверьте оси, шаг и число рядов.");
                if (f.Piles > 25) r.Notes.Add("Проверьте применимость модели большого свайного поля.");
            }
            else r.Notes.Add("Условная подошва принята по ростверку. Продавливание и сжатие свай не рассчитаны.");
            if (f.Pit < f.Earth && (f.PitA+Eps < f.A || f.PitB+Eps < f.B))
                throw new ArgumentException("Размеры котлована меньше габаритов ростверка.");
            r.Length = Math.Max(a,b);
            r.Width = Math.Min(a,b);
            r.PileMass = f.AddPileMass ? f.Piles*f.Length*f.Side*f.Side*f.PileDensity : 0;
            r.Pressure = (f.MassHouse+r.PileMass)*G/(a*b);
            if (!Positive(r.Pressure)) throw new ArgumentException("Не удалось определить давление под подошвой.");
            r.Minimum = r.Width <= 10 ? r.Width/2 : Math.Min(10,4+0.1*r.Width);
            if (f.EstimatedMass) r.Notes.Add(f.OutsideCalibration ? "Масса по объёму вне диапазона исходной выборки." : "Масса оценена по объёму здания.");
            if (f.EstimatedCount) r.Notes.Add("Количество свай оценено по заданной нагрузке на сваю.");
            if (f.K != 0.5) r.Notes.Add("Применён пользовательский критерий k вместо 0,5.");
            return r;
        }

        public static GroundResult Depth(InitialDataFundament f)
        {
            GroundResult r = Foundation(f);
            var soil = new Profile(f);
            soil.ValidatePressure(f.Earth);
            r.Profile = GroundInput.Profile(f.Layers,f.Earth);
            if (soil.Measured)
                r.Measurements = string.Join(Environment.NewLine, f.PressureReadings
                    .Split(new[] { '\r','\n' },StringSplitOptions.RemoveEmptyEntries)
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .Select(line => string.Join(";",line.Split(';','\t').Select(token =>
                        GroundInput.Number(token,"Замер").ToString(System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))))));
            r.WaterDepth = f.Toe-soil.Water;
            if (soil.Measured) r.Notes.Add("Поровое давление интерполировано по замерам.");
            else if (soil.Water.HasValue) r.Notes.Add("Поровое давление принято гидростатическим.");
            else r.Notes.Add("УГВ не задан, u = 0.");
            r.InputSummary = $"Земля {f.Earth} м, дно {f.Pit} м, забой {f.BoreholeBottom?.ToString() ?? "не задан"} м, котлован {f.PitA} × {f.PitB} м, ростверк {f.A} × {f.B} м, сваи {f.Side} × {f.Side} м длиной {f.Length} м, k = {f.K}, шаг по глубине {f.Step} м" +
                (f.AddPileMass ? $", плотность свай {f.PileDensity} т/м³" : ", масса свай отдельно не добавлялась") +
                (f.Regular ? $", ряды {f.RowsA} × {f.RowsB}, шаг {f.Spacing} м, E сваи {f.PileGPa} ГПа, ν₂ {f.Poisson}, E₂ {f.ActiveModulus?.ToString() ?? "по Hс"}" : "") +
                (soil.Water.HasValue ? $", УГВ {soil.Water.Value} м" : "");
            if (!f.BoreholeBottom.HasValue) r.Notes.Add("Забой не задан. Последний слой продолжен до расчётной границы.");
            if (soil.AssumedDensity) r.Notes.Add("При пустой ρнас ниже УГВ использована введённая полная ρ.");
            r.Removed = soil.Effective(f.Pit);
            if (soil.Water > f.Pit) r.Notes.Add("УГВ выше дна котлована. Водопонижение, фильтрация и всплытие не моделируются.");
            double pitWidth = Math.Min(f.PitA,f.PitB);
            double pitRatio = Math.Max(f.PitA,f.PitB)/pitWidth;
            double Alpha(double z) => DepthZ.GetExtrapol(2*z/r.Width,r.Length/r.Width);
            double Applied(double z) => Alpha(z)*r.Pressure;
            // Разгрузка начинается на дне котлована, нагрузка поля — на уровне острия.
            double Excavated(double z) => r.Removed == 0 ? 0 :
                r.Removed*DepthZ.GetExtrapol(2*(z+f.Length)/pitWidth,pitRatio);
            double limit = f.Toe-soil.Bottom;
            string insufficient = soil.MeasurementLimit ? "Измерения порового давления не покрывают Hс. Добавьте более глубокие замеры." :
                f.BoreholeBottom.HasValue
                ? "До забоя не удалось подтвердить нижнюю границу Hс. Уточните глубину изысканий."
                : "Не найдена граница Hс до технического предела расчёта. Проверьте нагрузки и грунт.";
            if (limit < r.Minimum) throw new InvalidOperationException(insufficient);

            // Для гидростатики и положительного взвешенного веса функция монотонна.
            double Find(double start, double end, double k)
            {
                bool Reached(double z) => Applied(z) <= k*soil.Effective(f.Toe-z);
                if (Reached(start)) return start;
                if (!Reached(end)) return double.PositiveInfinity;
                while (end-start > 1e-7)
                {
                    double mid = (start+end)/2;
                    if (mid == start || mid == end) break;
                    if (Reached(mid)) end = mid;
                    else start = mid;
                }
                return end;
            }
            double hc = Find(r.Minimum,limit,f.K);
            if (!GroundInput.Finite(hc)) throw new InvalidOperationException(insufficient);
            r.Stop = hc == r.Minimum ? "Минимальная толща" : "Критерий σzp ≤ " + f.K + " σ′zg";
            var atBoundary = soil.At(f.Toe-hc);
            if (atBoundary.Elasticity <= 7 && f.K > 0.2)
            {
                double weakBase = f.Toe-soil.Base(atBoundary.LayerNumber-1);
                double refined = Find(hc,limit,0.2);
                if (refined > weakBase && weakBase >= limit-Eps)
                    throw new InvalidOperationException(insufficient + " Слабый слой не пройден.");
                hc = Math.Min(weakBase,refined);
                r.Stop = refined <= weakBase ? "Слабый слой, σzp ≤ 0,2 σ′zg" : "Подошва слабого слоя";
            }
            r.Depth = hc;
            if (2*hc/r.Width > 12 || (r.Removed > 0 && 2*(hc+f.Length)/pitWidth > 12))
                r.Notes.Add("Для ξ > 12 применено приближённое продолжение таблицы 5.8 по Буссинеску.");

            double step = Math.Min(f.Step,0.4*r.Width);
            bool assumedReload = false;
            double settlement = 0;
            for (double top = 0; top < hc-Eps;)
            {
                var layer = soil.At(f.Toe-top);
                double end = Math.Min(hc,Math.Min(top+step,f.Toe-soil.Base(layer.LayerNumber-1)));
                if (soil.Measured) end = Math.Min(end,f.Toe-soil.NextReading(f.Toe-top));
                double water = f.Toe-(soil.Water ?? f.Earth);
                if (water > top+Eps && water < end) end = water;
                double h = end-top;
                if (r.Rows.Count >= 50000 || !(h > 0))
                    throw new InvalidOperationException("Не удалось разбить разрез. Проверьте шаг и отметки.");
                double p = (Applied(top)+Applied(end))/2;
                double y = (Excavated(top)+Excavated(end))/2;
                // Разделяем приращение по ветвям без повторного вычитания разгрузки.
                double repeat = Math.Min(p,y);
                if (repeat > 0 && !layer.Reload.HasValue)
                {
                    if (!f.AllowEstimate)
                        throw new ArgumentException("Не задан Eₑ для слоя " + layer.LayerNumber +
                            ". Введите его в разрезе или разрешите приближение для ГТК 1–2.");
                    assumedReload = true;
                }
                double ee = layer.Reload ?? 5*layer.Elasticity;
                // кПа · м / МПа численно даёт мм.
                double first = 0.8*(p-repeat)*h/layer.Elasticity;
                double second = 0.8*repeat*h/ee;
                settlement += first+second;
                if (!GroundInput.Finite(settlement)) throw new ArgumentException("Проверьте модули и нагрузки.");
                var row = new DataLayer
                {
                    NumLayer = layer.LayerNumber, ZRelative = end, ZAbs = f.Toe-end, Thickness = h,
                    Density = soil.Density(layer,f.Toe-(top+end)/2), Mpa = layer.Elasticity,
                    Reload = repeat > 0 ? ee : 0, A = Alpha(end), Total = soil.Total(f.Toe-end),
                    Pore = soil.Pore(f.Toe-end), Applied = Applied(end), Excavated = Excavated(end),
                    PrimaryMm = first, SecondaryMm = second, SettlementMm = settlement
                };
                if (row.Initial < -1e-6 || !GroundInput.Finite(row.Effective))
                    throw new InvalidOperationException("Проверьте эффективное напряжение после выемки.");
                r.Rows.Add(row);
                top = end;
            }
            if (r.Rows.Count == 0) throw new InvalidOperationException("Нет расчётных интервалов.");
            if (assumedReload) r.Notes.Add("В слоях без Eₑ принято 5E для ГТК 1–2.");
            if (f.Regular)
            {
                // СП 24, (7.46)–(7.49), вертикальные квадратные сваи с одинаковым шагом.
                r.E1 = soil.AverageModulus(f.Pit,f.Toe);
                r.E2 = f.ActiveModulus ?? soil.AverageModulus(f.Toe,f.Toe-hc);
                if (!f.ActiveModulus.HasValue)
                    r.Notes.Add("Для оценки E₂ принят средневзвешенный по толщине E в пределах Hс. Проверьте активную зону.");
                double a = f.Spacing, d = f.Side;
                double force = r.Pressure*a*a;
                double factor = (1-f.Poisson*f.Poisson)/r.E2;
                double sp1 = Math.PI/4*factor*r.Pressure*(a-1.5*d);
                double sp0 = factor*(1-d/a)*force/d;
                double ratio = r.E1/r.E2;
                r.Punching = sp1/(sp1/sp0*(1-ratio)+ratio);
                r.Shortening = force*(f.Length-a)/(f.PileGPa*1000*d*d);
                if (!Positive(r.Punching.Value) || !Positive(r.Shortening.Value) || !Positive(r.Total.Value))
                    throw new InvalidOperationException("Проверьте параметры свайного поля.");
            }
            r.Summary = $"Подошва {r.Length:0.###} × {r.Width:0.###} м   •   отметка {f.Toe:0.###} м   •   p = {r.Pressure:F2} кПа   •   выемка {r.Removed:F2} кПа" +
                $"\nМасса {f.MassHouse:F2} т + сваи {r.PileMass:F2} т   •   свай {f.Piles}   •   УГВ " +
                (soil.Water.HasValue ? $"{soil.Water:0.###} м" : "не задан") +
                $"   •   Hmin = {r.Minimum:F2} м   •   {r.Stop}";
            if (f.Regular)
                r.Summary += $"\nШаг {f.Spacing:0.###} м   •   E₁ / E₂ = {r.E1:F2} / {r.E2:F2} МПа   •   ν₂ = {f.Poisson:0.###}   •   E сваи {f.PileGPa:0.##} ГПа";
            return r;
        }
    }
}
