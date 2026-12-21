using System;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private int RefreshedSymbolCount { get; set; }

        private ILookup<string, FamilySymbol> GetPileSymbolCatalog() => new FilteredElementCollector(Document)
            .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
            .Where(symbol => symbol.Name.StartsWith("УГО_", StringComparison.OrdinalIgnoreCase))
            .ToLookup(symbol => symbol.Name, StringComparer.OrdinalIgnoreCase);

        private static Parameter FindUgoParameter(Element element) =>
            element.LookupParameter(nameYGO) ?? element.LookupParameter(nameYGO2);

        private void RefreshPileSymbols()
        {
            var byFamily = GetPileSymbolCatalog().SelectMany(group => group)
                .OrderBy(symbol => symbol.Name, StringComparer.OrdinalIgnoreCase).ThenBy(symbol => symbol.Id.Value)
                .ToLookup(symbol => symbol.Family.Id.Value);
            var changes = AllPiles.Select(pile =>
            {
                Parameter parameter = FindUgoParameter(pile.Element);
                if (parameter?.StorageType != StorageType.ElementId || parameter.IsReadOnly)
                    return (Pile: pile, Parameter: parameter, Current: (FamilySymbol)null, Alternate: (FamilySymbol)null);
                var current = Document.GetElement(parameter.AsElementId()) as FamilySymbol;
                var alternate = current == null ? null : byFamily[current.Family.Id.Value]
                    .FirstOrDefault(symbol => symbol.Id != current.Id);
                return (Pile: pile, Parameter: parameter, Current: current, Alternate: alternate);
            }).Where(change => change.Alternate != null).ToList();

            if (changes.Count == 0) return;
            InTransaction("Временное обновление УГО", () =>
            {
                foreach (var change in changes)
                    SetUgoSymbol(change.Pile, change.Parameter, change.Alternate.Id);
            });
            InTransaction("Восстановление исходных УГО", () =>
            {
                foreach (var change in changes)
                    SetUgoSymbol(change.Pile, change.Parameter, change.Current.Id);
            });
            RefreshedSymbolCount = changes.Count;
        }

        private static void SetUgoSymbol(PileData pile, Parameter parameter, ElementId id)
        {
            if (parameter.AsElementId() == id) return;
            if (parameter.IsReadOnly || !parameter.Set(id))
                throw UgoError(pile, pile.Element.Document.GetElement(id)?.Name ?? id.Value.ToString());
        }

        private static InvalidOperationException UgoError(PileData pile, string name) =>
            new InvalidOperationException($"Не удалось назначить «{name}» элементу Id {pile.IdValue}. Проверьте параметр УГО.");
    }
}
