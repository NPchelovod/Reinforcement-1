using System;
using System.Collections.Generic;
using System.Linq;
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

        private RaftBoundary Boundary { get; set; }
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

                RevitModelessWindow.Show(application, session => new PileSettingsWindow2(session, uiDocument));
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

        internal PileAuditReport Run(UIDocument document, PileSettingsWindow2 settings, List<Element> elements)
        {
            Document = document.Document;
            Settings = settings;
            SortRules = Settings.UstanNumPile
                ? Settings.SortCode.Select(digit => (SortCodeEnum)(digit - '0')).ToArray()
                : Array.Empty<SortCodeEnum>();
            if (Settings.UseRaft && (Settings.ApplyChanges && Settings.AdjustPilePositions || Settings.NeedReport))
                Boundary = RaftSelection.Read(Document, Settings.RaftId, Settings.EdgeDistance);
            AllPiles = ReadPiles(elements);
            if (Settings.ApplyChanges)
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

            if (!Settings.NeedReport) return null;
            var checks = Settings.Checks;
            var neighbors = Settings.SelectionOnly && checks.Spacing ? WithVisibleNeighbors() : null;
            var report = new PileAuditReport(AllPiles, Settings.MinDistanceBetweenPiles, Settings.SectorStep,
                Settings.CutoffParameter, checks, Boundary, neighbors, Document.Title);
            report.Heading = Summary(elements.Count, report);
            return report;
        }

        internal string Summary(int count, PileAuditReport report)
        {
            string result = Settings.ApplyChanges ? "Сохранено. " : "";
            result += report == null ? $"Обработано · {count}" : $"Свай · {count}    Замечаний · {report.Issues.Count}";
            if (Settings.ApplyChanges && (Settings.AdjustPositionsRound || Settings.AdjustPilePositions))
                result += $"    Перемещено · {MovedCount}    Наибольший сдвиг · {MaxMove:0.##} мм";
            if (FixedCount > 0)
                result += $"    Неподвижных в наборе · {FixedCount}";
            if (Settings.ApplyChanges && Settings.ReloadUGO)
                result += $"    Обновлено УГО · {RefreshedSymbolCount}";
            return result;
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
