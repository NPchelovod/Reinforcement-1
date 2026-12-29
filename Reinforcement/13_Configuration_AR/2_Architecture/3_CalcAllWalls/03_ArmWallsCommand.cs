using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Reinforcement.Aspirant;
using Spire.Xls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Reinforcement
{
    


    [Transaction(TransactionMode.Manual)]
    public class ArmWalls : IExternalCommand
    {
        public Result Execute(
           ExternalCommandData commandData,
           ref string message,
           ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = RevitAPI.UiDocument;
            if (uidoc == null) return Result.Succeeded;
            Document doc = uidoc.Document;
            //сбор всех стен
            var eCWalls = ReadAndGet(doc);


            //затем мои методы подсчета, мой алгоритм
            return Result.Succeeded;
        }

        public static List<ECWall> ReadAndGet(Document doc) => ReadAndGet(doc, true);

        internal static List<ECWall> ReadAndGet(Document doc, bool excel, WallAnalysis trace = null)
        {
            var eCWalls = CalcWalls.GetWalls(doc, true, trace);
            if (eCWalls == null) throw new InvalidOperationException("Не найдены стены для расчёта.");

            //обрезаем наши стены тут стены КР есть
            eCWalls = GetArmCalcWalls(eCWalls);

            //находим пересечения с ними - все стены друг с другом
            trace?.ArmSettings(eCWalls, EWallTypesForCalc, ArmEWallTypes);
            IntersectWalls.CalcIntersects(doc, eCWalls, trace);
            //затем инициируем начальные данные или сразу рассчитываем??
            //но тут можно записывать начальные данные

            //рассчитываем
            CalculateArm(eCWalls, trace);
            if (ArmElementConstants.FillParametersInProject)
            {
                using (Transaction transaction = new Transaction(doc, "Расчёт армирования архитектурных стен"))
                {
                    transaction.Start();

                    try
                    {
                        //устанавливаем
                        SetArmForWallInRevit(doc, eCWalls);
                        var status = transaction.Commit();
                        if (trace != null) trace.ParameterWrite = status.ToString();
                    }
                    catch (Exception ex)
                    {
                        transaction.RollBack();
                        if (trace != null) trace.ParameterWrite = "Rollback: " + ex.Message;
                        //message = ex.ToString(); // если это IExternalCommand — верните Result.Failed с этим message
                        //return Result.Failed;
                    }
                }
            }

            eCWalls = GetArmExportWalls(eCWalls).Where(w => w.Curve != null && w.ECLevel != null).ToList();
            if (excel)
            {
                if (eCWalls.Count == 0) MessageBox.Show("Нет стен для экспорта.");
                else ExcelGroupExporter.Exporter(BuildExcelSheets(eCWalls), "Армирование стен");
            }
            //возврат стен не КР!
            return eCWalls;
        }

        internal static List<ExportElementOnSheetExcell> BuildExcelSheets(List<ECWall> eCWalls)
        {
            var answerArm = new List<List<IExportStringDoubleData>>();
            var answerWalls = new List<List<IExportStringDoubleData>>();

            var groupsLevel = eCWalls
                .GroupBy(x => x.ECLevel.LevelElevation)
                .OrderBy(g => g.Key)
                .ToList();

            foreach (var levelGroup in groupsLevel)
            {


                //группируем по типу стены
                

                foreach (var typeGroup in levelGroup.GroupBy(x => x.EWallTypes).OrderBy(g => g.Key))
                {

                    //группируем по толщине стены
                    foreach (var widthGroup in typeGroup.GroupBy(x => x.ECArmWallElement.WidthDo200).OrderBy(g => g.Key))
                    {
                        var walls = widthGroup
                        .OrderBy(x => x.WallType?.EWallTypes ?? 0)
                        .ThenByDescending(x => x.WidthM)
                        .ThenByDescending(x => x.ECOutsideWall.OutWallFromNAmeMaterial)
                        .ThenByDescending(x => x.WallType.Name ?? string.Empty)
                        .ThenByDescending(x => x.RelationsWallsKR.Count)
                        .ThenByDescending(x => x.RelationsWalls.Count)
                        .ThenByDescending(x => x.ECDoorOrWindows.Count)
                        .ThenByDescending(x => x.AreaNetM2)
                        .ThenBy(x => x.Id)
                        .ToList();
                        //сразу несколько данных по выгрузу
                        var LevelAndTypeArm = new List<IExportStringDoubleData>();
                        var LevelAndTypeWalls = new List<IExportStringDoubleData>();
                        foreach (var wall in walls)
                        {
                            LevelAndTypeArm.Add(new WallReportRow(wall.ECArmWallElement));
                            LevelAndTypeWalls.Add(new WallReportRow(wall));
                        }
                        if (LevelAndTypeArm.Count > 0)
                        {
                            answerArm.Add(LevelAndTypeArm);
                            answerWalls.Add(LevelAndTypeWalls);
                        }
                    }
                }
            }
            var sheetWalls = new ExportElementOnSheetExcell
            {
                SheetName = "Стены",
                exportStringDoubleDatas = answerWalls
            };
            var sheetArm = new ExportElementOnSheetExcell
            {
                SheetName = "СтеныАрмирование",
                exportStringDoubleDatas = answerArm
            };

            return new List<ExportElementOnSheetExcell> { sheetWalls, sheetArm };
        }


        /// <summary>
        /// Получение только тех стен которые будут участвовать в наших расчетах
        /// </summary>
        /// <param name="doc"></param>
        /// <param name="eCWalls"></param>
        /// <returns></returns>
        private static List<ECWall> GetArmCalcWalls( List<ECWall> eCWalls)
        {
            return eCWalls.Where(x => EWallTypesForCalc.Contains(x.EWallTypes)).ToList();
        }
        /// <summary>
        /// Стены АР которые мы армируем
        /// </summary>
        /// <param name="eCWalls"></param>
        /// <returns></returns>
        private static List<ECWall> GetArmExportWalls(List<ECWall> eCWalls)
        {
            return eCWalls.Where(x => ArmEWallTypes.Contains(x.EWallTypes)).ToList();
        }

        private static HashSet<EWallTypes> EWallTypesForCalc = new HashSet<EWallTypes>() { EWallTypes.KR_Reinforcement, EWallTypes.AR_Brick, EWallTypes.AR_Aerocrete };

        public static HashSet<EWallTypes> ArmEWallTypes = new HashSet<EWallTypes>() { EWallTypes.AR_Brick, EWallTypes.AR_Aerocrete };


        private static void CalculateArm(List<ECWall> eCWalls, WallAnalysis trace)
        {
            foreach (var wall in eCWalls)
            {
                var type = wall.EWallTypes;
                if (!ArmEWallTypes.Contains(type)) { continue; }
                CalcOneArm(wall, trace);
            }
        }

        private static void CalcOneArm(ECWall wall, WallAnalysis trace)
        {
            var el = wall.ECArmWallElement;
            el.ECWall = wall;
            el.InitialValueSet();
            var step = trace?.BeginMasonry(wall);
            el.CalculateArm(step);
            step?.Finish(el);
        }

        private static void SetArmForWallInRevit(Document doc, List<ECWall> eCWalls)
        {
            foreach (var wall in eCWalls)
            {
                var type = wall.EWallTypes;
                if (!ArmEWallTypes.Contains(type)) { continue; }
                SetOneWallInRevit(wall, type);
            }
        }
        private static void SetOneWallInRevit(ECWall wall, EWallTypes eWallTypes)
        {
            ArmElementConstants.SetParametersInWallElement(eWallTypes, wall.ECArmWallElement, wall.Element);
        }

    }
}
