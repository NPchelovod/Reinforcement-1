using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    public static class RecreatePiles
    {
        internal static HashSet<Element> CopyInPlace(Document document, IEnumerable<PileData> piles)
        {
            var copies = new HashSet<Element>();
            foreach (PileData pile in piles)
            {
                Element original = pile.Element;
                if (!(original is FamilyInstance instance) || instance.SuperComponent != null
                    || original.GroupId != ElementId.InvalidElementId)
                    throw new InvalidOperationException($"Пересоздание недоступно для элемента Id {pile.IdValue}.");

                ElementId originalId = original.Id;
                var nested = new HashSet<ElementId> { originalId };
                CollectSubcomponents(document, instance, nested);
                var ids = ElementTransformUtils.CopyElement(document, originalId, XYZ.Zero);
                var matches = ids.Select(document.GetElement).OfType<FamilyInstance>()
                    .Where(element => element.GetTypeId() == original.GetTypeId()
                        && element.SuperComponent == null && element.Location is LocationPoint).ToList();
                if (matches.Count != 1)
                    throw new InvalidOperationException($"Не удалось скопировать сваю Id {pile.IdValue}.");

                if (document.Delete(originalId).Any(id => !nested.Contains(id)))
                    throw new InvalidOperationException($"У сваи Id {pile.IdValue} есть зависимые элементы. Пересоздание отменено.");

                copies.Add(matches[0]);
            }
            return copies;
        }

        private static void CollectSubcomponents(Document document, FamilyInstance instance, HashSet<ElementId> ids)
        {
            foreach (ElementId id in instance.GetSubComponentIds())
            {
                if (ids.Add(id) && document.GetElement(id) is FamilyInstance nested)
                    CollectSubcomponents(document, nested, ids);
            }
        }
    }
}
