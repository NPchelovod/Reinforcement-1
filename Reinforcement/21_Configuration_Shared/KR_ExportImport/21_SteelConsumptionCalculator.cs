using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Расчёт расхода стали (ВРС) по спецификациям Revit.
    /// <para>
    /// Каждая строка спецификации превращается в <see cref="ECArmElement"/>
    /// (одна позиция арматуры). Масса строки = «Кол-во» × «Масса ед.».
    /// </para>
    /// <para>
    /// Колонки ищутся сначала по заголовкам, а если заголовков нет (у спецификаций
    /// арматуры секция Header часто пустая) — по содержимому тела: колонка
    /// «Наименование» определяется по максимальному числу распознанных имён вида
    /// «⌀12 A500C ГОСТ 34028-2016 L=3180», затем правее ищутся числовые колонки
    /// «Кол-во» (целочисленная) и «Масса ед.».
    /// </para>
    /// <para>
    /// Вид элемента (изделие / каркас / стержень) берётся из строки-заголовка
    /// группы внутри спецификации («Детали», «Стержни», «Каркасы»), а если её нет —
    /// из имени спецификации («…_Гнутые», «…_Прямые», «…_Фоновая»).
    /// </para>
    /// </summary>
    public static class SteelConsumptionCalculator
    {
        #region Результат расчёта

        /// <summary>Результат расчёта ВРС.</summary>
        public class CalcResult
        {
            /// <summary>Разобранные строки спецификаций (одна строка = одна позиция арматуры).</summary>
            public List<ECArmElement> Elements = new List<ECArmElement>();

            /// <summary>Суммы по маркам элементов (для таблицы на экране и ВРС).</summary>
            public List<ECArmElementMark> Marks = new List<ECArmElementMark>();

            /// <summary>Сквозной порядок столбцов «⌀12 A500C -И» и т. п.</summary>
            public List<string> Columns = new List<string>();

            /// <summary>Таблица для экрана: марка элемента × столбец «⌀…».</summary>
            public DataTable MarkTable;

            /// <summary>Таблица для экрана: сводка по классам, диаметрам и видам.</summary>
            public DataTable SummaryTable;

            /// <summary>Предупреждения разбора (что не распознано и почему).</summary>
            public List<string> Warnings = new List<string>();

            /// <summary>Общая масса, кг.</summary>
            public double MassTotalKg;

            /// <summary>Общее количество, шт.</summary>
            public double CountTotal;

            /// <summary>Общая длина, пог.м.</summary>
            public double LengthTotalM;

            /// <summary>Число позиций.</summary>
            public int PositionCount
            {
                get { return Elements.Count; }
            }

            /// <summary>Заполнены ли данные.</summary>
            public bool HasData
            {
                get { return Elements != null && Elements.Count > 0; }
            }
        }

        #endregion

        #region Вход

        /// <summary>Считает выбранные спецификации.</summary>
        public static CalcResult Calculate(IEnumerable<ViewSchedule> schedules)
        {
            var result = new CalcResult();
            result.Elements = CalculateElements(schedules, result.Warnings);
            result.Elements = MergeEqualPositions(result.Elements);
            Refresh(result);
            return result;
        }

        /// <summary>
        /// Собирает результат из уже готовых элементов (например, из модели Revit).
        /// </summary>
        public static CalcResult BuildResult(IEnumerable<ECArmElement> elements,
            List<string> warnings = null, bool mergePositions = true)
        {
            var result = new CalcResult();
            if (warnings != null) result.Warnings = warnings;
            if (elements != null) result.Elements = elements.Where(x => x != null).ToList();
            if (mergePositions) result.Elements = MergeEqualPositions(result.Elements);
            Refresh(result);
            return result;
        }

        /// <summary>
        /// Пересчитывает таблицы и итоги (например, после смены
        /// <see cref="EArmElementConstants.SplitByKind"/>).
        /// </summary>
        public static void Refresh(CalcResult result)
        {
            if (result == null) return;
            if (result.Elements == null) result.Elements = new List<ECArmElement>();

            // сбрасываем кэш строк экспорта: количество могло измениться при
            // объединении одинаковых позиций, а имя столбца — при смене SplitByKind
            foreach (var element in result.Elements)
            {
                if (element != null) element._exportElements = null;
            }

            result.Columns = BuildColumns(result.Elements);
            result.Elements = SortElements(result.Elements, result.Columns);
            result.Marks = BuildMarks(result.Elements, result.Columns);

            result.MarkTable = BuildMarkTable(result.Marks, result.Columns);
            result.SummaryTable = BuildSummaryTable(result.Elements, result.Columns);

            result.MassTotalKg = Math.Round(result.Elements.Sum(x => x.MassAllKg), 2);
            result.CountTotal = result.Elements.Where(x => x.IncludeInQuantityTotals).Sum(x => x.Count);
            result.LengthTotalM = Math.Round(result.Elements.Sum(x => x.LengthAllM), 2);
        }

        /// <summary>
        /// Разбирает спецификации и возвращает строки арматуры.
        /// </summary>
        public static List<ECArmElement> CalculateElements(
            IEnumerable<ViewSchedule> schedules, List<string> warnings = null)
        {
            var elements = new List<ECArmElement>();
            if (warnings == null) warnings = new List<string>();
            if (schedules == null) return elements;

            foreach (var schedule in schedules)
            {
                if (schedule == null) continue;

                List<ECArmElement> parsed;
                try
                {
                    parsed = ParseSchedule(schedule, warnings);
                }
                catch (Exception ex)
                {
                    warnings.Add(string.Format("«{0}»: ошибка чтения — {1}", schedule.Name, ex.Message));
                    continue;
                }

                if (parsed.Count == 0)
                {
                    warnings.Add(string.Format(
                        "«{0}»: не найдено ни одной строки арматуры. " +
                        "Ожидаются колонки «Наименование» (⌀ и класс), «Кол-во», «Масса ед.».",
                        schedule.Name));
                }
                elements.AddRange(parsed);
            }

            return elements;
        }

        #endregion

        #region Разбор одной спецификации

        /// <summary>Разметка колонок разобранной спецификации.</summary>
        private sealed class ScheduleLayout
        {
            public int Name = -1;
            public int Qty = -1;
            public int Mass = -1;
            public int UnitMass = -1;
            public int TotalMass = -1;
            public int Position = -1;
            public int Designation = -1;

            /// <summary>0 — неизвестно, 1 — «Масса ед.», 2 — «Масса всего».</summary>
            public int MassKind = 0;

            public bool IsComplete
            {
                get { return Name >= 0 && Qty >= 0 && Mass >= 0; }
            }
        }

        internal static List<ECArmElement> ParseSchedule(ViewSchedule schedule, List<string> warnings)
        {
            TableData tableData = schedule.GetTableData();
            TableSectionData body = tableData.GetSectionData(SectionType.Body);

            int rows = body.NumberOfRows;
            int columns = body.NumberOfColumns;
            if (rows <= 0 || columns <= 0) return new List<ECArmElement>();

            var cells = new string[rows, columns];
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    cells[r, c] = SafeCell(schedule, SectionType.Body,
                        body.FirstRowNumber + r, body.FirstColumnNumber + c);
                }
            }

            ScheduleLayout layout = BuildLayout(schedule, tableData, cells, rows, columns);
            if (!layout.IsComplete)
            {
                warnings.Add(string.Format(
                    "«{0}»: не удалось определить колонки «Наименование / Кол-во / Масса ед.».",
                    schedule.Name));
                return new List<ECArmElement>();
            }

            return ParseRows(cells, rows, columns, layout, GetElementMark(schedule.Name),
                schedule.Name, warnings);
        }

        /// <summary>
        /// Разбирает уже прочитанное тело таблицы (без обращения к Revit API).
        /// Колонки определяются по содержимому — удобно для проверки на выгрузках.
        /// </summary>
        public static List<ECArmElement> ParseTable(
            string[,] cells, string mark, string scheduleName, List<string> warnings = null)
        {
            if (cells == null) return new List<ECArmElement>();

            int rows = cells.GetLength(0);
            int columns = cells.GetLength(1);
            if (rows <= 0 || columns <= 0) return new List<ECArmElement>();
            if (warnings == null) warnings = new List<string>();

            ScheduleLayout layout = DetectLayoutFromBody(cells, rows, columns);
            if (!layout.IsComplete) return new List<ECArmElement>();

            return ParseRows(cells, rows, columns, layout, mark, scheduleName, warnings);
        }

        private static List<ECArmElement> ParseRows(
            string[,] cells, int rows, int columns, ScheduleLayout layout,
            string mark, string scheduleName, List<string> warnings)
        {
            var result = new List<ECArmElement>();
            int skipped = 0;

            // Вид элемента по умолчанию — из имени спецификации («…_Гнутые» → изделие).
            EArmElementKind kind = EArmElementConstants.KindFromText(scheduleName);
            if (kind == EArmElementKind.None) kind = EArmElementKind.Izdelie;

            for (int r = 0; r < rows; r++)
            {
                // Строка-заголовок группы («Детали», «Стержни», «Каркасы») —
                // задаёт вид для всех следующих строк.
                EArmElementKind groupKind;
                if (TryReadGroupHeader(cells, r, columns, out groupKind))
                {
                    kind = groupKind;
                    continue;
                }

                string name = Clean(cells[r, layout.Name]);
                if (string.IsNullOrEmpty(name)) continue;
                if (IsTotalRowText(name)) continue;

                double qty;
                bool hasQty = TryParseNumber(cells[r, layout.Qty], out qty) && qty > 0;

                double mass;
                bool hasMass = TryParseNumber(cells[r, layout.Mass], out mass) && mass > 0;

                if (!hasQty || !hasMass)
                {
                    // Строка без количества и массы — заголовок, примечание, «1шт.»
                    // в шапке и т. п. Ошибкой считаем только частично заполненную.
                    if (hasQty || hasMass) skipped++;
                    continue;
                }

                string position = layout.Position >= 0 ? Clean(cells[r, layout.Position]) : string.Empty;

                double lengthMm;
                bool perMeter;
                if (!TryParseLength(name, out lengthMm, out perMeter)
                    && !TryParseLength(position, out lengthMm, out perMeter))
                {
                    lengthMm = 0;
                    perMeter = false;
                }

                // Арматура с диаметром и классом («⌀12 A500C … L=1980»).
                double diameter;
                string steelClass;
                bool isRebar = TryParseRebarName(name, out diameter, out steelClass);

                double massPerUnit = NormalizeUnitMass(mass, qty, isRebar ? diameter : 0,
                    lengthMm / 1000.0, layout.MassKind);

                var element = new ECArmElement
                {
                    Mark = mark,
                    ScheduleName = scheduleName,
                    Position = position,
                    Designation = layout.Designation >= 0 ? Clean(cells[r, layout.Designation]) : string.Empty,
                    Naimenovanie = name,
                    SteelClass = isRebar ? steelClass : string.Empty,
                    GosT = ParseGost(name),
                    DiameterMm = isRebar ? Math.Round(diameter, 2) : 0.0,
                    LengthMm = lengthMm,
                    IsPerMeter = perMeter,
                    Count = qty,
                    MassEdKg = Math.Round(massPerUnit, 6),
                    PublishedUnitMassKg = layout.UnitMass >= 0 &&
                        TryParseNumber(cells[r, layout.UnitMass], out double unitMass) ? (double?)unitMass : null,
                    PublishedTotalMassKg = layout.TotalMass >= 0 &&
                        TryParseNumber(cells[r, layout.TotalMass], out double totalMass) ? (double?)totalMass : null,
                    Kind = EArmElementConstants.KindFromText(name) == EArmElementKind.Zakladnoe
                        ? EArmElementKind.Zakladnoe : kind,
                    // Состав арматуры неизвестен («Каркас плоский КР1, L=п.м») —
                    // считаем позицию отдельным типоразмером со своим столбцом.
                    IsNamed = !isRebar,
                };

                if (element.IsValid) result.Add(element);
                else skipped++;
            }

            if (skipped > 0 && warnings != null)
            {
                warnings.Add(string.Format("«{0}»: пропущено строк — {1}.", scheduleName, skipped));
            }

            return result;
        }

        /// <summary>
        /// Определяет вид элемента по строке-заголовку группы внутри тела таблицы.
        /// Строка считается заголовком, если в ней нет ни одного имени арматуры,
        /// ни одного числа (у данных всегда есть количество и масса),
        /// но есть текст вида «Детали», «Стержни», «Каркасы», «Изделия», «Сетки».
        /// </summary>
        private static bool TryReadGroupHeader(
            string[,] cells, int row, int columns, out EArmElementKind kind)
        {
            kind = EArmElementKind.None;

            EArmElementKind found = EArmElementKind.None;
            for (int c = 0; c < columns; c++)
            {
                string text = Clean(cells[row, c]);
                if (string.IsNullOrEmpty(text)) continue;
                if (IsTotalRowText(text)) return false;

                double diameter;
                string steelClass;
                if (TryParseRebarName(text, out diameter, out steelClass))
                {
                    // В строке есть арматура — это не заголовок группы.
                    return false;
                }

                double number;
                if (TryParseNumber(text, out number) && number > 0)
                {
                    // В заголовке группы чисел не бывает, а в данных («КР1», «592») — бывают.
                    return false;
                }

                if (found == EArmElementKind.None)
                {
                    EArmElementKind candidate = EArmElementConstants.KindFromText(text);
                    if (candidate != EArmElementKind.None) found = candidate;
                }
            }

            if (found == EArmElementKind.None) return false;

            kind = found;
            return true;
        }

        /// <summary>
        /// Склеивает полностью совпадающие позиции (одна и та же арматура,
        /// попавшая в несколько выбранных спецификаций), чтобы не задваивать ВРС.
        /// Масса единицы должна совпадать — иначе строки считаются разными.
        /// </summary>
        public static List<ECArmElement> MergeEqualPositions(IEnumerable<ECArmElement> elements)
        {
            var result = new List<ECArmElement>();
            if (elements == null) return result;

            var index = new Dictionary<string, ECArmElement>(StringComparer.Ordinal);

            foreach (var element in elements)
            {
                if (element == null) continue;

                string key = string.Join("|", new[]
                {
                    element.Mark ?? string.Empty,
                    element.ReportMark ?? string.Empty,
                    element.Position ?? string.Empty,
                    element.Naimenovanie ?? string.Empty,
                    element.Kind.ToString(),
                    element.IncludeInQuantityTotals.ToString(),
                    element.MassEdKg.ToString("0.######", CultureInfo.InvariantCulture),
                });

                ECArmElement existing;
                if (index.TryGetValue(key, out existing))
                {
                    existing.Count += element.Count;
                    continue;
                }

                index[key] = element;
                result.Add(element);
            }

            return result;
        }

        #endregion

        #region Определение колонок

        /// <summary>
        /// Определяет колонки: по заголовкам, а при их отсутствии — по содержимому тела.
        /// </summary>
        private static ScheduleLayout BuildLayout(
            ViewSchedule schedule, TableData tableData, string[,] cells, int rows, int columns)
        {
            ScheduleLayout layout = ReadLayoutFromHeader(schedule, tableData, columns);
            ScheduleLayout bodyLayout = DetectLayoutFromBody(cells, rows, columns);

            if (bodyLayout.Name >= 0)
            {
                if (layout.Name < 0 || CountRebarRows(cells, rows, layout.Name) == 0)
                {
                    layout.Name = bodyLayout.Name;
                }
            }

            if (layout.Qty < 0) layout.Qty = bodyLayout.Qty;
            if (layout.Mass < 0)
            {
                layout.Mass = bodyLayout.Mass;
                layout.MassKind = bodyLayout.MassKind;
            }
            if (layout.UnitMass < 0) layout.UnitMass = bodyLayout.UnitMass;
            if (layout.TotalMass < 0) layout.TotalMass = bodyLayout.TotalMass;
            if (layout.Position < 0) layout.Position = bodyLayout.Position;
            if (layout.Designation < 0) layout.Designation = bodyLayout.Designation;

            // В типовой форме между «Поз.» и «Наименование» стоит «Обозначение».
            if (layout.Designation < 0 && layout.Position >= 0 && layout.Name == layout.Position + 2)
                layout.Designation = layout.Position + 1;

            return layout;
        }

        /// <summary>Ищет колонки по тексту заголовков (если они есть).</summary>
        private static ScheduleLayout ReadLayoutFromHeader(
            ViewSchedule schedule, TableData tableData, int bodyColumnCount)
        {
            var layout = new ScheduleLayout();

            TableSectionData header;
            try
            {
                header = tableData.GetSectionData(SectionType.Header);
            }
            catch
            {
                return layout;
            }
            if (header == null) return layout;

            int headerRows = header.NumberOfRows;
            int headerColumns = header.NumberOfColumns;
            int plainMass = -1;

            for (int r = 0; r < headerRows; r++)
            {
                for (int c = 0; c < headerColumns; c++)
                {
                    if (c >= bodyColumnCount) continue;
                    string text = Clean(SafeCell(schedule, SectionType.Header,
                        header.FirstRowNumber + r, header.FirstColumnNumber + c));
                    if (string.IsNullOrEmpty(text)) continue;
                    string lower = text.ToLowerInvariant();

                    bool isMass = lower.IndexOf("масс", StringComparison.Ordinal) >= 0;

                    if (layout.Name < 0 && !isMass
                        && (lower.IndexOf("наимен", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("назван", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("эскиз", StringComparison.Ordinal) >= 0))
                    {
                        layout.Name = c;
                    }
                    if (layout.Position < 0 && !isMass
                        && (lower.IndexOf("позиц", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("поз.", StringComparison.Ordinal) >= 0))
                    {
                        layout.Position = c;
                    }
                    if (layout.Designation < 0 && lower == "обозначение") layout.Designation = c;
                    if (layout.Qty < 0 && !isMass
                        && (lower.IndexOf("кол-во", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("количество", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("кол.", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("шт", StringComparison.Ordinal) >= 0))
                    {
                        layout.Qty = c;
                    }
                    if (isMass)
                    {
                        if (layout.UnitMass < 0 && IsUnitMassHeader(lower)) layout.UnitMass = c;
                        if (layout.TotalMass < 0 && IsTotalMassHeader(lower)) layout.TotalMass = c;
                        if (plainMass < 0 && IsPlainMassHeader(lower)) plainMass = c;
                    }

                    if (layout.Mass < 0 && isMass)
                    {
                        layout.Mass = c;
                        if (lower.IndexOf("ед", StringComparison.Ordinal) >= 0) layout.MassKind = 1;
                        else if (IsTotalMassHeader(lower))
                            layout.MassKind = 2;
                        else layout.MassKind = 0;
                    }
                }
            }

            if (layout.TotalMass < 0 && layout.UnitMass >= 0 && plainMass != layout.UnitMass)
                layout.TotalMass = plainMass;
            return layout;
        }

        private static bool IsUnitMassHeader(string header) =>
            header.IndexOf("ед", StringComparison.Ordinal) >= 0;

        private static bool IsPlainMassHeader(string header) =>
            header == "масса" || header == "масса, кг" || header == "масса (кг)" || header == "масса кг";

        private static bool IsTotalMassHeader(string header) =>
            header.IndexOf("общ", StringComparison.Ordinal) >= 0 ||
            header.IndexOf("всего", StringComparison.Ordinal) >= 0 ||
            header.IndexOf("итог", StringComparison.Ordinal) >= 0 ||
            header.IndexOf("сумм", StringComparison.Ordinal) >= 0;

        /// <summary>Определяет колонки по содержимому тела спецификации (заголовки не нужны).</summary>
        private static ScheduleLayout DetectLayoutFromBody(string[,] cells, int rows, int columns)
        {
            // 1) сначала пробуем найти строку-шапку внутри тела
            //    (выгрузки «ручных» спецификаций пишут её как обычную строку)
            ScheduleLayout layout = DetectLayoutFromHeaderRows(cells, rows, columns);

            // 2) имя колонки — по содержимому, если шапка не помогла
            if (layout.Name < 0)
            {
                layout.Name = DetectNameColumn(cells, rows, columns);
            }
            if (layout.Name < 0) return layout;

            // Числовые колонки: сначала справа от «Наименования», иначе слева.
            var numeric = new List<int>();
            for (int c = layout.Name + 1; c < columns; c++)
            {
                if (IsNumericColumn(cells, rows, c)) numeric.Add(c);
            }
            if (numeric.Count == 0)
            {
                for (int c = 0; c < layout.Name; c++)
                {
                    if (IsNumericColumn(cells, rows, c)) numeric.Add(c);
                }
            }
            if (numeric.Count == 0) return layout;

            // «Кол-во» — первая целочисленная числовая колонка.
            int qty = numeric[0];
            foreach (int c in numeric)
            {
                double integerShare;
                IsNumericColumn(cells, rows, c, out integerShare);
                if (integerShare >= 0.5)
                {
                    qty = c;
                    break;
                }
            }
            if (layout.Qty < 0) layout.Qty = qty;

            // «Масса» — следующая числовая после «Кол-ва», иначе ближайшая перед ним.
            if (layout.Mass < 0)
            {
                int mass = -1;
                foreach (int c in numeric)
                {
                    if (c > qty)
                    {
                        mass = c;
                        break;
                    }
                }
                if (mass < 0)
                {
                    for (int i = numeric.Count - 1; i >= 0; i--)
                    {
                        if (numeric[i] != qty)
                        {
                            mass = numeric[i];
                            break;
                        }
                    }
                }
                layout.Mass = mass;
                layout.MassKind = 0;
            }

            if (layout.Position < 0) layout.Position = DetectPositionColumn(cells, rows, layout.Name);
            if (layout.Designation < 0 && layout.Position >= 0 && layout.Name == layout.Position + 2)
                layout.Designation = layout.Position + 1;
            return layout;
        }

        /// <summary>
        /// Ищет строку с заголовками колонок («Поз. | Наименование | Кол. | Масса…»)
        /// в первых строках тела — так выглядят спецификации, у которых шапка
        /// нарисована вручную, а не секцией Header.
        /// </summary>
        private static ScheduleLayout DetectLayoutFromHeaderRows(string[,] cells, int rows, int columns)
        {
            var layout = new ScheduleLayout();

            int scan = Math.Min(rows, 8);
            for (int r = 0; r < scan; r++)
            {
                int name = -1, qty = -1, mass = -1, unitMass = -1, totalMass = -1, plainMass = -1;
                int position = -1, designation = -1, massKind = 0;

                for (int c = 0; c < columns; c++)
                {
                    string text = Clean(cells[r, c]);
                    if (string.IsNullOrEmpty(text)) continue;

                    string lower = text.ToLowerInvariant();
                    bool isMass = lower.IndexOf("масс", StringComparison.Ordinal) >= 0;
                    if (lower == "обозначение") designation = c;

                    if (name < 0 && !isMass
                        && (lower.IndexOf("наимен", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("назван", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("эскиз", StringComparison.Ordinal) >= 0))
                    {
                        name = c;
                    }
                    if (position < 0 && !isMass
                        && (lower.IndexOf("позиц", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("поз.", StringComparison.Ordinal) >= 0))
                    {
                        position = c;
                    }
                    if (qty < 0 && !isMass
                        && (lower.IndexOf("кол-во", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("количество", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("кол.", StringComparison.Ordinal) >= 0
                            || lower.IndexOf("шт", StringComparison.Ordinal) >= 0))
                    {
                        qty = c;
                    }
                    if (isMass)
                    {
                        if (unitMass < 0 && IsUnitMassHeader(lower)) unitMass = c;
                        if (totalMass < 0 && IsTotalMassHeader(lower)) totalMass = c;
                        if (plainMass < 0 && IsPlainMassHeader(lower)) plainMass = c;
                    }

                    if (mass < 0 && isMass)
                    {
                        mass = c;
                        if (lower.IndexOf("ед", StringComparison.Ordinal) >= 0) massKind = 1;
                        else if (IsTotalMassHeader(lower))
                            massKind = 2;
                    }
                }

                if (name >= 0 && qty >= 0 && mass >= 0)
                {
                    layout.Name = name;
                    layout.Qty = qty;
                    layout.Mass = mass;
                    layout.MassKind = massKind;
                    layout.UnitMass = unitMass;
                    layout.TotalMass = totalMass < 0 && unitMass >= 0 && plainMass != unitMass ? plainMass : totalMass;
                    layout.Position = position;
                    layout.Designation = designation;
                    return layout;
                }
            }

            return layout;
        }

        /// <summary>
        /// Колонка «Наименование»: сначала по максимальному числу имён арматуры
        /// («⌀12 A500C …»). Если таких имён нет (каркасы, закладные), берём
        /// текстовую колонку, где чаще встречаются слова «Каркас»/«Сетка»/«Деталь»,
        /// иначе — самую «длиннотекстовую».
        /// </summary>
        private static int DetectNameColumn(string[,] cells, int rows, int columns)
        {
            int best = -1;
            int bestCount = 0;

            for (int c = 0; c < columns; c++)
            {
                int count = CountRebarRows(cells, rows, c);
                if (count > bestCount)
                {
                    bestCount = count;
                    best = c;
                }
            }

            if (bestCount > 0) return best;

            // Имён с диаметром нет — ищем текстовую колонку-наименование.
            int bestKindColumn = -1;
            int bestKindHits = 0;
            int bestLengthColumn = -1;
            double bestAverage = 0;

            for (int c = 0; c < columns; c++)
            {
                if (IsNumericColumn(cells, rows, c)) continue;

                int filled = 0;
                int kindHits = 0;
                int totalLength = 0;

                for (int r = 0; r < rows; r++)
                {
                    string text = Clean(cells[r, c]);
                    if (string.IsNullOrEmpty(text)) continue;
                    if (IsTotalRowText(text)) continue;
                    if (IsPureNumber(text)) continue;

                    filled++;
                    totalLength += text.Length;
                    if (EArmElementConstants.KindFromText(text) != EArmElementKind.None) kindHits++;
                }

                if (filled == 0) continue;

                double average = (double)totalLength / filled;

                if (kindHits > bestKindHits)
                {
                    bestKindHits = kindHits;
                    bestKindColumn = c;
                }
                if (average > bestAverage)
                {
                    bestAverage = average;
                    bestLengthColumn = c;
                }
            }

            if (bestKindHits > 0) return bestKindColumn;

            // совсем без подсказок: колонка с самыми длинными текстами
            return bestAverage >= 8 ? bestLengthColumn : -1;
        }

        private static int CountRebarRows(string[,] cells, int rows, int column)
        {
            if (column < 0) return 0;
            int count = 0;
            for (int r = 0; r < rows; r++)
            {
                double diameter;
                string steelClass;
                if (TryParseRebarName(cells[r, column], out diameter, out steelClass)) count++;
            }
            return count;
        }

        private static bool IsNumericColumn(string[,] cells, int rows, int column)
        {
            double integerShare;
            return IsNumericColumn(cells, rows, column, out integerShare);
        }

        /// <summary>
        /// Ячейка — «чистое» число, без букв. «592» → true, «504 шт» → false,
        /// «КР1» → false (иначе обозначения позиций считались бы числами).
        /// </summary>
        private static bool IsPureNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            foreach (char c in text)
            {
                if (char.IsDigit(c) || c == ' ' || c == '.' || c == ',' || c == '-' || c == '+')
                {
                    continue;
                }
                return false;
            }

            double value;
            return TryParseNumber(text, out value);
        }

        /// <summary>Колонка числовая, если ≥60% заполненных ячеек — числа.</summary>
        private static bool IsNumericColumn(string[,] cells, int rows, int column, out double integerShare)
        {
            integerShare = 0;
            int filled = 0;
            int numeric = 0;
            int integers = 0;

            for (int r = 0; r < rows; r++)
            {
                string text = Clean(cells[r, column]);
                if (string.IsNullOrEmpty(text)) continue;
                if (IsTotalRowText(text)) continue;

                filled++;
                double value;
                if (TryParseNumber(text, out value))
                {
                    numeric++;
                    if (Math.Abs(value - Math.Round(value)) < 1e-9) integers++;
                }
            }

            if (filled == 0 || numeric * 5 < filled * 3) return false;

            integerShare = (double)integers / numeric;
            return true;
        }

        /// <summary>
        /// Текстовая колонка слева от «Наименования» — позиция/марка стержня.
        /// Предпочитаем короткие подписи («КР1», «12-М1»), а не длинные обозначения
        /// вида «2023-14-0-1-1.3-КЖ1.И-КР1».
        /// </summary>
        private static int DetectPositionColumn(string[,] cells, int rows, int columnName)
        {
            int nearestText = -1;
            int nearestShort = -1;

            for (int c = columnName - 1; c >= 0; c--)
            {
                int filled = 0;
                int text = 0;
                int totalLength = 0;

                for (int r = 0; r < rows; r++)
                {
                    string text2 = Clean(cells[r, c]);
                    if (string.IsNullOrEmpty(text2)) continue;
                    if (IsTotalRowText(text2)) continue;

                    filled++;
                    if (!IsPureNumber(text2))
                    {
                        text++;
                        totalLength += text2.Length;
                    }
                }

                if (filled == 0 || text * 2 < filled) continue;

                if (nearestText < 0) nearestText = c;

                double average = text > 0 ? (double)totalLength / text : 0;
                if (average <= 12 && nearestShort < 0) nearestShort = c;
            }

            return nearestShort >= 0 ? nearestShort : nearestText;
        }

        /// <summary>Строка-итог внутри тела («Итого», «Всего», «В том числе»).</summary>
        public static bool IsTotalRowText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string lower = text.Trim().ToLowerInvariant();
            return lower.StartsWith("итого", StringComparison.Ordinal)
                || lower.StartsWith("всего", StringComparison.Ordinal)
                || lower.StartsWith("в том числе", StringComparison.Ordinal)
                || lower.StartsWith("в т.ч", StringComparison.Ordinal)
                || lower == "итог";
        }

        #endregion

        #region Масса

        /// <summary>
        /// Приводит число из колонки «Масса» к массе единицы.
        /// <para>Если в шапке явно написано «Масса ед.» — берём как есть; если «Масса всего» —
        /// делим на количество. Если шапки нет, проверяем геометрию: масса единицы ≈
        /// (длина из «L=...») × 0,006165·d². Когда значение ближе к «всему» — делим на количество.</para>
        /// </summary>
        private static double NormalizeUnitMass(
            double mass, double qty, double diameter, double lengthM, int massKind)
        {
            if (massKind == 1) return mass;
            if (massKind == 2) return mass / qty;

            if (qty > 1.5 && lengthM > 0.05 && diameter > 0)
            {
                double kgPerMeter = EArmElementConstants.MassPerMeterKg(diameter);
                double expectedTotal = kgPerMeter * lengthM * qty;
                if (expectedTotal > 0)
                {
                    double delta = Math.Abs(mass - expectedTotal);
                    if (delta <= expectedTotal * 0.3)
                    {
                        return mass / qty;
                    }
                }
            }

            return mass;
        }

        private static readonly Regex LengthRegex = new Regex(
            @"L\s*=\s*(\d{2,7})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex GostRegex = new Regex(
            @"ГОСТ\s*([0-9]{1,5}(?:[.\-][0-9]{1,4})*)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Длина элемента из наименования или позиции:
        /// «L=1980» → 1980 мм; «п.м» → 1000 мм (и признак «в погонных метрах»).
        /// </summary>
        public static bool TryParseLength(string text, out double lengthMm, out bool perMeter)
        {
            lengthMm = 0;
            perMeter = false;
            if (string.IsNullOrWhiteSpace(text)) return false;

            Match match = LengthRegex.Match(text);
            if (match.Success)
            {
                int mm;
                if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out mm) && mm > 0)
                {
                    lengthMm = mm;
                    return true;
                }
            }

            if (text.IndexOf("п.м", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("пог.м", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("пог м", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                lengthMm = 1000.0;
                perMeter = true;
                return true;
            }

            return false;
        }

        /// <summary>Длина в метрах (совместимый вход).</summary>
        public static bool TryParseLengthM(string text, out double lengthM)
        {
            double lengthMm;
            bool perMeter;
            bool ok = TryParseLength(text, out lengthMm, out perMeter);
            lengthM = lengthMm / 1000.0;
            return ok;
        }

        /// <summary>Стандарт из наименования: «ГОСТ 34028-2016».</summary>
        public static string ParseGost(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            Match match = GostRegex.Match(text);
            if (!match.Success) return string.Empty;
            return "ГОСТ " + match.Groups[1].Value;
        }

        #endregion

        #region Парсинг имён и чисел

        // «⌀20 A500C …», «∅12 A240 …», «12 А500С …», «12A500C», «A-III»
        // Хвост класса ограничен (C/С или старая запись I/II/III/IV/V), чтобы
        // «A240 ГОСТ 34028-2016» не превращалось в класс «A240ГОС».
        private static readonly Regex RebarNameRegex = new Regex(
            @"(?<diam>\d{1,3}(?:[.,]\d+)?)\s*(?<cls>(?:[AА]\s?\d{2,4}(?:\s?[CС])?|[AА]\s?(?:III|II|IV|I|V)))(?![A-ZА-Я0-9])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Только диаметр: «⌀12 …», «12 …»
        private static readonly Regex DiameterOnlyRegex = new Regex(
            @"[⌀∅ØøΦφ]\s*(\d{1,3}(?:[.,]\d+)?)",
            RegexOptions.Compiled);

        /// <summary>
        /// Разбирает наименование арматуры: диаметр в мм и класс стали.
        /// Если класс в наименовании не указан, возвращает пустой класс.
        /// </summary>
        public static bool TryParseRebarName(string name, out double diameter, out string steelClass)
        {
            diameter = 0;
            steelClass = string.Empty;
            if (string.IsNullOrWhiteSpace(name)) return false;

            Match match = RebarNameRegex.Match(name);
            if (match.Success)
            {
                if (!double.TryParse(match.Groups["diam"].Value.Replace(',', '.'),
                    NumberStyles.Float, CultureInfo.InvariantCulture, out diameter))
                {
                    return false;
                }

                steelClass = EArmElementConstants.NormalizeClass(match.Groups["cls"].Value);
                return diameter > 0 && diameter <= 200;
            }

            // Класс не указан, но диаметр есть — «⌀12».
            match = DiameterOnlyRegex.Match(name);
            if (!match.Success) return false;

            if (!double.TryParse(match.Groups[1].Value.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out diameter))
            {
                return false;
            }

            steelClass = string.Empty;
            return diameter > 0 && diameter <= 200;
        }

        /// <summary>
        /// Разбирает число из ячейки: «2 964,45», «1 234.5», «504 шт», «2,84» → double.
        /// Возвращает false для текста, где числа перемешаны с буквами/дефисами («12-3180»).
        /// </summary>
        public static bool TryParseNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            string source = text.Replace('\u00A0', ' ').Trim();
            var builder = new StringBuilder(source.Length);
            foreach (char c in source)
            {
                if (char.IsDigit(c) || c == '.' || c == ',' || c == '-' || c == '+')
                {
                    builder.Append(c == ',' ? '.' : c);
                }
            }

            string clean = builder.ToString();
            if (string.IsNullOrEmpty(clean) || clean == "." || clean == "-" || clean == "+") return false;

            // «12-3180» и подобные обозначения — не число.
            int minusIndex = clean.IndexOf('-', 1);
            if (clean[0] == '-' || minusIndex > 0) return false;

            return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static string SafeCell(ViewSchedule schedule, SectionType sectionType, int row, int column)
        {
            try
            {
                return schedule.GetCellText(sectionType, row, column) ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace('\u00A0', ' ').Trim();
        }

        /// <summary>
        /// Марка элемента из имени спецификации: «21_Стм1_Прямые» → «Стм1».
        /// Отбрасывается числовой префикс и известные хвосты (Прямые/Гнутые/Фоновая/ВРС…).
        /// </summary>
        public static string GetElementMark(string scheduleName)
        {
            if (string.IsNullOrWhiteSpace(scheduleName)) return string.Empty;

            var parts = scheduleName
                .Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .ToList();

            if (parts.Count > 0 && parts[0].All(char.IsDigit)) parts.RemoveAt(0);

            string[] stopWords =
            {
                "ВРС", "Прямые", "Гнутые", "Фоновая", "Стержни", "Детали",
                "Изделия", "Арматура", "Спецификация", "Ведомость"
            };

            while (parts.Count > 1)
            {
                string last = parts[parts.Count - 1];
                bool isStop = false;
                foreach (string word in stopWords)
                {
                    if (last.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        isStop = true;
                        break;
                    }
                }
                if (!isStop) break;
                parts.RemoveAt(parts.Count - 1);
            }

            return parts.Count > 0 ? string.Join("_", parts) : scheduleName.Trim();
        }

        #endregion

        #region Столбцы и таблицы

        private static readonly Regex SteelClassNumber = new Regex(@"[0-9]+", RegexOptions.Compiled);

        /// <summary>Описание столбца «⌀12 A500C -И».</summary>
        private sealed class ColumnInfo
        {
            public string Name;
            public string SteelClass;
            public int ClassNumber;
            public double DiameterMm;
            public int Group;
        }

        /// <summary>
        /// Столбцы арматурных изделий, затем каркасов и закладных.
        /// В каждой группе класс стали убывает, диаметр внутри класса возрастает.
        /// Позиции без разбивки по диаметрам идут в конце.
        /// </summary>
        private static List<string> BuildColumns(List<ECArmElement> elements)
        {
            var infos = new Dictionary<string, ColumnInfo>(StringComparer.Ordinal);

            foreach (var element in elements)
            {
                if (element == null) continue;
                string name = element.ColumnName;

                if (!infos.ContainsKey(name))
                {
                    bool isNamed = element.IsNamed || element.DiameterMm <= 0;
                    bool isFrameOrInsert = (element.SplitByKind ?? EArmElementConstants.SplitByKind)
                        && (element.Kind == EArmElementKind.Karkas || element.Kind == EArmElementKind.Zakladnoe);
                    string steelClass = isNamed ? string.Empty : EArmElementConstants.NormalizeClass(element.SteelClass);
                    int.TryParse(SteelClassNumber.Match(steelClass).Value, NumberStyles.None,
                        CultureInfo.InvariantCulture, out int classNumber);
                    infos.Add(name, new ColumnInfo
                    {
                        Name = name,
                        SteelClass = steelClass,
                        ClassNumber = classNumber,
                        DiameterMm = isNamed ? 0 : Math.Round(element.DiameterMm, 2),
                        Group = isNamed ? 2 : isFrameOrInsert ? 1 : 0,
                    });
                }
            }

            return infos.Values
                .OrderBy(i => i.Group)
                .ThenByDescending(i => i.ClassNumber)
                .ThenByDescending(i => i.SteelClass, StringComparer.Ordinal)
                .ThenBy(i => i.DiameterMm)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .Select(i => i.Name)
                .ToList();
        }

        /// <summary>Порядок строк: столбец, затем позиция (как в примере ВРС).</summary>
        private static List<ECArmElement> SortElements(
            List<ECArmElement> elements, List<string> columns)
        {
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < columns.Count; i++) order[columns[i]] = i;

            return elements
                .OrderBy(e =>
                {
                    int index;
                    return order.TryGetValue(e.ColumnName, out index) ? index : int.MaxValue;
                })
                .ThenBy(e => e.Position ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(e => e.Naimenovanie ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        private static List<ECArmElementMark> BuildMarks(
            List<ECArmElement> elements, List<string> columns)
        {
            var marks = new List<ECArmElementMark>();
            var indexByMark = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var element in elements)
            {
                if (element == null || !element.IsValid) continue;

                string key = element.ReportMark ?? (string.IsNullOrWhiteSpace(element.Mark)
                    ? (element.ScheduleName ?? string.Empty)
                    : element.Mark);

                int index;
                if (!indexByMark.TryGetValue(key, out index))
                {
                    index = marks.Count;
                    indexByMark[key] = index;

                    ECArmElementMark mark = ECArmElementMark.Create(key);
                    mark.ColumnsOrder = columns;
                    marks.Add(mark);
                }
                marks[index].Add(element);
            }

            // марки — по имени, чтобы порядок строк ВРС не зависел от порядка столбцов
            return marks
                .OrderBy(m => m.Mark, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Таблица «марка × столбец» с итоговой строкой.</summary>
        private static DataTable BuildMarkTable(List<ECArmElementMark> marks, List<string> columns)
        {
            var table = new DataTable();
            if (marks == null || marks.Count == 0) return table;

            table.Columns.Add("Марка элемента", typeof(string));
            table.Columns.Add("Кол-во, шт", typeof(double));
            table.Columns.Add("Итого, пог.м", typeof(double));
            foreach (string column in columns) table.Columns.Add(column, typeof(double));
            table.Columns.Add("Всего, кг", typeof(double));

            foreach (var mark in marks)
            {
                DataRow row = table.NewRow();
                row["Марка элемента"] = mark.Mark;
                row["Кол-во, шт"] = mark.CountTotal;
                row["Итого, пог.м"] = mark.LengthTotalM;

                foreach (string column in columns)
                {
                    double value;
                    row[column] = mark.MassByColumn.TryGetValue(column, out value)
                        ? Math.Round(value, 2) : 0.0;
                }
                row["Всего, кг"] = mark.MassTotalKg;
                table.Rows.Add(row);
            }

            DataRow total = table.NewRow();
            total["Марка элемента"] = "ИТОГО";
            total["Кол-во, шт"] = marks.Sum(m => m.CountTotal);
            total["Итого, пог.м"] = Math.Round(marks.Sum(m => m.LengthTotalM), 2);
            foreach (string column in columns)
            {
                total[column] = Math.Round(marks.Sum(m =>
                {
                    double value;
                    return m.MassByColumn.TryGetValue(column, out value) ? value : 0.0;
                }), 2);
            }
            total["Всего, кг"] = Math.Round(marks.Sum(m => m.MassTotalKg), 2);
            table.Rows.Add(total);

            return table;
        }

        /// <summary>Сводка по классам, диаметрам и видам с долей от общей массы.</summary>
        private static DataTable BuildSummaryTable(List<ECArmElement> elements, List<string> columns)
        {
            var table = new DataTable();
            if (elements == null || elements.Count == 0) return table;

            table.Columns.Add("Обозначение", typeof(string));
            table.Columns.Add("Класс стали", typeof(string));
            table.Columns.Add("Диаметр, мм", typeof(double));
            table.Columns.Add("Вид", typeof(string));
            table.Columns.Add("Позиций", typeof(int));
            table.Columns.Add("Кол-во, шт", typeof(double));
            table.Columns.Add("Пог.м", typeof(double));
            table.Columns.Add("Масса, кг", typeof(double));
            table.Columns.Add("Доля, %", typeof(double));

            double totalMass = elements.Sum(e => e.MassAllKg);

            foreach (string column in columns)
            {
                var group = elements.Where(e => e.ColumnName == column).ToList();
                if (group.Count == 0) continue;

                var first = group[0];
                double mass = Math.Round(group.Sum(e => e.MassAllKg), 2);

                DataRow row = table.NewRow();
                row["Обозначение"] = column;
                row["Класс стали"] = first.SteelClass ?? string.Empty;
                row["Диаметр, мм"] = first.DiameterMm;
                row["Вид"] = first.KindName;
                row["Позиций"] = group.Count;
                row["Кол-во, шт"] = group.Where(e => e.IncludeInQuantityTotals).Sum(e => e.Count);
                row["Пог.м"] = Math.Round(group.Sum(e => e.LengthAllM), 2);
                row["Масса, кг"] = mass;
                row["Доля, %"] = totalMass > 0 ? Math.Round(mass / totalMass * 100.0, 1) : 0.0;
                table.Rows.Add(row);
            }

            DataRow total = table.NewRow();
            total["Обозначение"] = "ИТОГО";
            total["Класс стали"] = string.Empty;
            total["Диаметр, мм"] = DBNull.Value;
            total["Вид"] = string.Empty;
            total["Позиций"] = elements.Count;
            total["Кол-во, шт"] = elements.Where(e => e.IncludeInQuantityTotals).Sum(e => e.Count);
            total["Пог.м"] = Math.Round(elements.Sum(e => e.LengthAllM), 2);
            total["Масса, кг"] = Math.Round(totalMass, 2);
            total["Доля, %"] = totalMass > 0 ? 100.0 : 0.0;
            table.Rows.Add(total);

            return table;
        }

        #endregion
    }
}
