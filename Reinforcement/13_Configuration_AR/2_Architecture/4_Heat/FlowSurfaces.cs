using System;
using System.Collections.Generic;
using System.Linq;
using static System.Math;

namespace Reinforcement.Heat
{
    internal enum SectionEdge { Left, Right, Floor, Ceiling, Hidden }

    // Одна полоса поверхности и одномерная сетка от воздуха комнаты к улице.
    // Температуры в центрах объёмов. Сопротивления половин соседних ячеек складываются.
    internal sealed class SurfaceStrip
    {
        internal readonly SectionEdge Edge;
        internal readonly SurfaceKind Kind;
        internal readonly int Cell;
        internal readonly double From, To;
        internal readonly double[] Nodes;
        internal double Temperature, RH;
        internal string Name => (Kind == SurfaceKind.Glazing ? "стекло" : Kind == SurfaceKind.Wall ? "стена" :
            Kind == SurfaceKind.Floor ? "пол" : Kind == SurfaceKind.Ceiling ? "потолок" : "дверь") +
            (Edge == SectionEdge.Left ? " слева" : Edge == SectionEdge.Right ? " справа" :
             Edge == SectionEdge.Hidden ? " вне среза" : "");
        internal string Location => Edge == SectionEdge.Hidden ? Name :
            $"{Name}, {(Edge == SectionEdge.Left || Edge == SectionEdge.Right ? "Z" : "X")} {From:0.00}–{To:0.00} м";

        private readonly double[] gain, term, weight, next;
        private readonly double airFactor, surfaceFactor, ambientGain, heaterOffset;
        internal readonly double Conductance;

        internal SurfaceStrip(SectionEdge edge, SurfaceKind kind, int cell, double from, double to,
            double ua, double start, double outsideTemperature, double alpha,
            double[] capacity, double[] resistance, double floorFlux = 0)
        {
            Edge = edge;
            Kind = kind;
            Cell = cell;
            From = from;
            To = to;
            double outside = outsideTemperature;
            heaterOffset = floorFlux / alpha;
            int n = capacity.Length;
            Nodes = new double[n];
            gain = new double[n];
            term = new double[n];
            weight = new double[n];
            next = new double[n];
            double total = resistance.Sum();
            double flux = (start - outside) / total;
            double distance = 0;
            for (int i = 0; i < n; i++)
            {
                distance += resistance[i];
                Nodes[i] = start - flux * distance;
            }
            Temperature = start - flux / alpha;
            // Неявный шаг 1 с. Исключаем внутренние узлы от улицы к комнате.
            // После исключения T[i] = gain[i] * T[i-1] + term[i].
            for (int i = n - 1; i >= 0; i--)
            {
                double inner = 1 / resistance[i], outer = 1 / resistance[i + 1];
                double den = capacity[i] + inner + outer * (i + 1 == n ? 1 : 1 - gain[i + 1]);
                gain[i] = inner / den;
                weight[i] = capacity[i] / den;
                next[i] = outer / den;
            }
            ambientGain = next[n - 1] * outside;
            // Приведение площади к UA из баланса сохраняет потери всего окна при расчёте центра стекла.
            airFactor = ua * total / resistance[0];
            surfaceFactor = 1 / (alpha * resistance[0]);
            Conductance = airFactor * (1 - gain[0]);
        }

        internal double Prepare()
        {
            int last = Nodes.Length - 1;
            term[last] = weight[last] * Nodes[last] + ambientGain;
            for (int i = last - 1; i >= 0; i--)
                term[i] = weight[i] * Nodes[i] + next[i] * term[i + 1];
            return airFactor * term[0] - Conductance * heaterOffset;
        }

        internal void Advance(double air)
        {
            air += heaterOffset;
            double value = air;
            for (int i = 0; i < Nodes.Length; i++)
                Nodes[i] = value = term[i] + gain[i] * value;
            Temperature = air - (air - Nodes[0]) * surfaceFactor;
        }
    }

