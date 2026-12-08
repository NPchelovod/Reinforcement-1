//using System;
//using System.Windows.Interop;
//using Autodesk.Revit.Attributes;
//using Autodesk.Revit.DB;
//using Autodesk.Revit.UI;
//using LiraSapr.Core;
//using LiraSapr.UI;

//namespace LiraSapr.Commands
//{
//    /// <summary>
//    /// Кнопка Revit «Создать расчётный DWG».
//    /// Читает стены, перекрытия, проёмы и типовые этажи и собирает расчётный файл
//    /// SAPFIR из шаблона Шаблон_нодов.dwg (как «Подзолкова (Спец)_Дом.dwg»).
//    /// </summary>
//    [Transaction(TransactionMode.ReadOnly)]
//    [Regeneration(RegenerationOption.Manual)]
//    public class SaprCreateDwgCommand : IExternalCommand
//    {
//        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
//        {
//            try
//            {
//                if (commandData == null || commandData.Application == null) return Result.Cancelled;

//                UIDocument uidoc = commandData.Application.ActiveUIDocument;
//                if (uidoc == null)
//                {
//                    TaskDialog.Show("Расчётный DWG", "Откройте проект Revit и повторите команду.");
//                    return Result.Cancelled;
//                }

//                Document doc = uidoc.Document;
//                if (doc == null)
//                {
//                    TaskDialog.Show("Расчётный DWG", "Активный документ недоступен.");
//                    return Result.Cancelled;
//                }
//                if (doc.IsFamilyDocument)
//                {
//                    TaskDialog.Show("Расчётный DWG", "Команда работает только в проекте, а не в семействе.");
//                    return Result.Cancelled;
//                }

//                SaprSettings settings = SaprSettings.Load();

//                var window = new SaprExportWindow(doc, settings);
//                new WindowInteropHelper(window) { Owner = commandData.Application.MainWindowHandle };
//                window.ShowDialog();

//                return Result.Succeeded;
//            }
//            catch (Exception ex)
//            {
//                message = ex.ToString();
//                TaskDialog.Show("Расчётный DWG", "Ошибка команды:\n" + ex.Message);
//                return Result.Failed;
//            }
//        }
//    }
//}
