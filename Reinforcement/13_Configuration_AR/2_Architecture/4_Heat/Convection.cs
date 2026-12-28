using System;
using System.Threading;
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
        internal bool HasWindow => Head > Sill;
        internal bool Converged = true;
        internal string Details;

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

    // Качественный разрез эквивалентной прямоугольной комнаты.
    // Тепловые нагрузки берём из баланса, аэродинамические коэффициенты условны.
    internal static class RoomConvection
    {
        internal static FlowField Solve(HeatProject p, Balance b, CancellationToken token)
        {
            double height = b.Volume / b.Area;
            double length = p.UseImportedRoom ? p.ImportedRoom.Length : p.Length;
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
            double dx = length / nx, dz = height / nz, depth = b.Area / length;
            double ax = 1 / (dx * dx), az = 1 / (dz * dz);
            const double capacity = 1200; // Дж/(м³·К)
            double cell = capacity * b.Volume / t.Length;
            double source = Min(b.Required, b.Available);
            double floor = p.UseImportedRoom ? b.Floor : p.Upward ? 0 : b.Slab;
            double ceiling = b.Slab - floor;
            double ambient = p.Inside - p.Outside;
            int heater = new[] { 2, nx / 2, nx - 3 }[p.HeaterPosition];
            // Все проёмы представлены одним эквивалентным окном. Усиление относится
            // только к этому сценарию и не меняет расчёт отопления или мощность прибора.
            if (b.WindowArea > 0 && !p.WindowOffSection)
            {
                if (!(p.SillHeight >= 0 && p.GlassHeight > 0 && p.SillHeight + p.GlassHeight <= height + 1e-8))
                    throw new ArgumentException($"Окно выходит за высоту комнаты {height:0.##} м. Уменьшите высоту окна или подоконника.");
                if (heater == 2 && p.SillHeight < 5 * dz)
                    throw new ArgumentException($"Поднимите подоконник над радиатором до {Ceiling(500 * dz) / 100:0.00} м или выше.");
                field.Sill = p.SillHeight;
                field.Head = p.SillHeight + p.GlassHeight;
            }
            field.WindowLoad = b.Windows * (field.HasWindow && b.Windows > 0 ? 1 + p.ExtraWindowLoss / 100 : 1);
            for (int i = 0; i < t.Length; i++)
            {
                int x = i % nx, z = i / nx;
                t[i] = p.Inside;
                field.Source[i] = Abs(x - heater) <= 1 && z >= 1 && z <= 4;
                // Потери при заданной температуре распределены по соответствующим граням.
                double external = x == 0 ? (b.Wall + b.Doors + b.Bridges) / nz : 0;
                if (x == 0)
                {
                    // Доля высоты стекла в ячейке. Сумма весов равна единице даже между узлами сетки.
                    double part = field.HasWindow
                        ? Max(0, Min(field.Head, (z + 1) * dz) - Max(field.Sill, z * dz)) / (field.Head - field.Sill)
                        : 1.0 / nz;
                    external += field.WindowLoad * part;
                }
                double slab = z == 0 ? floor / nx : z == nz - 1 ? ceiling / nx : 0;
                load[i] = (field.Source[i] ? source / 12 : 0) - external - slab - b.Air / t.Length;
                conductance[i] = .33 * b.Volume * p.AirChanges * (1 - p.Recovery / 100) / t.Length
                    + Abs(external) / Max(1, Abs(ambient)) + Abs(slab) / Max(1, Abs(p.Inside - p.SlabTemperature));
            }

            // Непроницаемые границы: функция тока на периметре равна нулю.
            // Скорости на гранях из одной функции дают нулевую дивергенцию в ячейке.
            double gx = .008 * cell * ax, gz = .008 * cell * az;
            for (int second = 0; second < p.FlowMinutes * 60; second++)
            {
                token.ThrowIfCancellationRequested();
                Array.Copy(t, old, t.Length);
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
                        double rhs = cell * old[i] + load[i] + conductance[i] * p.Inside;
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
                    if (residual < .0001) break;
                }
                if (residual >= .0001) field.Converged = false;
            }
            field.Power = source;
            field.Details = $"Разрез {length:0.##} × {height:0.##} м   ·   начальная температура {p.Inside:0.#} °C   ·   через {p.FlowMinutes} мин   ·   подвод {source:0} Вт из {b.Available:0} Вт";
            string place = new[] { "у наружной стены", "в центре", "у внутренней стены" }[p.HeaterPosition];
            string opening = b.WindowArea <= 0 ? "без окон" : !field.HasWindow ? "окно вне среза" :
                $"окно {(heater == 2 ? "над радиатором" : "слева")} · {field.Sill:0.##}–{field.Head:0.##} м";
            field.Details += $"\nПрибор {place}   ·   {opening}";
            if (b.WindowArea > 0)
                field.Details += $"   ·   окна {b.WindowArea:0.##} м²   ·   потери при {p.Inside:0.#} °C  {field.WindowLoad:0.#} Вт" +
                    (field.HasWindow && b.Windows > 0 ? $" (+{p.ExtraWindowLoss:0.#} %)" : "");
            return field;
        }

        private static void Add(double k, double temperature, ref double rhs, ref double den)
        {
            den += k;
            rhs += k * temperature;
        }
    }
}
