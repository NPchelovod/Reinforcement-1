using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class DisallowSelectedWallEndJoinsCommand : RevitCommandBase
    {
        internal const string Title = "Запретить соединение торцов стен";

        protected override Result ExecuteCore(UIDocument uiDoc)
        {
            Document doc = uiDoc.Document;
            var walls = uiDoc.Selection.GetElementIds()
                .Select(doc.GetElement)
                .OfType<Wall>()
                .Where(wall => wall.Location is LocationCurve)
                .ToList();

            if (walls.Count == 0)
            {
                TaskDialog.Show(Title, "Выделите стены в текущем проекте и запустите команду.");
                return Result.Cancelled;
            }

            using (var transaction = new Transaction(doc, Title))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    return Result.Failed;

                bool changed = false;
                foreach (Wall wall in walls)
                {
                    for (int end = 0; end < 2; end++)
                    {
                        if (!WallUtils.IsWallJoinAllowedAtEnd(wall, end))
                            continue;

                        WallUtils.DisallowWallJoinAtEnd(wall, end);
                        changed = true;
                    }
                }

                if (!changed)
                {
                    transaction.RollBack();
                    return Result.Succeeded;
                }

                return transaction.Commit() == TransactionStatus.Committed
                    ? Result.Succeeded
                    : Result.Failed;
            }
        }
    }
}
