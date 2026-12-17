using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace Reinforcement
{
    /// <summary>
    /// ВРС из спецификации конструкции.
    /// <para>
    /// Два режима:
    /// <list type="bullet">
    /// <item><b>как есть</b> — каркас одной позицией (столбец «Каркас плоский КР1»);</item>
    /// <item><b>с разбором каркасов</b> — каркас раскладывается на свою внутреннюю
    /// арматуру по параметрам «ЕС_m10 А500С» и попадает в столбцы «⌀10 A500C -К».</item>
    /// </list>
    /// </para>
    /// </summary>
    public static class ArmSpecificationVrs
    {
        /// <summary>
        /// Строит ВРС по строкам спецификации.
        /// </summary>
        /// <param name="rows">Строки спецификации.</param>
        /// <param name="mark">Марка конструкции (она же марка в ВРС).</param>
        /// <param name="splitKarkas">Раскладывать каркасы на внутреннюю арматуру.</param>
        /// <param name="warnings">Куда складывать предупреждения.</param>
        public static SteelConsumptionCalculator.CalcResult Build(
            List<ArmSpecRow> rows, string mark, bool splitKarkas, List<string> warnings = null,
            bool groupFrames = false)
        {
            List<ECArmElement> elements = BuildElements(rows, mark, splitKarkas, warnings, groupFrames);
            return SteelConsumptionCalculator.BuildResult(elements, warnings, mergePositions: false);
        }

        /// <summary>Таблица вкладки «ВРС» с итогами по классу стали и виду арматуры.</summary>
        internal static DataTable BuildDisplayTable(SteelConsumptionCalculator.CalcResult result)
        {
            DataTable source = result.MarkTable;
            if (source == null || source.Rows.Count == 0 || result.Columns.Count == 0) return source;

            var classified = result.Elements
                .Where(element => !element.IsNamed && element.DiameterMm > 0
                    && (element.SplitByKind ?? EArmElementConstants.SplitByKind))
                .GroupBy(element => element.ColumnName, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var columnsByKind = result.Columns
                .Where(classified.ContainsKey)
                .Select(name => (
                    Name: name,
                    Suffix: EArmElementConstants.KindSuffix(classified[name].Kind),
                    SteelClass: EArmElementConstants.NormalizeClass(classified[name].SteelClass)))
                .Where(column => column.Suffix == EArmElementConstants.SuffixIzdelie ||
                    column.Suffix == EArmElementConstants.SuffixKarkas)
                .ToLookup(column => column.Suffix, StringComparer.Ordinal);
            if (columnsByKind.Count == 0) return source;

            DataTable table = source.Copy();
            int ordinal = table.Columns[result.Columns[0]].Ordinal;
            foreach (string suffix in new[] { EArmElementConstants.SuffixIzdelie, EArmElementConstants.SuffixKarkas })
            {
                var classTotals = new List<DataColumn>();
                foreach (var group in columnsByKind[suffix].GroupBy(column => column.SteelClass))
                {
                    var diameters = group.Select(column => table.Columns[column.Name]).ToList();
                    foreach (DataColumn diameter in diameters)
                        diameter.SetOrdinal(ordinal++);

                    string steelClass = group.Key.Length > 0 ? group.Key : "без класса";
                    classTotals.Add(AddSubtotal(table, "Итого " + steelClass + suffix, diameters, ordinal++));
                }

                if (classTotals.Count > 0)
                    AddSubtotal(table, "Итого" + suffix, classTotals, ordinal++);
            }

            return table;
        }

        private static DataColumn AddSubtotal(
            DataTable table, string label, List<DataColumn> source, int ordinal)
        {
            string name = label;
            for (int index = 2; table.Columns.Contains(name); index++)
                name = label + " (" + index.ToString(CultureInfo.InvariantCulture) + ")";

            DataColumn total = table.Columns.Add(name, typeof(double));
            total.SetOrdinal(ordinal);
            foreach (DataRow row in table.Rows)
                row[total] = Math.Round(source.Sum(column => (double)row[column]), 2);

            return total;
        }

        /// <summary>
        /// Строки спецификации → элементы ВРС. Марка берётся из строки
        /// (<see cref="ArmSpecRow.ConstructionMark"/>) — можно считать сразу
        /// несколько конструкций.
        /// </summary>
        public static List<ECArmElement> BuildElements(
            IEnumerable<ArmSpecRow> rows, string mark, bool splitKarkas, List<string> warnings = null,
            bool groupFrames = false)
        {
            var elements = new List<ECArmElement>();
            if (rows == null) return elements;

            string fallbackMark = string.IsNullOrWhiteSpace(mark) ? "Конструкция" : mark.Trim();

            foreach (ArmSpecRow row in rows)
            {
                if (row == null) continue;

                string rowMark = string.IsNullOrWhiteSpace(row.ConstructionMark)
                    ? fallbackMark
                    : row.ConstructionMark.Trim();

                bool karkas = ArmSpecGroupNames.IsKarkas(row.Group);
                bool hasInner = row.Source != null && row.Source.HasInnerMasses;
                if (row.Count <= 0 || (row.MassEdKg <= 0 && !(splitKarkas && karkas && hasInner))) continue;
                string reportMark = rowMark;
                if (groupFrames && karkas)
                {
                    string groupName = string.IsNullOrEmpty(row.ScheduleName) ? row.GroupName
                        : row.ScheduleName.Substring(row.ScheduleName.LastIndexOf('_') + 1);
                    reportMark += "_" + groupName;
                }

                if (splitKarkas && karkas && hasInner)
                {
                    AddInnerElements(elements, row, rowMark, reportMark, warnings);
                    continue;
                }

                if (splitKarkas && karkas && !hasInner && warnings != null)
                {
                    warnings.Add(string.Format(
                        "{0}, {1}: состав «{2}…» не определён однозначно. Учтена масса каркаса целиком.",
                        rowMark, row.Position, ArmSpecParameters.InnerMassPrefix));
                }

                ECArmElement element = CreateElement(row, rowMark, karkas);
                element.ReportMark = reportMark;
                elements.Add(element);
            }

            return elements;
        }

        private static void AddInnerElements(
            List<ECArmElement> elements, ArmSpecRow row, string mark, string reportMark, List<string> warnings)
        {
            ArmSpecElement source = row.Source;

            // Состав каркаса (параметры «ЕС_m…»), сгруппированный по столбцу ВРС.
            var bars = source.InnerMasses
                .Where(x => x != null && x.MassKg > 0)
                .GroupBy(x => x.ColumnName, StringComparer.Ordinal)
                .Select(group => new { Inner = group.First(), Mass = group.Sum(x => x.MassKg) })
                .ToList();

            double innerTotal = bars.Sum(x => x.Mass);

            // Источник истины по массе — строка спецификации (уже 2 знака).
            // По столбцам раскладываем именно её, а не «физическую» сумму ЕС_m:
            // иначе итог ВРС расходится с итогом спецификации.
            double rowMass = Math.Round(row.MassKg, 2);
            bool useRowMass = rowMass > 0 && innerTotal > 0;

            double remainingMass = rowMass;
            double remainingWeight = innerTotal;

            for (int i = 0; i < bars.Count; i++)
            {
                var bar = bars[i];
                bool first = i == 0;
                double partMass;

                if (useRowMass)
                {
                    if (i == bars.Count - 1)
                    {
                        // остаток забирает последний столбец — «потерянных» копеек нет
                        partMass = Math.Round(remainingMass, 2);
                    }
                    else
                    {
                        double portion = remainingWeight > 0
                            ? remainingMass * bar.Mass / remainingWeight
                            : 0;
                        partMass = Math.Round(portion, 2);
                        remainingMass -= partMass;
                        remainingWeight -= bar.Mass;
                    }
                }
                else
                {
                    partMass = Math.Round(row.Count * bar.Mass, 2);
                }

                elements.Add(new ECArmElement
                {
                    Mark = mark,
                    ReportMark = reportMark,
                    ScheduleName = string.IsNullOrEmpty(row.ScheduleName) ? row.GroupName : row.ScheduleName,
                    Position = row.Position,
                    Naimenovanie = string.Format(CultureInfo.InvariantCulture,
                        "{0}{1:0.##} {2} — {3}",
                        EArmElementConstants.DiameterPrefix, bar.Inner.DiameterMm,
                        string.IsNullOrEmpty(bar.Inner.SteelClass) ? "б/к" : bar.Inner.SteelClass,
                        row.Name),
                    SteelClass = bar.Inner.SteelClass,
                    DiameterMm = bar.Inner.DiameterMm,
                    LengthMm = first ? ReportedLengthMm(row) : 0,
                    Count = row.Count,
                    MassEdKg = bar.Mass,
                    MassOverrideKg = partMass,
                    IncludeInQuantityTotals = first,
                    Kind = EArmElementKind.Karkas,
                    SplitByKind = true,
                    IsNamed = false,
                });
            }

            if (warnings != null && Math.Abs((innerTotal - row.MassEdKg) * row.Count) >= 0.01)
            {
                warnings.Add(string.Format(CultureInfo.CurrentCulture,
                    "{0}, {1}: по составу {2:0.##} кг, по спецификации {3:0.##} кг. " +
                    "В ВРС разложена масса из спецификации.",
                    mark, row.Position, innerTotal * row.Count, rowMass));
            }

            if (warnings != null && !useRowMass && innerTotal > 0)
            {
                warnings.Add(string.Format(CultureInfo.CurrentCulture,
                    "{0}, {1}: в спецификации масса не заполнена — в ВРС взята масса по составу {2}.",
                    mark, row.Position, ArmSpecParameters.InnerMassPrefix + "…"));
            }
        }

        private static ECArmElement CreateElement(ArmSpecRow row, string mark, bool karkas)
        {
            ArmSpecElement source = row.Source;

            bool hasDiameter = !karkas && source != null
                && source.DiameterMm > 0
                && !string.IsNullOrWhiteSpace(source.SteelClass);
            EArmElementKind kind = karkas ? EArmElementKind.Karkas : EArmElementKind.Izdelie;
            if (!karkas && (EArmElementConstants.KindFromText(source?.ElementType) == EArmElementKind.Zakladnoe
                || EArmElementConstants.KindFromText(row.Name) == EArmElementKind.Zakladnoe))
                kind = EArmElementKind.Zakladnoe;

            return new ECArmElement
            {
                Mark = mark,
                ScheduleName = string.IsNullOrEmpty(row.ScheduleName) ? row.GroupName : row.ScheduleName,
                Position = row.Position,
                Naimenovanie = row.Name,
                SteelClass = hasDiameter ? source.SteelClass : string.Empty,
                DiameterMm = hasDiameter ? source.DiameterMm : 0,
                GosT = SteelConsumptionCalculator.ParseGost(row.Name),
                LengthMm = ReportedLengthMm(row),
                IsPerMeter = row.Unit == ArmSpecParameters.UnitMeter,
                Count = row.Count,
                MassEdKg = row.MassEdKg,
                // масса строки берётся из спецификации как есть (2 знака) —
                // тогда «Всего, кг» в ВРС = итог спецификации
                MassOverrideKg = row.MassKg > 0 ? (double?)Math.Round(row.MassKg, 2) : null,
                Kind = kind,
                SplitByKind = true,
                // каркас без ⌀ и класса — отдельный столбец по наименованию
                IsNamed = !hasDiameter,
            };
        }

        private static double ReportedLengthMm(ArmSpecRow row)
        {
            return row.Unit == ArmSpecParameters.UnitMeter ? 1000 : row.Source?.LengthMm ?? 0;
        }
    }

    #region Экспорт спецификации

    /// <summary>Строка спецификации как элемент выгрузки (31_ExportToExcellBetter).</summary>
    public sealed class ArmSpecRowExport : IExportStringDoubleData
    {
        private readonly ArmSpecRow _row;
        private readonly bool _split;

        public ArmSpecRowExport(ArmSpecRow row, bool split = false)
        {
            _row = row;
            _split = split;
        }

        public string NameThisClass
        {
            get { return nameof(ArmSpecRowExport); }
        }

        public List<ExportElement> _exportElements { get; set; } = null;

        public List<ExportElement> GetCalcData(EExportConfig eExportConfig = EExportConfig.None)
        {
            if (_exportElements != null) return _exportElements;

            var data = new List<ExportElement>();
            data.AddRange(
                new List<ExportElement>()
                {
                    new ExportElement("Конструкция", _row.ConstructionMark ?? string.Empty, data),
                    new ExportElement("Группа", _row.GroupName, data),
                    new ExportElement("Позиция", _row.Position ?? string.Empty, data),
                    new ExportElement("Обозначение", _row.Designation ?? string.Empty, data),
                    new ExportElement("Наименование", _row.Name ?? string.Empty, data),
                    new ExportElement("Кол-во", _row.Count, data) { SumItog = false },
                    new ExportElement("Ед.", _row.Unit ?? string.Empty, data),
                    new ExportElement("Масса ед., кг", _row.MassEdKg, data) { SumItog = false },
                    new ExportElement("Масса, кг", _row.MassKg, data),
                }
            );

            foreach (var group in ArmSpecificationVrs.BuildElements(new[] { _row }, null, _split)
                .GroupBy(element => element.ColumnName, StringComparer.Ordinal))
            {
                // 2 знака: столбцы ВРС должны совпадать с массой строки спецификации
                data.Add(new ExportElement(group.Key, Math.Round(group.Sum(element => element.MassAllKg), 2), data));
            }

            _exportElements = data;
            return data;
        }
    }

    /// <summary>
    /// Выгрузка спецификации арматуры в Excel: один лист, общий итог по массе.
    /// </summary>
    public static class ArmSpecificationExport
    {
        /// <summary>Порядок столбцов листа спецификации.</summary>
        public static List<string> Columns()
        {
            return new List<string>
            {
                "Конструкция", "Группа", "Позиция", "Обозначение", "Наименование",
                "Кол-во", "Ед.", "Масса ед., кг", "Масса, кг",
            };
        }

        /// <summary>Листы для <see cref="ExcelGroupExporter"/>.</summary>
        public static List<ExportElementOnSheetExcell> BuildSheets(
            List<ArmSpecRow> rows, string constructionMark, IEnumerable<string> massColumns = null,
            bool splitKarkas = false)
        {
            var sheets = new List<ExportElementOnSheetExcell>();
            if (rows == null || rows.Count == 0) return sheets;

            string mark = string.IsNullOrWhiteSpace(constructionMark)
                ? string.Empty : constructionMark.Trim();

            var sheet = new ExportElementOnSheetExcell
            {
                SheetName = SteelVrsExport.SanitizeSheetName(
                    string.IsNullOrEmpty(mark) ? "Спецификация" : mark + "_Спецификация"),
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>>(),
                ColumnOrder = Columns().Concat(massColumns ?? Enumerable.Empty<string>()).ToList(),
            };

            sheet.exportStringDoubleDatas.Add(rows.Select(row =>
                (IExportStringDoubleData)new ArmSpecRowExport(row, splitKarkas)).ToList());

            sheets.Add(sheet);
            return sheets;
        }

        /// <summary>Экспорт спецификации. outputPath = null — диалог сохранения.</summary>
        public static void Exporter(
            List<ArmSpecRow> rows, string constructionMark,
            string fileName = null, string outputPath = null, IEnumerable<string> massColumns = null,
            bool splitKarkas = false)
        {
            if (rows == null || rows.Count == 0) return;

            string mark = string.IsNullOrWhiteSpace(constructionMark)
                ? "Конструкция" : constructionMark.Trim();

            string name = string.IsNullOrWhiteSpace(fileName)
                ? mark + "_Спецификация_арматуры"
                : fileName;

            ExcelGroupExporter.Exporter(BuildSheets(rows, constructionMark, massColumns, splitKarkas), name, outputPath);
        }

        internal static DataTable BuildTable(List<ArmSpecRow> rows,
            IEnumerable<string> massColumns, bool splitKarkas)
        {
            var table = new DataTable();
            if (rows.Count == 0) return table;

            List<string> columns = Columns();
            foreach (string name in columns)
                table.Columns.Add(name, name == "Кол-во" || name.StartsWith("Масса", StringComparison.Ordinal)
                    ? typeof(double) : typeof(string));
            foreach (string name in massColumns)
                if (!table.Columns.Contains(name)) table.Columns.Add(name, typeof(double));

            foreach (ArmSpecRow row in rows)
            {
                DataRow values = table.Rows.Add(row.ConstructionMark, row.GroupName, row.Position,
                    row.Designation, row.Name, row.Count, row.Unit, row.MassEdKg, row.MassKg);
                foreach (var group in ArmSpecificationVrs.BuildElements(new[] { row }, null, splitKarkas)
                    .GroupBy(element => element.ColumnName, StringComparer.Ordinal))
                    values[group.Key] = group.Sum(element => element.MassAllKg);
            }

            DataRow total = table.NewRow();
            total[0] = "Итого";
            foreach (DataColumn column in table.Columns)
                if (column.DataType == typeof(double) && column.ColumnName != "Кол-во"
                    && column.ColumnName != "Масса ед., кг")
                    total[column] = Math.Round(table.Rows.Cast<DataRow>()
                        .Sum(row => row.IsNull(column) ? 0 : (double)row[column]), 2);
            table.Rows.Add(total);
            return table;
        }
    }

    #endregion
}
