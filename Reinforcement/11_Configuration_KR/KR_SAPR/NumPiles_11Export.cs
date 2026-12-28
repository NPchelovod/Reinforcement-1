using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;

namespace Reinforcement
{
    internal static class PileReportExport
    {
        internal static void Save(PileAuditReport report, string path, int format, int colorMode, bool labels)
        {
            string text = format == 0 ? Plan(report, colorMode, labels)
                : string.Join(Environment.NewLine, format == 1 ? Csv(report) : Text(report));
            File.WriteAllText(path, text, new UTF8Encoding(true));
        }

        private static string Plan(PileAuditReport report, int mode, bool labels)
        {
            var data = new
            {
                report.Project, report.Heading, report.Scope, report.Minimum, report.Piles,
                Created = report.Created.ToString("dd.MM.yyyy HH:mm"),
                Mode = mode, Labels = labels, Loops = report.Boundary?.Loops,
                Setback = report.Boundary?.Setback, Raft = report.Boundary?.Id.ToString(CultureInfo.InvariantCulture),
                Groups = report.Groups.Select(g => new { g.Type, g.Ugo, g.Count, g.Z, g.Cutoff, g.Positions, Ids = string.Join(", ", g.ElementIds) }),
                Issues = report.Issues.Select(i => new { i.Severity, i.Check, i.Description, i.Positions, i.Ids })
            };
            // Параметры семейств могут содержать кавычки, разметку и закрывающий тег script.
            string json = JsonConvert.SerializeObject(data, new JsonSerializerSettings
            {
                StringEscapeHandling = StringEscapeHandling.EscapeHtml,
                Culture = CultureInfo.InvariantCulture
            });
            using (var stream = typeof(PileReportExport).Assembly.GetManifestResourceStream("Reinforcement.NumPilesPlan.html"))
            {
                if (stream == null) throw new InvalidOperationException("Шаблон плана не найден в сборке.");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd().Replace("<!--PILE_DATA-->", json);
            }
        }

        private static IEnumerable<string> Text(PileAuditReport report)
        {
            yield return $"{report.Project} · {report.Created:dd.MM.yyyy HH:mm}";
            yield return report.Heading;
            yield return "Состав · " + report.Scope;
            yield return $"3 × D = {report.Minimum:0.###} мм";
            if (report.Boundary != null)
                yield return $"Ростверк Id {report.Boundary.Id} · отступ {report.Boundary.Setback:0.###} мм";
            yield return "";
            foreach (var i in report.Issues)
                yield return $"{i.Severity} · {i.Check} · {i.Description} · {i.Positions} · Id {i.Ids}";
            if (report.Groups.Count == 0) yield break;
            yield return "";
            yield return "Позиции по группам";
            foreach (var g in report.Groups)
                yield return $"{g.Type} · {g.Ugo} · Z {g.Z:0.##} мм · {g.Cutoff} · {g.Count} шт. · {g.Positions}";
        }

        private static IEnumerable<string> Csv(PileAuditReport report)
        {
            yield return "Id;Марка;Тип;УГО;X, мм;Y, мм;Z, мм;До края, мм;Приоритет;Замечания";
            foreach (var p in report.Piles)
                yield return string.Join(";", p.Id, Cell(p.Mark), Cell(p.Type), Cell(p.Ugo),
                    Number(p.X), Number(p.Y), Number(p.Z), Number(p.Edge), Cell(p.Severity), Cell(p.Notes));
        }

        private static string Number(double? value) => value?.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) ?? "";

        private static string Cell(string text)
        {
            string value = text ?? "";
            string start = value.TrimStart();
            if (start.Length > 0 && "=+-@".Contains(start[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
