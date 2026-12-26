using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LiraSapr.Core
{
    public sealed class SaprExportResult
    {
        public bool Success;
        public string Message = string.Empty;
        public string OutputDwgPath = string.Empty;
        public string WorkFolder = string.Empty;
        public int Polylines;
        public int Points;
        public int Storeys;
        public long ElapsedMs;
        public string ConsoleLog = string.Empty;
    }

    /// <summary>
    /// Оркестратор экспорта: копия Шаблон_нодов.dwg -> LISP -> accoreconsole -> готовый DWG.
    /// </summary>
    public static class SaprExporter
    {
        public static SaprExportResult Export(
            SaprModel model,
            IList<SaprStorey> storeys,
            SaprSettings settings,
            Action<string> log)
        {
            var result = new SaprExportResult();
            if (log == null) log = delegate { };

            var watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (settings == null) throw new InvalidOperationException("Не заданы настройки экспорта.");
                if (model == null) throw new InvalidOperationException("Модель не прочитана.");
                if (storeys == null || storeys.Count == 0)
                    throw new InvalidOperationException("Не выбрано ни одного типового этажа для экспорта.");

                string template = settings.TemplateDwgPath;
                if (string.IsNullOrWhiteSpace(template) || !File.Exists(template))
                    throw new FileNotFoundException("Не найден шаблон расчётного файла (Шаблон_нодов.dwg).\nУкажите путь к шаблону в настройках.", template);

                string output = settings.OutputDwgPath;
                if (string.IsNullOrWhiteSpace(output))
                    throw new InvalidOperationException("Не задан путь к выходному DWG.");
                if (!string.Equals(Path.GetExtension(output), ".dwg", StringComparison.OrdinalIgnoreCase))
                    output = Path.ChangeExtension(output, ".dwg");

                if (string.Equals(Path.GetFullPath(template), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выходной файл совпадает с шаблоном. Выберите другое имя файла.");

                string accore = settings.AccoreConsolePath;
                if (string.IsNullOrWhiteSpace(accore) || !File.Exists(accore))
                {
                    accore = SaprSettings.FindAccoreConsole();
                    settings.AccoreConsolePath = accore ?? string.Empty;
                }
                if (string.IsNullOrWhiteSpace(accore) || !File.Exists(accore))
                    throw new FileNotFoundException(
                        "Не найден accoreconsole.exe (ядро AutoCAD).\n" +
                        "Укажите путь к accoreconsole.exe в настройках, например:\n" +
                        @"C:\Program Files\Autodesk\AutoCAD 2018\accoreconsole.exe");

                string outputDir = Path.GetDirectoryName(Path.GetFullPath(output));
                if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir)) Directory.CreateDirectory(outputDir);

                string workFolder = CreateWorkFolder();
                string lispPath = Path.Combine(workFolder, "sapr_build.lsp");
                string scriptPath = Path.Combine(workFolder, "sapr_run.scr");
                string markerPath = Path.Combine(workFolder, "sapr_done.flag");
                string reportPath = Path.Combine(workFolder, "sapr_report.txt");

                log("Шаблон:  " + template);
                log("Выходной файл: " + output);
                log("AutoCAD ядро:  " + accore);
                log("Типовых этажей: " + storeys.Count);

                // ---------- 1. LISP ----------
                var writer = new SaprLispWriter(settings);
                SaprLispPlan plan = writer.Build(model, storeys, reportPath, markerPath);
                if (plan.OriginX != 0 || plan.OriginY != 0)
                    log($"План выходит за рамку. Единое смещение всех планов от начала КР, мм: X={-plan.OriginX:0.###}, Y={-plan.OriginY:0.###}.");
                string lisp = SaprLispWriter.ApplyPaths(plan.LispText, reportPath, markerPath);
                WriteTextFile(lispPath, lisp, Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback));
                log(string.Format("Сформирован скрипт: {0} полилиний, {1} точек на {2} этаж(ей)",
                    plan.PolylineCount, plan.PointCount, storeys.Count));

                string drawing = Path.Combine(workFolder, "plans.dwg");
                File.Copy(template, drawing);
                File.SetAttributes(drawing, FileAttributes.Normal);

                string scr = BuildScript(lispPath, markerPath);
                WriteTextFile(scriptPath, scr, Encoding.GetEncoding(1251));

                // ---------- 4. запуск ----------
                int timeoutMs = Math.Max(30, settings.TimeoutSeconds) * 1000;
                AccoreRunResult run = AccoreConsoleRunner.Run(
                    accore, drawing, scriptPath, markerPath, reportPath, timeoutMs, log);
                result.ConsoleLog = run.Log;

                if (!run.StartedOk)
                    throw new InvalidOperationException(run.StartError);

                if (!run.MarkerFound)
                {
                    string tail = run.ShortLog(1500);
                    throw new InvalidOperationException(
                        "AutoCAD (accoreconsole) не завершил построение" +
                        (run.TimedOut ? " за отведённое время" : "") + ".\n" +
                        "Журнал работы:\n" + Environment.NewLine + tail);
                }

                if (string.Equals(run.Marker, "ERROR", StringComparison.OrdinalIgnoreCase))
                {
                    string report = StripPrefix(run.Report, "ERROR|");
                    throw new InvalidOperationException("Ошибка при построении DWG:\n" + report);
                }

                if (string.Equals(run.Marker, "LOADERROR", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "AutoCAD не смог загрузить сгенерированный LISP-скрипт. Журнал:\n" + run.ShortLog(1500));

                if (run.Marker.StartsWith("SAVEERROR", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "Чертёж построен, но не сохранён:\n" + StripPrefix(run.Report, "SAVEERROR|") +
                        "\nСкорее всего файл открыт в AutoCAD. Закройте его и повторите.");

                if (!run.DwgSaved)
                    throw new InvalidOperationException(
                        "Файл-признак получен, но выходной DWG не обновился на диске:\n" + output);

                // ---------- 5. итог ----------
                ParseReport(run.Report, result);
                if (run.Marker != "OK" || !run.Report.StartsWith("OK|", StringComparison.Ordinal)
                    || result.Polylines != plan.PolylineCount + storeys.Count
                    || result.Points != plan.PointCount + storeys.Count)
                    throw new InvalidOperationException("Не все объекты созданы. Отчёт AutoCAD: " + run.Report);
                // Публикуем только проверенный чертёж. При ошибке исходный файл остаётся на месте.
                string pending = Path.Combine(outputDir, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(drawing, pending);
                    if (File.Exists(output)) File.Replace(pending, output, null);
                    else File.Move(pending, output);
                }
                finally { if (File.Exists(pending)) File.Delete(pending); }
                result.Success = true;
                result.OutputDwgPath = output;
                result.WorkFolder = workFolder;
                result.Storeys = storeys.Count;
                result.ElapsedMs = watch.ElapsedMilliseconds;

                result.Message = string.Format("Создано рамок: {0}, полилиний: {1}, точек свай: {2}.",
                    storeys.Count, plan.PolylineCount, plan.PointCount);
                log(result.Message);
                log("Выходной файл: " + output);
                if (settings.KeepWorkFiles)
                    log("Рабочие файлы: " + workFolder);

                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                result.ElapsedMs = watch.ElapsedMilliseconds;
                log("ОШИБКА: " + ex.Message);
                return result;
            }
        }

        /// <summary>
        /// Скрипт для accoreconsole: загрузка LISP с перехватом ошибки загрузки
        /// (иначе ядро AutoCAD зависнет в ожидании команды и мы получим только таймаут),
        /// затем три отдельные команды: построение, чистка слоёв STOREY, сохранение.
        /// Разделение на команды важно: удалённые через entdel объекты освобождают
        /// свой слой только к началу следующей команды, иначе слои STOREY не чистятся.
        /// </summary>
        private static string BuildScript(string lispPath, string markerPath)
        {
            string lisp = SaprLispWriter.Quote(SaprLispWriter.ToLispPath(lispPath));
            string marker = SaprLispWriter.Quote(SaprLispWriter.ToLispPath(markerPath));

            return string.Join(Environment.NewLine, new[]
            {
                "(setq *sapr-load* (vl-catch-all-apply 'load (list " + lisp + ")))",
                "(if (vl-catch-all-error-p *sapr-load*) (progn (princ (vl-catch-all-error-message *sapr-load*)) " +
                    "(setq f (open " + marker + " \"w\")) (write-line \"LOADERROR\" f) (close f)))",
                "(if (not (vl-catch-all-error-p *sapr-load*)) (sapr-run))",
                "(if (not (vl-catch-all-error-p *sapr-load*)) (sapr-purge-empty-storeys))",
                "(if (not (vl-catch-all-error-p *sapr-load*)) (sapr-finish))",
                "_.QUIT", "_Y", ""
            });
        }

        private static string CreateWorkFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "LiraSaprExport");
            string folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static void WriteTextFile(string path, string text, Encoding encoding)
        {
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            File.WriteAllText(path, text, encoding);
        }

        private static string StripPrefix(string text, string prefix)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return text.Substring(prefix.Length);
            return text;
        }

        private static void ParseReport(string report, SaprExportResult result)
        {
            if (string.IsNullOrEmpty(report)) return;
            string[] parts = report.Split('|');
            int value;
            if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                result.Polylines = value;
            if (parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                result.Points = value;
        }
    }
}
