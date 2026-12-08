using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using LiraSapr.Core;

namespace LiraSapr.Commands
{
    /// <summary>
    /// Технологическая проверка: строит DWG на синтетической модели (без документа Revit).
    /// Нужна, чтобы отдельно проверить связку «шаблон -> accoreconsole -> DWG»
    /// (например, когда в проекте ещё нет нужных стен).
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    [Regeneration(RegenerationOption.Manual)]
    public class SaprSelfTestCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                SaprSettings settings = SaprSettings.Load();

                string folder = Path.Combine(Path.GetTempPath(), "LiraSaprExport", "selftest");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                settings.OutputDwgPath = Path.Combine(folder, "Проверка_расчётный.dwg");

                var log = new StringBuilder();
                Action<string> logger = delegate(string text) { log.AppendLine(text); };

                SaprModel model = SaprDemoModel.Create();
                List<SaprStorey> storeys = SaprStoreyBuilder.Build(model, settings, logger);
                SaprExportResult result = SaprExporter.Export(model, storeys, settings, logger);

                string report = log.ToString();
                string full = report + Environment.NewLine + "----------------------------------------" + Environment.NewLine
                              + (result.Success ? "РЕЗУЛЬТАТ: " + result.Message : "РЕЗУЛЬТАТ: ОШИБКА — " + result.Message);

                var dialog = new TaskDialog("Проверка шаблона и ядра AutoCAD");
                dialog.MainInstruction = result.Success ? "Проверка пройдена" : "Проверка не пройдена";
                dialog.MainContent = result.Success
                    ? "Создан файл:\n" + result.OutputDwgPath
                    : "Смотрите журнал ниже. Чаще всего причина — путь к accoreconsole.exe или открытый выходной DWG.";
                dialog.ExpandedContent = full.Length > 8000 ? full.Substring(full.Length - 8000) : full;
                dialog.Show();

                return result.Success ? Result.Succeeded : Result.Failed;
            }
            catch (Exception ex)
            {
                message = ex.ToString();
                TaskDialog.Show("Проверка шаблона", "Ошибка:\n" + ex.Message);
                return Result.Failed;
            }
        }
    }
}
