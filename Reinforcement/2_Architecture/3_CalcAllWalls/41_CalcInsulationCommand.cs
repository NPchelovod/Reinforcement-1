using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class CalcInsulationCommand : IExternalCommand
    {
        private const double MinWidthM = 0.1;

        public static readonly HashSet<EWallTypes> NotOuterWalls = new HashSet<EWallTypes>
        {
            EWallTypes.AR_Vitrage, EWallTypes.AR_VentFasad, EWallTypes.AR_Uteplitel
        };

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                UIDocument uidoc = RevitAPI.UiDocument;
                if (uidoc == null) throw new InvalidOperationException("Нет активного документа Revit.");
                var notes = new List<string>();
                List<ECWall> walls = ExecuteLogic(uidoc.Document, notes, null);
                List<ElementId> ids = walls.Where(w => w != null && w.ElementId != null)
                    .Select(w => w.ElementId).ToList();
                if (ids.Count > 0)
                {
                    uidoc.Selection.SetElementIds(ids);
                    uidoc.ShowElements(ids);
                }
                if (notes.Count > 0)
                    TaskDialog.Show("Расчёт охлаждаемой длины", string.Join(Environment.NewLine, notes.Distinct()));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                message = "Расчёт охлаждаемой длины стен не выполнен: " + error.Message;
                return Result.Failed;
            }
        }

        public static List<ECWall> ExecuteLogic(Document doc)
        {
            return ExecuteLogic(doc, new List<string>(), null);
        }

        public static List<ECWall> ExecuteLogic(Document doc, List<string> diagnostics, string outputPath)
        {
            if (doc == null) throw new ArgumentNullException("doc");
            // The architects hide conflicting walls on this view. Ignore any old selection.
            List<ECWall> wallsOnView = CalcWalls.GetWallsOnActiveView(doc);
            if (wallsOnView == null || wallsOnView.Count == 0)
                throw new InvalidOperationException("На активном виде нет видимых стен.");

            List<ECWall> walls = wallsOnView.Where(w => w != null && w.ECLevel != null &&
                w.ECInsulation != null && !w.ECInsulation.InWallFromNAmeMaterial &&
                !NotOuterWalls.Contains(w.EWallTypes) && w.WidthM > MinWidthM).ToList();
            if (walls.Count == 0)
                throw new InvalidOperationException("На активном виде нет стен после фильтрации типов.");

            IntersectWalls.CalcIntersects(doc, walls);
            var groups = walls.GroupBy(w => w.ECLevel.Id).OrderBy(g => g.First().ECLevel.LevelElevation);
            var answerWalls = new List<List<IExportStringDoubleData>>();
            var answerInsulation = new List<List<IExportStringDoubleData>>();
            var allWalls = new List<ECWall>();

            foreach (var group in groups)
            {
                List<ECWall> ordered = ECWallPerimeterChainBuilder.FillLengthInsideM(group.ToList(), doc, diagnostics);
                if (ordered.Count == 0) continue;
                //рассчитываем другие свойства
                CalcOtherProp(ordered);

                allWalls.AddRange(ordered);
                answerWalls.Add(ordered.Cast<IExportStringDoubleData>().ToList());
                answerInsulation.Add(ordered.Select(w => w.ECInsulation)
                    .Cast<IExportStringDoubleData>().ToList());

                
            }

            if (allWalls.Count == 0)
                throw new InvalidOperationException("На подготовленном виде не найдены участки стен с охлаждаемой длиной.");

            ExcelGroupExporter.Exporter(new List<ExportElementOnSheetExcell>
            {
                new ExportElementOnSheetExcell
                {
                    SheetName = "Стены", exportStringDoubleDatas = answerWalls
                },
                new ExportElementOnSheetExcell
                {
                    SheetName = "ТеплоИзол", exportStringDoubleDatas = answerInsulation
                }
            }, "ТеплоизолСтен", outputPath);
            return allWalls;
        }

        /// <summary>
        /// расчет отливов и тд
        /// </summary>
        /// <param name="eCWalls"></param>
        private static void CalcOtherProp(List<ECWall> eCWalls)
        {
            foreach (var wall in eCWalls)
            {
                foreach(var doorOrWind in wall.ECDoorOrWindows)
                {
                    doorOrWind.ECLineElements.Clear();
                    //определяем длину отлива и тд
                    switch (doorOrWind.TypeInsidersWalls)
                    {
                        case ETypeInsidersWalls.Door:
                            CalcLineDoor(doorOrWind, wall);
                            break;
                        case ETypeInsidersWalls.Window:
                            CalcLineWindow(doorOrWind, wall);
                            break;
                        case ETypeInsidersWalls.Vitrage:
                            CalcLineVitrage(doorOrWind, wall);
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// заполняем по типам линейного элемента
        /// </summary>
        /// <param name="eCDoorOrWindow"></param>
        /// <param name="eCWall"></param>
        private static void CalcLineDoor(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall)
        {
            var tw=eCWall.EWallTypes;
        }
        private static void CalcLineWindow(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall)
        {
            var tw = eCWall.EWallTypes;
        }
        private static void CalcLineVitrage(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall)
        {
            var tw = eCWall.EWallTypes;

        }
    }
    /// <summary>
    /// Типы линейных элементов для учёта откосов, примыканий и низа витражей.
    /// 
    /// Line1 — боковые и нижние откосы в кирпиче/газобетоне. Включает окна и балконные двери (только боковые откосы) в жилых помещениях, а также окна, витражные двери в лестнично‑лифтовом узле и витражные окна/двери в нежилых помещениях.
    /// Line2 — верхний откос с перемычкой. В жилых помещениях применяется только для окон; балконные перемычки учитываются отдельно.
    /// Line3 — боковые и нижние откосы в монолите.
    /// Line4 — нижний откос балконного блока (только для жилых помещений). Применяется для стен с НВФ либо со штукатурным фасадом — в зависимости от объекта.
    /// Line5 — примыкание балконной плиты к кирпичной/газобетонной стене. Тип фасада (НВФ или штукатурный) зависит от объекта.
    /// Line6 — примыкание балконной плиты к монолитной стене. Тип фасада (НВФ или штукатурный) зависит от объекта.
    /// Line7 — низ витражей и витражных дверей на 1‑м этаже.
    /// 
    /// Элементы Line8 и Line9 применяются только при наличии штукатурного фасада на балконах:
    /// Line8 — боковые и нижние откосы в кирпиче/газобетоне для балконных окон и дверей. Нижние откосы учитываются только у окон, если они не «в пол». Если окно «в пол», нижний откос в этот элемент не включается.
    /// Line9 — боковые и нижние откосы в монолите на балконах (при штукатурном фасаде).
    /// </summary>
    public enum ELineElement
    {
        None = 0,
        Line1,
        Line2,
        Line3,
        Line4,
        Line5,
        Line6,
        Line7,
        Line8,
        Line9,
        Line10,
        Line11,
        Line12,
    }

}