using System;
using System.Collections.Generic;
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
            List<ArmSpecRow> rows, string mark, bool splitKarkas, List<string> warnings = null)
        {
            List<ECArmElement> elements = BuildElements(rows, mark, splitKarkas, warnings);
            return SteelConsumptionCalculator.BuildResult(elements, warnings);
        }

        /// <summary>
        /// Строки спецификации → элементы ВРС. Марка берётся из строки
        /// (<see cref="ArmSpecRow.ConstructionMark"/>) — можно считать сразу
        /// несколько конструкций.
        /// </summary>
        public static List<ECArmElement> BuildElements(
            List<ArmSpecRow> rows, string mark, bool splitKarkas, List<string> warnings = null)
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

                if (splitKarkas && karkas && hasInner)
                {
                    AddInnerElements(elements, row, rowMark, warnings);
                    continue;
                }

                if (splitKarkas && karkas && !hasInner && warnings != null)
                {
                    warnings.Add(string.Format(
                        "{0}: у каркаса нет параметров «{1}…» — считается отдельной позицией.",
                        row.Position, ArmSpecParameters.InnerMassPrefix));
                }

                elements.Add(CreateElement(row, rowMark, karkas));
            }

            return elements;
        }

        private static void AddInnerElements(
            List<ECArmElement> elements, ArmSpecRow row, string mark, List<string> warnings)
        {
            ArmSpecElement source = row.Source;
            double innerTotal = 0;

            foreach (ArmInnerMass inner in source.InnerMasses)
            {
                if (inner == null || inner.MassKg <= 0) continue;

                innerTotal += inner.MassKg;

                elements.Add(new ECArmElement
                {
                    Mark = mark,
                    ScheduleName = row.GroupName,
                    Position = row.Position,
                    Naimenovanie = string.Format(CultureInfo.InvariantCulture,
                        "{0}{1:0.##} {2} — {3}",
                        EArmElementConstants.DiameterPrefix, inner.DiameterMm,
                        string.IsNullOrEmpty(inner.SteelClass) ? "б/к" : inner.SteelClass,
                        row.Name),
                    SteelClass = inner.SteelClass,
                    DiameterMm = inner.DiameterMm,
                    LengthMm = 0,
                    Count = row.Count,
                    MassEdKg = inner.MassKg,
                    Kind = EArmElementKind.Karkas,
                    IsNamed = false,
                });
            }

            if (warnings != null && source.MassKg > 0 && innerTotal > 0)
            {
                double delta = Math.Abs(innerTotal - source.MassKg);
                if (delta > source.MassKg * 0.05)
                {
                    warnings.Add(string.Format(CultureInfo.InvariantCulture,
                        "{0}: внутренняя арматура {1:0.##} кг ≠ масса каркаса {2:0.##} кг.",
                        row.Position, innerTotal, source.MassKg));
                }
            }
        }

        private static ECArmElement CreateElement(ArmSpecRow row, string mark, bool karkas)
        {
            ArmSpecElement source = row.Source;

            bool hasDiameter = source != null
                && source.DiameterMm > 0
                && !string.IsNullOrWhiteSpace(source.SteelClass);

            return new ECArmElement
            {
                Mark = mark,
                ScheduleName = row.GroupName,
                Position = row.Position,
                Naimenovanie = row.Name,
                SteelClass = hasDiameter ? source.SteelClass : string.Empty,
                DiameterMm = hasDiameter ? source.DiameterMm : 0,
                LengthMm = source != null ? source.LengthMm : 0,
                Count = row.Count,
                MassEdKg = row.MassEdKg,
                Kind = karkas ? EArmElementKind.Karkas : EArmElementKind.Izdelie,
                // каркас без ⌀ и класса — отдельный столбец по наименованию
                IsNamed = !hasDiameter,
            };
        }
    }

    #region Экспорт спецификации

    /// <summary>Строка спецификации как элемент выгрузки (31_ExportToExcellBetter).</summary>
    public sealed class ArmSpecRowExport : IExportStringDoubleData
    {
        private readonly ArmSpecRow _row;

        public ArmSpecRowExport(ArmSpecRow row)
        {
            _row = row;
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

            _exportElements = data;
            return data;
        }
    }

    /// <summary>
    /// Выгрузка спецификации арматуры в Excel: один лист, по группам
    /// (после каждой группы — «Итого» по массе).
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
            List<ArmSpecRow> rows, string constructionMark)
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
                ColumnOrder = Columns(),
            };

            foreach (List<ArmSpecRow> group in ArmSpecificationBuilder.GroupRows(rows))
            {
                var groupRows = new List<IExportStringDoubleData>();
                foreach (ArmSpecRow row in group) groupRows.Add(new ArmSpecRowExport(row));
                if (groupRows.Count > 0) sheet.exportStringDoubleDatas.Add(groupRows);
            }

            sheets.Add(sheet);
            return sheets;
        }

        /// <summary>Экспорт спецификации. outputPath = null — диалог сохранения.</summary>
        public static void Exporter(
            List<ArmSpecRow> rows, string constructionMark,
            string fileName = null, string outputPath = null)
        {
            if (rows == null || rows.Count == 0) return;

            string mark = string.IsNullOrWhiteSpace(constructionMark)
                ? "Конструкция" : constructionMark.Trim();

            string name = string.IsNullOrWhiteSpace(fileName)
                ? mark + "_Спецификация_арматуры"
                : fileName;

            ExcelGroupExporter.Exporter(BuildSheets(rows, constructionMark), name, outputPath);
        }
    }

    #endregion
}
