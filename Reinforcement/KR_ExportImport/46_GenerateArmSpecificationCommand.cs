using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    /// <summary>
    /// Команда «Спецификация арматуры и ВРС конструкции».
    /// <para>
    /// Открывает <see cref="ArmSpecificationWindow"/>: выбор марки конструкции,
    /// сбор арматуры из проекта, спецификация по 6 группам и ВРС — с разбором
    /// каркасов на внутреннюю арматуру (параметры «ЕС_m…») или без него.
    /// </para>
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class GenerateArmSpecificationCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData,
            ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);

                Document doc = null;
                if (commandData != null && commandData.Application != null
                    && commandData.Application.ActiveUIDocument != null)
                {
                    doc = commandData.Application.ActiveUIDocument.Document;
                }
                if (doc == null) doc = RevitAPI.Document;

                if (doc == null)
                {
                    message = "Нет открытого документа Revit.";
                    TaskDialog.Show("Спецификация арматуры", message);
                    return Result.Failed;
                }

                var window = new ArmSpecificationWindow();
                window.ShowDialog();

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                TaskDialog.Show("Спецификация арматуры",
                    "Не удалось построить спецификацию:\n" + ex.Message);
                return Result.Failed;
            }
        }
    }
}