    internal static class FlowSurfaces
    {
        internal static List<SurfaceStrip> Build(HeatProject p, Balance b, FlowField f)
        {
            var strips = new List<SurfaceStrip>();
            double right = !f.RightWindow ? 0 : f.LeftWindow ? .5 : 1;
            double extra = f.HasWindow && b.Windows > 0 ? 1 + p.ExtraWindowLoss / 100 : 1;
            var glass = Physics.Window(p);
            void Attach(SurfaceKind kind, double area, double ua, double outside, double alphaOut)
            {
                if (area <= 0 || ua <= 0) return;
                bool window = kind == SurfaceKind.Glazing;
                bool horizontal = kind == SurfaceKind.Floor || kind == SurfaceKind.Ceiling;
                double alpha = window ? 8 : 8.7;
                var capacity = new List<double>();
                var links = new List<double>();
                double prev = 1 / alpha;
                void Volume(double r, double massHeat)
                {
                    links.Add(prev + r / 2);
                    capacity.Add(massHeat);
                    prev = r / 2;
                }
                if (window)
                {
                    ua *= extra;
                    double pane = p.GlassMm / 1000;
                    double u = p.UseImportedRoom ? ua / area : glass.Ug * extra;
                    double gap = p.Chambers == 0 ? 0 :
                        Max(0, 1 / u - prev - 1 / alphaOut - (p.Chambers + 1) * pane) / p.Chambers;
                    for (int i = 0; i <= p.Chambers; i++)
                    {
                        if (i != 0) prev += gap;
                        Volume(pane, pane * 2500 * 840);
                    }
                }
                else if (kind == SurfaceKind.Door)
                {
                    // У двери в снимке нет состава. Нулевая теплоёмкость даёт стационарную связь.
                    Volume(Max(0, area / ua - prev - 1 / alphaOut), 0);
                }
                else
                {
                    var layers = horizontal ? p.Slab : p.Wall;
                    double scale = p.UseImportedRoom ?
                        Max(0, area / ua - prev - 1 / alphaOut) / layers.Sum(l => l.R) : 1;
                    foreach (var layer in layers)
                    {
                        int count = Min(16, Max(1, (int)Ceiling(layer.Mm / 20)));
                        for (int i = 0; i < count; i++)
                            Volume(Max(1e-9, layer.R * scale / count), layer.Mass * layer.SpecificHeat / count);
                    }
                }
                links.Add(prev + 1 / alphaOut);
                var c = p.FlowSteady ? new double[capacity.Count] : capacity.ToArray();
                var resistances = links.ToArray();
                void Strip(SectionEdge side, int cell, double from, double to, double fraction)
                {
                    if (fraction <= 0 || to <= from) return;
                    strips.Add(new SurfaceStrip(side, kind, cell, from, to,
                        ua * fraction, p.InitialAir, outside, alpha, c, resistances,
                        kind == SurfaceKind.Floor ? f.FloorPower / b.Area : 0));
                }

                if (horizontal)
                {
                    bool floor = kind == SurfaceKind.Floor;
                    double dx = f.Width / f.Columns;
                    for (int x = 0; x < f.Columns; x++)
                        Strip(floor ? SectionEdge.Floor : SectionEdge.Ceiling,
                            (floor ? 0 : f.Rows - 1) * f.Columns + x, x * dx, (x + 1) * dx, 1.0 / f.Columns);
                    return;
                }

                double dz = f.Height / f.Rows;
                for (int z = 0; z < f.Rows; z++)
                {
                    double lo = z * dz, hi = (z + 1) * dz;
                    void Pair(double start, double end, double fraction)
                    {
                        if (end <= start + 1e-9) return;
                        Strip(SectionEdge.Left, z * f.Columns, start, end, fraction * (1 - right));
                        Strip(SectionEdge.Right, (z + 1) * f.Columns - 1, start, end, fraction * right);
                    }
                    if (kind == SurfaceKind.Door || (window && !f.HasWindow))
                        Strip(SectionEdge.Hidden, z * f.Columns, lo, hi, 1.0 / f.Rows);
                    else if (window)
                    {
                        double start = Max(lo, f.Sill), end = Min(hi, f.Head);
                        Pair(start, end, (end - start) / (f.Head - f.Sill));
                    }
                    else if (f.HasWindow && f.Height - (f.Head - f.Sill) > 1e-6)
                    {
                        double solid = f.Height - (f.Head - f.Sill);
                        double low = Min(hi, f.Sill), high = Max(lo, f.Head);
                        Pair(lo, low, (low - lo) / solid);
                        Pair(high, hi, (hi - high) / solid);
                    }
                    else Pair(lo, hi, 1.0 / f.Rows);
                }
            }
            if (p.UseImportedRoom)
            {
                // Снимок хранит U, площади и среды, но не сетку слоёв каждой грани.
                foreach (var group in b.Parts.Where(a => !a.Heated && a.NetArea > 0).GroupBy(a => a.Kind))
                {
                    double ua = group.Sum(a => a.U * a.NetArea);
                    if (ua > 0) Attach(group.Key, group.Sum(a => a.NetArea), ua,
                        group.Sum(a => a.Temperature * a.U * a.NetArea) / ua, 23);
                }
            }
            else
            {
                Attach(SurfaceKind.Wall, b.NetWall, b.NetWall * b.WallU, p.Outside, 23);
                Attach(SurfaceKind.Glazing, b.WindowArea, b.WindowArea * glass.Uw, p.Outside, 23);
                if (p.UseSlab) Attach(p.Upward ? SurfaceKind.Ceiling : SurfaceKind.Floor,
                    b.Area, b.Area * b.SlabU, p.SlabTemperature, b.SlabAlphaOut);
            }
            return strips;
        }
    }
}
