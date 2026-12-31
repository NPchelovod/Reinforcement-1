using Autodesk.Revit.Attributes;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using form = System.Windows.Forms;
using System.Windows.Documents;
using System.Windows.Markup.Localizer;


namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]

    public class DecorWallReinfViewSection : IExternalCommand
    {
        //Family name of brake line
        public static string FamNameBrakeLine { get; } = "Линейный обрыв";

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            return Run(RevitAPI.Document, "Дж", ref message);
        }

        internal static Result Run(Document doc, string prefix, ref string message)
        {
            View activeView = doc?.ActiveView;
            

            //check if activeView is section view
            if (activeView?.ViewType != ViewType.Section)
            {
                TaskDialog.Show("Оформление разреза", "Откройте разрез стен.");
                return Result.Cancelled;
            }

            try
            {
                var cropRegion = activeView.GetCropRegionShapeManager();
                if (activeView.CropBox == null || cropRegion.Split)
                {
                    TaskDialog.Show("Оформление разреза", "Для команды нужен разрез с неразделённой областью обрезки.");
                    return Result.Cancelled;
                }

                var options = new Options { ComputeReferences = true, View = activeView };
                //create list to collect grids after cropBox change
                List<Grid> gridList = new FilteredElementCollector(doc, activeView.Id)
                            .OfClass(typeof(Grid))
                            .ToElements()
                            .Cast<Grid>()
                            .Where(grid => FindVerticalGridLine(grid, options) != null)
                            .ToList(); //get all grids on activeView here because of changing cropbox
                if (gridList.Count <= 1)
                {
                    TaskDialog.Show("Оформление разреза", "На виде нужны как минимум две прямые вертикальные оси.");
                    return Result.Cancelled;
                }
                //get family symbol of brake line
                FamilySymbol breakLine = new FilteredElementCollector(doc)
                    .OfClass(typeof(FamilySymbol))
                    .WhereElementIsElementType()
                    .Cast<FamilySymbol>()
                    .Where(symbol => symbol.Family.FamilyPlacementType == FamilyPlacementType.CurveBasedDetail &&
                        (symbol.Name == FamNameBrakeLine || symbol.FamilyName == FamNameBrakeLine))
                    .OrderByDescending(symbol => symbol.Name == FamNameBrakeLine)
                    .ThenBy(symbol => symbol.Name)
                    .FirstOrDefault();
                if (breakLine == null)
                {
                    TaskDialog.Show("Оформление разреза", $"Загрузите линейное семейство элемента узла «{FamNameBrakeLine}».");
                    return Result.Cancelled;
                }

                //get all floors on activeView
                List<Floor> floorList =  new FilteredElementCollector(doc, activeView.Id)
                    .OfClass(typeof(Floor))
                    .ToElements()
                    .Cast<Floor>()
                    .Where(floor => floor.get_BoundingBox(activeView) != null)
                    .ToList();
                if (floorList.Count == 0)
                {
                    form.MessageBox.Show("На виде должна быть плита перекрытия выше выбранных стен Стм");
                    return Result.Failed;
                }

                //get all walls on activeView           
                //List<Wall> wallList =  new FilteredElementCollector(doc, activeView.Id)
                //     .OfClass(typeof(Wall))
                //     .ToElements()
                //     .Cast<Wall>()
                //     .Where(x => x.LookupParameter("• Тип элемента").AsString() == "Стм" || x.LookupParameter("• Тип элемента").AsString() == "Дж")
                //     .ToList();

                List<Wall> wallList = new FilteredElementCollector(doc, activeView.Id)
                    .OfClass(typeof(Wall))
                    .ToElements()
                    .Cast<Wall>()
                
                    .ToList();  //get all walls on activeView


                string DG = prefix;
                string Stm = "Стм";

                var possibleMarks = new List<string>()
                {
                    DG,Stm
                };

                wallList = wallList
                .Where(x =>
                {
                    Parameter param = x.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                    if (param == null) return false;

                    string paramValue = param.AsString();
                    if (paramValue == null || !(x.Location is LocationCurve) || x.get_BoundingBox(activeView) == null)
                        return false;
                    foreach (var mark in possibleMarks)
                    {
                        if(paramValue.TrimStart().StartsWith(mark, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    return false;
                })
                .ToList();  //get all walls on activeView





                /*
                if (wallList.Count == 0)
                {
                    MessageBox.Show("Не найдено ни одной стены!");
                    return Result.Failed;
                }
                */
                //if (!wallList.Any(x => x.LookupParameter("• Тип элемента").AsString() == "Стм"))
                //{
                //    form.MessageBox.Show("Не найдено ни одной стены Стм!");
                //    return Result.Failed;
                //}

                if(wallList.Count==0)
                {
                    form.MessageBox.Show($"На разрезе не найдены стены с началом марки Стм или {prefix}.");
                    return Result.Failed;
                }


                //Get active view transform
                Transform viewTransform = activeView.CropBox.Transform;

                //get min and max points of walls in active view
                #region min and max points X (left/right) and Y (up/down) is coordinates of view, Z is global coordinate
                double minPtXWall = wallList
                    .Select(w =>
                    {
                        var locationCurve = w.Location as LocationCurve;
                        var pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).X;
                        var pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).X;
                        return Math.Min(pt0, pt1);
                    })
                    .OrderBy(w => w)
                    .First();

                double minPtYWall = wallList
                    .Select(w =>
                    {
                        var wallOffset = w.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET).AsDouble();
                        var locationCurve = w.Location as LocationCurve;
                        var pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).Y;
                        var pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).Y;
                        return Math.Min(pt0 + wallOffset, pt1 + wallOffset);
                    })
                    .OrderBy(w => w)
                    .First();

                double maxPtXWall = wallList
                    .Select(w =>
                    {
                        var locationCurve = w.Location as LocationCurve;
                        var pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).X;
                        var pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).X;
                        return Math.Max(pt0, pt1);
                    })
                    .OrderByDescending(w => w)
                    .First();

                double maxPtYWall = wallList
                    .Select(w =>
                    {
                        var wallOffset = w.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET).AsDouble();
                        var locationCurve = w.Location as LocationCurve;
                        var pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).Y;
                        var pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).Y;
                        return Math.Max(pt0 + wallOffset, pt1 + wallOffset);
                    })
                    .OrderByDescending(w => w)
                    .First();

                double minPtZWall = wallList
                    .Select(w => w.get_BoundingBox(activeView).Min.Z)
                    .OrderBy(w => w)
                    .First();

                double maxPtZWall = wallList
                    .Select(w => w.get_BoundingBox(activeView).Max.Z)
                    .OrderBy(w => w)
                    .First();

                //get min and max points of floors in active view
                double minPtXFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Min.X)
                    .OrderBy(w => w)
                    .First(),
                       minPtYFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Min.Y)
                    .OrderBy(w => w)
                    .First(),
                       minPtZFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Min.Z)
                    .OrderBy(w => w)
                    .First(),

                       maxPtXFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Max.X)
                    .OrderByDescending(w => w)
                    .First(),
                       maxPtYFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Max.Y)
                    .OrderByDescending(w => w)
                    .First(),
                       maxPtZFloor = floorList
                    .Select(w => w.get_BoundingBox(activeView).Max.Z)
                    .OrderByDescending(w => w)
                    .First();
                #endregion

                //Create dictionary with X coord to create vertical breake lines
                Dictionary<int, double> xCoordinatesVerticalBreakeLineLast = new Dictionary<int, double>();
                Dictionary<int, double> xCoordinatesVerticalBreakeLinePrelast = new Dictionary<int, double>();

                //Get viescale
                var viewScale = activeView.Scale;

                using (TransactionGroup tg = new TransactionGroup(doc, "Оформление вида стен подвала"))
                {
                    tg.Start();
                    using (Transaction t1 = new Transaction(doc, "Изменение обрезки вида стен"))
                    {
                        t1.Start();
                        CurveLoop cropBoxBounds = new CurveLoop();

                        Dictionary<Wall,XYZ> wallTransform = new Dictionary<Wall, XYZ>();

                        //Transfrom Wall coordinates to View
                        foreach (Wall wall in wallList)
                        {
                            XYZ max = wall.get_BoundingBox(activeView).Max;
                            XYZ min = wall.get_BoundingBox(activeView).Min;
                            XYZ centr = (max + min) / 2;
                            wallTransform.Add(wall, viewTransform.Inverse.OfPoint(centr));
                        }

                        //Get wall from left to right
                        List<Wall> wallsFromRightToLeft = wallTransform.OrderByDescending(x => x.Value.X).Select(x => x.Key).ToList();

                        //Get "Стм" walls я не пон зачем жто

                        var wallsSTMFromRightToLeft = wallsFromRightToLeft;
                        //List<Wall> wallsSTMFromRightToLeft = wallsFromRightToLeft
                        //    .Where(w => w.LookupParameter("• Тип элемента").AsString().Contains("Стм"))
                        //    .ToList();

                        //Get X cropBox line
                        Line cropBoxLine = activeView
                                .GetCropRegionShapeManager()
                                .GetCropShape()
                                .SelectMany(loop => loop)
                                .OfType<Line>()
                                .Select(x => (Line)x.CreateTransformed(viewTransform.Inverse))
                                .FirstOrDefault(x => Math.Abs(Math.Abs(x.Direction.X) - 1) < 1e-8);
                        if (cropBoxLine == null)
                            throw new InvalidOperationException("В области обрезки нет горизонтальной границы.");
                        double cropBoxLength = cropBoxLine.Length;
                        XYZ startpoint = cropBoxLine.GetEndPoint(0);
                        XYZ endpoint = cropBoxLine.GetEndPoint(1);
                        var cropBoxLineMinPtX = startpoint.X < endpoint.X ? startpoint.X : endpoint.X;

                        int i = 0;
                        int n = 0;
                        while (i < wallsSTMFromRightToLeft.Count - 1)
                        {
                            //check min and max points for last and preLast walls, depends of coordinates by view (not Global)
                            LocationCurve locationCurve = wallsSTMFromRightToLeft[i].Location as LocationCurve;
                            var pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).X;
                            var pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).X;
                            double last = Math.Min(pt0, pt1);


                            /*
                            var min = viewTransform.Inverse.OfPoint(wallsSTMFromRightToLeft[i].get_BoundingBox(activeView).Min);
                            var max = viewTransform.Inverse.OfPoint(wallsSTMFromRightToLeft[i].get_BoundingBox(activeView).Max);
                            var last = Math.Min(min.X, max.X);
                                                        NOT WORKING BECAUSE OF ROTATION OF WALLS REALTIVELY TO PROJECT COORD

                            */
                            i++;

                            locationCurve = wallsSTMFromRightToLeft[i].Location as LocationCurve;
                            pt0 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(0)).X;
                            pt1 = viewTransform.Inverse.OfPoint(locationCurve.Curve.GetEndPoint(1)).X;
                            double preLast = Math.Max(pt0, pt1);


                            /*
                            min = viewTransform.Inverse.OfPoint(wallsSTMFromRightToLeft[i].get_BoundingBox(activeView).Min);
                            max = viewTransform.Inverse.OfPoint(wallsSTMFromRightToLeft[i].get_BoundingBox(activeView).Max);
                            var preLast = Math.Max(min.X, max.X);
                                                         NOT WORKING BECAUSE OF ROTATION OF WALLS REALTIVELY TO PROJECT COORD
                            */

                            var cropBoxOffset = RevitAPI.ToFoot(800);

                            if (last - preLast > RevitAPI.ToFoot(3000)) //length between two "Стм" more than 3000 mm
                            {
                                double left = (preLast - cropBoxLineMinPtX + cropBoxOffset) / cropBoxLength;
                                double right = (last - cropBoxLineMinPtX - cropBoxOffset) / cropBoxLength;
                                if (!cropRegion.CanBeSplit || left <= 0 || right >= 1 || left >= right)
                                    continue;

                                cropRegion.SplitRegionHorizontally(0, left, right);
                                cropBoxLength = (preLast - cropBoxLineMinPtX + cropBoxOffset);

                                xCoordinatesVerticalBreakeLineLast.Add(n, last - cropBoxOffset / 2);
                                xCoordinatesVerticalBreakeLinePrelast.Add(n++, preLast + cropBoxOffset / 2);
                            }

                        }
                        if (t1.Commit() != TransactionStatus.Committed)
                            return Result.Failed;
                    }
                    using (Transaction t2 = new Transaction(doc, "Изменение осей"))
                    {
                        t2.Start();
                        //Тут пишем основной код для изменения элементов модели
                        gridList = new FilteredElementCollector(doc, activeView.Id)
                        .OfClass(typeof(Grid))
                        .ToElements()
                        .Cast<Grid>()
                        .Where(grid => FindVerticalGridLine(grid, options) != null)
                        .ToList(); //get all grids on activeView here because of changing cropbox
                        if (gridList.Count < 2)
                            throw new InvalidOperationException("Внутри обрезки осталось меньше двух вертикальных осей.");
                        foreach (Grid grid in gridList)
                        {
                            //check grids if they are 3D set to 2D
                            if (grid.GetDatumExtentTypeInView(DatumEnds.End0, activeView) == DatumExtentType.Model)
                            {
                                grid.SetDatumExtentType(DatumEnds.End0, activeView, DatumExtentType.ViewSpecific);
                            }
                            if (grid.GetDatumExtentTypeInView(DatumEnds.End1, activeView) == DatumExtentType.Model)
                            {
                                grid.SetDatumExtentType(DatumEnds.End1, activeView, DatumExtentType.ViewSpecific);
                            }
                            IList<Curve> curveList = grid.GetCurvesInView(DatumExtentType.ViewSpecific, activeView);
                            Line curve = curveList.OfType<Line>().FirstOrDefault();
                            if (curve == null)
                                throw new InvalidOperationException($"На разрезе отсутствует прямая линия оси «{grid.Name}».");
                            XYZ directionView = activeView.ViewDirection;
                            double startXPtGrid = curve.GetEndPoint(0).X;
                            double startYPtGrid = curve.GetEndPoint(0).Y;
                            double endXPtGrid = curve.GetEndPoint(1).X;
                            double endYPtGrid = curve.GetEndPoint(1).Y;
                            var endpoint1Z = minPtZWall - RevitAPI.ToFoot(30*viewScale); //calcualte offset from minpt wall
                            var endpoint2Z = maxPtZWall + RevitAPI.ToFoot(10*viewScale); //calcualte offset from maxpt wall
                            bool startsAtBottom = curve.GetEndPoint(0).Z < curve.GetEndPoint(1).Z;
                            XYZ endpoint1 = new XYZ(startXPtGrid, startYPtGrid, startsAtBottom ? endpoint1Z : endpoint2Z);
                            XYZ endpoint2 = new XYZ(endXPtGrid, endYPtGrid, startsAtBottom ? endpoint2Z : endpoint1Z);
                            Line newGridCurve = Line.CreateBound(endpoint1, endpoint2);
                            grid.SetCurveInView(DatumExtentType.ViewSpecific, activeView, newGridCurve);
                        }
                        if (t2.Commit() != TransactionStatus.Committed)
                            return Result.Failed;
                    }
                    var dimensionFailures = new InvalidDimensionReferencesPreprocessor();
                    using (Transaction t3 = new Transaction(doc, "Создание размерных линий"))
                    {
                        t3.Start();
                        dimensionFailures.AttachTo(t3);
                        var referenceArray = new ReferenceArray();
                        var referenceArrayLeftRight = new ReferenceArray();
                        Options opt = new Options()
                        {
                            ComputeReferences = true,
                            View = activeView
                        };

                        //sort grids from left to right
                        List<Line> gridListFromLeftToRight = gridList.Select(grid => FindVerticalGridLine(grid, opt))
                            .Where(line => line != null)
                            .OrderBy(line => viewTransform.Inverse.OfPoint(line.GetEndPoint(0)).X)
                            .ToList();
                        if (gridListFromLeftToRight.Count < 2)
                            throw new InvalidOperationException("Не найдены ссылки для нанесения размеров между осями.");

                        //get reference from first and last grid
                        Line leftGrid = gridListFromLeftToRight.First();
                        Line rightGrid = gridListFromLeftToRight.Last();

                        XYZ offset5mm = new XYZ(0, 0, RevitAPI.ToFoot(5 * viewScale));
                        XYZ offset12mm = new XYZ(0, 0, RevitAPI.ToFoot(12 * viewScale));
                        XYZ point1 = leftGrid.GetEndPoint(0);
                        XYZ rightPoint = rightGrid.GetEndPoint(0);
                        double z = Math.Max(Math.Max(point1.Z, leftGrid.GetEndPoint(1).Z),
                            Math.Max(rightPoint.Z, rightGrid.GetEndPoint(1).Z));
                        point1 = new XYZ(point1.X, point1.Y, z);
                        XYZ point2 = new XYZ(rightPoint.X, rightPoint.Y, z);

                        referenceArrayLeftRight.Append(leftGrid.Reference); referenceArrayLeftRight.Append(rightGrid.Reference);

                        Line lineDim = Line.CreateBound(point1 + offset5mm, point2 + offset5mm);
                        dimensionFailures.Track(doc.Create.NewDimension(activeView, lineDim, referenceArrayLeftRight));

                        if (gridListFromLeftToRight.Count > 2)
                        {
                            foreach (Line gridLine in gridListFromLeftToRight)
                                referenceArray.Append(gridLine.Reference);
                            lineDim = Line.CreateBound(point1 + offset12mm, point2 + offset12mm);
                            dimensionFailures.Track(doc.Create.NewDimension(activeView, lineDim, referenceArray));
                        }
                        if (t3.Commit() != TransactionStatus.Committed)
                            return Result.Failed;
                    }
                    using (Transaction t4 = new Transaction(doc, "Создание линий разрыва"))
                    {
                        t4.Start();
                        if (!breakLine.IsActive)
                            breakLine.Activate();

                        //Create break lines if we split crop region
                        if (xCoordinatesVerticalBreakeLineLast.Count > 0 || xCoordinatesVerticalBreakeLinePrelast.Count > 0)
                        {
                            double x1, x2;
                            XYZ pt1, pt2, ptZ;
                            Line line;

                            foreach (var pair in xCoordinatesVerticalBreakeLineLast)
                            {
                                var ptX = pair.Value;
                                ptZ = new XYZ(0, 0, maxPtZFloor - viewTransform.Origin.Z + RevitAPI.ToFoot(6 * viewScale));
                                pt1 = viewTransform.OfPoint(new XYZ(ptX, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                                pt2 = viewTransform.OfPoint(new XYZ(ptX, 0, 0)) + ptZ;

                                Line verticalLine = Line.CreateBound(pt2, pt1);
                                doc.Create.NewFamilyInstance(verticalLine, breakLine, activeView);
                            }
                            foreach (var pair in xCoordinatesVerticalBreakeLinePrelast)
                            {
                                var ptX = pair.Value;
                                ptZ = new XYZ(0, 0, maxPtZFloor - viewTransform.Origin.Z + RevitAPI.ToFoot(6 * viewScale));
                                pt1 = viewTransform.OfPoint(new XYZ(ptX, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                                pt2 = viewTransform.OfPoint(new XYZ(ptX, 0, 0)) + ptZ;

                                Line verticalLine = Line.CreateBound(pt1, pt2);
                                doc.Create.NewFamilyInstance(verticalLine, breakLine, activeView);
                            }

                            //Create bottom horizontal brake line
                            for (int i = 0; i + 1 < xCoordinatesVerticalBreakeLineLast.Count; i++)
                            {
                                x1 = xCoordinatesVerticalBreakeLineLast[i + 1];
                                x2 = xCoordinatesVerticalBreakeLinePrelast[i];
                                pt1 = viewTransform.OfPoint(new XYZ(x1, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                                pt2 = viewTransform.OfPoint(new XYZ(x2, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                                line = Line.CreateBound(pt1, pt2);
                                doc.Create.NewFamilyInstance(line, breakLine, activeView);
                            }

                            //Create last and first break lines
                            x1 = xCoordinatesVerticalBreakeLineLast.First().Value;
                            pt1 = viewTransform.OfPoint(new XYZ(x1, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                            pt2 = viewTransform.OfPoint(new XYZ(maxPtXWall + RevitAPI.ToFoot(6 * viewScale), minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                            line = Line.CreateBound(pt1, pt2);
                            doc.Create.NewFamilyInstance(line, breakLine, activeView);

                            x2 = xCoordinatesVerticalBreakeLinePrelast.Last().Value;
                            pt1 = viewTransform.OfPoint(new XYZ(minPtXWall - RevitAPI.ToFoot(6 * viewScale), minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                            pt2 = viewTransform.OfPoint(new XYZ(x2, minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                            line = Line.CreateBound(pt1, pt2);
                            doc.Create.NewFamilyInstance(line, breakLine, activeView);

                        }
                        else
                        {
                            //Translate points from view coord to global
                            XYZ pt1 = viewTransform.OfPoint(new XYZ(minPtXWall - RevitAPI.ToFoot(6 * viewScale), minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));
                            XYZ pt2 = viewTransform.OfPoint(new XYZ(maxPtXWall + RevitAPI.ToFoot(6 * viewScale), minPtYWall - RevitAPI.ToFoot(6 * viewScale), 0));

                            Line bottomLine = Line.CreateBound(pt1, pt2);
                            doc.Create.NewFamilyInstance(bottomLine, breakLine, activeView);
                        }
                        if (t4.Commit() != TransactionStatus.Committed)
                            return Result.Failed;
                    }
                    if (tg.Assimilate() != TransactionStatus.Committed)
                        return Result.Failed;

                    if (dimensionFailures.HandledCount > 0)
                        TaskDialog.Show("Оформление разреза",
                            $"Revit автоматически исправил привязки или исключил размеры с некорректными привязками: {dimensionFailures.HandledCount}.");
                }
            }
            catch (Exception ex)
            {

               AppErrors.LogError(ex);
                //Код в случае ошибки
                message = ex.Message;
                return Result.Failed;
            }
            return Result.Succeeded;
        }

        private static Line FindVerticalGridLine(Grid grid, Options options)
        {
            return grid.get_Geometry(options)?.OfType<Line>().FirstOrDefault(line =>
                line.Reference != null && Math.Abs(Math.Abs(line.Direction.Z) - 1) < 1e-8);
        }
        public class MassSelectionFilterTypeName : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                if (element is Wall)
                {
                    return true;
                }
                return false;
            }

            public bool AllowReference(Reference refer, XYZ point)
            {
                return false;
            }

        }
    }
}
