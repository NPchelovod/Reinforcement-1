using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    /// <summary>
    /// Выгрузка ВРС (ведомости расхода стали) в Excel через общий экспортёр
    /// <see cref="ExcelGroupExporter"/> из 31_ExportToExcellBetter.
    /// <para>
    /// Получаются два листа:
    /// <list type="bullet">
    /// <item>«ВРС» — по одной строке на марку элемента, столбцы «⌀12 A500C -И»,
    /// «⌀12 A500C -К», «⌀12 A500C -З»… и «Всего, кг», внизу — «Итого» (SUM).</item>
    /// <item>«ВРС_элементы» — построчно каждый арматурный элемент
    /// (позиция, наименование, кол-во, масса ед., масса), масса разложена
    /// по столбцам «⌀…», внизу — «Итого» (SUM).</item>
    /// </list>
    /// </para>
    /// </summary>
    public static class SteelVrsExport
    {
        /// <summary>
        /// Готовит листы для <see cref="ExcelGroupExporter"/>.
        /// </summary>
        public static List<ExportElementOnSheetExcell> BuildSheets(
            SteelConsumptionCalculator.CalcResult result,
            string vrsSheetName = null,
            string elementsSheetName = null)
        {
            var sheets = new List<ExportElementOnSheetExcell>();
            if (result == null || !result.HasData) return sheets;

            string mark = SingleMark(result);
            string vrsName = string.IsNullOrWhiteSpace(vrsSheetName)
                ? (string.IsNullOrEmpty(mark) ? "ВРС" : mark + "_ВРС")
                : vrsSheetName;
            string elementsName = string.IsNullOrWhiteSpace(elementsSheetName)
                ? (string.IsNullOrEmpty(mark) ? "ВРС_элементы" : mark + "_ВРС_элементы")
                : elementsSheetName;

            // --- Лист 1: сводка по маркам (одна строка = марка) ---
            var vrs = new ExportElementOnSheetExcell
            {
                SheetName = SanitizeSheetName(vrsName),
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>>(),
                // у разных марок набор столбцов разный — фиксируем общий порядок,
                // иначе «Всего, кг» уедет в середину шапки
                ColumnOrder = BuildMarkSheetColumns(result),
            };

            var markRows = new List<IExportStringDoubleData>();
            foreach (var elementMark in result.Marks) markRows.Add(elementMark);
            vrs.exportStringDoubleDatas.Add(markRows);
            sheets.Add(vrs);

            // --- Лист 2: арматурные элементы построчно ---
            var elements = new ExportElementOnSheetExcell
            {
                SheetName = SanitizeSheetName(elementsName),
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>>(),
                ColumnOrder = new[]
                {
                    "Позиция", "Наименование", "Марка", "Спецификация", "Вид элемента",
                    "Класс стали", "Стандарт", "Диаметр, мм", "Длина, мм", "Кол-во, шт",
                    "Масса ед., кг", "Масса, кг", "Итого, пог.м",
                }.Concat(result.Columns).ToList(),
            };

            // Одна группа строк для общего итога по листу.
            var elementRows = result.Elements
                .Where(x => x != null && x.IsValid)
                .Cast<IExportStringDoubleData>()
                .ToList();

            if (elementRows.Count > 0)
            {
                elements.exportStringDoubleDatas.Add(elementRows);
                sheets.Add(elements);
            }

            return sheets;
        }

        /// <summary>
        /// Экспорт ВРС в Excel. Если <paramref name="outputPath"/> не задан —
        /// показывается диалог сохранения (как в остальном проекте).
        /// </summary>
        public static void Exporter(
            SteelConsumptionCalculator.CalcResult result,
            string fileName = null,
            string outputPath = null)
        {
            if (result == null || !result.HasData) return;

            string mark = SingleMark(result);
            string defaultName = string.IsNullOrWhiteSpace(fileName)
                ? (string.IsNullOrEmpty(mark) ? "ВРС_расход_стали" : mark + "_ВРС")
                : fileName;

            ExcelGroupExporter.Exporter(BuildSheets(result), defaultName, outputPath);
        }

        /// <summary>
        /// Экспорт ВРС из готового списка элементов.
        /// </summary>
        public static void Exporter(
            IEnumerable<ECArmElement> elements,
            string fileName = null,
            string outputPath = null)
        {
            var result = SteelConsumptionCalculator.BuildResult(elements);
            Exporter(result, fileName, outputPath);
        }

        /// <summary>
        /// Порядок столбцов листа «ВРС»: марка, количество, пог.м,
        /// все «⌀…» столбцы в общем порядке, затем «Всего, кг».
        /// </summary>
        private static List<string> BuildMarkSheetColumns(
            SteelConsumptionCalculator.CalcResult result)
        {
            var columns = new List<string>
            {
                "Марка элемента",
                "Кол-во, шт",
                "Итого, пог.м",
            };

            if (result.Columns != null) columns.AddRange(result.Columns);

            columns.Add("Всего, кг");
            return columns;
        }

        /// <summary>
        /// Марка, если она в расчёте одна (тогда её и выносим в имя листа/файла).
        /// </summary>
        public static string SingleMark(SteelConsumptionCalculator.CalcResult result)
        {
            if (result == null) return string.Empty;
            var marks = result.Elements.Select(x => x.Mark).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return marks.Count == 1 ? marks[0].Trim() : string.Empty;
        }

        /// <summary>Excel: имя листа ≤ 31 символа и без \ / ? * : [ ].</summary>
        public static string SanitizeSheetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Лист";

            foreach (char c in new[] { '\\', '/', '?', '*', ':', '[', ']' })
            {
                name = name.Replace(c, '_');
            }

            name = name.Trim();
            if (name.Length == 0) name = "Лист";
            if (name.Length > 31) name = name.Substring(0, 31);
            return name;
        }
    }
}
