using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.UI.Selection;
using Reinforcement.Stage1.DecorViewPlan;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using form = System.Windows.Forms;
using System.Windows.Forms.VisualStyles;
using View = Autodesk.Revit.DB.View;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]

    public class DecorViewPlan : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {

            RevitAPI.Initialize(commandData);
            Document doc = RevitAPI.Document;
            if (!(doc?.ActiveView is ViewPlan plan) || plan.GenLevel == null)
            {
                TaskDialog.Show("Оформление плана", "Откройте план, связанный с уровнем.");
                return Result.Cancelled;
            }

            try
            {
                View activeView = doc.ActiveView;
                int viewScale = activeView.Scale;
                Options opt = new Options()
                {
                    ComputeReferences = true,
                    View = activeView
                };

                Options optFloor = new Options()
                {
                    ComputeReferences = true,
                    View = activeView,
                    IncludeNonVisibleObjects = true
                };//options for joined walls

                List<Line> gridLinesListX = new List<Line>();
                List<Line> gridLinesListY = new List<Line>(); //to create dims

                bool hasFloor = new FilteredElementCollector(doc, activeView.Id)
                    .OfClass(typeof(Floor))
                    .WhereElementIsNotElementType()
                    .Any();

                if (!hasFloor)
                {
                    form.MessageBox.Show("На виде должна быть плита!");
                    return Result.Failed;
                }

                List<Wall> wallList = new FilteredElementCollector(doc, activeView.Id)
                    .OfClass(typeof(Wall))
                    .ToElements()
                    .Cast<Wall>()
                    .Where(x => x.LevelId == activeView.GenLevel.Id)
                    .ToList();  //get all walls on activeView

                if (wallList.Count == 0)
                {
                    form.MessageBox.Show("На виде должны быть стены!");
                    return Result.Failed;
                }
                wallList = wallList
                .Where(x =>
                {
                    Parameter param = x.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                    if (param == null) return false;

                    string paramValue = param.AsString();
                    return paramValue != null && paramValue.IndexOf("Дж", StringComparison.OrdinalIgnoreCase) >= 0
                        && x.get_BoundingBox(activeView) != null;
                })
                .ToList();  //get all walls on activeView

                List<Grid> gridList = new FilteredElementCollector(doc, activeView.Id)
                    .OfClass(typeof(Grid))
                    .ToElements()
                    .Cast<Grid>()
                    .ToList(); //get all grids on activeView

                if (gridList.Count == 0)
                {
                    form.MessageBox.Show("На виде должны быть оси!");
                    return Result.Failed;
                }


                var gridGeometry = gridList.Select(grid => new
                {
                    Grid = grid,
                    Line = grid.get_Geometry(opt)?.OfType<Line>().FirstOrDefault(line => line.Reference != null)
                }).Where(item => item.Line != null).ToList();
                List<Grid> XGridList = gridGeometry.Where(item => IsParallel(item.Line.Direction.X)).Select(item => item.Grid).ToList();
                List<Grid> YGridList = gridGeometry.Where(item => IsParallel(item.Line.Direction.Y)).Select(item => item.Grid).ToList();
                if (XGridList.Count < 2 || YGridList.Count < 2)
                {
                    TaskDialog.Show("Оформление плана", "Для размеров нужны по две прямые оси вдоль X и Y проекта.");
                    return Result.Cancelled;
                }
                gridList = XGridList.Concat(YGridList).ToList();


                try //ловим ошибкуs
                {
                    using (TransactionGroup tg = new TransactionGroup(doc, "Оформление плана"))
                    {
                        tg.Start();
                        using (Transaction t1 = new Transaction(doc, "Изменение осей"))
                        {
                            t1.Start();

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
                                Line line = curveList.OfType<Line>().FirstOrDefault();
                                if (line == null)
                                    throw new InvalidOperationException($"На плане отсутствует прямая линия оси «{grid.Name}».");
                                if (IsParallel(line.Direction.Y))
                                {
                                    gridLinesListY.Add(line); // Используем исходную линию
                                }
                                else if (IsParallel(line.Direction.X))
                                {
                                    gridLinesListX.Add(line); // Используем исходную линию
                                }
                            }
                            if (t1.Commit() != TransactionStatus.Committed)
                                return Result.Failed;
                        }
                        var dimensionFailures = new InvalidDimensionReferencesPreprocessor();
                        int skippedWalls = 0;
                        using (Transaction t2 = new Transaction(doc, "Добавление размерных линий"))
                        {
                            t2.Start();
                            dimensionFailures.AttachTo(t2);

                            Dimension CreateDimension(Line line, ReferenceArray references)
                            {
                                Dimension dimension = doc.Create.NewDimension(activeView, line, references);
                                dimensionFailures.Track(dimension);
                                return dimension;
                            }

                            //creating dims for grids
                            var referenceArrayX = new ReferenceArray();
                            var referenceArrayY = new ReferenceArray();
                            var referenceArrayLeftRight = new ReferenceArray();
                            var referenceArrayUpDown = new ReferenceArray();
                            double[] ptXArray = new double[0], ptYArray = new double[0];
                            Reference[] referencesLineLR = new Reference[0]; //initialize this massive to get left and right grids, in array we can get max or min value
                            Reference[] referencesLineUD = new Reference[0]; //initialize this massive to get up and down grids, in array we can get max or min value

                            foreach (Grid grid in XGridList)
                            {
                                Line line = grid.get_Geometry(opt).OfType<Line>().First(item => item.Reference != null);
                                ptYArray = ptYArray.Append(line.GetEndPoint(0).Y).ToArray();

                                Reference refLine = line.Reference;
                                referencesLineUD = referencesLineUD.Append(refLine).ToArray();
                                referenceArrayX.Insert(refLine, referenceArrayX.Size);
                            }//create reference array from grids to create dimension

                            foreach (Grid grid in YGridList)
                            {
                                Line line = grid.get_Geometry(opt).OfType<Line>().First(item => item.Reference != null);
                                ptXArray = ptXArray.Append(line.GetEndPoint(0).X).ToArray();

                                Reference refLine = line.Reference;
                                referencesLineLR = referencesLineLR.Append(refLine).ToArray();
                                referenceArrayY.Insert(refLine, referenceArrayY.Size);
                            }//create reference array from grids to create dimension

                            var indexOfMaxX = Array.IndexOf(ptXArray, ptXArray.Max());
                            var indexOfMinX = Array.IndexOf(ptXArray, ptXArray.Min());
                            var indexOfMaxY = Array.IndexOf(ptYArray, ptYArray.Max());
                            var indexOfMinY = Array.IndexOf(ptYArray, ptYArray.Min());

                            referenceArrayLeftRight.Insert(referencesLineLR.ElementAt(indexOfMinX), 0);
                            referenceArrayLeftRight.Insert(referencesLineLR.ElementAt(indexOfMaxX), 1);

                            referenceArrayUpDown.Insert(referencesLineUD.ElementAt(indexOfMinY), 0);
                            referenceArrayUpDown.Insert(referencesLineUD.ElementAt(indexOfMaxY), 1);

                            var gridY1 = gridLinesListY.ElementAt(0) as Line;
                            var gridY2 = gridLinesListY.ElementAt(1) as Line;
                            XYZ endpoint1 = new XYZ(gridY1.GetEndPoint(0).X, gridY1.GetEndPoint(0).Y + RevitAPI.ToFoot(12 * viewScale), gridY1.GetEndPoint(0).Z);
                            XYZ endpoint2 = new XYZ(gridY2.GetEndPoint(0).X, gridY2.GetEndPoint(0).Y + RevitAPI.ToFoot(12 * viewScale), gridY2.GetEndPoint(0).Z);
                            Line lineDim = Line.CreateBound(endpoint1, endpoint2);
                            CreateDimension(lineDim, referenceArrayY); //create dimension between all grids

                            var gridX1 = gridLinesListX.ElementAt(0) as Line;
                            var gridX2 = gridLinesListX.ElementAt(1) as Line;
                            endpoint1 = new XYZ(gridX1.GetEndPoint(0).X + RevitAPI.ToFoot(12 * viewScale), gridX1.GetEndPoint(0).Y, gridX1.GetEndPoint(0).Z);
                            endpoint2 = new XYZ(gridX2.GetEndPoint(0).X + RevitAPI.ToFoot(12 * viewScale), gridX2.GetEndPoint(0).Y, gridX2.GetEndPoint(0).Z);
                            lineDim = Line.CreateBound(endpoint1, endpoint2);
                            CreateDimension(lineDim, referenceArrayX); //create dimension between all grids

                            endpoint1 = new XYZ(gridY1.GetEndPoint(0).X, gridY1.GetEndPoint(0).Y + RevitAPI.ToFoot(5 * viewScale), gridY1.GetEndPoint(0).Z);
                            endpoint2 = new XYZ(gridY2.GetEndPoint(0).X, gridY2.GetEndPoint(0).Y + RevitAPI.ToFoot(5 * viewScale), gridY2.GetEndPoint(0).Z);
                            lineDim = Line.CreateBound(endpoint1, endpoint2);
                            CreateDimension(lineDim, referenceArrayLeftRight); //create dimension between first and last grids
                            endpoint1 = new XYZ(gridX1.GetEndPoint(0).X + RevitAPI.ToFoot(5 * viewScale), gridX1.GetEndPoint(0).Y, gridX1.GetEndPoint(0).Z);
                            endpoint2 = new XYZ(gridX2.GetEndPoint(0).X + RevitAPI.ToFoot(5 * viewScale), gridX2.GetEndPoint(0).Y, gridX2.GetEndPoint(0).Z);
                            lineDim = Line.CreateBound(endpoint1, endpoint2);
                            CreateDimension(lineDim, referenceArrayUpDown); //create dimension between first and last grids




                            //creating dims for walls
                            foreach (var wall in wallList)
                            {
                                try
                                {
                                    List<Dimension> dimensions = new List<Dimension>();//create list of dimensions
                                    EdgeArray edges = wall.get_Geometry(optFloor)?.OfType<Solid>().LastOrDefault(solid => solid.Edges.Size > 0)?.Edges;
                                    if (edges == null)
                                    {
                                        skippedWalls++;
                                        continue;
                                    }



                                    //creating dims X direction
                                    List<Line> edgeLinesY = new List<Line>();
                                    List<Edge> wallEdgesY = new List<Edge>();
                                    ReferenceArray referenceArray = new ReferenceArray();
                                    Line edgeLineX = null;
                                    foreach (Edge edge in edges)
                                    {
                                        Line edgeLine = edge.AsCurve() as Line;
                                        if (edgeLine == null || edge.Reference == null)
                                            continue;
                                        var directionY = Math.Abs(edgeLine.Direction.Y);
                                        var directionX = Math.Abs(edgeLine.Direction.X);
                                        if (edge.Reference.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_CUT_EDGE && IsParallel(directionY))
                                        {
                                            edgeLinesY.Add(edgeLine);
                                            wallEdgesY.Add(edge);
                                            string stableReference = edge.Reference.ConvertToStableRepresentation(doc);
                                            int lastIndex = stableReference.LastIndexOf(':');
                                            stableReference = stableReference.Substring(0, ++lastIndex) + "SURFACE";
                                            var newStableReference = Reference.ParseFromStableRepresentation(doc, stableReference);
                                            referenceArray.Insert(newStableReference, referenceArray.Size);
                                        }
                                        else if (edge.Reference.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_CUT_EDGE && IsParallel(directionX))
                                        {
                                            edgeLineX = edgeLine;
                                        }
                                    }
                                    if (referenceArray.Size == 0 || edgeLineX == null)
                                    {
                                        skippedWalls++;
                                        continue;
                                    }
                                    bool isAllDisjoint = YGridList.TrueForAll(x => x.get_Geometry(opt).OfType<Line>().First().Intersect(edgeLineX, out var res) == SetComparisonResult.Disjoint);
                                    if (isAllDisjoint)
                                    {
                                        var wallLocation = wall.Location as LocationCurve;
                                        var wallLocationX = (wallLocation.Curve.GetEndPoint(0).X + wallLocation.Curve.GetEndPoint(1).X) / 2;
                                        var nearestGrid = YGridList
                                            .OrderBy(x => Math.Abs(x.Curve.GetEndPoint(0).X - wallLocationX))
                                            .First();
                                        int position = nearestGrid.Curve.GetEndPoint(0).X < wallLocationX ? 0 : 1;
                                        referenceArray.Insert(new Reference(nearestGrid), position);
                                    }
                                    else
                                    {
                                        foreach (Grid grid in YGridList)
                                        {
                                            Line gridCurve = grid.get_Geometry(opt).OfType<Line>().First();
                                            var intersectX = gridCurve.Intersect(edgeLineX, out var res);
                                            int i = 0;
                                            if (intersectX == SetComparisonResult.Overlap && !edgeLinesY.Any(x => gridCurve.Intersect(x) == SetComparisonResult.Equal))
                                            {
                                                referenceArray.Insert(new Reference(grid), referenceArray.Size / 2);
                                            }
                                            else if (intersectX == SetComparisonResult.Overlap)
                                            {
                                                foreach (Line edge in edgeLinesY)
                                                {
                                                    if (gridCurve.Intersect(edge) == SetComparisonResult.Equal)
                                                    {
                                                        referenceArray.set_Item(i, new Reference(grid));
                                                        break;
                                                    }
                                                    i++;
                                                }
                                            }
                                        }//check for intersection between walls and grids, and find nearest grid to wall
                                    }

                                    endpoint1 = new XYZ(wall.get_BoundingBox(activeView).Min.X, wall.get_BoundingBox(activeView).Min.Y - RevitAPI.ToFoot(7 * viewScale), edgeLinesY.First().Origin.Z);
                                    endpoint2 = new XYZ(wall.get_BoundingBox(activeView).Max.X, wall.get_BoundingBox(activeView).Min.Y - RevitAPI.ToFoot(7 * viewScale), edgeLinesY.First().Origin.Z);
                                    lineDim = Line.CreateBound(endpoint1, endpoint2);
                                    referenceArray.ReverseIterator();
                                    var dimension = CreateDimension(lineDim, referenceArray); //create dimension
                                    dimensions.Add(dimension);






                                    //creating dims Y direction
                                    List<Line> edgeLinesX = new List<Line>();
                                    List<Edge> wallEdgesX = new List<Edge>();
                                    referenceArray = new ReferenceArray();
                                    Line edgeLineY = null;
                                    foreach (Edge edge in edges)
                                    {
                                        Line edgeLine = edge.AsCurve() as Line;
                                        if (edgeLine == null || edge.Reference == null)
                                            continue;
                                        var directionY = Math.Abs(edgeLine.Direction.Y);
                                        var directionX = Math.Abs(edgeLine.Direction.X);
                                        if (edge.Reference.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_CUT_EDGE && IsParallel(directionX))
                                        {
                                            edgeLinesX.Add(edgeLine);
                                            wallEdgesX.Add(edge);
                                            string stableReference = edge.Reference.ConvertToStableRepresentation(doc);
                                            int lastIndex = stableReference.LastIndexOf(':');
                                            stableReference = stableReference.Substring(0, ++lastIndex) + "SURFACE";
                                            var newStableReference = Reference.ParseFromStableRepresentation(doc, stableReference);
                                            referenceArray.Insert(newStableReference, referenceArray.Size);
                                        }
                                        else if (edge.Reference.ElementReferenceType == ElementReferenceType.REFERENCE_TYPE_CUT_EDGE && IsParallel(directionY))
                                        {
                                            edgeLineY = edgeLine;
                                        }
                                    }
                                    if (referenceArray.Size == 0 || edgeLineY == null)
                                    {
                                        skippedWalls++;
                                        continue;
                                    }

                                    isAllDisjoint = XGridList.TrueForAll(x => x.get_Geometry(opt).OfType<Line>().First().Intersect(edgeLineY, out var res) == SetComparisonResult.Disjoint);
                                    if (isAllDisjoint)
                                    {
                                        var wallLocation = wall.Location as LocationCurve;
                                        var wallLocationY = (wallLocation.Curve.GetEndPoint(0).Y + wallLocation.Curve.GetEndPoint(1).Y) / 2;
                                        var nearestGrid = XGridList
                                            .OrderBy(x => Math.Abs(x.Curve.GetEndPoint(0).Y - wallLocationY))
                                            .First();
                                        int position = nearestGrid.Curve.GetEndPoint(0).Y < wallLocationY ? 0 : 1;
                                        referenceArray.Insert(new Reference(nearestGrid), position);
                                    }
                                    else
                                    {
                                        foreach (Grid grid in XGridList)
                                        {
                                            Line gridCurve = grid.get_Geometry(opt).OfType<Line>().First();
                                            var intersectY = gridCurve.Intersect(edgeLineY, out var res);
                                            int i = 0;
                                            if (intersectY == SetComparisonResult.Overlap && !edgeLinesX.Any(x => gridCurve.Intersect(x) == SetComparisonResult.Equal))
                                            {
                                                referenceArray.Insert(new Reference(grid), referenceArray.Size / 2);
                                            }
                                            else if (intersectY == SetComparisonResult.Overlap)
                                            {
                                                foreach (Line edge in edgeLinesX)
                                                {
                                                    if (gridCurve.Intersect(edge) == SetComparisonResult.Equal)
                                                    {
                                                        referenceArray.set_Item(i, new Reference(grid));
                                                        break;
                                                    }
                                                    i++;
                                                }
                                            }
                                        }//check for intersection between walls and grids, and find nearest grid to wall
                                    }
                                    endpoint1 = new XYZ(wall.get_BoundingBox(activeView).Min.X - RevitAPI.ToFoot(7 * viewScale), wall.get_BoundingBox(activeView).Min.Y, edgeLinesX.First().Origin.Z);
                                    endpoint2 = new XYZ(wall.get_BoundingBox(activeView).Min.X - RevitAPI.ToFoot(7 * viewScale), wall.get_BoundingBox(activeView).Max.Y, edgeLinesX.First().Origin.Z);
                                    lineDim = Line.CreateBound(endpoint1, endpoint2);
                                    dimension = CreateDimension(lineDim, referenceArray); //create dimension
                                    dimensions.Add(dimension);

                                    foreach (Dimension dim in dimensions)
                                    {
                                        MoveTextInDimension.Move(dim, viewScale, activeView);
                                    }

                                    dimensions.Clear();

                                }
                                catch (Exception ex)
                                {
                                    AppErrors.LogError(ex);
                                    skippedWalls++;
                                }
                            }

                            if (t2.Commit() != TransactionStatus.Committed)
                                return Result.Failed;
                        }
                        if (tg.Assimilate() != TransactionStatus.Committed)
                            return Result.Failed;

                        var summary = new List<string>();
                        if (wallList.Count == 0)
                            summary.Add("Не найдено стен с параметром Марка = Дж!");
                        if (skippedWalls > 0)
                            summary.Add($"Не удалось полностью образмерить стен Дж: {skippedWalls}.");
                        if (dimensionFailures.HandledCount > 0)
                            summary.Add($"Revit автоматически исправил привязки или исключил размеры с некорректными привязками: {dimensionFailures.HandledCount}.");
                        if (summary.Count > 0)
                            TaskDialog.Show("Оформление плана", string.Join(Environment.NewLine, summary));
                    }
                }
                catch (Exception ex)
                {
                   AppErrors.LogError(ex);
                    //Код в случае ошибки
                    form.MessageBox.Show("Чет пошло не так (скорее стена Дж не отдельно стоит а вместе с кем-то углом)!\n" + ex.Message);
                    return Result.Failed;
                }
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
               AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        private static bool IsParallel(double directionComponent)
        {
            return Math.Abs(Math.Abs(directionComponent) - 1) < 1e-8;
        }
    }
}
