using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using static System.Math;

namespace Reinforcement.Heat
{
    internal sealed class FlowField
    {
        internal readonly int Columns, Rows;
        internal readonly double Width, Height;
        internal readonly double[] T, U, V;
        internal readonly bool[] Source;
        internal double Power, Air, Water, Condensate;
        internal double Sill, Head, WindowLoad;
        internal bool LeftWindow, RightWindow;
        internal bool HasWindow => LeftWindow || RightWindow;
        internal double FloorPower, LeftPower, CenterPower, RightPower;
        internal bool Converged = true;
        internal string Details, Stability;
        internal List<SurfaceStrip> Surfaces;
        internal SurfaceStrip Coldest;
        internal double Dew, TemperatureSpan, BalanceError;
        internal readonly List<string> History = new List<string>();

        internal FlowField(int columns, int rows, double width, double height)
        {
            Columns = columns;
            Rows = rows;
            Width = width;
            Height = height;
            T = new double[columns * rows];
            U = new double[T.Length];
            V = new double[T.Length];
            Source = new bool[T.Length];
        }
    }

    internal sealed class FlowConclusion
    {
        internal string Title, Detail;
        internal bool Condensation, Damp, Shortfall;

        internal static FlowConclusion Evaluate(HeatProject p, Balance b, FlowField field)
        {
            var result = new FlowConclusion();
            var cold = field.Coldest;
            if (cold == null) result.Title = "Нет поверхностей для оценки конденсата";
            else
            {
                result.Condensation = cold.RH >= 100;
                result.Damp = cold.RH >= 80;
                string state = result.Condensation ? (cold.Temperature < 0 ? "Риск инея" : "Риск конденсата") :
                    result.Damp ? "Высокая влажность поверхности" : "Есть запас до точки росы";
                result.Title = $"{state} · {cold.Location} · {cold.Temperature:0.00} °C · точка росы {field.Dew:0.00} °C · Δ {cold.Temperature - field.Dew:+0.00;-0.00;0} °C";
            }
            double delta = b.Available - b.Required;
            result.Shortfall = delta < 0;
            string heat = result.Shortfall ? $"Не хватает {Abs(delta):0.#} Вт" : $"Запас мощности {delta:0.#} Вт";
            result.Detail = $"{heat} при {p.Inside:0.#} °C. " + field.Stability;
            return result;
        }
    }

    // Размах температур в каждой точке за последние 10 минут, включая толщу ограждений.
    internal sealed class FlowTrend
    {
        private readonly double[] min, max;
        internal double Span { get; private set; }

        internal FlowTrend(FlowField field)
        {
            int count = field.T.Length + field.Surfaces.Sum(s => s.Nodes.Length + 1);
            min = new double[count];
            max = new double[count];
            Sample(field, true);
        }

        internal void Sample(FlowField field, bool first = false)
        {
            int i = 0;
            void Track(double value)
            {
                if (first) min[i] = max[i] = value;
                else
                {
                    min[i] = Min(min[i], value);
                    max[i] = Max(max[i], value);
                    Span = Max(Span, max[i] - min[i]);
                }
                i++;
            }
            foreach (double t in field.T) Track(t);
            foreach (var s in field.Surfaces)
            {
                Track(s.Temperature);
                foreach (double t in s.Nodes) Track(t);
            }
        }
    }

