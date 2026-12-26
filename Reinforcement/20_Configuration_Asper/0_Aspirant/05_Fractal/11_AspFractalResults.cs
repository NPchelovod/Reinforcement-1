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
        public double? MinimumKn { get; private set; }
        public double? MaximumKn { get; private set; }
        public double? Importance { get; private set; }
        public double? Slenderness { get; private set; }
        public double? CompressionPenalty { get; private set; }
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
            var lost = solution?.RemovedNodes == null ? null : new HashSet<int>(solution.RemovedNodes);
            AspTrussEnvelope envelope = null;
            FModel model = null;
            if (settings.TrussMode && run != null && run.Cases[0].Solution.Converged && run.Cases[0].ExcludedBar < 0 &&
                !(run.Cases[0].Solution.RemovedNodes?.Length > 0))
            {
                model = new FModel();
                model.Nodes.AddRange(nodes);
                model.Bars.AddRange(bars);
                envelope = new AspTrussEnvelope(model, run.Cases[0].Solution,
                    run.Cases.Skip(1).Where(c => !c.Service).Select(c => new FBarFailureResult(c.ExcludedBar, c.Solution)), settings);
            }
            if (model == null && settings.TrussMode && settings.TrussCheckSp16 && solution?.Converged == true)
            {
                model = new FModel();
                model.Nodes.AddRange(nodes);
                model.Bars.AddRange(bars);
            }
            foreach (var binding in scheme.Bindings)
            {
                var bar = bars[binding.BarIndex];
                var pipe = settings.DisplayPipe(bar);
                var length = (nodes[bar.NodeB].Position - nodes[bar.NodeA].Position).Length;
                bool excluded = !AspTrussSolver.IsActive(bar, result?.ExcludedBar ?? -1, lost);
                bool converged = solution != null && solution.Converged;
                bool hasForces = converged && !excluded;
                double? usage = !bar.Disabled && envelope != null ? (double?)envelope.Importance[bar.Index] : null;
                bool wallCheck = settings.TrussMode && settings.TrussCheckSp16 && hasForces &&
                    !AspTrussResistance.WallExempt(bar.A, Math.Min(bar.Iy, bar.Iz), settings);
                double? slenderness = null;
                if (model != null && hasForces && settings.TrussCheckSp16)
                {
                    var resistance = new AspTrussResistance(model, bar, length, settings);
                    slenderness = resistance.Slenderness;
                    if (usage == null) usage = resistance.Utilization(solution.AxialForces[bar.Index]);
                }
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
                    MassKg = bar.Disabled ? 0 : length * bar.MassPerMm,
                    AxialKn = hasForces ? (double?)(solution.AxialForces[bar.Index] / 1000) : null,
                    MinimumKn = !bar.Disabled && envelope != null ? (double?)(envelope.Minimum[bar.Index] / 1000) : null,
                    MaximumKn = !bar.Disabled && envelope != null ? (double?)(envelope.Maximum[bar.Index] / 1000) : null,
                    Importance = wallCheck ? null : usage,
                    Slenderness = slenderness,
                    CompressionPenalty = !bar.Disabled && envelope != null ? (double?)envelope.CompressionPenalty[bar.Index] : null,
                    BendingKnm = hasForces ? (double?)(solution.BendingMoments[bar.Index] / 1e6) : null,
                    VerticalMm = hasForces ? (double?)Math.Max(Math.Abs(solution.U[bar.NodeA * 6 + 2]),
                        Math.Abs(solution.U[bar.NodeB * 6 + 2])) : null,
                    Status = bar.Disabled ? "Исключён при подборе" : excluded ? "Исключён в сценарии" : result == null ? "Ожидает расчёта" :
                        !converged ? "Расчёт не сошёлся" : wallCheck ? "Требуется проверка стенки" :
                        (usage > 1 && settings.TrussCheckSp16) ? "СП 16: η > 1" :
                        result.Paths?.Contains(bar.Index) == true ? "Силовой путь" : "Рассчитан"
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
