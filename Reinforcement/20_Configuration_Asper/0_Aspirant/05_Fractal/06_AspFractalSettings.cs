using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Reinforcement.Aspirant
{
    internal enum AspLoadCase { Strength, Service, Accident }
    public enum FractalGeometry { Flat, Dome }
    public enum AspSolverKind { Fractal, Exhaustive, Neighborhood, Continuous, Annealing, AlternatePaths, AdaptiveGraph, Adjoint, HybridGraph, Multiscale, MultiStart, Ntp, MultiNtp }
    public enum AspNodeLossMode { PreserveAll, AllowLocalLoss }
    public enum AspFractalStartKind { Optimized, Hierarchy, Thin }

    /// <summary>
    /// Параметры фрактальной схемы. Файл: %APPDATA%\Reinforcement\AspFractalSettings.txt
    /// </summary>
    public sealed class AspFractalSettings
    {
        /// <summary>Глубина дробления от 0 до 5. На каждом уровне треугольник делится на четыре.</summary>
        public int Depth = 2;

        public FractalGeometry Geometry = FractalGeometry.Flat;
        public string BeamFamilyName = "ЕСБалкаАдапV1";
        public double StructuralDepthMm = 1000;
        public bool BuildDownward;

        /// <summary>Стрела подъёма в режиме Dome. При 0 выбирается автоматически.</summary>
        public double RiseMm = 0;

        public double E_MPa = 206000;
        public double PoissonRatio = 0.3;
        public double DensityKgM3 = 7850;
        public double DiameterMm = 114;
        public double WallMm = 4;
        public bool UsePipeCatalog = true;
        public bool TrussMode;
        public double TrussSupportToleranceMm = 200;
        public int TrussPipeTypesPerLevel = 3;
        public bool TrussUseCatalog;
        public double TrussLevelRatio = 0.65;
        public double TrussResistanceMPa = 200;
        public double TrussBucklingReserve = 2;
        public bool TrussCheckSp16;
        public double Sp16GammaC = 1;
        public double Sp16LengthFactor = 1;
        public double TrussDisplacementMm = 50;

        public bool SeparateCombinations;
        public bool SnowLoad;
        public bool ReduceMirrors;
        public double FailureSpanMm = 0;
        public double ServiceQ = 1;
        public double LongLoadKPa = 0;
        public double PermanentGamma = 1.1;
        public double LongDesignFactor = 1.2;
        public double SteelWeightGamma = 1.05;

        internal bool Separate => TrussMode && SeparateCombinations;
        internal double LongLoad => Separate ? LongLoadKPa : 0;
        internal double AccidentQ => SnowLoad ? 0.5 : 0.35;
        internal double DesignQ => SnowLoad ? 1.4 : AreaLoadKPa < 2 ? 1.3 : 1.2;

        // Векторы узлов содержат нормативную сумму. Добавки, в том числе
        // импортированные, относятся к постоянным, вес труб выделен отдельно.
        internal double LoadZ(FNode n, AspLoadCase kind)
        {
            if (!Separate) return n.Fz;
            if (kind == AspLoadCase.Accident) return n.Fz + (AccidentQ - 1) * n.ShortZ;
            if (kind == AspLoadCase.Service) return n.Fz + (ServiceQ - 1) * n.ShortZ;
            return PermanentGamma * (n.Fz - n.WeightZ - n.LongZ - n.ShortZ) +
                SteelWeightGamma * n.WeightZ + LongDesignFactor * n.LongZ + DesignQ * n.ShortZ;
        }

        internal void Combine(FModel model, double[] vector, AspLoadCase kind)
        {
            if (!Separate) return;
            foreach (var node in model.Nodes)
            {
                int i = 6 * node.Index;
                if (kind == AspLoadCase.Strength)
                {
                    vector[i] *= PermanentGamma;
                    vector[i + 1] *= PermanentGamma;
                }
                vector[i + 2] = LoadZ(node, kind);
            }
        }

        internal bool PassMovement(FSolverResult solution, bool failure)
        {
            if (solution?.Converged != true) return false;
            if (!Separate) return solution.MaxTranslation <= TrussDisplacementMm;
            return failure ? solution.MaxVerticalDisplacement <= FailureSpanMm / 30 :
                solution.Service?.Converged == true && solution.Service.MaxVerticalDisplacement <= TrussDisplacementMm;
        }

        internal string CombinationText => $"Целая, прочность: {PermanentGamma:G}G + {SteelWeightGamma:G}W + {LongDesignFactor:G}D + {DesignQ:G}Q. " +
            $"Эксплуатация: G + W + D + {ServiceQ:G}Q, |Uz| ≤ {TrussDisplacementMm:G} мм." +
            (IntactOnly ? "" : $" Отказ: G + W + D + {AccidentQ:G}Q, |Uz| ≤ {FailureSpanMm:G}/30 = {FailureSpanMm/30:G5} мм.") +
            " Q — " + (SnowLoad ? "снег." : "нагрузка от людей.") + " Статическая модель, применимость пролёта проверяет проектировщик.";

        public bool IncludeSelfWeight = true;
        public double PermanentLoadKPa = 1.0;
        public double AreaLoadKPa = 1.5;
        public int VariableLoadSector;
        public double NodeLoadN = 0;

        // 0 отключает автоматические сценарии. Выбранный в Revit стержень проверяется отдельно.
        public int FailureScenarioCount = 3;
        public bool IntactOnly;
        public bool FailurePullDown;
        public AspNodeLossMode NodeLossMode;
        public int MaxLostNodes = 2;
        public double MaxLostVerticalLoadPercent = 5;

        internal bool AllowLocalLoss => NodeLossMode == AspNodeLossMode.AllowLocalLoss;

        internal bool AcceptsLoss(FModel model, FSolverResult solution)
        {
            if (!solution.Converged) return false;
            var removed = solution.RemovedNodes;
            if (removed.Length == 0) return true;
            if (!AllowLocalLoss || removed.Length > MaxLostNodes) return false;
            double lost = 0, total = 0;
            foreach (var node in model.Nodes) total += Math.Abs(LoadZ(node, AspLoadCase.Accident));
            foreach (int index in removed) lost += Math.Abs(LoadZ(model.Nodes[index], AspLoadCase.Accident));
            return lost <= total * MaxLostVerticalLoadPercent / 100;
        }

        internal string FailureCriterion => IntactOnly ? "Только целая схема. Одиночные отказы отключены." :
            AllowLocalLoss ? $"Допустимая локальная потеря: до {MaxLostNodes} узл., до {MaxLostVerticalLoadPercent:G}% вертикальной нагрузки за сценарий."
                : "Сохранение всех узлов при проверяемых отказах.";
        internal string TrussChecks => (TrussCheckSp16
            ? $"СП 16 для круглых труб: Ry {TrussResistanceMPa:G} МПа, γc {Sp16GammaC:G}, μ {Sp16LengthFactor:G}. Проверены осевое усилие, устойчивость стержня и гибкость."
            : $"Ферма: сопротивление {TrussResistanceMPa:G} МПа, запас к силе Эйлера {TrussBucklingReserve:G}.") +
            (Separate ? " " + CombinationText : $" Предел |U| {TrussDisplacementMm:G} мм.");

        internal string FailureLoading => Separate
            ? (FailurePullDown ? "PullDown по усилиям целой схемы на особое сочетание." : "Статический отказ при особом сочетании.")
            : FailurePullDown
            ? "PullDown: исходные нагрузки и однократная догрузка противоположным действием удалённого стержня."
            : "Статический отказ: удаление стержня при исходных нагрузках.";

        public AspSolverKind Solver = AspSolverKind.Fractal;
        public int ExhaustiveSeconds = 30;
        public int ExhaustiveWorkers;
        public int GeneratorCalls; // 0 — распределить по общему лимиту
        public int RefinementBudget = 64;
        public int RefinementSeed = 4253;
        public bool RotateRoofGroups;
        internal AspFractalSettings BranchCopy() => (AspFractalSettings)MemberwiseClone();
        public int SolveLimit; // 0 — число вызовов МКЭ не ограничено.
        public bool ExhaustiveUseFractalSeed = true;
        public bool DirectedExhaustive;
        public bool MirrorFirstExhaustive;
        public bool CoarseExhaustive;
        public string AllowedTrussPipes = "";
        public AspFractalStartKind FractalStartKind;
        public bool ExhaustiveRemoveOtherBars = true;
        public bool PerimeterFrameProtection = true;
        public bool MirrorFractal;

        public double IntervalSeconds = 10;
        public int Frames = 10;
        public bool AnimateDeformation;
        internal int DisplayFrames => AnimateDeformation ? Frames : Math.Min(Frames, 1);
        public bool AutoScale = true;
        public double MaxScale = 500;

        private readonly double[] _levelFactors = { 1, 1, 1, 1, 1, 1 };
        private readonly double[] _roleFactors = { 1, 1, 1, 1, 1 };

        internal double GetLevelFactor(int level) => _levelFactors[level];
        internal double GetRoleFactor(FBarRole role) => _roleFactors[(int)role];
        internal void SetLevelFactor(int level, double factor) => _levelFactors[level] = ValidateFactor(factor);
        internal void SetRoleFactor(FBarRole role, double factor) => _roleFactors[(int)role] = ValidateFactor(factor);
        internal double GetStiffnessFactor(int level, FBarRole role) => GetLevelFactor(level) * GetRoleFactor(role);

        // Для геометрически подобных сечений момент инерции пропорционален четвёртой степени стороны.
        internal static double VisualSectionSideMm(double diameterMm, double stiffnessFactor)
            => diameterMm * Math.Sqrt(Math.Sqrt(stiffnessFactor));

        internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        internal void ValidateTruss()
        {
            if (!IsFinite(TrussSupportToleranceMm) || TrussSupportToleranceMm < 0)
                throw new InvalidOperationException("Допуск опор должен быть конечным неотрицательным числом.");
            if (MaxLostNodes < 1 || MaxLostNodes > AspTrussSolver.LocalLossLimit ||
                !IsFinite(MaxLostVerticalLoadPercent) || MaxLostVerticalLoadPercent < 0 || MaxLostVerticalLoadPercent > 100)
                throw new InvalidOperationException("Проверьте пределы локальной потери узлов и вертикальной нагрузки.");
            if (TrussPipeTypesPerLevel < 1 || TrussPipeTypesPerLevel > 16)
                throw new InvalidOperationException("Число типоразмеров на уровень должно быть от 1 до 16.");
            ValidateFactor(TrussLevelRatio);
            ValidateFactor(TrussResistanceMPa);
            if (!TrussCheckSp16) ValidateFactor(TrussBucklingReserve);
            ValidateFactor(TrussDisplacementMm);
            if (Separate)
            {
                if (!IntactOnly && (!IsFinite(FailureSpanMm) || FailureSpanMm <= 0))
                    throw new InvalidOperationException("Укажите обоснованный расчётный пролёт для проверки L/30 при отказе, мм.");
                if (!IsFinite(ServiceQ) || ServiceQ < 0 || ServiceQ > 1 || !IsFinite(LongLoadKPa) || LongLoadKPa < 0 ||
                    !IsFinite(PermanentGamma) || PermanentGamma < 1 || !IsFinite(LongDesignFactor) || LongDesignFactor <= 0 ||
                    !IsFinite(SteelWeightGamma) || SteelWeightGamma < 1)
                    throw new InvalidOperationException("Проверьте коэффициенты сочетаний и длительную нагрузку.");
            }
            if (TrussCheckSp16 && (!(Sp16GammaC > 0 && Sp16GammaC <= 1.1) ||
                !IsFinite(Sp16LengthFactor) || Sp16LengthFactor <= 0 || !(TrussResistanceMPa < E_MPa)))
                throw new InvalidOperationException("СП 16: проверьте Ry, γc и коэффициент расчётной длины μ.");
            if (TrussLevelRatio > 1 || (!TrussCheckSp16 && TrussBucklingReserve < 1))
                throw new InvalidOperationException("Для фермы требуется 0 < коэффициент вложенности ≤ 1. В режиме Эйлера запас должен быть не меньше 1.");
        }
        private static double ValidateFactor(double factor)
        {
            if (!IsFinite(factor) || factor <= 0)
                throw new InvalidOperationException("Коэффициенты жёсткости должны быть положительными конечными числами.");
            return factor;
        }

        internal void ValidateStiffness()
        {
            if (!IsFinite(E_MPa) || E_MPa <= 1 || !IsFinite(PoissonRatio) || PoissonRatio <= -1 || PoissonRatio >= 0.5)
                throw new InvalidOperationException("Для материала нужно задать E > 1 МПа и −1 < ν < 0,5.");
            double shear = E_MPa / (2 * (1 + PoissonRatio));
            foreach (var role in (FBarRole[])Enum.GetValues(typeof(FBarRole)))
            {
                for (int level = 0; level <= Depth; level++)
                {
                    double factor = ValidateFactor(GetStiffnessFactor(level, role));
                    ValidateFactor(E_MPa * factor);
                    ValidateFactor(shear * factor);
                }
            }
        }

        // AUDIT: выбор ближайшей трубы по EI — не оптимизация массы и не проверка
        // прочности/устойчивости. Для P0.3 нужны группы и дискретный поиск.
        internal void SetBarSectionAndStiffness(FBar bar, double area, double inertia)
        {
            bar.StiffnessFactor = GetStiffnessFactor(bar.Level, bar.Role) * bar.MemberFactor;
            if (TrussMode) bar.StiffnessFactor = Math.Pow(TrussLevelRatio, bar.Level);
            else if (UsePipeCatalog)
            {
                // При общем E поиск по EI эквивалентен поиску по I.
                var selected = FindNearestPipe(ValidateFactor(inertia * bar.StiffnessFactor));
                area = selected.Area;
                inertia = selected.Inertia;
            }
            double materialFactor = UsePipeCatalog && !TrussMode ? 1 : bar.StiffnessFactor;
            bar.E = E_MPa * materialFactor;
            bar.G = E_MPa / (2 * (1 + PoissonRatio)) * materialFactor;
            bar.A = area;
            bar.Iy = inertia;
            bar.Iz = inertia;
            bar.J = 2 * inertia;
            bar.MassPerMm = DensityKgM3 * area * 1e-9;
        }

        internal void ApplyStiffness(FModel model)
        {
            ValidateStiffness();
            GetSection(out double area, out double inertia, out _, out _);
            foreach (var bar in model.Bars)
                SetBarSectionAndStiffness(bar, area, inertia);
        }

        internal bool SameMeshAndLoads(AspFractalSettings other) => SameGeometry(other) && SameSection(other) && SameLoads(other);

        internal bool SameGeometry(AspFractalSettings other) => Geometry == other.Geometry && Depth == other.Depth && TrussMode == other.TrussMode &&
            (Geometry == FractalGeometry.Flat ? StructuralDepthMm == other.StructuralDepthMm && BuildDownward == other.BuildDownward
                : RiseMm == other.RiseMm);

        internal bool SameSection(AspFractalSettings other) =>
            DiameterMm == other.DiameterMm && WallMm == other.WallMm && DensityKgM3 == other.DensityKgM3 &&
            UsePipeCatalog == other.UsePipeCatalog;

        internal bool SameLoads(AspFractalSettings other) => IncludeSelfWeight == other.IncludeSelfWeight &&
            PermanentLoadKPa == other.PermanentLoadKPa && AreaLoadKPa == other.AreaLoadKPa &&
            VariableLoadSector == other.VariableLoadSector && NodeLoadN == other.NodeLoadN &&
            Separate == other.Separate && LongLoad == other.LongLoad;

        public static string SettingsPath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Reinforcement");
                return Path.Combine(dir, "AspFractalSettings.txt");
            }
        }

        public static AspFractalSettings Load() => LoadFrom(SettingsPath);

        internal static AspFractalSettings LoadFrom(string path)
        {
            var settings = new AspFractalSettings { TrussMode = true };
            try
            {
                if (!File.Exists(path))
                {
                    settings.SaveTo(path);
                    return settings;
                }
                return FromText(File.ReadAllText(path, Encoding.UTF8), defaultPipeCatalog: true, defaultTrussMode: true);
            }
            catch
            {
            }
            return settings;
        }

        internal static AspFractalSettings FromText(string text, bool defaultPipeCatalog = false, bool defaultTrussMode = false)
        {
            // В старом файле AreaLoadKPa была единственной нагрузкой по площади.
            var settings = new AspFractalSettings { PermanentLoadKPa = 0, UsePipeCatalog = defaultPipeCatalog, TrussMode = defaultTrussMode };
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                    int eq = trimmed.IndexOf('=');
                    if (eq <= 0) continue;
                    settings.Apply(trimmed.Substring(0, eq).Trim(), trimmed.Substring(eq + 1).Trim());
                }
            }
            return settings;
        }

        private void Apply(string key, string value)
        {
            double d;
            int i;
            bool b;
            const string levelPrefix = "LevelStiffness";
            const string rolePrefix = "RoleStiffness";
            if (key.StartsWith(levelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(key.Substring(levelPrefix.Length), out i) && i >= 0 && i < _levelFactors.Length &&
                    TryReadDouble(value, out d) && d > 0) SetLevelFactor(i, d);
                return;
            }
            if (key.StartsWith(rolePrefix, StringComparison.OrdinalIgnoreCase))
            {
                FBarRole role;
                if (Enum.TryParse(key.Substring(rolePrefix.Length), true, out role) && Enum.IsDefined(typeof(FBarRole), role) &&
                    TryReadDouble(value, out d) && d > 0) SetRoleFactor(role, d);
                return;
            }
            switch (key.ToLowerInvariant())
            {
                case "solver":
                    if (Enum.TryParse(value, true, out AspSolverKind solver) && Enum.IsDefined(typeof(AspSolverKind), solver))
                        Solver = solver;
                    break;
                case "intactonly":
                    if (bool.TryParse(value, out b)) IntactOnly = b;
                    break;
                case "failurepulldown":
                    if (bool.TryParse(value, out b)) FailurePullDown = b;
                    break;
                case "trusschecksp16":
                    if (bool.TryParse(value, out b)) TrussCheckSp16 = b;
                    break;
                case "sp16gammac":
                    if (TryReadDouble(value, out d)) Sp16GammaC = d;
                    break;
                case "sp16lengthfactor":
                    if (TryReadDouble(value, out d)) Sp16LengthFactor = d;
                    break;
                case "nodelossmode":
                    if (Enum.TryParse(value, true, out AspNodeLossMode mode) && Enum.IsDefined(typeof(AspNodeLossMode), mode))
                        NodeLossMode = mode;
                    break;
                case "maxlostnodes":
                    if (int.TryParse(value, out i) && i >= 1 && i <= AspTrussSolver.LocalLossLimit) MaxLostNodes = i;
                    break;
                case "maxlostverticalloadpercent":
                    if (TryReadDouble(value, out d) && d >= 0 && d <= 100) MaxLostVerticalLoadPercent = d;
                    break;
                case "exhaustiveseconds":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 86400) ExhaustiveSeconds = i;
                    break;
                case "generatorcalls":
                    if (int.TryParse(value, out i) && i >= 0) GeneratorCalls = i;
                    break;
                case "refinementbudget":
                    if (int.TryParse(value, out i) && i >= 48 && i <= 4096) RefinementBudget = i;
                    break;
                case "refinementseed":
                    if (int.TryParse(value, out i) && i >= 0) RefinementSeed = i;
                    break;
                case "rotateroofgroups":
                    if (bool.TryParse(value, out b)) RotateRoofGroups = b;
                    break;
                case "solvelimit":
                    if (int.TryParse(value, out i) && i >= 0) SolveLimit = i;
                    break;
                case "exhaustiveworkers":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 256) ExhaustiveWorkers = i;
                    break;
                case "allowedtrusspipes":
                    AllowedTrussPipes = value.Trim();
                    break;
                case "mirrorfirstexhaustive":
                    if (bool.TryParse(value, out b)) MirrorFirstExhaustive = b;
                    break;
                case "coarseexhaustive":
                    if (bool.TryParse(value, out b)) CoarseExhaustive = b;
                    break;
                case "directedexhaustive":
                    if (bool.TryParse(value, out b)) DirectedExhaustive = b;
                    break;
                case "exhaustiveusefractalseed":
                    if (bool.TryParse(value, out b)) ExhaustiveUseFractalSeed = b;
                    break;
                case "fractalstartkind":
                    if (Enum.TryParse(value, true, out AspFractalStartKind start) && Enum.IsDefined(typeof(AspFractalStartKind), start))
                        FractalStartKind = start;
                    break;
                case "exhaustiveremoveotherbars":
                    if (bool.TryParse(value, out b)) ExhaustiveRemoveOtherBars = b;
                    break;
                case "mirrorfractal":
                    if (bool.TryParse(value, out b)) MirrorFractal = b;
                    break;
                case "perimeterframeprotection":
                    if (bool.TryParse(value, out b)) PerimeterFrameProtection = b;
                    break;
                case "depth":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 5) Depth = i;
                    break;
                case "beamfamilyname":
                    if (!string.IsNullOrWhiteSpace(value)) BeamFamilyName = value;
                    break;
                case "geometry":
                    if (string.Equals(value, "Flat", StringComparison.OrdinalIgnoreCase)) Geometry = FractalGeometry.Flat;
                    if (string.Equals(value, "Dome", StringComparison.OrdinalIgnoreCase)) Geometry = FractalGeometry.Dome;
                    break;
                case "structuraldepthmm":
                    if (TryReadDouble(value, out d) && d > 0) StructuralDepthMm = d;
                    break;
                case "builddownward":
                    if (bool.TryParse(value, out b)) BuildDownward = b;
                    break;
                case "risemm":
                    if (TryReadDouble(value, out d) && d >= 0) RiseMm = d;
                    break;
                case "e_mpa":
                    if (TryReadDouble(value, out d) && d > 1) E_MPa = d;
                    break;
                case "poissonratio":
                    if (TryReadDouble(value, out d) && d > -1 && d < 0.5) PoissonRatio = d;
                    break;
                case "densitykgm3":
                    if (TryReadDouble(value, out d) && d > 0) DensityKgM3 = d;
                    break;
                case "diametermm":
                    if (TryReadDouble(value, out d) && d > 1) DiameterMm = d;
                    break;
                case "wallmm":
                    if (TryReadDouble(value, out d) && d > 0.5) WallMm = d;
                    break;
                case "usepipecatalog":
                    if (bool.TryParse(value, out b)) UsePipeCatalog = b;
                    break;
                case "trussmode":
                    if (bool.TryParse(value, out b)) TrussMode = b;
                    break;
                case "trusssupporttolerancemm":
                    if (TryReadDouble(value, out d)) TrussSupportToleranceMm = d;
                    break;
                case "trusspipetypesperlevel":
                    if (int.TryParse(value, out i)) TrussPipeTypesPerLevel = i;
                    break;
                case "trussusecatalog":
                    if (bool.TryParse(value, out b)) TrussUseCatalog = b;
                    break;
                case "trusslevelratio":
                    if (TryReadDouble(value, out d)) TrussLevelRatio = d;
                    break;
                case "trussresistancempa":
                    if (TryReadDouble(value, out d)) TrussResistanceMPa = d;
                    break;
                case "trussbucklingreserve":
                    if (TryReadDouble(value, out d)) TrussBucklingReserve = d;
                    break;
                case "separatecombinations":
                    if (bool.TryParse(value, out b)) SeparateCombinations = b;
                    break;
                case "snowload":
                    if (bool.TryParse(value, out b)) SnowLoad = b;
                    break;
                case "reducemirrors":
                    if (bool.TryParse(value, out b)) ReduceMirrors = b;
                    break;
                case "failurespanmm":
                    if (TryReadDouble(value, out d)) FailureSpanMm = d;
                    break;
                case "serviceq":
                    if (TryReadDouble(value, out d)) ServiceQ = d;
                    break;
                case "longloadkpa":
                    if (TryReadDouble(value, out d)) LongLoadKPa = d;
                    break;
                case "permanentgamma":
                    if (TryReadDouble(value, out d)) PermanentGamma = d;
                    break;
                case "longdesignfactor":
                    if (TryReadDouble(value, out d)) LongDesignFactor = d;
                    break;
                case "steelweightgamma":
                    if (TryReadDouble(value, out d)) SteelWeightGamma = d;
                    break;
                case "trussdisplacementmm":
                    if (TryReadDouble(value, out d)) TrussDisplacementMm = d;
                    break;
                case "includeselfweight":
                    if (bool.TryParse(value, out b)) IncludeSelfWeight = b;
                    break;
                case "permanentloadkpa":
                    if (TryReadDouble(value, out d) && d >= 0) PermanentLoadKPa = d;
                    break;
                case "variableloadsector":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 6) VariableLoadSector = i;
                    break;
                case "arealoadkpa":
                    if (TryReadDouble(value, out d) && d >= 0) AreaLoadKPa = d;
                    break;
                case "nodeloadn":
                    if (TryReadDouble(value, out d) && d >= 0) NodeLoadN = d;
                    break;
                case "failurescenariocount":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 500) FailureScenarioCount = i;
                    break;
                case "intervalseconds":
                    if (TryReadDouble(value, out d) && d >= 0.2) IntervalSeconds = d;
                    break;
                case "frames":
                    if (int.TryParse(value, out i) && i >= 0 && i <= 200) Frames = i;
                    break;
                case "animatedeformation":
                    if (bool.TryParse(value, out b)) AnimateDeformation = b;
                    break;
                case "autoscale":
                    if (bool.TryParse(value, out b)) AutoScale = b;
                    break;
                case "maxscale":
                    if (TryReadDouble(value, out d) && d > 0) MaxScale = d;
                    break;
            }
        }

        private static bool TryReadDouble(string value, out double number)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && !double.IsNaN(number) && !double.IsInfinity(number);
        }

        public void Save() => SaveTo(SettingsPath);

        internal string ToText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# Фрактальная схема: параметры расчёта");
            sb.AppendLine("Depth=" + Depth);
            sb.AppendLine("# Flat: два параллельных пояса. Dome: однослойный купол.");
            sb.AppendLine("Geometry=" + Geometry);
            sb.AppendLine("BeamFamilyName=" + BeamFamilyName);
            sb.AppendLine("TrussMode=" + (TrussMode ? "true" : "false"));
            sb.AppendLine("TrussSupportToleranceMm=" + TrussSupportToleranceMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("TrussPipeTypesPerLevel=" + TrussPipeTypesPerLevel.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("TrussUseCatalog=" + (TrussUseCatalog ? "true" : "false"));
            sb.AppendLine("TrussLevelRatio=" + TrussLevelRatio.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("TrussResistanceMPa=" + TrussResistanceMPa.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("TrussBucklingReserve=" + TrussBucklingReserve.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("SeparateCombinations=" + SeparateCombinations);
            sb.AppendLine("SnowLoad=" + SnowLoad);
            sb.AppendLine("ReduceMirrors=" + ReduceMirrors);
            sb.AppendLine("FailureSpanMm=" + FailureSpanMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("ServiceQ=" + ServiceQ.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("LongLoadKPa=" + LongLoadKPa.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("PermanentGamma=" + PermanentGamma.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("LongDesignFactor=" + LongDesignFactor.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("SteelWeightGamma=" + SteelWeightGamma.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("TrussDisplacementMm=" + TrussDisplacementMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("StructuralDepthMm=" + StructuralDepthMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("BuildDownward=" + (BuildDownward ? "true" : "false"));
            sb.AppendLine("# RiseMm используется только при Geometry=Dome.");
            sb.AppendLine("RiseMm=" + RiseMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("E_MPa=" + E_MPa.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("DensityKgM3=" + DensityKgM3.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("DiameterMm=" + DiameterMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("WallMm=" + WallMm.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("UsePipeCatalog=" + (UsePipeCatalog ? "true" : "false"));
            sb.AppendLine("IncludeSelfWeight=" + (IncludeSelfWeight ? "true" : "false"));
            sb.AppendLine("PermanentLoadKPa=" + PermanentLoadKPa.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("# AreaLoadKPa — временная нагрузка. Сектор 0 — вся площадь.");
            sb.AppendLine("AreaLoadKPa=" + AreaLoadKPa.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("VariableLoadSector=" + VariableLoadSector);
            sb.AppendLine("NodeLoadN=" + NodeLoadN.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("FailureScenarioCount=" + FailureScenarioCount);
            sb.AppendLine("IntactOnly=" + IntactOnly);
            sb.AppendLine("FailurePullDown=" + FailurePullDown);
            sb.AppendLine("TrussCheckSp16=" + TrussCheckSp16);
            sb.AppendLine("Sp16GammaC=" + Sp16GammaC.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("Sp16LengthFactor=" + Sp16LengthFactor.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("NodeLossMode=" + NodeLossMode);
            sb.AppendLine("MaxLostNodes=" + MaxLostNodes);
            sb.AppendLine("MaxLostVerticalLoadPercent=" + MaxLostVerticalLoadPercent.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("Solver=" + Solver);
            sb.AppendLine("ExhaustiveSeconds=" + ExhaustiveSeconds);
            sb.AppendLine("ExhaustiveWorkers=" + ExhaustiveWorkers);
            sb.AppendLine("GeneratorCalls=" + GeneratorCalls);
            sb.AppendLine("RefinementBudget=" + RefinementBudget);
            sb.AppendLine("RefinementSeed=" + RefinementSeed);
            sb.AppendLine("RotateRoofGroups=" + RotateRoofGroups);
            sb.AppendLine("SolveLimit=" + SolveLimit);
            sb.AppendLine("AllowedTrussPipes=" + AllowedTrussPipes);
            sb.AppendLine("DirectedExhaustive=" + DirectedExhaustive);
            sb.AppendLine("MirrorFirstExhaustive=" + MirrorFirstExhaustive);
            sb.AppendLine("CoarseExhaustive=" + CoarseExhaustive);
            sb.AppendLine("ExhaustiveUseFractalSeed=" + ExhaustiveUseFractalSeed);
            sb.AppendLine("FractalStartKind=" + FractalStartKind);
            sb.AppendLine("ExhaustiveRemoveOtherBars=" + ExhaustiveRemoveOtherBars);
            sb.AppendLine("PerimeterFrameProtection=" + PerimeterFrameProtection);
            sb.AppendLine("MirrorFractal=" + MirrorFractal);
            sb.AppendLine("IntervalSeconds=" + IntervalSeconds.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("Frames=" + Frames);
            sb.AppendLine("AnimateDeformation=" + (AnimateDeformation ? "true" : "false"));
            sb.AppendLine("AutoScale=" + (AutoScale ? "true" : "false"));
            sb.AppendLine("MaxScale=" + MaxScale.ToString("G17", CultureInfo.InvariantCulture));
            sb.AppendLine("PoissonRatio=" + PoissonRatio.ToString("G17", CultureInfo.InvariantCulture));
            for (int level = 0; level < _levelFactors.Length; level++)
                sb.AppendLine("LevelStiffness" + level + "=" + GetLevelFactor(level).ToString("G17", CultureInfo.InvariantCulture));
            foreach (var role in (FBarRole[])Enum.GetValues(typeof(FBarRole)))
                sb.AppendLine("RoleStiffness" + role + "=" + GetRoleFactor(role).ToString("G17", CultureInfo.InvariantCulture));

            return sb.ToString();
        }

        internal void SaveTo(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, ToText(), Encoding.UTF8);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        /// <summary>Труба: площадь и моменты инерции, мм² и мм⁴.</summary>
        public void GetSection(out double area, out double iy, out double iz, out double j)
        {
            double d = DiameterMm;
            double t = WallMm;
            if (!(d > 0 && t > 0 && 2 * t < d) || double.IsInfinity(d))
                throw new InvalidOperationException("Диаметр и стенка трубы должны удовлетворять условию 0 < 2·WallMm < DiameterMm.");
            var pipe = PipeProperties(d, t);
            area = pipe.Area;
            double inertia = pipe.Inertia;
            iy = inertia;
            iz = inertia;
            j = 2.0 * inertia;
        }

        internal (double Diameter, double Wall) DisplayPipe(FBar bar)
        {
            if (!UsePipeCatalog && !TrussMode) return (DiameterMm, WallMm);
            // В JSON/XLSX уже сохраняются A и Iy каждого стержня.
            double outerSquared = 8 * bar.Iy / bar.A + 2 * bar.A / Math.PI;
            double outer = Math.Sqrt(outerSquared);
            double inner = Math.Sqrt(Math.Max(0, outerSquared - 4 * bar.A / Math.PI));
            return (Math.Round(outer, 3), Math.Round((outer - inner) / 2, 3));
        }

        private static (double Area, double Inertia) PipeProperties(double diameter, double wall)
        {
            double inner = diameter - 2 * wall;
            double area = Math.PI * (diameter - wall) * wall;
            return (area, area * (diameter * diameter + inner * inner) / 16);
        }

        // AUDIT: это рабочая выборка, а не полная таблица 1 ГОСТ 10704-91.
        // Расширить до полного сортамента и проверить все D×t. См. AUDIT.md, P0.3.
        // Рабочая выборка D×t из таблицы 1 ГОСТ 10704-91.
        private static readonly (double Area, double Inertia)[] PipeCatalog = CreatePipeCatalog();
        internal (double Area, double Inertia)[] GetTrussPipes()
        {
            var pipes = new List<(double Area, double Inertia)>(PipeCatalog);
            if (!TrussUseCatalog)
            {
                // Исследовательский ряд размеров с возможностью оставить заданную базовую трубу.
                for (int diameter = 20; diameter <= 430; diameter += 5)
                    for (int halfMillimetres = 3; halfMillimetres <= 18 && halfMillimetres < diameter; halfMillimetres++)
                        pipes.Add(PipeProperties(diameter, halfMillimetres / 2.0));
                pipes.Add(PipeProperties(DiameterMm, WallMm));
            }
            if (TrussCheckSp16)
            {
                pipes.RemoveAll(pipe => !AspTrussResistance.WallExempt(pipe.Area, pipe.Inertia, this));
                if (pipes.Count == 0)
                    throw new InvalidOperationException("В ряду нет труб, удовлетворяющих условию освобождения от проверки стенки по СП 16, п. 11.2.2.");
            }
            if (!string.IsNullOrWhiteSpace(AllowedTrussPipes))
            {
                var allowed = new HashSet<(double Area, double Inertia)>();
                foreach (var token in AllowedTrussPipes.Split(new[] { ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var dims = token.Replace(',', '.').Split('x', 'X', 'х', 'Х', '×');
                    if (dims.Length != 2 || !TryReadDouble(dims[0], out double d) ||
                        !TryReadDouble(dims[1], out double t) || !(t > 0 && d > 2 * t))
                        throw new InvalidOperationException($"Проверьте запись трубы «{token}». Пример списка: 89×3 114×4 159×5.");
                    var item = PipeProperties(d, t);
                    if (!pipes.Contains(item))
                        throw new InvalidOperationException($"Труба «{token}» отсутствует в выбранном ряду или не проходит проверку стенки.");
                    allowed.Add(item);
                }
                if (allowed.Count == 0) throw new InvalidOperationException("Укажите трубы или очистите поле ограничения ряда.");
                pipes = new List<(double Area, double Inertia)>(allowed);
            }
            var result = pipes.ToArray();
            Array.Sort(result, (a, b) =>
            {
                int byArea = a.Area.CompareTo(b.Area);
                return byArea != 0 ? byArea : a.Inertia.CompareTo(b.Inertia);
            });
            return result;
        }

        private static (double Area, double Inertia)[] CreatePipeCatalog()
        {
            var pipes = new List<(double Area, double Inertia)>();
            void Add(double diameter, params double[] walls)
            {
                foreach (double wall in walls) pipes.Add(PipeProperties(diameter, wall));
            }

            Add(20, 1.5, 2, 2.5);
            Add(25, 1.5, 2, 2.5, 3);
            Add(32, 1.5, 2, 2.5, 3);
            Add(42, 2, 2.5, 3, 4);
            Add(48.3, 2, 2.5, 3, 3.5);
            Add(57, 2, 2.5, 3, 3.5);
            Add(60, 2, 2.5, 3, 3.5);
            Add(63.5, 2, 2.5, 3, 3.5);
            Add(70, 2, 2.5, 3, 3.5);
            Add(73, 2, 2.5, 3, 3.5);
            Add(76, 2, 2.5, 3, 3.5);
            Add(83, 2.5, 3, 3.5);
            Add(89, 2.5, 3, 3.5);
            Add(102, 3, 3.5, 4, 5, 6);
            Add(108, 3, 3.5, 4, 5, 6);
            Add(114, 3, 3.5, 4, 4.5, 5, 6, 8);
            Add(127, 3, 3.5, 4, 5, 6, 8);
            Add(133, 3, 3.5, 4, 5, 6, 8);
            Add(140, 3, 3.5, 4, 5, 6, 8);
            Add(152, 3, 4, 5, 6, 8);
            Add(159, 3, 4, 5, 6, 8);
            Add(168, 3, 4, 5, 6, 8);
            Add(193.7, 4, 5, 6, 8);
            Add(219, 4, 5, 6, 8, 9);
            Add(244.5, 4, 5, 6, 8, 9);
            Add(273, 4, 5, 6, 8, 9);
            Add(325, 4, 5, 6, 8, 9);
            Add(377, 4, 5, 6, 8, 9);
            Add(426, 4, 5, 6, 8, 9);
            pipes.Sort((left, right) => left.Inertia.CompareTo(right.Inertia));
            return pipes.ToArray();
        }

        private static (double Area, double Inertia) FindNearestPipe(double target)
        {
            int low = 0, high = PipeCatalog.Length - 1;
            while (high - low > 1)
            {
                int mid = low + (high - low) / 2;
                if (PipeCatalog[mid].Inertia < target) low = mid;
                else high = mid;
            }
            var smaller = PipeCatalog[low];
            var larger = PipeCatalog[high];
            double deltaSmall = target - smaller.Inertia;
            double deltaLarge = larger.Inertia - target;
            if (deltaSmall == deltaLarge) return smaller.Area <= larger.Area ? smaller : larger;
            return deltaSmall < deltaLarge ? smaller : larger;
        }
    }
}