    // Качественный разрез эквивалентной прямоугольной комнаты.
    // Тепловые нагрузки берём из баланса, аэродинамические коэффициенты условны.
    internal static class RoomConvection
    {
        internal static FlowField Solve(HeatProject p, Balance b, CancellationToken token, Action<int> progress = null)
        {
            double height = b.Volume / b.Area;
            double length = p.UseImportedRoom
                ? (p.ImportedSectionLength > 0 ? p.ImportedSectionLength : p.ImportedRoom.Length)
                : p.Length;
            if (!(length > 0)) length = Sqrt(b.Area);
            if (!(length >= 1 && length <= 30 && height >= 1 && height <= 10 && b.Area / length >= .5))
                throw new ArgumentException("Для среза нужна комната длиной 1–30 м, высотой 1–10 м и шириной от 0,5 м.");

            const int nx = 40, nz = 24, stride = nx + 1;
            var field = new FlowField(nx, nz, length, height);
            var psi = new double[stride * (nz + 1)];
            var t = field.T;
            var old = new double[t.Length];
            var load = new double[t.Length];
            var conductance = new double[t.Length];
            double dx = length / nx, dz = height / nz;
            double ax = 1 / (dx * dx), az = 1 / (dz * dz);
            const double capacity = 1200; // Дж/(м³·К)
            double cell = capacity * b.Volume / t.Length;
            // Термостат уменьшает отдачу всех зон в одной пропорции.
            double share = p.FlowFullPower ? 1 : b.Available > 0 ? Min(1, b.Required / b.Available) : 0;
            field.Power = b.Available * share;
            field.LeftPower = b.LeftHeat * share;
            field.CenterPower = b.CenterHeat * share;
            field.RightPower = b.RightHeat * share;
            field.FloorPower = b.FloorHeat * share;
            double vapour = Physics.Saturation(p.InitialAir) * p.Humidity / 100;
            field.Dew = Physics.Dew(vapour);
            // Расположение меняет распределение потерь, но не площадь ограждений.
            if (b.WindowArea > 0 && !p.WindowOffSection)
            {
                if (!(p.SillHeight >= 0 && p.GlassHeight > 0 && p.SillHeight + p.GlassHeight <= height + 1e-8))
                    throw new ArgumentException($"Окно выходит за высоту комнаты {height:0.##} м. Уменьшите высоту окна или подоконника.");
                field.LeftWindow = p.FlowWindows != WindowSide.Right;
                field.RightWindow = p.FlowWindows != WindowSide.Left;
                if (((field.LeftWindow && b.LeftHeat > 0) || (field.RightWindow && b.RightHeat > 0)) && p.SillHeight < 5 * dz)
                    throw new ArgumentException($"Поднимите подоконник над радиатором до {Ceiling(500 * dz) / 100:0.00} м или выше.");
                field.Sill = p.SillHeight;
                field.Head = p.SillHeight + p.GlassHeight;
            }
            field.WindowLoad = b.Windows * (field.HasWindow && b.Windows > 0 ? 1 + p.ExtraWindowLoss / 100 : 1);
            field.Surfaces = FlowSurfaces.Build(p, b, field);
            var forcing = new double[t.Length];
            double airLoss = .33 * b.Volume * p.AirChanges * (1 - p.Recovery / 100) / t.Length;
            double rightShare = !field.RightWindow ? 0 : field.LeftWindow ? .5 : 1;
            for (int i = 0; i < t.Length; i++)
            {
                int x = i % nx, z = i / nx;
                t[i] = p.InitialAir;
                // Каждая группа радиаторов занимает 3 × 4 ячейки. Пол греет весь нижний ряд.
                double radiator = 0;
                if (z >= 1 && z <= 4)
                {
                    if (Abs(x - 2) <= 1) radiator = b.LeftHeat;
                    else if (Abs(x - nx / 2) <= 1) radiator = b.CenterHeat;
                    else if (Abs(x - (nx - 3)) <= 1) radiator = b.RightHeat;
                }
                field.Source[i] = radiator > 0;
                double heat = share * (radiator / 12 + p.ExtraWatts / t.Length);
                if (z == 0) heat += field.FloorPower / nx;
                double bridge = p.Bridges * (x == 0 ? 1 - rightShare : x == nx - 1 ? rightShare : 0) / nz;
                conductance[i] = airLoss + bridge;
                load[i] = heat + conductance[i] * p.Outside;
            }
            foreach (var strip in field.Surfaces)
                conductance[strip.Cell] += strip.Conductance;

            void Record(int minute)
            {
                string Minimum(SurfaceKind kind, SectionEdge edge)
                {
                    double? value = field.Surfaces.Where(s => s.Kind == kind && s.Edge == edge)
                        .Select(s => (double?)s.Temperature).Min();
                    return value.HasValue ? value.Value.ToString("0.00") : "—";
                }
                field.History.Add($"{minute}\t{t.Average():0.00}\t{Minimum(SurfaceKind.Wall, SectionEdge.Left)}\t{Minimum(SurfaceKind.Glazing, SectionEdge.Left)}\t" +
                    $"{Minimum(SurfaceKind.Glazing, SectionEdge.Right)}\t{Minimum(SurfaceKind.Wall, SectionEdge.Right)}");
            }
            if (!p.FlowSteady) Record(0);
            FlowTrend trend = null;
            int steps = p.FlowSteady ? 5000 : p.FlowMinutes * 60;
            double totalG = conductance.Sum();
            if (p.FlowSteady && totalG < 1e-10 && field.Power > 0)
                throw new ArgumentException("Без отвода тепла постоянный нагрев не имеет стационарного решения.");
            int stableSteps = 0;
            double tolerance = p.FlowSteady ? 1e-7 : 1e-5;

            // Непроницаемые границы: функция тока на периметре равна нулю.
            // Скорости на гранях из одной функции дают нулевую дивергенцию в ячейке.
            double gx = .008 * cell * ax, gz = .008 * cell * az;
            for (int step = 0; step < steps; step++)
            {
                token.ThrowIfCancellationRequested();
                if (!p.FlowSteady && step == steps - 600) trend = new FlowTrend(field);
                Array.Copy(t, old, t.Length);
                Array.Copy(load, forcing, load.Length);
                foreach (var strip in field.Surfaces)
                    forcing[strip.Cell] += strip.Prepare();
                for (int pass = 0; pass < 12; pass++)
                for (int z = 1; z < nz; z++)
                for (int x = 1; x < nx; x++)
                {
                    int j = z * stride + x, i = z * nx + x;
                    double drive = .018 * (t[i] - t[i - 1] + t[i - nx] - t[i - nx - 1]) / (2 * dx);
                    double target = (ax * (psi[j - 1] + psi[j + 1]) +
                        az * (psi[j - stride] + psi[j + stride]) + drive) / (2 * (ax + az));
                    psi[j] += 1.6 * (target - psi[j]);
                }

                // Неявный шаг в одну секунду с переносом тепла против потока (upwind).
                double residual = 0;
                for (int pass = 0; pass < 40; pass++)
                {
                    residual = 0;
                    for (int i = 0; i < t.Length; i++)
                    {
                        int x = i % nx, z = i / nx, j = z * stride + x;
                        double left = (psi[j + stride] - psi[j]) / dz;
                        double right = (psi[j + stride + 1] - psi[j + 1]) / dz;
                        double bottom = (psi[j] - psi[j + 1]) / dx;
                        double top = (psi[j + stride] - psi[j + stride + 1]) / dx;
                        field.U[i] = (left + right) / 2;
                        field.V[i] = (bottom + top) / 2;
                        double den = cell + conductance[i];
                        double rhs = cell * old[i] + forcing[i];
                        if (x > 0) Add(gx + Max(0, left) * cell / dx, t[i - 1], ref rhs, ref den);
                        if (x + 1 < nx) Add(gx + Max(0, -right) * cell / dx, t[i + 1], ref rhs, ref den);
                        if (z > 0) Add(gz + Max(0, bottom) * cell / dz, t[i - nx], ref rhs, ref den);
                        if (z + 1 < nz) Add(gz + Max(0, -top) * cell / dz, t[i + nx], ref rhs, ref den);
                        double next = rhs / den;
                        if (!(next > -100 && next < 150))
                            throw new ArgumentException("Условия выходят за диапазон модели конвекции.");
                        residual = Max(residual, Abs(next - t[i]));
                        t[i] = next;
                    }
                    if (residual < tolerance) break;
                }
                if (p.FlowSteady)
                {
                    // В стационарном режиме нет накопления в слоях. Устраняем медленную
                    // общую моду температуры по невязке интегрального баланса, Вт.
                    double net = 0, change = 0;
                    for (int i = 0; i < t.Length; i++)
                    {
                        net += forcing[i] - conductance[i] * t[i];
                        change = Max(change, Abs(t[i] - old[i]));
                    }
                    field.BalanceError = Abs(net);
                    double shift = totalG > 1e-10 ? net / totalG : 0;
                    stableSteps = residual < tolerance && change < .00001 && Abs(shift) < .001 && Abs(net) < .05
                        ? stableSteps + 1 : 0;
                    if (stableSteps >= 15)
                    {
                        foreach (var strip in field.Surfaces) strip.Advance(t[strip.Cell]);
                        break;
                    }
                    if (step == steps - 1)
                        throw new ArgumentException("Установившееся поле не найдено. Проверьте динамику в режиме «По времени».");
                    double correction = Max(-1, Min(1, .3 * shift));
                    for (int i = 0; i < t.Length; i++) t[i] += correction;
                    continue;
                }
                if (residual >= tolerance) field.Converged = false;
                foreach (var strip in field.Surfaces) strip.Advance(t[strip.Cell]);
                if ((step + 1) % 60 == 0)
                {
                    int minute = (step + 1) / 60;
                    trend?.Sample(field);
                    if (minute == 5 || minute == 30 || minute % 60 == 0 || minute == p.FlowMinutes) Record(minute);
                    progress?.Invoke(minute);
                }
            }
            foreach (var strip in field.Surfaces)
                strip.RH = 100 * vapour / Physics.Saturation(strip.Temperature);
            field.Coldest = field.Surfaces.OrderBy(s => s.Temperature).FirstOrDefault();
            field.TemperatureSpan = trend?.Span ?? double.NaN;
            field.Stability = p.FlowSteady ? $"Стационарный режим · невязка баланса {field.BalanceError:0.000} Вт." :
                trend == null ? "Для оценки стабилизации задайте от 10 минут." :
                (!field.Converged ? "Стабилизация не подтверждена" : trend.Span <= .1 ? "Медленное изменение температур" : "Температуры меняются") +
                $" · макс. разброс за 10 мин {trend.Span:0.000} °C.";
            string mode = p.FlowFullPower ? "Полная мощность" : "Авто по потерям";
            string moment = p.FlowSteady ? "стационарный режим" : $"через {p.FlowMinutes} мин";
            field.Details = $"Срез {length:0.##} × {height:0.##} м · глубина {b.Area / length:0.##} м · старт {p.InitialAir:0.#} °C, φ {p.Humidity:0.#} % · {moment}" +
                $"\n{mode} · подвод {field.Power:0.#} из {b.Available:0.#} Вт · потребность комнаты {b.Required:0.#} Вт";
            if (b.LeftHeat > 0) field.Details += $" · слева {field.LeftPower:0.#} Вт";
            if (b.CenterHeat > 0) field.Details += $" · в центре {field.CenterPower:0.#} Вт";
            if (b.RightHeat > 0) field.Details += $" · справа {field.RightPower:0.#} Вт";
            if (p.ExtraWatts > 0) field.Details += $" · прочие {share * p.ExtraWatts:0.#} Вт";
            if (p.FloorHeating)
                field.Details += $"\nТёплый пол · {p.FloorWattsPerM2:0.##} Вт/м² × {b.Area:0.##} м² = {b.FloorHeat:0.#} Вт · отдаёт {field.FloorPower:0.#} Вт";
            string opening = !field.HasWindow ? "вне среза" : field.LeftWindow && field.RightWindow ? "с двух сторон" :
                field.LeftWindow ? "слева" : "справа";
            field.Details += b.WindowArea <= 0 ? "\nБез окон" :
                $"\nОкна {opening} · всего {b.WindowArea:0.##} м²" +
                (field.HasWindow ? $" · отметки {field.Sill:0.##}–{field.Head:0.##} м" : "") +
                $" · потери при {p.Inside:0.#} °C по балансу среза {field.WindowLoad:0.#} Вт" +
                (field.HasWindow && b.Windows > 0 ? $" (+{p.ExtraWindowLoss:0.#} %)" : "");
            if (p.UseImportedRoom)
                field.Details += "\nRevit · средние U по типам ограждений, теплоёмкость по слоям вкладок «Стена» и «Перекрытие».";
            return field;
        }

        private static void Add(double k, double temperature, ref double rhs, ref double den)
        {
            den += k;
            rhs += k * temperature;
        }
    }
}
