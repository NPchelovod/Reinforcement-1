using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal static class SlabReinforcementViews
    {
        internal static string[] Create(Document document, SlabArmResult result, SlabLapSettings lap, string layout)
        {
            const ViewDuplicateOption option = ViewDuplicateOption.Duplicate;
            var source = document.ActiveView as ViewPlan;
            if (source == null || source.IsTemplate || !source.CanViewBeDuplicated(option))
                throw new InvalidOperationException("Откройте план, который можно дублировать, и повторите команду.");

            var names = AvailableNames(document, source.Name);
            var fields = PlateSection.Keys.Select(key =>
                PlateRebarLayout.DisplayField(result, key, lap, layout)).ToArray();
            var numbers = new SlabNumberDisplay(document);

            // Одна транзакция для всего комплекта. Любая ошибка до Commit отменяет и копии, и оформление.
            using (var transaction = new Transaction(document, "ЕС: создать виды армирования"))
            {
                transaction.Start();
                var views = new ViewPlan[fields.Length];
                for (int i = 0; i < views.Length; i++)
                {
                    // Обычная независимая копия не наследует старые числа и изополя исходного вида.
                    var view = document.GetElement(source.Duplicate(option)) as ViewPlan;
                    if (view == null)
                        throw new InvalidOperationException($"Не удалось создать вид «{names[i]}».");
                    view.Name = names[i];
                    views[i] = view;
                }
                document.Regenerate();

                ElementId textType = numbers.EnsureOwnTypeId();
                for (int i = 0; i < views.Length; i++)
                {
                    ViewPlan view = views[i];
                    SlabField field = fields[i];
                    SlabContourDisplay.Draw(view, result.Mesh, field, result.TopZmm);
                    if (numbers.Draw(view, result.Mesh, field, result.TopZmm, lap, textType) == 0)
                        throw new InvalidOperationException($"На виде «{view.Name}» не удалось разместить числа.");
                    SlabViewLegend.Draw(view, result.Mesh, field, result.TopZmm, fitCrop: true);
                }
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил комплект видов армирования.");
            }
            return names;
        }

        private static string[] AvailableNames(Document document, string sourceName)
        {
            var used = new HashSet<string>(new FilteredElementCollector(document)
                .OfClass(typeof(View)).Cast<View>().Select(view => view.Name), StringComparer.OrdinalIgnoreCase);
            for (int set = 1; ; set++)
            {
                string suffix = set == 1 ? "" : $" ({set})";
                var names = PlateSection.Keys.Select((key, i) =>
                    sourceName + " — Армирование " + PlateSection.LayerName(i, false) + suffix).ToArray();
                if (!names.Any(used.Contains)) return names;
            }
        }
    }
}
