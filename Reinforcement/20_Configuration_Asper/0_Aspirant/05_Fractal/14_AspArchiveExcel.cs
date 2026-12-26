// AUDIT 2026-12-19. Excel-обмен покрывает исходные данные и линейные результаты.
// Нет листов «Проверки», «Оптимизация», «Итерации», «Сравнение».
// См. 05_Fractal/AUDIT.md, P0.5/P1.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using ExcelDataReader;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Reinforcement.Aspirant
{
    internal static class AspArchiveExcel
    {
        private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string DocumentRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string NodeColumns = "Index X Y Z Fixed Fx Fy Fz";
        private const string BarColumns = "Index NodeA NodeB Level Role MemberFactor StiffnessFactor E G A Iy Iz J MassPerMm Disabled";
        private const string IdentityColumns = " RevitId UniqueId";
        private const string CrossingColumns = " CrossesAnother PlanCrossing";
        private const string SolutionColumns = "Converged Message Iterations Residual MaxTranslation MaxVerticalDisplacement TotalAppliedLoadZ " +
            "VerticalEquilibriumError MaxReaction TotalReactionZ MaxAxialForce MaxBendingMoment ElapsedMs";
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static void Write(Stream output, AspArchive archive)
        {
            archive.SyncBarIdentities();
            var serializer = AspArchive.CreateSerializer();
            var runs = archive.Calculations;
            var cases = runs.SelectMany(run => run.Cases.Select((entry, index) => new { Run = run, Index = index, Entry = entry })).ToArray();
            var sheets = new[]
            {
                new Sheet("Схема", "Version SchemeId Summary Settings", new[] { new JObject
                    {
                        ["Version"] = archive.Version, ["SchemeId"] = archive.SchemeId.ToString("D"),
                        ["Summary"] = archive.Summary, ["Settings"] = archive.Settings
                    }}),
                new Sheet("Узлы", NodeColumns, archive.Nodes.Select(node => Object(node, serializer))),
                new Sheet("Стержни", BarColumns + IdentityColumns + CrossingColumns, archive.Bars.Select((bar, index) =>
                {
                    var row = Object(bar, serializer);
                    row["RevitId"] = archive.Beams[index].RevitId.ToString(Invariant);
                    row["UniqueId"] = archive.Beams[index].UniqueId;
                    return row;
                })),
                new Sheet("Грани нагрузки", "A B C Sector D", archive.LoadFaces.Select(face => Object(face, serializer))),
                new Sheet("Расчёты", "Run Summary Settings OptimizationSeconds", runs.Select(run => new JObject
                    {
                        ["Run"] = run.Number, ["Summary"] = run.Summary, ["Settings"] = run.Settings,
                        ["OptimizationSeconds"] = run.OptimizationSeconds
                    })),
                new Sheet("Узлы расчётов", "Run " + NodeColumns, runs.SelectMany(run =>
                    run.Nodes.Select(node => WithKey(Object(node, serializer), run.Number)))),
                new Sheet("Стержни расчётов", "Run " + BarColumns + IdentityColumns + CrossingColumns, runs.SelectMany(run =>
                    run.Bars.Select((bar, index) =>
                    {
                        var row = WithKey(Object(bar, serializer), run.Number);
                        if (index < archive.Beams.Length)
                        {
                            row["RevitId"] = archive.Beams[index].RevitId.ToString(Invariant);
                            row["UniqueId"] = archive.Beams[index].UniqueId;
                        }
                        return row;
                    }))),
                new Sheet("Сценарии", "Run Case Name ExcludedBar Service Scale RemovedNodes RemovedLoadZ PullDownLoads " + SolutionColumns, cases.Select(item =>
                {
                    var row = WithKey(Object(item.Entry.Solution, serializer, "U", "AxialForces", "BendingMoments", "RemovedNodes", "PullDownLoads"), item.Run.Number, item.Index);
                    row["Name"] = item.Entry.Name;
                    row["ExcludedBar"] = item.Entry.ExcludedBar;
                    row["Service"] = item.Entry.Service ? 1 : 0;
                    row["Scale"] = item.Entry.Scale;
                    row["RemovedNodes"] = item.Entry.Solution.RemovedNodes == null ? "" :
                        string.Join(",", item.Entry.Solution.RemovedNodes.Select(i => i.ToString(Invariant)));
                    var release = item.Entry.Solution.PullDownLoads;
                    if (release != null)
                        row["PullDownLoads"] = string.Join(",", release.Select(force => force.ToString("G17", Invariant)));
                    return row;
                })),
                new Sheet("Перемещения", "Run Case Index Ux Uy Uz Rx Ry Rz", cases.Where(item => item.Entry.Solution.Converged)
                    .SelectMany(item => item.Run.Nodes.Select((node, index) =>
                    {
                        var u = item.Entry.Solution.U;
                        int d = index * 6;
                        return WithKey(new JObject { ["Index"] = index, ["Ux"] = u[d], ["Uy"] = u[d + 1], ["Uz"] = u[d + 2],
                            ["Rx"] = u[d + 3], ["Ry"] = u[d + 4], ["Rz"] = u[d + 5] }, item.Run.Number, item.Index);
                    }))),
                new Sheet("Усилия", "Run Case Index N M Path", cases.Where(item => item.Entry.Solution.Converged)
                    .SelectMany(item => item.Run.Bars.Select((bar, index) => WithKey(new JObject
                    {
                        ["Index"] = index, ["N"] = item.Entry.Solution.AxialForces[index],
                        ["M"] = item.Entry.Solution.BendingMoments[index], ["Path"] = item.Entry.Paths?.Contains(index) == true
                    }, item.Run.Number, item.Index)))),
                new Sheet("График массы", "Run Step Seconds MassKg", runs.SelectMany(run =>
                    (run.MassHistory ?? Array.Empty<AspMassPoint>()).Select((point, index) => new JObject
                    {
                        ["Run"] = run.Number, ["Step"] = index, ["Seconds"] = point.Seconds, ["MassKg"] = point.MassKg
                    })))
            };

            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            {
                const string types = "http://schemas.openxmlformats.org/package/2006/content-types";
                using (var writer = Open(zip, "[Content_Types].xml"))
                {
                    writer.WriteStartElement("Types", types);
                    Attr(writer, "Default", ("Extension", "rels"), ("ContentType", "application/vnd.openxmlformats-package.relationships+xml"));
                    Attr(writer, "Default", ("Extension", "xml"), ("ContentType", "application/xml"));
                    const string typePrefix = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
                    Attr(writer, "Override", ("PartName", "/xl/workbook.xml"), ("ContentType", typePrefix + "sheet.main+xml"));
                    for (int i = 1; i <= sheets.Length; i++)
                        Attr(writer, "Override", ("PartName", "/xl/" + SheetPath(i)), ("ContentType", typePrefix + "worksheet+xml"));
                    writer.WriteEndElement();
                }
                using (var writer = Open(zip, "_rels/.rels"))
                {
                    writer.WriteStartElement("Relationships", PackageRel);
                    Relationship(writer, 1, "officeDocument", "xl/workbook.xml");
                    writer.WriteEndElement();
                }
                using (var writer = Open(zip, "xl/_rels/workbook.xml.rels"))
                {
                    writer.WriteStartElement("Relationships", PackageRel);
                    for (int i = 1; i <= sheets.Length; i++) Relationship(writer, i, "worksheet", SheetPath(i));
                    writer.WriteEndElement();
                }
                using (var writer = Open(zip, "xl/workbook.xml"))
                {
                    writer.WriteStartElement("workbook", Main);
                    writer.WriteStartElement("bookViews");
                    Attr(writer, "workbookView", ("activeTab", "0"));
                    writer.WriteEndElement();
                    writer.WriteStartElement("sheets");
                    for (int i = 1; i <= sheets.Length; i++)
                    {
                        writer.WriteStartElement("sheet");
                        writer.WriteAttributeString("name", sheets[i - 1].Name);
                        writer.WriteAttributeString("sheetId", i.ToString(Invariant));
                        writer.WriteAttributeString("r", "id", DocumentRel, "rId" + i);
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                }
                for (int i = 1; i <= sheets.Length; i++) WriteSheet(zip, sheets[i - 1], i);
            }
        }

        internal static AspArchive Read(Stream input)
        {
            var sheets = new Dictionary<string, List<JObject>>(StringComparer.OrdinalIgnoreCase);
            using (var reader = ExcelReaderFactory.CreateOpenXmlReader(input, new ExcelReaderConfiguration { LeaveOpen = true }))
            {
                do
                {
                    string name = reader.Name;
                    if (!reader.Read()) continue;
                    var headers = Enumerable.Range(0, reader.FieldCount).Select(column => reader.GetString(column)).ToArray();
                    var rows = new List<JObject>();
                    while (reader.Read())
                    {
                        var row = new JObject();
                        for (int column = 0; column < headers.Length; column++)
                        {
                            object value = reader.GetValue(column);
                            if (!string.IsNullOrWhiteSpace(headers[column]) && value != null)
                                row.Add(headers[column], new JValue(value));
                        }
                        if (row.HasValues) rows.Add(row);
                    }
                    sheets.Add(name, rows);
                } while (reader.NextResult());
            }

            var serializer = AspArchive.CreateSerializer();
            List<JObject> Rows(string name)
            {
                if (!sheets.TryGetValue(name, out var rows))
                    throw new InvalidOperationException("В книге отсутствует лист «" + name + "».");
                return rows;
            }
            var meta = Rows("Схема").Single();
            var nodeRows = Ordered(Rows("Узлы"), "Index");
            var barRows = Ordered(Rows("Стержни"), "Index");
            var runNodes = Group(Rows("Узлы расчётов"), "Run");
            var runBars = Group(Rows("Стержни расчётов"), "Run");
            var scenarios = Group(Rows("Сценарии"), "Run");
            var moves = GroupCases(Rows("Перемещения"));
            var forces = GroupCases(Rows("Усилия"));
            var massHistory = Group(sheets.TryGetValue("График массы", out var graphRows) ? graphRows : new List<JObject>(), "Run");
            var archive = new AspArchive
            {
                Version = meta.Value<int>("Version"), SchemeId = Guid.Parse(meta.Value<string>("SchemeId")),
                Summary = meta.Value<string>("Summary"), Settings = meta.Value<string>("Settings"),
                Nodes = nodeRows.Select(row => Data<FNode>(row, NodeColumns, serializer)).ToArray(),
                Bars = barRows.Select(row => Data<FBar>(row, BarColumns + CrossingColumns, serializer)).ToArray(),
                Beams = barRows.Select(row => new AspBeamIdentity
                {
                    RevitId = long.Parse(row.Value<string>("RevitId"), Invariant), UniqueId = row.Value<string>("UniqueId")
                }).ToArray(),
                LoadFaces = Rows("Грани нагрузки").Select(row => Data<AspLoadFace>(row, "A B C Sector D", serializer)).ToArray(),
                Calculations = Rows("Расчёты").Select(row =>
                {
                    int number = row.Value<int>("Run");
                    return new AspCalculation
                    {
                        Number = number, Summary = row.Value<string>("Summary"), Settings = row.Value<string>("Settings"),
                        OptimizationSeconds = row.Value<double?>("OptimizationSeconds"),
                        MassHistory = massHistory.ContainsKey(number) ? Ordered(Take(massHistory, number), "Step")
                            .Select(item => Data<AspMassPoint>(item, "Seconds MassKg", serializer)).ToArray() : Array.Empty<AspMassPoint>(),
                        Nodes = Ordered(Take(runNodes, number), "Index").Select(item => Data<FNode>(item, NodeColumns, serializer)).ToArray(),
                        Bars = Ordered(Take(runBars, number), "Index").Select(item => Data<FBar>(item, BarColumns + CrossingColumns, serializer)).ToArray(),
                        Cases = Ordered(Take(scenarios, number), "Case").Select((item, caseIndex) =>
                        {
                            var solution = Data<FSolverResult>(item, SolutionColumns, serializer);
                            string release = item.Value<string>("PullDownLoads");
                            if (!string.IsNullOrEmpty(release))
                                solution.PullDownLoads = release.Split(',').Select(value => double.Parse(value, Invariant)).ToArray();
                            var lost = item.Value<string>("RemovedNodes");
                            solution.RemovedNodes = string.IsNullOrEmpty(lost) ? null : lost.Split(',').Select(i => int.Parse(i, Invariant)).ToArray();
                            solution.RemovedLoadZ = item.Value<double?>("RemovedLoadZ") ?? 0;
                            var result = new AspResultCase(item.Value<string>("Name"), solution, item.Value<int>("ExcludedBar"), null)
                                { Scale = item.Value<double>("Scale"), Service = item.Value<int?>("Service") == 1 };
                            if (solution.Converged)
                            {
                                var key = (number, caseIndex);
                                solution.U = Ordered(Take(moves, key), "Index").SelectMany(move =>
                                    new[] { Number(move, "Ux"), Number(move, "Uy"), Number(move, "Uz"),
                                        Number(move, "Rx"), Number(move, "Ry"), Number(move, "Rz") }).ToArray();
                                var forceRows = Ordered(Take(forces, key), "Index");
                                solution.AxialForces = forceRows.Select(force => Number(force, "N")).ToArray();
                                solution.BendingMoments = forceRows.Select(force => Number(force, "M")).ToArray();
                                result.Paths = new HashSet<int>(forceRows.Where(force => force.Value<bool>("Path"))
                                    .Select(force => force.Value<int>("Index")));
                            }
                            return result;
                        }).ToArray()
                    };
                }).OrderBy(run => run.Number).ToArray()
            };
            AspArchive.Require(runNodes.Count + runBars.Count + scenarios.Count + moves.Count + forces.Count + massHistory.Count == 0,
                "В книге есть строки узлов, стержней или результатов без соответствующего расчёта и сценария.");
            return archive;
        }

        private static T Data<T>(JObject row, string fields, JsonSerializer serializer)
        {
            foreach (string field in fields.Split(' '))
                AspArchive.Require(row[field] != null || field == "Message" || field == "Disabled" ||
                    field == "CrossesAnother" || field == "PlanCrossing" || field == "D", "В книге не заполнено поле " + field + ".");
            var data = new JObject();
            foreach (string field in fields.Split(' '))
                if (row[field] != null) data[field] = row[field].DeepClone();
            return data.ToObject<T>(serializer);
        }

        private static double Number(JObject row, string key)
        {
            AspArchive.Require(row[key] != null, "В книге не заполнено поле " + key + ".");
            return row.Value<double>(key);
        }

        private static JObject[] Ordered(IEnumerable<JObject> rows, string key)
        {
            var sorted = rows.OrderBy(row => row.Value<int>(key)).ToArray();
            for (int i = 0; i < sorted.Length; i++)
                AspArchive.Require(sorted[i][key] != null && sorted[i].Value<int>(key) == i,
                    "В книге пропущен или повторяется индекс " + key + " " + i + ".");
            return sorted;
        }

        private static Dictionary<int, List<JObject>> Group(IEnumerable<JObject> rows, string key) =>
            rows.GroupBy(row => row.Value<int>(key)).ToDictionary(group => group.Key, group => group.ToList());

        private static Dictionary<(int, int), List<JObject>> GroupCases(IEnumerable<JObject> rows) =>
            rows.GroupBy(row => (row.Value<int>("Run"), row.Value<int>("Case")))
                .ToDictionary(group => group.Key, group => group.ToList());

        private static List<JObject> Take<TKey>(Dictionary<TKey, List<JObject>> groups, TKey key)
        {
            if (!groups.TryGetValue(key, out var rows))
                throw new InvalidOperationException("Не найдены строки расчёта или сценария " + key + ".");
            groups.Remove(key);
            return rows;
        }

        private static JObject Object(object item, JsonSerializer serializer, params string[] omitted)
        {
            var row = JObject.FromObject(item, serializer);
            foreach (string property in omitted) row.Remove(property);
            return row;
        }

        private static JObject WithKey(JObject row, int run, int? scenario = null)
        {
            row["Run"] = run;
            if (scenario.HasValue) row["Case"] = scenario.Value;
            return row;
        }

        private static XmlWriter Open(ZipArchive zip, string path) =>
            XmlWriter.Create(zip.CreateEntry(path, CompressionLevel.Fastest).Open(),
                new XmlWriterSettings { CloseOutput = true, NewLineHandling = NewLineHandling.Entitize });

        private static string SheetPath(int index) => "worksheets/sheet" + index + ".xml";

        private static void Relationship(XmlWriter writer, int id, string use, string target) =>
            Attr(writer, "Relationship", ("Id", "rId" + id), ("Type", DocumentRel + "/" + use), ("Target", target));

        private static void Attr(XmlWriter writer, string name, params (string Name, string Value)[] attributes)
        {
            writer.WriteStartElement(name);
            foreach (var attribute in attributes) writer.WriteAttributeString(attribute.Name, attribute.Value);
            writer.WriteEndElement();
        }

        private static void WriteSheet(ZipArchive zip, Sheet sheet, int index)
        {
            using (var writer = Open(zip, "xl/" + SheetPath(index)))
            {
                writer.WriteStartElement("worksheet", Main);
                writer.WriteStartElement("sheetViews");
                writer.WriteStartElement("sheetView");
                writer.WriteAttributeString("workbookViewId", "0");
                Attr(writer, "pane", ("ySplit", "1"), ("topLeftCell", "A2"), ("activePane", "bottomLeft"), ("state", "frozen"));
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteStartElement("cols");
                for (int column = 1; column <= sheet.Headers.Length; column++)
                {
                    string position = column.ToString(Invariant);
                    string width = new[] { "Settings", "Summary", "UniqueId", "Message", "Name" }.Contains(sheet.Headers[column - 1]) ? "35" : "18";
                    Attr(writer, "col", ("min", position), ("max", position), ("width", width), ("customWidth", "1"));
                }
                writer.WriteEndElement();
                writer.WriteStartElement("sheetData");
                writer.WriteStartElement("row");
                writer.WriteAttributeString("r", "1");
                for (int column = 0; column < sheet.Headers.Length; column++)
                    Cell(writer, column, "1", new JValue(sheet.Headers[column]));
                writer.WriteEndElement();
                int rowNumber = 1;
                foreach (var row in sheet.Rows)
                {
                    rowNumber++;
                    AspArchive.Require(rowNumber <= 1048576, "Превышен лимит строк Excel на листе «" + sheet.Name + "». Используйте JSON.");
                    string rowId = rowNumber.ToString(Invariant);
                    writer.WriteStartElement("row");
                    writer.WriteAttributeString("r", rowId);
                    for (int column = 0; column < sheet.Headers.Length; column++)
                    {
                        var value = row[sheet.Headers[column]] as JValue;
                        if (value?.Value != null) Cell(writer, column, rowId, value);
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
        }

        private static void Cell(XmlWriter writer, int column, string row, JValue value)
        {
            writer.WriteStartElement("c");
            string col = column < 26 ? ((char)('A' + column)).ToString() : "A" + (char)('A' + column - 26);
            writer.WriteAttributeString("r", col + row);
            if (value.Type == JTokenType.Boolean)
            {
                writer.WriteAttributeString("t", "b");
                writer.WriteElementString("v", value.Value<bool>() ? "1" : "0");
            }
            else if (value.Type == JTokenType.Integer ||
                     (value.Type == JTokenType.Float && AspFractalSettings.IsFinite(value.Value<double>())))
            {
                string number = value.Type == JTokenType.Float ? value.Value<double>().ToString("G17", Invariant) :
                    Convert.ToString(value.Value, Invariant);
                writer.WriteElementString("v", number);
            }
            else
            {
                string text = Convert.ToString(value.Value, Invariant);
                AspArchive.Require(text.Length <= 32767, "Значение в ячейке " + col + row + " слишком длинное. Используйте JSON.");
                writer.WriteAttributeString("t", "inlineStr");
                writer.WriteStartElement("is");
                writer.WriteStartElement("t");
                writer.WriteAttributeString("xml", "space", null, "preserve");
                writer.WriteString(text);
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        private sealed class Sheet
        {
            internal readonly string Name;
            internal readonly string[] Headers;
            internal readonly IEnumerable<JObject> Rows;

            internal Sheet(string name, string headers, IEnumerable<JObject> rows)
            {
                Name = name;
                Headers = headers.Split(' ');
                Rows = rows;
            }
        }
    }
}
