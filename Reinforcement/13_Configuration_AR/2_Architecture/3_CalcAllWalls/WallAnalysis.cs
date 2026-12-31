using Autodesk.Revit.DB;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    // Только числа, строки и результаты работы чистых геометрических правил.
    // Не передаём Element, XYZ, ленивые запросы или ссылки на словари Revit в окно.
    internal sealed class MasonryStep
    {
        public long WallId;
        public Dictionary<EValuesExportData, double> Inputs, Final;
        public readonly List<object> Joints = new List<object>();
        public readonly List<object> OpeningCuts = new List<object>();
        public readonly List<object> DetailCuts = new List<object>();

        public readonly List<object> ContactChecks = new List<object>();
        private static readonly EValuesExportData[] Keys = Enum.GetValues(typeof(EValuesExportData)).Cast<EValuesExportData>()
                .Where(k => k.ToString().StartsWith("Wall_Arm_", StringComparison.Ordinal) ||
                    k.ToString().StartsWith("Wall_Detailed_", StringComparison.Ordinal) ||
                    k == EValuesExportData.Wall_OtherWallsKRCount).Distinct().ToArray();

        internal MasonryStep(ECWall wall)
        {
            WallId = wall.Id;
            Inputs = Keys.ToDictionary(k => k, k => wall.ECArmWallElement[k]);
        }

        internal void Finish(ECArmWallElement arm)
        {
            Final = Keys.ToDictionary(k => k, k => arm[k]);
        }
    }

    internal sealed class WallAnalysis
    {
        internal List<ECWall> Source;
        internal HashSet<long> Candidates;
        internal bool FromSelection;
        internal object Settings, Stories;
        internal string ParameterWrite = "NotRequested";
        internal readonly List<object> Connections = new List<object>();
        internal readonly Dictionary<long, WallScene.CoolingFaces> Cooling = new Dictionary<long, WallScene.CoolingFaces>();
        internal readonly List<object> CoolingPaths = new List<object>();
        internal readonly List<object> Contours = new List<object>();
        internal readonly List<object> OpeningRules = new List<object>();
        internal readonly List<object> BalconyBlocks = new List<object>();
        internal readonly List<object> SlopeChecks = new List<object>();
        private readonly List<MasonryStep> masonry = new List<MasonryStep>();
        private readonly List<string> warnings = new List<string>();
        private readonly object origin;

        internal WallAnalysis(Document doc)
        {
            var view = doc.ActiveView;
            origin = new
            {
                Project = doc.Title, ViewId = view.Id.Value, View = view.Name, ViewUniqueId = view.UniqueId,
                ViewType = view.ViewType.ToString(), PhaseId = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId()?.Value,
                Revit = doc.Application.VersionNumber, Build = doc.Application.VersionBuild,
                Assembly = typeof(WallAnalysis).Assembly.GetName().Version.ToString(),
                ModuleId = typeof(WallAnalysis).Module.ModuleVersionId, CapturedUtc = DateTime.UtcNow
            };
        }

        internal void ArmSettings(List<ECWall> walls, HashSet<EWallTypes> types, HashSet<EWallTypes> reportTypes)
        {
            Candidates = new HashSet<long>(walls.Select(w => w.Id));
            Settings = new
            {
                CalculationTypes = types.ToArray(), ReportTypes = reportTypes.ToArray(),
                ArmElementConstants.GetParamFromGeomElement, ArmElementConstants.GetParamFromECPropElement,
                ArmElementConstants.GetParamOnlyNonZero, ArmElementConstants.FillParametersInProject,
                ArmElementConstants.ExportDetailCalculation,
                ParameterNames = new Dictionary<EValuesExportData, string>(EValuesGetter.NamesParametersInRevit),
                Brick = ArmElementConstants.GetConstantsParameters(EWallTypes.AR_Brick),
                Aerocrete = ArmElementConstants.GetConstantsParameters(EWallTypes.AR_Aerocrete),
                MaxJoints = 2, JointMergeMm = 200, WidthGroupThresholdM = .2,
                GridCount = "step > 0 ? floor(length / step) : 0",
                OpeningRowsFromStep = "floor(HeightM / Wall_Detailed_Row_Step_m)",
                CutLimit = "min(sum(cuts), gross)",
                MasonryVersion = 2,
                EndContactThresholdMm = "WidthM * 1000 / 2 + RequestedToleranceMm",
                DetailCutRows = "min(Wall_Arm_Row_{Window|Door|Vitrage}, Wall_Detailed_Rows)"
            };
            if (ArmElementConstants.GetParamFromECPropElement && EValuesGetter.NamesParametersInRevit.Count == 0)
                warnings.Add("Чтение параметров включено, но таблица имён параметров пуста. Использованы константы.");
        }

        internal IEnumerable<MasonryStep> MasonrySteps => masonry;

        internal MasonryStep BeginMasonry(ECWall w)
        {
            var step = new MasonryStep(w);
            masonry.Add(step);
            return step;
        }

        internal static double[] Point(XYZ point) => point == null ? null : new[] { point.X, point.Y, point.Z };

        private object Axis(ECWall w)
        {
            var curve = w.Curve;
            if (curve == null || !curve.IsBound) return null;
            try
            {
                return new
                {
                    Kind = curve.GetType().Name, StartFt = Point(curve.GetEndPoint(0)), EndFt = Point(curve.GetEndPoint(1)),
                    MidFt = Point(curve.Evaluate(.5, true)), VerticesFt = curve.Tessellate().Select(Point).ToArray(),
                    ArcCenterFt = curve is Arc arc ? Point(arc.Center) : null
                };
            }
            catch (Exception ex)
            {
                warnings.Add($"Ось стены {w.Id} не прочитана. {ex.Message}");
                return null;
            }
        }

        private object ElementInfo(Element element)
        {
            if (element == null || !element.IsValidObject) return null;
            try
            {
                var family = element as FamilyInstance;
                return new
                {
                    element.UniqueId, TypeId = element.GetTypeId()?.Value, Category = element.Category?.Name,
                    LevelId = element.LevelId?.Value, OptionId = element.DesignOption?.Id.Value,
                    Mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
                    Family = family?.Symbol?.FamilyName, TypeName = family?.Symbol?.Name, HostId = family?.Host?.Id.Value
                };
            }
            catch (Exception ex)
            {
                warnings.Add($"Дополнительные свойства элемента {element.Id.Value} недоступны. {ex.Message}");
                return null;
            }
        }

        private object Wall(ECWall w, HashSet<long> reported, bool energy)
        {
            var outside = w.ECOutsideWall;
            return new
            {
                w.Id, w.Name, Element = ElementInfo(w.Element), TypeId = w.WallType?.Id,
                Class = w.EWallTypes, LevelId = w.ECLevel?.Id, Candidate = Candidates.Contains(w.Id),
                Reported = reported.Contains(w.Id), Axis = Axis(w),
                w.LengthM, w.HeightM, w.WidthM, w.AreaNetM2, w.AreaGrossM2, w.OpeningsAreaM2, w.PlanAreaM2, w.VolumeM3,
                ExteriorByName = outside?.OutWallFromNAmeMaterial, InteriorByName = outside?.InWallFromNAmeMaterial,
                ContourNumber = energy && Candidates.Contains(w.Id) ? outside?.Number : null,
                InsideLengthM = energy && Candidates.Contains(w.Id) ? outside?.LengthInsideM : null,
                RelatedIds = w.RelationsWalls.Select(v => v.Id).ToArray(),
                StructuralJointIds = w.RelationsWallsKR.Select(v => v.Id).ToArray(),
                OutsideWallId = w.OutsideWall?.Id, OpeningIds = w.ECDoorOrWindows.Select(v => v.Id).ToArray(),
                RoomIds = w.ECRooms.Select(v => v.Id).ToArray()
            };
        }

        private object Opening(ECDoorOrWindow o)
        {
            return new
            {
                o.Id, o.Name, Element = ElementInfo(o.Element), Kind = o.TypeInsidersWalls,
                o.LengthM, o.HeightM, o.AreaM2, o.SillAboveLevelM, o.BottomRelWallM, o.MinDistEndWallM,
                StartFt = Point(o.StartPt), EndFt = Point(o.EndPt), NearestWallEndFt = Point(o.NearlyPtWall),
                CutWallIds = o.ECWalls.Select(w => w.Id).ToArray(),
                NearbyWallIds = o.ECWallsNearly.Select(w => w.Id).ToArray(), RoomIds = o.ECRooms.Select(r => r.Id).ToArray(),
                Lines = o.ECLineElements.Select(line => new { Line = line.ELineElement, line.LengthM, Key = line.EValuesExportData }).ToArray()
            };
        }

        private static object WallType(ECWallType type)
        {
            return new
            {
                type.Id, type.Name, type.FamilyName, Class = type.EWallTypes, type.WidthM,
                Layers = type.ECLayerWalls.Select(l => new
                {
                    l.Index, l.WidthM, Function = l.Function.ToString(), l.IsCore, l.IsVariable, l.Wraps,
                    MaterialId = l.Id, MaterialUniqueId = l.Element?.UniqueId, l.Name, l.MaterialClass, l.MaterialDescription,
                    DensityRevitRaw = l.DensityKgM3, ThermalConductivityRevitRaw = l.ThermalConductivityWmK
                }).ToArray()
            };
        }

        private static object[] Cells(IExportStringDoubleData row)
        {
            return (row.GetCalcData() ?? new List<ExportElement>()).Where(c => c != null).Select(c => (object)new
            {
                Key = c.EValuesExportData, c.Name, Value = c.ExportDoubleOrString ? (object)c.ValueDouble : c.ValueString,
                Formula = string.IsNullOrEmpty(c.Formula) ? null : c.Formula, Sum = c.SumItog
            }).ToArray();
        }

        internal WallJsonReport Capture(WallScene scene, List<ECWall> reported, IEnumerable<string> notes = null)
        {
            try
            {
                var ids = new HashSet<long>(reported.Select(w => w.Id));
                var openings = Source.SelectMany(w => w.ECDoorOrWindows).GroupBy(o => o.Id).Select(g => g.First()).ToList();
                var rooms = Source.SelectMany(w => w.ECRooms).Concat(openings.SelectMany(o => o.ECRooms))
                    .GroupBy(r => r.Id).Select(g => g.First());
                var report = new WallJsonReport(scene.Energy);
                report.Add("Origin", origin);
                report.Add("Scope", FromSelection ? "SelectedWalls" : "ActiveView");
                report.Add("Settings", Settings);
                report.Add("ReportedWallIds", reported.Select(w => w.Id).ToArray());
                report.Add("Summary", reported.GroupBy(w => w.EWallTypes).Select(g => new
                {
                    Class = g.Key, Count = g.Count(), LengthM = g.Sum(w => w.LengthM),
                    AreaNetM2 = g.Sum(w => w.AreaNetM2),
                    InsideLengthM = scene.Energy ? (double?)g.Sum(w => w.ECOutsideWall.LengthInsideM) : null,
                    ReinforcementM = scene.Energy ? null : (double?)g.Sum(w => w.ECArmWallElement[EValuesExportData.Wall_Arm_Itog_m]),
                    ReinforcementM2 = scene.Energy ? null : (double?)g.Sum(w => w.ECArmWallElement[EValuesExportData.Wall_Arm_Itog_m2]),
                    VilatermM = scene.Energy ? null : (double?)g.Sum(w => w.ECArmWallElement[EValuesExportData.Wall_Arm_Vilaterm_Itog_m]),
                    RoofCount = scene.Energy ? null : (double?)g.Sum(w => w.ECArmWallElement[EValuesExportData.Wall_Detailed_Roof_Count]),
                    SideCount = scene.Energy ? null : (double?)g.Sum(w => w.ECArmWallElement[EValuesExportData.Wall_Detailed_Hor_Count])
                }).ToArray());
                report.Add("Levels", Source.Select(w => w.ECLevel).Where(l => l != null).GroupBy(l => l.Id)
                    .Select(g => g.First()).Select(l => new { l.Id, l.Name, UniqueId = l.Level?.UniqueId, ElevationFt = l.LevelElevation }).ToArray());
                report.Add("WallTypes", Source.Select(w => w.WallType).Where(t => t != null).Distinct().Select(WallType).ToArray());
                report.Add("Walls", Source.Select(w => Wall(w, ids, scene.Energy)).ToArray());
                report.Add("Openings", openings.Select(Opening).ToArray());
                report.Add("Rooms", rooms.Select(r => new
                {
                    r.Id, Element = ElementInfo(r.Element), r.Name, r.Number, r.NameFromParam, r.ETypeRoom,
                    r.TypeOfRoom, r.TypeOfKvartir, r.AreaM2, r.VolumeM3, r.PerimeterM
                }).ToArray());
                report.Add("Connections", Connections);
                if (scene.Energy)
                {
                    report.Add("StoryCandidates", Stories);
                    report.Add("Contours", Contours);
                    report.Add("SlopeChecks", SlopeChecks);
                    report.Add("BalconyBlocks", BalconyBlocks);
                    report.Add("OpeningRules", OpeningRules);
                }
                else
                {
                    report.Add("ParameterWrite", ParameterWrite);
                    report.Add("Masonry", masonry);
                }
                report.Add("Results", reported.Select(w => new
                {
                    WallId = w.Id, WallCells = Cells(w),
                    CalculationCells = Cells(scene.Energy ? (IExportStringDoubleData)w.ECOutsideWall : w.ECArmWallElement)
                }).ToArray());
                report.Add("Diagnostics", warnings.Concat(notes ?? Enumerable.Empty<string>()).Distinct().ToArray());
                report.Add("Meshes", scene.Walls.Select(w => new
                {
                    WallId = long.Parse(w.Id, System.Globalization.CultureInfo.InvariantCulture),
                    XYZM = w.Points, TriangleIndices = w.Faces, w.Warning
                }).ToArray());
                return report;
            }
            catch (Exception error)
            {
                // Ошибка дополнительной диагностики не должна блокировать HTML и Excel.
                return new WallJsonReport(scene.Energy, error.Message);
            }
        }
    }

    // Снимок принадлежит одному открытому окну. Сохранение не требует ExternalEvent.
    internal sealed class WallJsonReport
    {
        private readonly Dictionary<string, object> sections = new Dictionary<string, object>();
        private readonly bool energy;
        private readonly string error;

        internal WallJsonReport(bool energy, string error = null)
        {
            this.energy = energy;
            this.error = error;
            Add("Schema", "Reinforcement.WallAnalysis/1");
            Add("Command", energy ? "Reinforcement.CalcInsulationCommand" : "Reinforcement.AR_Arm_Wall_LoadWPF");
            Add("Units", new
            {
                Distance = "m", Area = "m2", Volume = "m3", Ft = "Revit internal feet", FeetToMeters = .3048,
                Coordinates = "Revit internal XYZ, axes and contours in feet, mesh XYZ in metres",
                MeshPrecisionM = .00001, MeshIndexBase = 0, Level_Elevation = "ft", RevitRaw = "unconverted Revit storage values"
            });
            Add("Readme", energy
                ? "В Contours индекс WallIndex отсчитывается с нуля по WallIds, −1 обозначает виртуальный участок. " +
                  "SlabSources[i] описывает SlabRingsFt[i]. Повторите CoolingContourGeometry.Calculate(AxesFt, SlabRingsFt) " +
                  "и OpeningLineRules.Calculate(OpeningRules[].Input). Ключи ResultFt.Lengths — индексы стен."
                : "В Masonry сохранены значения Inputs до CalculateArm и Final после него. ContactChecks содержит расстояния " +
                  "и пороги в футах. Joints и вычеты идут в порядке обработки. DeductionM указан до ограничения суммарного " +
                  "вычета. Сверяйте Final с Results по WallId и Key.");
        }

        internal void Add(string key, object value) => sections.Add(key, value);

        internal string SaveAs(System.Windows.Window owner)
        {
            if (error != null) throw new InvalidOperationException("Данные JSON не собраны. " + error);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Сохранить данные расчёта для анализа", DefaultExt = ".json", AddExtension = true,
                Filter = "Данные расчёта (*.json)|*.json", OverwritePrompt = true,
                FileName = energy ? "ЭЭФ — анализ.json" : "Армирование кладки — анализ.json"
            };
            if (dialog.ShowDialog(owner) != true) return null;
            Save(dialog.FileName);
            return "JSON · " + dialog.FileName;
        }

        internal void Save(string path)
        {
            if (error != null) throw new InvalidOperationException(error);
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetRandomFileName());
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var text = new StreamWriter(stream, new UTF8Encoding(false)))
                using (var writer = new JsonTextWriter(text))
                {
                    var serializer = new JsonSerializer { NullValueHandling = NullValueHandling.Ignore };
                    serializer.Converters.Add(new StringEnumConverter());
                    writer.WriteStartObject();
                    foreach (var part in sections)
                    {
                        writer.WriteWhitespace("\n");
                        writer.WritePropertyName(part.Key);
                        if (part.Value is IEnumerable<object> records)
                        {
                            writer.WriteStartArray();
                            foreach (var record in records)
                            {
                                writer.WriteWhitespace("\n");
                                serializer.Serialize(writer, record);
                            }
                            writer.WriteEndArray();
                        }
                        else serializer.Serialize(writer, part.Value);
                    }
                    writer.WriteEndObject();
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
