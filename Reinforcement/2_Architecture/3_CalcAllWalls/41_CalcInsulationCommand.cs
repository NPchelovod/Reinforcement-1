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
                if(wall.ECDoorOrWindows.Count == 0) continue;

               

                foreach (var doorOrWind in wall.ECDoorOrWindows)
                {
                    doorOrWind.ECLineElements.Clear();

                    //определяем сначала тип наружного утепления
                    //работает если только дверь вырезает несколько стен - нашу и утеплиетль
                    var wallsOtherNames = doorOrWind.ECWalls.Where(x => x != wall).Select(x => x.EWallTypes).ToHashSet();

                    if(wallsOtherNames.Count == 0)
                    {
                        //попробуем зависимые стены??? крайне не надежно
                        wallsOtherNames = wall.RelationsWalls.Select(x => x.EWallTypes).ToHashSet();
                    }

                    EWallTypes eWallTypeUtep = EWallTypes.None;
                    if(wallsOtherNames.Contains(EWallTypes.AR_VentFasad))
                    {
                        eWallTypeUtep=  EWallTypes.AR_VentFasad;
                    }
                    else if(wallsOtherNames.Contains(EWallTypes.AR_Uteplitel))
                    {
                        eWallTypeUtep = EWallTypes.AR_Uteplitel;
                    }

                    //признак что балкон или лоджия для работы 
    
                    var typeRooms=doorOrWind.ECRooms.Select(x => x.ETypeRoom).ToHashSet();
                    bool balconOrLogii = typeRooms.Contains(ETypeRoom.Balcon)|| typeRooms.Contains(ETypeRoom.Logii);

                    //определяем длину отлива и тд
                    switch (doorOrWind.TypeInsidersWalls)
                    {
                        case ETypeInsidersWalls.Door:
                            CalcLineDoor(doorOrWind, wall, eWallTypeUtep, balconOrLogii);
                            break;
                        case ETypeInsidersWalls.Window:
                            CalcLineWindow(doorOrWind, wall, eWallTypeUtep, balconOrLogii);
                            break;
                        case ETypeInsidersWalls.Vitrage:
                            CalcLineVitrage(doorOrWind, wall, eWallTypeUtep, balconOrLogii);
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
        private static void CalcLineDoor(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall, EWallTypes eWallTypesUtep, bool balconOrLogii)
        {
            var tw=eCWall.EWallTypes;


        }
        private static void CalcLineWindow(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall, EWallTypes eWallTypesUtep, bool balconOrLogii)
        {
            var tw = eCWall.EWallTypes;
            var otherWallBorder = eCDoorOrWindow.ECWallsNearly.Select(x=>x.EWallTypes).ToHashSet();
            bool borderKR = otherWallBorder.Contains(EWallTypes.KR_Reinforcement);
            bool borderAR = otherWallBorder.Contains(EWallTypes.AR_Brick);
            //боковые откосы
            double lengthLine1=0; double lengthLine2=0;
            double lengthLine3=0;
            if (eCWall.EWallTypes== EWallTypes.AR_Brick || eCWall.EWallTypes == EWallTypes.AR_Aerocrete)
            {
                if (borderKR)
                {
                    lengthLine1 = eCDoorOrWindow.HeightM;
                    lengthLine3 = eCDoorOrWindow.HeightM;
                }
                else
                {
                    lengthLine1 = eCDoorOrWindow.HeightM * 2;
                }
                //нижний откос
                lengthLine1 += eCDoorOrWindow.LengthM;
                //верхний откос с перемычкой
                lengthLine2 = eCDoorOrWindow.LengthM;
            }
            else if(eCWall.EWallTypes== EWallTypes.KR_Reinforcement)
            {
                //боковые и нижние откосы в монолите
                lengthLine3 = eCDoorOrWindow.HeightM*2+ eCDoorOrWindow.LengthM;
            }


            if(lengthLine1>0)
            {
                eCDoorOrWindow.ECLineElements.Add(
                new ECLineElement(ELineElement.Line1, eCDoorOrWindow, lengthLine1));
                
            }
            //аналогично для остальных
        }
        private static void CalcLineVitrage(ECDoorOrWindow eCDoorOrWindow, ECWall eCWall, EWallTypes eWallTypesUtep, bool balconOrLogii)
        {
            var tw = eCWall.EWallTypes;

        }

        
       


    }
    /// <summary>
    /// Типы линейных элементов для учёта откосов, примыканий и низа витражей.
    /// 
    /// Базовые элементы (применяются всегда):
    /// Line1 — боковые и нижние откосы в кирпиче/газобетоне.
    ///         В жилых помещениях: окна и балконные двери (у балконных дверей учитываются только боковые откосы).
    ///         В местах общего пользования: окна и витражные двери лестнично-лифтового узла.
    ///         В нежилых помещениях: витражные окна и витражные двери.
    /// Line2 — верхний откос с перемычкой.
    ///         В жилых помещениях применяется только к окнам.
    ///         Перемычки балконных блоков учитываются отдельно (см. Line4).
    /// Line3 — боковые и нижние откосы в монолитных стенах.
    /// Line4 — нижний откос балконного блока (только для жилых помещений).
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line5 — примыкание балконной плиты к кирпичной/газобетонной стене.
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line6 — примыкание балконной плиты к монолитной стене.
    ///         Тип фасада (НВФ или штукатурный) зависит от конкретного объекта.
    /// Line7 — низ витражей и витражных дверей на 1-м этаже.
    /// 
    /// Дополнительные элементы (применяются только при штукатурном фасаде на балконах):
    /// Line8 — боковые и нижние откосы в кирпиче/газобетоне для балконных окон и дверей.
    ///         Нижние откосы учитываются только у окон.
    ///         Если окно на балконе не в пол — нижний откос учитывается.
    ///         Если окно в пол — нижний откос не учитывается.
    /// Line9 — боковые и нижние откосы в монолитных стенах (на балконах).
    /// </summary>
    public enum ELineElement
    {
        None = 0,
        Line1=1,
        Line2=2,
        Line3=3,
        Line4=4,
        Line5=5,
        Line6=6,
        Line7=7,
        Line8=8,
        Line9=9,
        Line10=10,
        Line11=11,
        Line12=12,
    }

}