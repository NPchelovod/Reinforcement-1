using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public partial class NumPiles : IExternalCommand
    {
        internal static readonly ForgeTypeId units = UnitTypeId.Millimeters;
        internal const string nameYGO = "ADSK_Типоразмер элемента узла";
        internal const string nameYGO2 = "Обозначение сваи";

        private Document Document { get; set; }
        private PileSettingsWindow2 Settings { get; set; }
        private List<PileData> AllPiles { get; set; }
        private SortCodeEnum[] SortRules { get; set; }

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                RevitAPI.Initialize(commandData);
                UIApplication application = commandData.Application;
                UIDocument uiDocument = application.ActiveUIDocument;
                if (uiDocument == null) return Result.Cancelled;

                Document = uiDocument.Document;
                Settings = new PileSettingsWindow2(uiDocument);
                new WindowInteropHelper(Settings).Owner = application.MainWindowHandle;
                if (Settings.ShowDialog() != true) return Result.Cancelled;

                SortRules = Settings.SortCode.Select(digit => (SortCodeEnum)(digit - '0')).ToArray();
                AllPiles = ReadPiles(Settings.FoundElements);
                if (AllPiles.Count == 0) return Result.Cancelled;

                if (Settings.ApplyChanges && Settings.HasChanges)
                {
                    using (var group = new TransactionGroup(Document, "Обработка свай"))
                    {
                        if (group.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Не удалось начать обработку свай.");
                        ApplyPileChanges();
                        if (group.Assimilate() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Изменения свай не сохранены.");
                    }
                }

                ShowPileReport(uiDocument, application.MainWindowHandle);
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }

        private List<PileData> ReadPiles(IEnumerable<Element> elements) => elements
            .OrderBy(element => element.Id.Value)
            .Select(element => new PileData(element, Settings.SectorStepPile, Settings.SectorStepZ,
                Settings.CutoffParameter))
            .ToList();

        private void InTransaction(string name, Action action)
        {
            using (var transaction = new Transaction(Document, name))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException($"Не удалось начать операцию «{name}».");
                action();
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException($"Операция «{name}» не сохранена.");
            }
        }

        private static void SetText(PileData pile, BuiltInParameter parameterId, string parameterName, string value)
        {
            Parameter parameter = pile.Element.get_Parameter(parameterId) ?? pile.Element.LookupParameter(parameterName);
            if (parameter?.StorageType != StorageType.String)
                throw new InvalidOperationException($"У элемента Id {pile.IdValue} отсутствует текстовый параметр «{parameterName}».");
            if (string.Equals(parameter.AsString(), value, StringComparison.Ordinal)) return;
            if (parameter.IsReadOnly || !parameter.Set(value))
                throw new InvalidOperationException($"Не удалось записать «{parameterName}» элемента Id {pile.IdValue}.");
        }
    }
}
