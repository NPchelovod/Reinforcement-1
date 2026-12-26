// AUDIT 2026-12-19. Версия архива 1. Новые поля (нагрузки, проверки, оптимизация,
// динамика) требуют версии 2 и миграции. Не хранить полные U для каждого кандидата.
// См. 05_Fractal/AUDIT.md, P0.5.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Reinforcement.Aspirant
{
    internal sealed class AspArchive
    {
        public const int CurrentVersion = 2;
        public int Version;
        public Guid SchemeId;
        public string Summary;
        public string Settings;
        public FNode[] Nodes;
        public FBar[] Bars;
        public AspLoadFace[] LoadFaces;
        public AspBeamIdentity[] Beams;
        public AspCalculation[] Calculations;

        internal AspArchive Copy() => (AspArchive)MemberwiseClone();

        /// <summary>
        /// Переносит RevitId/UniqueId из архива Beams в стержни, чтобы идентификаторы
        /// были и в JSON Bars, и в листах расчётов Excel, а не только в отдельном массиве Beams.
        /// </summary>
        internal void SyncBarIdentities()
        {
            if (Beams == null) return;
            Sync(Bars);
            if (Calculations == null) return;
            for (int i = 0; i < Calculations.Length; i++)
                if (Calculations[i] != null) Sync(Calculations[i].Bars);
        }

        private void Sync(FBar[] bars)
        {
            if (bars == null) return;
            int count = Math.Min(bars.Length, Beams.Length);
            for (int i = 0; i < count; i++)
            {
                if (bars[i] == null || Beams[i] == null) continue;
                bars[i].RevitId = Beams[i].RevitId;
                bars[i].UniqueId = Beams[i].UniqueId ?? "";
            }
        }

        internal static AspArchive Create(FractalBuildResult built, AspFractalSettings settings, string summary) =>
            new AspArchive
            {
                Version = CurrentVersion, SchemeId = Guid.NewGuid(), Summary = summary, Settings = settings.ToText(),
                Nodes = built.Model.Nodes.ToArray(), Bars = built.Model.Bars.ToArray(), LoadFaces = built.LoadFaces.ToArray(),
                Beams = new AspBeamIdentity[built.Model.Bars.Count], Calculations = Array.Empty<AspCalculation>()
            };

        internal FNode[] CaseNodes(AspCalculation run, AspResultCase scenario)
        {
            var settings = AspFractalSettings.FromText(run.Settings);
            if (!settings.Separate) return run.Nodes;
            var model = new FModel();
            model.Nodes.AddRange(run.Nodes.Select(n => n.Copy()));
            model.Bars.AddRange(run.Bars);
            var vector = model.GetLoadVector();
            FractalGridBuilder.AssignLoads(model, LoadFaces, settings, new FractalBuildResult());
            foreach (var n in model.Nodes) n.Fz = vector[6 * n.Index + 2];
            settings.Combine(model, vector, scenario?.ExcludedBar >= 0 ? AspLoadCase.Accident :
                scenario?.Service == true ? AspLoadCase.Service : AspLoadCase.Strength);
            foreach (var n in model.Nodes)
            {
                int i = n.Index * 6;
                n.Fx = vector[i];
                n.Fy = vector[i + 1];
                n.Fz = vector[i + 2];
            }
            return model.Nodes.ToArray();
        }

        internal FModel CreateModel(AspFractalSettings settings)
        {
            var original = AspFractalSettings.FromText(Settings);
            if (!settings.SameGeometry(original))
                throw new InvalidOperationException("Изменилась геометрия. Для новой сетки нажмите «Построить схему».");
            var model = new FModel();
            model.Nodes.AddRange(Nodes.Select(node => node.Copy()));
            model.Bars.AddRange(Bars.Select(bar => bar.Copy()));
            FractalGridBuilder.IdentifyPerimeter(model, LoadFaces, settings);
            bool sameSection = settings.SameSection(original);
            bool rebuildSections = settings.TrussMode || settings.UsePipeCatalog || original.UsePipeCatalog;
            bool recalculateLoads = settings.Separate || !settings.SameLoads(original) ||
                (settings.IncludeSelfWeight && (!sameSection || rebuildSections));
            double[] additionalLoads = null;
            if (recalculateLoads)
            {
                additionalLoads = model.GetLoadVector();
                FractalGridBuilder.AssignLoads(model, LoadFaces, original, new FractalBuildResult());
                var generated = model.GetLoadVector();
                for (int i = 0; i < additionalLoads.Length; i++) additionalLoads[i] -= generated[i];
            }
            settings.ValidateStiffness();
            settings.GetSection(out double area, out double iy, out double iz, out double j);
            foreach (var bar in model.Bars)
            {
                if (rebuildSections)
                {
                    settings.SetBarSectionAndStiffness(bar, area, iy);
                    CheckBar(bar, model.Nodes.Count);
                    continue;
                }
                double factorRatio = settings.GetStiffnessFactor(bar.Level, bar.Role) /
                    original.GetStiffnessFactor(bar.Level, bar.Role);
                double factor = factorRatio * bar.MemberFactor;
                bar.StiffnessFactor *= factor;
                bar.E *= settings.E_MPa / original.E_MPa * factor;
                bar.G *= settings.E_MPa / original.E_MPa * (1 + original.PoissonRatio) / (1 + settings.PoissonRatio) * factor;
                if (!sameSection)
                {
                    bar.A = area;
                    bar.Iy = iy;
                    bar.Iz = iz;
                    bar.J = j;
                    bar.MassPerMm = settings.DensityKgM3 * area * 1e-9;
                }
                CheckBar(bar, model.Nodes.Count);
            }

            if (recalculateLoads)
            {
                FractalGridBuilder.AssignLoads(model, LoadFaces, settings, new FractalBuildResult());
                foreach (var node in model.Nodes)
                {
                    int d = node.Index * 6;
                    node.Fx += additionalLoads[d];
                    node.Fy += additionalLoads[d + 1];
                    node.Fz += additionalLoads[d + 2];
                }
            }
            return model;
        }

        internal void Validate()
        {
            Require(Version == 1 || Version == CurrentVersion, "Эта версия архива схемы не поддерживается.");
            Require(SchemeId != Guid.Empty && !string.IsNullOrWhiteSpace(Settings), "Отсутствует идентификатор схемы или настройки.");
            var settings = CheckSettings(Settings);
            Require(Nodes?.Length > 0 && Bars?.Length > 0 && LoadFaces != null && Beams?.Length == Bars.Length &&
                Calculations != null, "В архиве отсутствуют обязательные данные схемы.");
            CheckModel(Nodes, Bars);
            CheckBarsDepth(Bars, settings.Depth);
            Require(Bars.All(bar => Positive(bar.E * bar.MemberFactor) && Positive(bar.G * bar.MemberFactor) &&
                Positive(bar.StiffnessFactor * bar.MemberFactor)), "Индивидуальный коэффициент даёт недопустимую жёсткость.");
            var uniqueIds = new HashSet<string>(StringComparer.Ordinal);
            var ids = new HashSet<long>();
            foreach (var beam in Beams)
            {
                Require(beam != null && beam.RevitId > 0 && !string.IsNullOrWhiteSpace(beam.UniqueId)
                    && uniqueIds.Add(beam.UniqueId) && ids.Add(beam.RevitId), "Повторяется или отсутствует ID балки.");
            }
            foreach (var face in LoadFaces)
                Require(face != null && face.A >= 0 && face.A < Nodes.Length && face.B >= 0 && face.B < Nodes.Length &&
                    face.C >= 0 && face.C < Nodes.Length && face.A != face.B && face.B != face.C && face.A != face.C &&
                    (face.D == -1 || (face.D >= 0 && face.D < Nodes.Length &&
                        face.D != face.A && face.D != face.B && face.D != face.C)) &&
                    face.Sector >= 0 && face.Sector <= 6, "Неверная грузовая грань.");
            var numbers = new HashSet<int>();
            foreach (var run in Calculations)
            {
                Require(run != null && run.Number > 0 && run.Number < int.MaxValue && numbers.Add(run.Number)
                    && run.Nodes?.Length == Nodes.Length && run.Bars?.Length == Bars.Length && run.Cases?.Length > 0,
                    "Неверный номер или размер сохранённого расчёта.");
                CheckMassHistory(run);
                var runSettings = CheckSettings(run.Settings);
                CheckModel(run.Nodes, run.Bars);
                CheckBarsDepth(run.Bars, runSettings.Depth);
                for (int i = 0; i < Bars.Length; i++)
                    Require(Bars[i].NodeA == run.Bars[i].NodeA && Bars[i].NodeB == run.Bars[i].NodeB &&
                        Bars[i].PlanCrossing == run.Bars[i].PlanCrossing && Bars[i].CrossesAnother == run.Bars[i].CrossesAnother,
                        "Связность стержней отличается от сохранённого расчёта.");
                var excludedBars = new HashSet<int>();
                foreach (var entry in run.Cases)
                {
                    Require(entry != null && entry.ExcludedBar >= -1 && entry.ExcludedBar < Bars.Length &&
                        (!entry.Service || (entry.ExcludedBar == -1 && runSettings.Separate && entry != run.Cases[0])) &&
                        excludedBars.Add(entry.Service ? -2 : entry.ExcludedBar) && entry.Solution != null && !string.IsNullOrWhiteSpace(entry.Name) &&
                        Finite(entry.Scale) && entry.Scale > 0 && (entry.Paths == null || entry.Paths.All(i => i >= 0 && i < Bars.Length)),
                        "Некорректный сценарий расчёта.");
                    var solution = entry.Solution;
                    Require(Finite(solution.RemovedLoadZ) && (solution.RemovedNodes == null ||
                        (solution.RemovedNodes.Distinct().Count() == solution.RemovedNodes.Length &&
                         solution.RemovedNodes.All(i => i >= 0 && i < run.Nodes.Length && !run.Nodes[i].Fixed))),
                        "Некорректный список утраченных узлов.");
                    Require(solution.PullDownLoads == null || (entry.ExcludedBar >= 0 &&
                        solution.PullDownLoads.Length == 12 && solution.PullDownLoads.All(Finite)),
                        "Неверный вектор догрузки PullDown.");
                    if (!solution.Converged) continue;
                    Require(solution.U?.Length == checked(Nodes.Length * 6) && solution.U.All(Finite) &&
                        solution.AxialForces?.Length == Bars.Length && solution.AxialForces.All(Finite) &&
                        solution.BendingMoments?.Length == Bars.Length && solution.BendingMoments.All(m => Finite(m) && m >= 0),
                        "Размеры или значения перемещений и усилий не соответствуют схеме.");
                }
            }
            Version = CurrentVersion; // Version 1 defaults to the historical frame and no removed joints.
        }

        private static void CheckMassHistory(AspCalculation run)
        {
            var duration = run.OptimizationSeconds;
            Require(!duration.HasValue || (Finite(duration.Value) && duration.Value >= 0),
                "Неверное время оптимизации.");
            double previous = 0;
            foreach (var point in run.MassHistory ?? Array.Empty<AspMassPoint>())
            {
                Require(duration.HasValue && point != null && Finite(point.Seconds) &&
                    point.Seconds >= previous && point.Seconds <= duration.Value + 1e-8 && Finite(point.MassKg) && point.MassKg >= 0,
                    "Неверная точка графика массы.");
                previous = point.Seconds;
            }
        }

        private static AspFractalSettings CheckSettings(string value)
        {
            Require(!string.IsNullOrWhiteSpace(value), "Отсутствуют параметры расчёта.");
            var settings = AspFractalSettings.FromText(value);
            settings.ValidateStiffness();
            if (settings.TrussMode) settings.ValidateTruss();
            settings.GetSection(out _, out _, out _, out _);
            return settings;
        }

        private static void CheckBarsDepth(FBar[] bars, int depth) =>
            Require(bars.All(bar => bar.Level <= depth), "Уровни стержней превышают глубину расчётной сетки.");

        private static void CheckModel(FNode[] nodes, FBar[] bars)
        {
            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                Require(node != null && node.Index == i && Finite(node.X) && Finite(node.Y) && Finite(node.Z) &&
                    Finite(node.Fx) && Finite(node.Fy) && Finite(node.Fz), "Неверные данные узла " + i + ".");
            }
            for (int i = 0; i < bars.Length; i++)
            {
                var bar = bars[i];
                Require(bar != null && bar.Index == i, "Неверный индекс стержня " + i + ".");
                CheckBar(bar, nodes.Length);
                double length = (nodes[bar.NodeA].Position - nodes[bar.NodeB].Position).Length;
                Require(length > 1e-6 && Finite(length), "Нулевая или некорректная длина стержня №" + (i + 1) + ".");
            }
        }

        private static void CheckBar(FBar bar, int nodes)
        {
            Require(bar.NodeA >= 0 && bar.NodeA < nodes && bar.NodeB >= 0 && bar.NodeB < nodes && bar.NodeA != bar.NodeB
                && bar.Level >= 0 && bar.Level <= 5 && Enum.IsDefined(typeof(FBarRole), bar.Role)
                && (bar.PlanCrossing == 0 || (bar.PlanCrossing != int.MinValue && bar.CrossesAnother))
                && Positive(bar.E) && Positive(bar.G) && Positive(bar.A) && Positive(bar.Iy) && Positive(bar.Iz) && Positive(bar.J)
                && Positive(bar.StiffnessFactor) && Positive(bar.MemberFactor) && Finite(bar.MassPerMm) && bar.MassPerMm >= 0,
                "Некорректные свойства стержня №" + (bar.Index + 1) + ".");
        }

        private static bool Finite(double value) => AspFractalSettings.IsFinite(value);
        private static bool Positive(double value) => Finite(value) && value > 0;
        internal static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException(error);
        }

        internal static JsonSerializer CreateSerializer() => JsonSerializer.Create(new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            FloatParseHandling = FloatParseHandling.Double,
            MaxDepth = 32,
            Converters = { new StringEnumConverter() },
            ContractResolver = new ArchiveContract()
        });

        private sealed class ArchiveContract : Newtonsoft.Json.Serialization.DefaultContractResolver
        {
            protected override IList<Newtonsoft.Json.Serialization.JsonProperty> CreateProperties(Type type, MemberSerialization serialization)
            {
                var properties = base.CreateProperties(type, serialization);
                if (type == typeof(FNode))
                    return properties.Where(property => property.UnderlyingName != nameof(FNode.Position)).ToList();
                if (type == typeof(AspCalculation))
                    return properties.Where(property => property.UnderlyingName != nameof(AspCalculation.Title)).ToList();
                return properties;
            }
        }
    }

    internal sealed class AspBeamIdentity
    {
        public long RevitId;
        public string UniqueId;
    }

    internal sealed class AspCalculation
    {
        public int Number;
        public string Settings;
        public string Summary;
        public FNode[] Nodes;
        public FBar[] Bars;
        public AspResultCase[] Cases;
        public AspMassPoint[] MassHistory = Array.Empty<AspMassPoint>();
        public double? OptimizationSeconds;

        public string Title => "Расчёт " + Number;
    }

    internal sealed class AspResultCase
    {
        public AspResultCase() { }

        internal AspResultCase(string name, FSolverResult solution, int excludedBar, ISet<int> paths)
        {
            Name = name;
            Solution = solution;
            ExcludedBar = excludedBar;
            Paths = paths == null ? null : new HashSet<int>(paths);
        }

        public string Name { get; set; }
        public FSolverResult Solution;
        public int ExcludedBar;
        public bool Service;
        public HashSet<int> Paths;
        public double Scale = 1;
    }
}
