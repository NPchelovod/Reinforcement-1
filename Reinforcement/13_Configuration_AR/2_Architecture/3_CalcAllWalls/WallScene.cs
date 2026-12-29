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

        internal sealed class SceneWall
        {
            public string Id, Level, Type, Kind, Warning;
            public double Width, Area, Height, Length;
            public double? Value;
            [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
            public RowLayout Layout;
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

        internal static WallScene Capture(Document document, IEnumerable<ECWall> source, bool energy)
        {
            var scene = new WallScene { Project = document.Title, Energy = energy, Date = DateTime.Now.ToString("dd.MM.yyyy HH:mm") };
            var options = new Options { DetailLevel = ViewDetailLevel.Medium, IncludeNonVisibleObjects = false };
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
                scene.Walls.Add(row);
            }
            if (scene.Walls.Count == 0) throw new InvalidOperationException("Нет стен для экспорта HTML.");
            return scene;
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
            return $"HTML · {Walls.Count} стен. " + (missing > 0 ? $"Без геометрии · {missing}. " : "") + path;
        }
    }
}
