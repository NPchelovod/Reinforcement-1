using System;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement.Aspirant
{
    [Transaction(TransactionMode.Manual)]
    public class GetInitialData : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument == null) return Result.Cancelled;
            try
            {
                RevitAPI.Initialize(commandData);
                CreateBeams(uiDocument);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                message = ex.Message;
                return Result.Failed;
            }
        }

        public static Element BeamElement;

        internal static int CreateBeams(UIDocument uiDocument)
        {
            AspFractalSession.CheckIdle();
            RevitAPI.Initialize(uiDocument.Application);
            var doc = uiDocument.Document;
            var floors = GetOpors.GetInitialPlaces();
            if (floors.Count == 0)
                throw new InvalidOperationException("На активном виде нет плит с подходящими опорами.");

            var symbol = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Where(item => item.FamilyName == AspBeam.FamilyName).OrderBy(item => item.Id.Value).FirstOrDefault();
            if (symbol == null)
                throw new InvalidOperationException("Загрузите адаптивное семейство «" + AspBeam.FamilyName + "».");

            int created = 0;
            using (var transaction = new Transaction(doc, "Создание адаптивных балок"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Revit не открыл транзакцию.");

                foreach (var floor in floors)
                {
                    var supports = floor.OporsMm;
                    for (int i = 0; i < supports.Count; i++)
                    {
                        for (int j = i + 1; j < supports.Count; j++)
                        {
                            if (AdaptiveBeamCreator.CreateAdaptiveBeam(doc, symbol, supports[i], supports[j]) != null)
                                created++;
                        }
                    }
                }

                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не подтвердил создание балок.");
            }
            BeamElement = symbol;
            return created;
        }
    }
}
