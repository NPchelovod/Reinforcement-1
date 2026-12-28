using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static System.Math;

namespace Reinforcement.Heat
{
    // Адаптация расчёта зимовки из «Модель/Program.cs» для одного режима.
    // Сетка X,Z,S — 18 × 14 × 6. Слой S=5 прилегает к плоскости симметрии.
    internal static class HiveModel
    {
        const int X = 18, Z = 14, L = X * Z, N = 6, n = N * L;
        const double face = .025 * .0375, A = .025 * .025, D = 2e-5;
        const int o = L;
        struct Row
        {
            public double l, r, b, u, a, c, d, f;
            public double Val(double[] x, int i) => l * x[i - 1] + r * x[i + 1] + b * x[i - X] + u * x[i + X] + a * x[i - L] + c * x[i + L] + f;
        }
        static double Sat(double T) => 611200 * Exp(T < 0 ? 22.46 * T / (272.62 + T) : 17.62 * T / (243.12 + T)) / (461.5 * (T + 273.15));
        internal static FlowField Solve(HeatProject settings, CancellationToken cancel)
        {
            int k = settings.BeeMass, bot = settings.LowerEntrance, top = settings.UpperEntrance;
            double front = settings.FrontInsulation, back = settings.BackInsulation, t = settings.HiveOutside;
            double dp = settings.HivePressure, speed = settings.HiveExchange, wet = settings.HiveWater;

            double[] Arr() => new double[n + 2 * L];
            double[] T = Arr(), old = Arr(), psi = Arr(), fresh = Arr(), weights = Arr(), loss = Arr(), input = Arr(), output = Arr(), sat = Arr();
            var row = new Row[n + 2 * L]; var transport = new Row[n + 2 * L];
            double[] U = new[] { 1 / (.17 + .04 / .14 + front * .001 / .04), 1 / (.17 + .015 / .14 + back * .001 / .04), 1 / (.17 + .015 / .14 + .100 / .04), 1 / (.17 + .3 / .055), 1 / (.17 + .015 / .14 + .1 / .04) };
            double R = new[] { 90, 105, 115, 125, 130 }[k], sum = 0, rho = 101300 / (287.05 * (t + 273.15)), cp = 1005 * rho;
            double a1 = bot * 15e-6, a2 = top * 12e-6, eff = a1 * a2 > 0 ? a1 * a2 / Sqrt(a1 * a1 + a2 * a2) : 0;
            double power = 4, q = 0, downF = 0, downB = 0;
            var faces = new List<(int i, int j, double area)>();
            int mid = o;
            for (int i = o; i < o + n; i++)
            {
                int x = i % X, z = i % L / X, s = i / L - 1;
                double a = (x * 25 + 12.5 - 225) / (1.22 * R), b = (z * 25 + 12.5 - 155) / (.9 * R), c = (s - 5.5) * 37.5 / R, r = a * a + b * b + c * c;
                if (r <= 1) sum += weights[i] = 1 - .65 * r;
                if (weights[i] > weights[mid]) mid = i;
                if (x == 0) faces.Add((i, 0, face)); if (x == 17) faces.Add((i, 1, face)); if (s == 0) faces.Add((i, 2, A)); if (z == 13) faces.Add((i, 3, face)); if (z == 0) faces.Add((i, 4, face));
            }
            foreach (var (i, j, S) in faces) loss[i] += U[j] * S;
            for (int i = o; i < o + n; i++) weights[i] /= 2 * sum;
            double frac(int s, int w) => w <= 0 ? 0 : Max(0, Min((s - 5) * 37.5, w * .5) - Max((s - 6) * 37.5, -w * .5)) / w;
            // Повторяем одну симметричную половину гнезда. Температура хранится как превышение над улицей.
            int iter = 0;
            for (; iter < 175; iter++)
            {
                cancel.ThrowIfCancellationRequested();
                Array.Copy(T, old, T.Length); Array.Clear(input, 0, input.Length); Array.Clear(output, 0, output.Length); Array.Clear(transport, 0, transport.Length);
                double mean = 0;
                for (int s = 0; s < N; s++) for (int i = o + s * L; i < o + s * L + 13 * X; i++) mean += T[i] / (N * 13 * X);
                double p = dp + 9.81 * .37 * (rho - 101300 / (287.05 * (t + mean + 273.15))), want = .6 * eff * Sign(p) * Sqrt(2 * Abs(p) / rho);
                q += .45 * (want - q);
                // Ускорение последовательной релаксации. Нуль функции тока по периметру.
                for (int pass = 0; pass < 36; pass++) for (int s = 0; s < N; s++) for (int z = 0; z < 13; z++) for (int i = o + s * L + z * X, end = i + 17; i < end; i++)
                {
                    double force = (T[i + 1] - T[i] + T[i + 1 + X] - T[i + X]) * 4.5e-8;
                    fresh[i] += 1.64 * ((fresh[i - 1] + fresh[i + 1] + fresh[i - X] + fresh[i + X] + force) * .25 - fresh[i]);
                }
                downF = downB = 0;
                for (int i = o; i < o + n; i++)
                {
                    psi[i] = .5 * (psi[i] + fresh[i]);
                    double u = psi[i] - psi[i - X], v = psi[i - 1] - psi[i];
                    if (u > 0) transport[i + 1].l += u; else transport[i].r -= u;
                    if (v > 0) transport[i + X].b += v; else transport[i].u -= v;
                    if (i % L / X >= 2 && i % L / X <= 10) { if (i % X == 0) downF -= v / (N * 9 * .0003) * 1000; if (i % X == 17) downB -= v / (N * 9 * .0003) * 1000; }
                }
                for (int s = 0; s < N; s++)
                {
                    int j = o + s * L, last = j + 12 * X;
                    double f = Abs(q) * frac(s, Min(bot, top));
                    if (q > 0) { input[j] += f; output[last] += f; transport[j + 1].l += f; transport[last].r += f; for (int i = j + 1 + X; i <= last + 1; i += X) transport[i].b += f; }
                    else { input[last] += f; output[j] += f; transport[last + 1].l += f; transport[j].r += f; for (int i = j + 1; i < last; i += X) transport[i].u += f; }
                    for (int h = 0; h < 2; h++) for (int x = 0; x < 3; x++)
                    {
                        int a = j + h * X + x, b = last + h * X + x; double u = a1 * speed * frac(s, bot) / 6, v = a2 * speed * frac(s, top) / 6;
                        input[a] += u; output[a] += u; input[b] += v; output[b] += v;
                    }
                }
                for (int i = o; i < o + n; i++)
                {
                    ref var e = ref row[i]; ref var v = ref transport[i]; int x = i % X, z = i % L / X, s = i / L - 1;
                    const double g = .17 * face / .025, h = .15 * A / .0375;
                    e.l = (x > 0 ? g : 0) + cp * v.l; e.r = (x < 17 ? g : 0) + cp * v.r; e.b = (z > 0 ? g : 0) + cp * v.b; e.u = (z < 13 ? g : 0) + cp * v.u; e.a = s > 0 ? h : 0; e.c = s < 5 ? h : 0;
                    e.d = 1 / (e.l + e.r + e.b + e.u + e.a + e.c + loss[i] + cp * input[i]); e.f = power * weights[i];
                }
                for (int pass = 0; pass < 33; pass++) for (int i = o; i < o + n; i++)
                {
                    ref var e = ref row[i]; T[i] += (Abs(q) > 1e-7 ? 1.02 : 1.33) * (e.Val(T, i) * e.d - T[i]);
                }
                double scale = (21 - t) / T[mid]; power *= scale;
                double err = 0;
                for (int i = o; i < o + n; i++) { T[i] *= scale; err = Max(err, Abs(T[i] - old[i])); }
                if (err < .000015 && Abs(q - want) < 1e-9) break;
            }
            double heat = 0, water = power * 22 / 5.9 * wet, co = settings.HiveHumidity * .01 * Sat(t), tf = 0, tb = 0;
            for (int i = o; i < o + n; i++) { heat += 2 * T[i] * (loss[i] + cp * output[i]); sat[i] = Sat(T[i] + t); }
            var sinks = new List<(double g, double cap, int j)>[n + 2 * L];
            foreach (var (i, j, S) in faces)
            {
                double ts = t + T[i] * (1 - .13 * U[j]);
                if (j == 0) tf += ts / (N * Z); if (j == 1) tb += ts / (N * Z);
                (sinks[i] ?? (sinks[i] = new List<(double g, double cap, int j)>())).Add((.002 * S, Sat(ts), j)); sinks[i].Sort((a, b) => a.cap.CompareTo(b.cap));
            }
            double sd = settings.OpenFloor ? .30 : 0;
            {
                var C = Arr(); double roof = D * face / .315, floor = sd == 0 ? 0 : D * face / (sd + .015);
                for (int i = o; i < o + n; i++)
                {
                    C[i] = co; ref var e = ref row[i]; ref var v = ref transport[i]; int x = i % X, z = i % L / X, s = i / L - 1;
                    double g = D * .012, h = (x == 0 || x == 17 || z == 0 || z == 13) ? D * A / .0375 : 0;
                    e.l = (x > 0 ? g : 0) + v.l; e.r = (x < 17 ? g : 0) + v.r; e.b = (z > 0 ? g : 0) + v.b; e.u = (z < 13 ? g : 0) + v.u; e.a = s > 0 ? h : 0; e.c = s < 5 ? h : 0;
                    double y = input[i] + (z == 0 ? floor : z == 13 ? roof : 0);
                    e.d = e.l + e.r + e.b + e.u + e.a + e.c + y; e.f = water * weights[i] / 86400 + co * y;
                }
                int iv = 0;
                for (; iv < 2700; iv++)
                {
                    cancel.ThrowIfCancellationRequested();
                    double err = 0;
                    for (int i = o; i < o + n; i++)
                    {
                        ref var e = ref row[i]; double den = e.d, b = e.Val(C, i);
                        if (sinks[i] != null) foreach (var (g, cap, j) in sinks[i]) { if (b <= cap * den) break; b += g * cap; den += g; }
                        double dif = Min(sat[i], b / den) - C[i]; C[i] = Min(sat[i], Max(0, C[i] + (1.0) * dif)); err = Max(err, Abs(dif));
                    }
                    if (err < 2e-8) break;
                }
                var dep = new double[5]; double bulk = 0, md = 0, mf = 0, mv = 0;
                for (int i = o; i < o + n; i++)
                {
                    double con = 0;
                    if (sinks[i] != null) foreach (var (g, cap, j) in sinks[i]) { double w = 2 * 86400 * g * Max(0, C[i] - cap); dep[j] += w; con += w; }
                    ref var e = ref row[i];
                    if (C[i] >= sat[i] - 1e-8) bulk += Max(0, 2 * 86400 * (e.Val(C, i) - e.d * C[i]) - con);
                    double v = (C[i] - co) * 2 * 86400;
                    if (i % L / X == 0) mf += floor * v; if (i % L / X == 13) md += roof * v; mv += output[i] * v;
                }
                var total = dep.Sum() + bulk;
                var field = new FlowField(X, Z, .45, .35);
                for (int j = 0; j < L; j++)
                {
                    int i = o + settings.HiveSlice * L + j;
                    field.T[j] = T[i] + t;
                    field.U[j] = (transport[i + 1].l - transport[i].r) / face;
                    field.V[j] = (transport[i + X].b - transport[i].u) / face;
                    field.Source[j] = weights[i] > 0;
                }
                field.Power = power;
                field.Air = (Abs(q) + (a1 + a2) * speed) * 3600;
                field.Water = water;
                field.Condensate = total;
                field.Converged = iter < 175 && iv < 2700 && Abs(power - heat) < .01 && Abs(water - total - md - mf - mv) < .01;
                field.Details = $"Стенки, °C   передняя {tf:0.0}   ·   задняя {tb:0.0}     |     Нисходящий поток, мм/с   {downF:0.00} / {downB:0.00}\n" +
                    $"Конденсат, г/сут   перед {dep[0]:0.00}   ·   зад {dep[1]:0.00}   ·   бока {dep[2]:0.00}   ·   крыша {dep[3]:0.00}   ·   дно {dep[4]:0.00}   ·   в объёме {bulk:0.00}\n" +
                    $"Вынос влаги, г/сут   летки {mv:0.00}   ·   крыша {md:0.00}   ·   дно {mf:0.00}     |     Сквозной расход {q * 3600:0.000} м³/ч";
                return field;
            }
        }
    }
}
