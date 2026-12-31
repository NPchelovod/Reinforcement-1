using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Newtonsoft.Json;

namespace Reinforcement
{
    // Создаётся в ExternalEvent. Просмотрщик и запись файла не обращаются к Revit.
    internal sealed class WallScene
    {
        [JsonIgnore] internal WallJsonReport Analysis { get; set; }
        public string Project { get; private set; }
        public bool Energy { get; private set; }
        public string Date { get; private set; }
        public List<SceneWall> Walls { get; } = new List<SceneWall>();

        [JsonIgnore] internal int ReportedCount { get; private set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<object> Paths;
        internal sealed class CoolingFaces
        {
            public readonly List<double[]> Sides = new List<double[]>();
            public readonly List<double[]> Ends = new List<double[]>();
        }

        internal sealed class SceneWall
        {
            public string Id, Level, Type, Kind, Warning;
            public double Width, Area, Height, Length;
            public double? Value;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public RowLayout Layout;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public object Calc;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public CoolingFaces Cooling;
            public List<double> Points = new List<double>();
            public List<int> Faces = new List<int>();
            public List<string[]> Data = new List<string[]>();
        }

        // Схема рядов для просмотра. Метраж и вычеты остаются в ECArmWallElement.
        internal sealed class RowLayout
        {
            public double X, Y, Radius, Angle, Rows, Step, Top, DetailRows, DetailStep, DetailLength, Bars;
            public bool Start, End, Block;
        }

        private static RowLayout GetLayout(ECWall wall)
        {
            var arm = wall.ECArmWallElement;
            var curve = wall.Curve;
            if (arm == null || curve == null || !curve.IsBound || !(curve is Line || curve is Arc)) return null;
            var start = curve.GetEndPoint(0);
            var end = curve.GetEndPoint(1);
            var axis = end - start;
            var layout = new RowLayout();
            if (curve is Arc arc)
            {
                if (Math.Abs(arc.Normal.Z) < .99999) return null;
                var mid = arc.Evaluate(.5, true) - arc.Center;
                layout.X = arc.Center.X * .3048;
                layout.Y = arc.Center.Y * .3048;
                layout.Radius = arc.Radius * .3048;
                layout.Angle = Math.Atan2(mid.Y, mid.X);
                if (arc.Normal.Z < 0) { var swap = start; start = end; end = swap; }
            }
            else layout.Angle = Math.Atan2(axis.Y, axis.X);
            layout.Block = wall.EWallTypes == EWallTypes.AR_Aerocrete;
            layout.Rows = arm[EValuesExportData.Wall_Arm_Rows];
            layout.Top = arm[EValuesExportData.Wall_Arm_DopTop_Count];
            layout.DetailRows = arm[EValuesExportData.Wall_Detailed_Rows];
            layout.DetailLength = arm[EValuesExportData.Wall_Arm_Detailed_Obram_Length_m];
            layout.Bars = arm[EValuesExportData.Wall_Arm_Detailed_Obram_Count];
            if (arm[EValuesExportData.Wall_Arm_Bool_CalcFromStepOrRows] > .1)
            {
                layout.Step = arm[EValuesExportData.Wall_Arm_Row_Step_m];
                layout.DetailStep = arm[EValuesExportData.Wall_Detailed_Row_Step_m];
            }
            foreach (var joint in arm._otherWalls)
            {
                if (joint.point == null) continue;
                if (joint.point.DistanceTo(start) < joint.point.DistanceTo(end)) layout.Start = true;
                else layout.End = true;
            }
            return layout;
        }

        // В HTML достаточно исходных параметров и числовых данных для вычетов.
        // После CalculateArm поля рядов и вычетов уже могут быть перезаписаны.
        private static object CaptureInputs(ECWall wall, MasonryStep step)
        {
            var p = step.Inputs;
            var joints = wall.ECArmWallElement._otherWalls;
            return new
            {
                Version = 2,
                Brick = wall.EWallTypes == EWallTypes.AR_Brick,
                Joints = joints.Count,
                Params = new
                {
                    ByStep = p[EValuesExportData.Wall_Arm_Bool_CalcFromStepOrRows] > .1,
                    Rows = p[EValuesExportData.Wall_Arm_Rows],
                    Step = p[EValuesExportData.Wall_Arm_Row_Step_m],
                    DetailRows = p[EValuesExportData.Wall_Detailed_Rows],
                    DetailStep = p[EValuesExportData.Wall_Detailed_Row_Step_m],
                    RoofStep = p[EValuesExportData.Wall_Detailed_Roof_Step_m],
                    Top = p[EValuesExportData.Wall_Arm_DopTop_Count],
                    Bars = p[EValuesExportData.Wall_Arm_Detailed_Obram_Count],
                    DetailLength = p[EValuesExportData.Wall_Arm_Detailed_Obram_Length_m],
                    Window = p[EValuesExportData.Wall_Arm_Row_Window],
                    Door = p[EValuesExportData.Wall_Arm_Row_Door],
                    Vitrage = p[EValuesExportData.Wall_Arm_Row_Vitrage]
                },
                // Сохраняем все проёмы в расчётном порядке. При увеличении длины
                // стержня могут появиться вычеты, которых не было в исходном варианте.
                Openings = wall.ECDoorOrWindows.Select(o => new
                {
                    Kind = o.TypeInsidersWalls.ToString(),
                    Width = o.LengthM, Height = o.HeightM, MinEnd = o.MinDistEndWallM,
                    Distances = joints.Select(j => o.StartPt == null || o.EndPt == null || j.point == null
                        ? (double?)null : RevitAPI.ToMm(Math.Min(o.StartPt.DistanceTo(j.point),
                            o.EndPt.DistanceTo(j.point))) / 1000).ToArray()
                }).ToArray()
            };
        }

        internal static string ChoosePath(System.Windows.Window owner, bool energy)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Сохранить интерактивную модель стен", Filter = "HTML (*.html)|*.html",
                DefaultExt = ".html", AddExtension = true,
                FileName = energy ? "ЭЭФ — охлаждаемые стены.html" : "Армирование кладки.html"
            };
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        }

