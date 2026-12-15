using System;
using System.Collections.Generic;
using System.Configuration.Assemblies;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    internal class PodlogkaExport : IExternalCommand
    {
        //var createButton = new PushButtonData(
        //            "SaprCreateDwg",
        //            "Расчётный DWG\nдля SAPFIR",
        //            assemblyPath,
        //            typeof(SaprCreateDwgCommand).FullName);
        //createButton.ToolTip = "Читает стены, перекрытия, проёмы и типовые этажи и создаёт расчётный файл SAPFIR " +
        //                               "из шаблона Шаблон_нодов.dwg.";
        //        createButton.LongDescription =
        //            "Стены Revit раскладываются по слоям SAPR walls / bearing / EXT / fasad ext, окна и двери — " +
        //            "на SAPR window / door, отверстия — на SAPR oTBePCTu9I, перекрытия — на SAPR kontur nJIuTbI. " +
        //            "Каждый типовой этаж оформляется рамкой STOREY(N-'…' L-…) с точкой вставки BASE POINT.";

        //        var testButton = new PushButtonData(
        //            "SaprSelfTest",
        //            "Проверка\nшаблона",
        //            assemblyPath,
        //            typeof(SaprSelfTestCommand).FullName);
        //testButton.ToolTip = "Строит тестовый DWG на демонстрационной модели. Проверяет шаблон и ядро AutoCAD.";

        //        panel.AddItem(createButton);
         public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                UIDocument uidoc = RevitAPI.UiDocument;
                if (uidoc == null) throw new InvalidOperationException("Нет активного документа Revit.");
                Document doc = uidoc.Document;
                //получение стен с вида для их экспорта
                List<ECWall> wallsOnView = CalcWalls.GetWallsOnActiveView(doc);

            }

            catch (Exception error)
            {
                message = "Расчёт охлаждаемой длины стен не выполнен: " + error.Message;
                return Result.Failed;
            }
            return Result.Succeeded;
        }
    
}
}
