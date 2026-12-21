using System;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private void PlanPileSymbols()
        {
            bool byComment = SortRules.Contains(SortCodeEnum.SortNumComment);
            bool byAdsk = !byComment && SortRules.Contains(SortCodeEnum.SortADSKGroup);
            var piles = AllPiles.Where(pile => !Settings.KeepManualSymbols
                || !pile.UgoName.EndsWith("УГО_Нет", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(Settings.CutoffParameter))
            {
                var missing = piles.FirstOrDefault(pile => string.IsNullOrWhiteSpace(pile.Cutoff));
                if (missing != null)
                    throw new InvalidOperationException($"У сваи Id {missing.IdValue} не заполнен параметр срубки «{Settings.CutoffParameter}».");
            }
            int number = 0;
            foreach (var section in piles.GroupBy(pile => (
                byComment ? pile.CommentaryNum : byAdsk ? pile.AdskGroupNumber : 0,
                byComment ? pile.Commentary : byAdsk ? pile.AdskGroup : ""))
                .OrderBy(group => group.Key.Item1).ThenBy(group => group.Key.Item2))
            {
                var groups = section.GroupBy(pile => (Name: pile.TypePile, Type: pile.TypeId.Value, Z: pile.Zs, Cutoff: pile.Cutoff));
                IOrderedEnumerable<IGrouping<(string Name, long Type, double Z, string Cutoff), PileData>> ordered = null;
                foreach (char rule in Settings.SortCodeUGO)
                {
                    switch (rule)
                    {
                        case '1': ordered = AddOrder(groups, ordered, g => g.Key.Name); break;
                        case '2': ordered = AddOrder(groups, ordered, g => -g.Count()); break;
                        case '3': ordered = AddOrder(groups, ordered, g => -g.Key.Z); break;
                        case '4': ordered = AddOrder(groups, ordered, g => g.Key.Z); break;
                    }
                }
                foreach (var group in AddOrder(groups, ordered, g => g.Key.Name)
                    .ThenBy(g => g.Key.Z).ThenBy(g => g.Key.Cutoff).ThenBy(g => g.Key.Type))
                {
                    number++;
                    foreach (var pile in group) pile.PlannedUgoNumber = number;
                }
            }
        }

        private void ApplyPileSymbols()
        {
            var plan = AllPiles.Where(pile => pile.PlannedUgoNumber > 0).ToList();
            if (plan.Count == 0) return;

            var catalog = GetPileSymbolCatalog();
            foreach (PileData pile in plan)
            {
                Parameter parameter = FindUgoParameter(pile.Element);
                string number = pile.PlannedUgoNumber.ToString(CultureInfo.InvariantCulture);
                string name = "УГО_" + number;
                switch (parameter?.StorageType)
                {
                    case StorageType.ElementId:
                        FamilySymbol symbol = ResolveUgoSymbol(catalog[name], parameter.AsElementId(), name, pile);
                        SetUgoSymbol(pile, parameter, symbol.Id);
                        break;
                    case StorageType.String:
                        string oldText = (parameter.AsString() ?? "").Trim();
                        string updated = int.TryParse(oldText, out _) ? number : name;
                        if (oldText != updated && (parameter.IsReadOnly || !parameter.Set(updated)))
                            throw UgoError(pile, name);
                        break;
                    case StorageType.Integer:
                        if (parameter.AsInteger() != pile.PlannedUgoNumber
                            && (parameter.IsReadOnly || !parameter.Set(pile.PlannedUgoNumber)))
                            throw UgoError(pile, name);
                        break;
                    default:
                        throw UgoError(pile, name);
                }
            }
        }

        private static FamilySymbol ResolveUgoSymbol(System.Collections.Generic.IEnumerable<FamilySymbol> candidates,
            ElementId currentId, string name, PileData pile)
        {
            var options = candidates.ToList();
            var current = pile.Element.Document.GetElement(currentId) as FamilySymbol;
            if (current != null)
            {
                var sameFamily = options.Where(symbol => symbol.Family.Id == current.Family.Id).ToList();
                if (sameFamily.Count == 1) return sameFamily[0];
                if (current.Name.StartsWith("УГО_", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"В семействе «{current.FamilyName}» отсутствует однозначный тип «{name}» для сваи Id {pile.IdValue}.");
            }
            var standard = options.Where(symbol => symbol.FamilyName == "ADSK_ЭУ_УсловноеОбозначениеСваи").ToList();
            if (standard.Count == 1) return standard[0];
            if (options.Count == 1) return options[0];
            throw new InvalidOperationException($"Для сваи Id {pile.IdValue} тип «{name}» отсутствует или встречается в нескольких семействах.");
        }
    }
}
