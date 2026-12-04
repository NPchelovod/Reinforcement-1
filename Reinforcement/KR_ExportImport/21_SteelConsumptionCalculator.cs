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
    /// Расчёт расхода стали по спецификациям Revit.
    /// <para>
    /// Каждая строка спецификации превращается в <see cref="ECElementArm"/>
    /// (одна позиция арматуры). Масса строки = «Кол-во» × «Масса ед.».
    /// </para>
    /// <para>
    /// Колонки ищутся сначала по заголовкам, а если заголовков нет (у спецификаций
    /// арматуры секция Header часто пустая) — по содержимому тела: колонка
    /// «Наименование» определяется по максимальному числу распознанных имён вида
    /// «⌀12 A500C ГОСТ 34028-2016 L=3180», затем правее ищутся числовые колонки
    /// «Кол-во» (целочисленная) и «Масса ед.».
    /// </para>
    /// </summary>
    public static class SteelConsumptionCalculator
    {
        #region Результат расчёта

        public class CalcResult
        {
            /// <summary>Разобранные строки спецификаций (одна строка = одна позиция арматуры).</summary>
            public List<ECElementArm> Elements = new List<ECElementArm>();

            /// <summary>Суммы по маркам элементов (для таблицы на экране и ВРС).</summary>
            public List<ECElementArmMark> Marks = new List<ECElementArmMark>();

            /// <summary>Таблица для отображения: марка элемента × класс/диаметр.</summary>
            public DataTable Table;

            /// <summary>Предупреждения разбора (что не распознано и почему).</summary>
            public List<string> Warnings = new List<string>();
        }

        #endregion

        #region Вход

        /// <summary>Считает выбранные спецификации.</summary>
        public static CalcResult Calculate(IEnumerable<ViewSchedule> schedules)
        {
            var result = new CalcResult();
            result.Elements = CalculateElements(schedules, result.Warnings);
            result.Marks = BuildMarks(result.Elements);
            result.Table = BuildTable(result.Marks);
            return result;
        }

        /// <summary>
        /// Разбирает спецификации и возвращает строки арматуры.
        /// </summary>
        public static List<ECElementArm> CalculateElements(
            IEnumerable<ViewSchedule> schedules, List<string> warnings = null)
        {
            var elements = new List<ECElementArm>();
            if (warnings == null) warnings = new List<string>();
            if (schedules == null) return elements;

            foreach (var schedule in schedules)
            {
                if (schedule == null) continue;

                List<ECElementArm> parsed;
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
            public int Position = -1;

            /// <summary>0 — неизвестно, 1 — «Масса ед.», 2 — «Масса всего».</summary>
            public int MassKind = 0;

            public bool IsComplete
            {
                get { return Name >= 0 && Qty >= 0 && Mass >= 0; }
            }
        }

        private static List<ECElementArm> ParseSchedule(ViewSchedule schedule, List<string> warnings)
        {
            TableData tableData = schedule.GetTableData();
            TableSectionData body = tableData.GetSectionData(SectionType.Body);

            int rows = body.NumberOfRows;
            int columns = body.NumberOfColumns;
            if (rows <= 0 || columns <= 0) return new List<ECElementArm>();

            var cells = new string[rows, columns];
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    cells[r, c] = SafeCell(schedule, SectionType.Body, r, c);
                }
            }

            ScheduleLayout layout = BuildLayout(schedule, tableData, cells, rows, columns);
            if (!layout.IsComplete)
            {
                warnings.Add(string.Format(
                    "«{0}»: не удалось определить колонки «Наименование / Кол-во / Масса ед.».",
                    schedule.Name));
                return new List<ECElementArm>();
            }

            return ParseRows(cells, rows, layout, GetElementMark(schedule.Name), schedule.Name, warnings);
        }

        /// <summary>
        /// Разбирает уже прочитанное тело таблицы (без обращения к Revit API).
        /// Колонки определяются по содержимому — удобно для проверки на выгрузках.
        /// </summary>
        public static List<ECElementArm> ParseTable(
            string[,] cells, string mark, string scheduleName, List<string> warnings = null)
        {
            if (cells == null) return new List<ECElementArm>();

            int rows = cells.GetLength(0);
            int columns = cells.GetLength(1);
            if (rows <= 0 || columns <= 0) return new List<ECElementArm>();
            if (warnings == null) warnings = new List<string>();

            ScheduleLayout layout = DetectLayoutFromBody(cells, rows, columns);
            if (!layout.IsComplete) return new List<ECElementArm>();

            return ParseRows(cells, rows, layout, mark, scheduleName, warnings);
        }

        private static List<ECElementArm> ParseRows(
            string[,] cells, int rows, ScheduleLayout layout,
            string mark, string scheduleName, List<string> warnings)
        {
            var result = new List<ECElementArm>();
            int skipped = 0;

            for (int r = 0; r < rows; r++)
            {
                string name = Clean(cells[r, layout.Name]);
                if (string.IsNullOrEmpty(name)) continue;
                if (IsTotalRowText(name)) continue;

                double diameter;
                string steelClass;
                if (!TryParseRebarName(name, out diameter, out steelClass))
                {
                    // Строки-заголовки групп («Детали», «Стержни») не считаем ошибкой,
                    // а вот строку с цифрами, но без диаметра/класса — считаем.
                    if (name.Any(char.IsDigit)) skipped++;
                    continue;
                }

                double qty;
                if (!TryParseNumber(cells[r, layout.Qty], out qty) || qty <= 0)
                {
                    skipped++;
                    continue;
                }

                double mass;
                if (!TryParseNumber(cells[r, layout.Mass], out mass) || mass <= 0)
                {
                    skipped++;
                    continue;
                }

                string position = layout.Position >= 0 ? Clean(cells[r, layout.Position]) : string.Empty;

                double lengthM;
                if (!TryParseLengthM(name, out lengthM) && !TryParseLengthM(position, out lengthM))
                {
                    lengthM = 0;
                }

                double massPerUnit = NormalizeUnitMass(mass, qty, diameter, lengthM, layout.MassKind);

                var element = new ECElementArm
                {
                    Mark = mark,
                    ScheduleName = scheduleName,
                    Position = position,
                    NameArm = name,
                    SteelClass = steelClass,
                    DiameterMm = Math.Round(diameter, 2),
                    Count = qty,
                    MassPerUnitKg = Math.Round(massPerUnit, 6)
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
        /// Определяет колонки: по заголовкам, а при их отсутствии — по содержимому тела.
        /// </summary>
        private static ScheduleLayout BuildLayout(
            ViewSchedule schedule, TableData tableData, string[,] cells, int rows, int columns)
        {
            ScheduleLayout layout = ReadLayoutFromHeader(schedule, tableData);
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
            if (layout.Position < 0) layout.Position = bodyLayout.Position;

            return layout;
        }

        /// <summary>Ищет колонки по тексту заголовков (если они есть).</summary>
        private static ScheduleLayout ReadLayoutFromHeader(ViewSchedule schedule, TableData tableData)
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

            for (int r = 0; r < headerRows; r++)
            {
                for (int c = 0; c < headerColumns; c++)
                {
                    string text = Clean(SafeCell(schedule, SectionType.Header, r, c));
                    if (string.IsNullOrEmpty(text)) continue;
                    string lower = text.ToLowerInvariant();

                    bool isMass = lower.Contains("масс");

                    if (layout.Name < 0 && !isMass
                        && (lower.Contains("наимен") || lower.Contains("назван") || lower.Contains("эскиз")))
                    {
                        layout.Name = c;
                    }
                    if (layout.Position < 0 && !isMass
                        && (lower.Contains("позиц") || lower.Contains("поз.")))
                    {
                        layout.Position = c;
                    }
                    if (layout.Qty < 0 && !isMass
                        && (lower.Contains("кол-во") || lower.Contains("количество")
                            || lower.Contains("кол.") || lower.Contains("шт")))
                    {
                        layout.Qty = c;
                    }
                    if (layout.Mass < 0 && isMass)
                    {
                        layout.Mass = c;
                        if (lower.Contains("ед")) layout.MassKind = 1;
                        else if (lower.Contains("общ") || lower.Contains("всего") || lower.Contains("итог"))
                            layout.MassKind = 2;
                        else layout.MassKind = 0;
                    }
                }
            }

            return layout;
        }

        /// <summary>Определяет колонки по содержимому тела спецификации (заголовки не нужны).</summary>
        private static ScheduleLayout DetectLayoutFromBody(string[,] cells, int rows, int columns)
        {
            var layout = new ScheduleLayout();

            layout.Name = DetectNameColumn(cells, rows, columns);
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
            layout.Qty = qty;

            // «Масса» — следующая числовая после «Кол-ва», иначе ближайшая перед ним.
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

            layout.Position = DetectPositionColumn(cells, rows, layout.Name);
            return layout;
        }

        /// <summary>Колонка с максимальным числом распознанных имён арматуры.</summary>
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

            return bestCount > 0 ? best : -1;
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

        /// <summary>Ближайшая текстовая колонка слева от «Наименования» — позиция/марка стержня.</summary>
        private static int DetectPositionColumn(string[,] cells, int rows, int columnName)
        {
            for (int c = columnName - 1; c >= 0; c--)
            {
                int filled = 0;
                int text = 0;

                for (int r = 0; r < rows; r++)
                {
                    string text2 = Clean(cells[r, c]);
                    if (string.IsNullOrEmpty(text2)) continue;
                    if (IsTotalRowText(text2)) continue;

                    filled++;
                    double value;
                    if (!TryParseNumber(text2, out value)) text++;
                }

                if (filled > 0 && text * 2 >= filled) return c;
            }

            return -1;
        }

        /// <summary>Строка-итог внутри тела («Итого», «Всего», «В том числе»).</summary>
        public static bool IsTotalRowText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string lower = text.Trim().ToLowerInvariant();
            return lower.StartsWith("итого") || lower.StartsWith("всего")
                || lower.StartsWith("в том числе") || lower.StartsWith("в т.ч")
                || lower == "итог";
        }

        #endregion

        #region Масса

        /// <summary>
        /// Приводит число из колонки «Масса» к массе единицы.
        /// <para>Если в шапке явно написано «Масса ед.» — берём как есть; если «Масса всего» —
        /// делим на количество. Если шапки нет, проверяем геометрию: масса единицы ≈
        /// (длина из «L=...» ) × 0,006165·d². Когда значение ближе к «всему» — делим на количество.</para>
        /// </summary>
        private static double NormalizeUnitMass(
            double mass, double qty, double diameter, double lengthM, int massKind)
        {
            if (massKind == 1) return mass;
            if (massKind == 2) return mass / qty;

            if (qty > 1.5 && lengthM > 0.05 && diameter > 0)
            {
                double kgPerMeter = 0.006165 * diameter * diameter;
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
            @"L\s*=\s*(\d{2,6})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Длина стержня из наименования («L=3180» → 3.18 м) или из позиции («12-3180»).</summary>
        public static bool TryParseLengthM(string text, out double lengthM)
        {
            lengthM = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;

            Match match = LengthRegex.Match(text);
            if (match.Success)
            {
                int mm;
                if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out mm) && mm > 0)
                {
                    lengthM = mm / 1000.0;
                    return true;
                }
            }

            if (text.IndexOf("п.м", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("пог.м", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                lengthM = 1.0;
                return true;
            }

            return false;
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

                steelClass = ECElementArm.NormalizeClass(match.Groups["cls"].Value);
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

        #region Таблица для экрана

        private static List<ECElementArmMark> BuildMarks(List<ECElementArm> elements)
        {
            var marks = new List<ECElementArmMark>();
            var indexByMark = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var element in elements)
            {
                if (element == null || !element.IsValid) continue;

                string key = string.IsNullOrWhiteSpace(element.Mark)
                    ? (element.ScheduleName ?? string.Empty)
                    : element.Mark;

                int index;
                if (!indexByMark.TryGetValue(key, out index))
                {
                    index = marks.Count;
                    indexByMark[key] = index;
                    marks.Add(ECElementArmMark.Create(key));
                }
                marks[index].Add(element);
            }

            return marks;
        }

        private static DataTable BuildTable(List<ECElementArmMark> marks)
        {
            var table = new DataTable();
            if (marks == null || marks.Count == 0) return table;

            var columnClass = new Dictionary<string, string>(StringComparer.Ordinal);
            var columnDiameter = new Dictionary<string, double>(StringComparer.Ordinal);
            var columnMass = new Dictionary<string, double>(StringComparer.Ordinal);
            var classMass = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

            foreach (var mark in marks)
            {
                foreach (var pair in mark.MassByColumn)
                {
                    double diameter;
                    string steelClass;
                    if (!ECElementArm.TryParseColumnName(pair.Key, out diameter, out steelClass)) continue;

                    columnClass[pair.Key] = steelClass;
                    columnDiameter[pair.Key] = diameter;
                    columnMass[pair.Key] = (columnMass.ContainsKey(pair.Key) ? columnMass[pair.Key] : 0)
                                           + pair.Value;
                    classMass[steelClass] = (classMass.ContainsKey(steelClass) ? classMass[steelClass] : 0)
                                            + pair.Value;
                }
            }

            var classes = classMass.Keys
                .OrderByDescending(c => classMass[c])
                .ThenBy(c => c, StringComparer.Ordinal)
                .ToList();

            var columns = columnMass.Keys
                .OrderBy(c => string.IsNullOrEmpty(columnClass[c]) ? 1 : 0)
                .ThenByDescending(c => classMass[columnClass[c]])
                .ThenBy(c => columnDiameter[c])
                .ThenBy(c => c, StringComparer.Ordinal)
                .ToList();

            var headerByColumn = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string column in columns)
            {
                headerByColumn[column] = string.Format(CultureInfo.InvariantCulture, "{0} ∅{1:0.##}",
                    columnClass[column], columnDiameter[column]);
            }

            table.Columns.Add("Марка элемента", typeof(string));
            foreach (string column in columns)
            {
                table.Columns.Add(headerByColumn[column], typeof(double));
            }
            foreach (string steelClass in classes)
            {
                table.Columns.Add(steelClass + " Итого", typeof(double));
            }
            table.Columns.Add("Всего", typeof(double));

            foreach (var mark in marks)
            {
                DataRow row = table.NewRow();
                row["Марка элемента"] = mark.Mark;

                double markTotal = 0;
                foreach (string column in columns)
                {
                    double value = mark.MassByColumn.ContainsKey(column) ? mark.MassByColumn[column] : 0;
                    row[headerByColumn[column]] = Math.Round(value, 2);
                    markTotal += value;
                }

                foreach (string steelClass in classes)
                {
                    double value = 0;
                    foreach (string column in columns)
                    {
                        if (string.Equals(columnClass[column], steelClass, StringComparison.OrdinalIgnoreCase))
                        {
                            value += mark.MassByColumn.ContainsKey(column) ? mark.MassByColumn[column] : 0;
                        }
                    }
                    row[steelClass + " Итого"] = Math.Round(value, 2);
                }

                row["Всего"] = Math.Round(markTotal, 2);
                table.Rows.Add(row);
            }

            if (marks.Count > 1)
            {
                DataRow totalRow = table.NewRow();
                totalRow["Марка элемента"] = "ИТОГО";

                foreach (string column in columns)
                {
                    double sum = 0;
                    foreach (var mark in marks)
                    {
                        if (mark.MassByColumn.ContainsKey(column)) sum += mark.MassByColumn[column];
                    }
                    totalRow[headerByColumn[column]] = Math.Round(sum, 2);
                }

                foreach (string steelClass in classes)
                {
                    double sum = 0;
                    foreach (var mark in marks)
                    {
                        foreach (var pair in mark.MassByColumn)
                        {
                            if (string.Equals(columnClass.ContainsKey(pair.Key) ? columnClass[pair.Key] : string.Empty,
                                steelClass, StringComparison.OrdinalIgnoreCase))
                            {
                                sum += pair.Value;
                            }
                        }
                    }
                    totalRow[steelClass + " Итого"] = Math.Round(sum, 2);
                }

                totalRow["Всего"] = Math.Round(marks.Sum(m => m.MassTotalKg), 2);
                table.Rows.Add(totalRow);
            }

            return table;
        }

        #endregion
    }
}
