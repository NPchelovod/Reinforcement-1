using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Reinforcement.Aspirant
{
    internal sealed class AspBarRow
    {
        public int Number { get; private set; }
        public long ElementId { get; private set; }
        public string Role { get; private set; }
        public int Level { get; private set; }
        public double LengthMm { get; private set; }
        public string Section { get; private set; }
        public double Factor { get; private set; }
        public double MemberFactor { get; private set; }
        public double Modulus { get; private set; }
        public double MassKg { get; private set; }
        public double? AxialKn { get; private set; }
        public double? BendingKnm { get; private set; }
        public double? VerticalMm { get; private set; }
        public string Status { get; private set; }

        internal static List<AspBarRow> Create(AspFractalSession.DocumentScheme scheme, AspCalculation run, AspResultCase result)
        {
            var rows = new List<AspBarRow>(scheme.Bindings.Count);
            var settings = AspFractalSettings.FromText(run?.Settings ?? scheme.Archive.Settings);
            var bars = run?.Bars ?? scheme.Archive.Bars;
            var nodes = run?.Nodes ?? scheme.Archive.Nodes;
            var solution = result?.Solution;
            foreach (var binding in scheme.Bindings)
            {
                var bar = bars[binding.BarIndex];
                var pipe = settings.DisplayPipe(bar);
                var length = (nodes[bar.NodeB].Position - nodes[bar.NodeA].Position).Length;
                bool excluded = result != null && result.ExcludedBar == bar.Index;
                bool converged = solution != null && solution.Converged;
                bool hasForces = converged && !excluded;
                rows.Add(new AspBarRow
                {
                    Number = bar.Index + 1,
                    ElementId = binding.BeamId.Value,
                    Role = RoleName(bar.Role),
                    Level = bar.Level,
                    LengthMm = length,
                    Section = PipeName(pipe.Diameter, pipe.Wall),
                    Factor = bar.StiffnessFactor * (run == null ? bar.MemberFactor : 1.0),
                    Modulus = bar.E * (run == null && !settings.UsePipeCatalog ? bar.MemberFactor : 1.0),
                    MemberFactor = bar.MemberFactor,
                    MassKg = length * bar.MassPerMm,
                    AxialKn = hasForces ? (double?)(solution.AxialForces[bar.Index] / 1000) : null,
                    BendingKnm = hasForces ? (double?)(solution.BendingMoments[bar.Index] / 1e6) : null,
                    VerticalMm = hasForces ? (double?)Math.Max(Math.Abs(solution.U[bar.NodeA * 6 + 2]),
                        Math.Abs(solution.U[bar.NodeB * 6 + 2])) : null,
                    Status = excluded ? "Исключён" : result == null ? "Ожидает расчёта" :
                        !converged ? "Расчёт не сошёлся" : result.Paths?.Contains(bar.Index) == true ? "Силовой путь" : "Рассчитан"
                });
            }
            return rows;
        }

        internal static string PipeName(double diameter, double wall) =>
            string.Format(CultureInfo.CurrentCulture, "Ø{0:G} × {1:G}", diameter, wall);

        internal static string RoleName(FBarRole role)
        {
            switch (role)
            {
                case FBarRole.LowerChord: return "Нижний пояс";
                case FBarRole.UpperChord: return "Верхний пояс";
                case FBarRole.Vertical: return "Стойка";
                case FBarRole.Diagonal: return "Раскос";
                default: return "Стержень купола";
            }
        }
    }
}
