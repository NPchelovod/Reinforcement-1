using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitApprovalAudit
{
    /// <summary>
    /// Команда «Выгрузить статистику кубиков»: пишет срез всех кубиков в журнал
    /// (EXPORT + SNAPSHOT по каждому кубику), сбрасывает локальный TSV на диск
    /// и сразу публикует его в общую папку — не дожидаясь закрытия документа или Revit.
    /// <para>
    /// Кнопку на ленту добавляет ваше IExternalApplication:
    /// <c>PushButtonData("ExportApprovalAudit", "Выгрузить статистику", assemblyPath,
    /// "RevitApprovalAudit.ExportApprovalAuditCommand")</c>.
    /// </para>
    /// </summary>
    [Transaction(TransactionMode.ReadOnly)]
    public class ExportApprovalAuditCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            ApprovalAudit audit = ApprovalAudit.Current;
            if (audit == null)
            {
                message = "Мониторинг кубиков не запущен (ApprovalAudit не создан в приложении).";
                TaskDialog.Show("Аудит кубиков", message);
                return Result.Failed;
            }

            try
            {
                Document document = commandData != null
                                    && commandData.Application != null
                                    && commandData.Application.ActiveUIDocument != null
                    ? commandData.Application.ActiveUIDocument.Document
                    : null;

                string info = audit.ExportSnapshot(commandData == null ? null : commandData.Application, document);
                TaskDialog.Show("Аудит кубиков", info);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("Аудит кубиков",
                    "Не удалось выгрузить статистику:\n" + ex.Message);
                return Result.Failed;
            }
        }
    }
}