        internal static WallScene Capture(Document document, IEnumerable<ECWall> source, bool energy, IEnumerable<MasonryStep> steps = null)
        {
            var scene = new WallScene { Project = document.Title, Energy = energy, Date = DateTime.Now.ToString("dd.MM.yyyy HH:mm") };
            var inputs = steps?.ToDictionary(s => s.WallId);
            var options = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false };
            scene.ReadWalls(source, options, inputs, false);
            if (scene.Walls.Count == 0) throw new InvalidOperationException("Нет стен для экспорта HTML.");
            scene.ReportedCount = scene.Walls.Count;
            return scene;
        }

        // Добавляем фон только после фиксации исходных ведомостей и JSON.
        // У отфильтрованных стен LengthInsideM может быть инициализирована полной длиной.
        internal void AddCoolingContext(List<ECWall> reported, WallAnalysis trace)
        {
            Paths = trace.CoolingPaths;
            var ids = new HashSet<long>(reported.Select(w => w.Id));
            var levels = new HashSet<long>(reported.Select(w => w.ECLevel.Id));
            foreach (var row in Walls)
                trace.Cooling.TryGetValue(long.Parse(row.Id, CultureInfo.InvariantCulture), out row.Cooling);
            var background = trace.Source.Where(w => w?.ECLevel != null && w.Element != null &&
                levels.Contains(w.ECLevel.Id) && ids.Add(w.Id));
            using (var options = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false })
                ReadWalls(background, options, null, true);
        }

        private void ReadWalls(IEnumerable<ECWall> source, Options options, Dictionary<long, MasonryStep> inputs, bool background)
        {
            bool energy = Energy;
            foreach (var wall in source)
            {
                var row = new SceneWall
                {
                    Id = wall.Id.ToString(CultureInfo.InvariantCulture), Level = wall.ECLevel.Name ?? "Без уровня",
                    Type = wall.WallType?.Name ?? wall.Name ?? "Стена",
                    Kind = wall.EWallTypes == EWallTypes.AR_Brick ? "Кирпич" :
                        wall.EWallTypes == EWallTypes.AR_Aerocrete ? "Газобетон" :
                        wall.EWallTypes == EWallTypes.KR_Reinforcement ? "Железобетон" : wall.EWallTypes.ToString(),
                    Width = wall.WidthM, Height = wall.HeightM, Length = wall.LengthM, Area = wall.AreaNetM2
                };
                if (!background)
                {
                    var details = energy ? wall.ECOutsideWall.GetCalcData() : wall.ECArmWallElement.GetCalcData();
                    row.Value = energy ? wall.ECOutsideWall.LengthInsideM :
                        details?.FirstOrDefault(c => c != null && c.EValuesExportData == EValuesExportData.Wall_Arm_Itog_m)?.ValueDouble;
                    var names = new HashSet<string>();
                    foreach (var cell in (details ?? new List<ExportElement>()).Concat(wall.GetCalcData() ?? new List<ExportElement>()))
                    {
                        if (cell == null || string.IsNullOrEmpty(cell.Name) || !names.Add(cell.Name)) continue;
                        row.Data.Add(new[] { cell.Name, cell.ExportDoubleOrString ?
                            cell.ValueDouble.ToString("0.####", CultureInfo.GetCultureInfo("ru-RU")) : cell.ValueString ?? "" });
                    }
                }
                else row.Value = 0;
                try
                {
                    using (var geometry = wall.Element.get_Geometry(options))
                        if (geometry != null) AddGeometry(row, geometry);
                }
                catch (Exception error) when (error is Autodesk.Revit.Exceptions.ApplicationException ||
                    error is InvalidOperationException || error is ArgumentException)
                {
                    row.Warning = "Ошибка чтения геометрии. " + error.Message;
                    row.Points.Clear();
                    row.Faces.Clear();
                }
                if (row.Faces.Count == 0 && row.Warning == null) row.Warning = "Нет видимых граней. Данные сохранены в ведомости.";
                if (!energy && row.Faces.Count > 0 && row.Value.HasValue)
                    row.Layout = GetLayout(wall);
                if (!energy && inputs != null && inputs.TryGetValue(wall.Id, out var step))
                    row.Calc = CaptureInputs(wall, step);
                Walls.Add(row);
            }
        }

        private static void AddGeometry(SceneWall row, GeometryElement geometry)
        {
            foreach (GeometryObject obj in geometry)
            {
                if (obj is Solid solid)
                {
                    foreach (Face face in solid.Faces)
                        using (Mesh mesh = face.Triangulate(.35)) AddMesh(row, mesh);
                }
                else if (obj is Mesh triangles) AddMesh(row, triangles);
                else if (obj is GeometryInstance instance)
                    using (var nested = instance.GetInstanceGeometry()) AddGeometry(row, nested);
            }
        }

        private static void AddMesh(SceneWall row, Mesh mesh)
        {
            if (mesh == null || mesh.NumTriangles == 0) return;
            int offset = row.Points.Count / 3;
            foreach (XYZ point in mesh.Vertices)
            {
                row.Points.Add(Math.Round(point.X * .3048, 5));
                row.Points.Add(Math.Round(point.Y * .3048, 5));
                row.Points.Add(Math.Round(point.Z * .3048, 5));
            }
            for (int i = 0; i < mesh.NumTriangles; i++)
            {
                var triangle = mesh.get_Triangle(i);
                for (int j = 0; j < 3; j++) row.Faces.Add(offset + (int)triangle.get_Index(j));
            }
        }

        internal string Save(string path)
        {
            using (var stream = typeof(WallScene).Assembly.GetManifestResourceStream("Reinforcement.WallScene.html"))
            {
                if (stream == null) throw new InvalidOperationException("Не найден шаблон 3D-ведомости.");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string template = reader.ReadToEnd();
                    int slot = template.IndexOf("<!--WALL_DATA-->", StringComparison.Ordinal);
                    if (slot < 0) throw new InvalidDataException("Повреждён шаблон 3D-ведомости.");
                    using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
                    {
                        writer.Write(template.Substring(0, slot));
                        var json = new JsonSerializer { StringEscapeHandling = StringEscapeHandling.EscapeHtml };
                        json.Serialize(writer, this);
                        writer.Write(template.Substring(slot + "<!--WALL_DATA-->".Length));
                    }
                }
            }
            int missing = Walls.Count(w => w.Faces.Count == 0);
            string scope = Energy ? $"Учтено {ReportedCount}, фон {Walls.Count - ReportedCount}. " : $"{Walls.Count} стен. ";
            return "HTML · " + scope + (missing > 0 ? $"Без геометрии · {missing}. " : "") + path;
        }
    }
}
