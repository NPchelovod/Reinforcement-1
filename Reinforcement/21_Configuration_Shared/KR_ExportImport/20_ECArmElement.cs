using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    #region Вид арматурного элемента

    /// <summary>
    /// Вид арматурного элемента.
    /// От вида зависит суффикс столбца при экспорте:
    /// «-И» — арматурное изделие, «-К» — каркас, «-З» — закладное изделие.
    /// </summary>
    public enum EArmElementKind
    {
        /// <summary>Вид не определён.</summary>
        None = 0,

        /// <summary>Арматурное изделие (гнутая деталь) — столбец «⌀12 A500C -И».</summary>
        Izdelie = 1,

        /// <summary>Каркас — столбец «⌀12 A500C -К».</summary>
        Karkas = 2,

        /// <summary>Прямой стержень (фоновая арматура) — столбец «⌀12 A500C -И».</summary>
        Strizhen = 3,

        /// <summary>Сетка — столбец «⌀12 A500C -И».</summary>
        Setka = 4,

        /// <summary>Закладное изделие — столбец «⌀12 A500C -З».</summary>
        Zakladnoe = 5,
    }

    /// <summary>
    /// Константы и соглашения по наименованию арматуры (ГОСТ 34028-2016).
    /// </summary>
    public static class EArmElementConstants
    {
        /// <summary>Знак диаметра в наименовании и в шапке столбца.</summary>
        public const string DiameterPrefix = "⌀";

        public const string SuffixIzdelie = "-И";
        public const string SuffixKarkas = "-К";
        public const string SuffixZakladnoe = "-З";

        /// <summary>Прямой стержень — тоже арматурное изделие, поэтому «-И».</summary>
        public const string SuffixStrizhen = "-И";

        /// <summary>Сетка — арматурное изделие, поэтому «-И».</summary>
        public const string SuffixSetka = "-И";

        /// <summary>
        /// Разделять массу по видам элементов в столбцах экспорта:
        /// «⌀12 A500C -И», «⌀12 A500C -К», «⌀12 A500C -З».
        /// <para>false — столбцы только по диаметру и классу: «⌀12 A500C».</para>
        /// </summary>
        public static bool SplitByKind = true;

        /// <summary>Плотность стали, кг/м3.</summary>
        public const double SteelDensityKgM3 = 7850.0;

        /// <summary>Масса 1 погонного метра стержня, кг/м (по диаметру).</summary>
        public static double MassPerMeterKg(double diameterMm)
        {
            if (diameterMm <= 0) return 0;
            double areaM2 = Math.PI * diameterMm * diameterMm / 4.0 / 1e6;
            return areaM2 * SteelDensityKgM3;
        }

        /// <summary>Суффикс столбца по виду элемента.</summary>
        public static string KindSuffix(EArmElementKind kind)
        {
            switch (kind)
            {
                case EArmElementKind.Izdelie: return SuffixIzdelie;
                case EArmElementKind.Karkas: return SuffixKarkas;
                case EArmElementKind.Strizhen: return SuffixStrizhen;
                case EArmElementKind.Setka: return SuffixSetka;
                case EArmElementKind.Zakladnoe: return SuffixZakladnoe;
                default: return string.Empty;
            }
        }

        /// <summary>Русское название вида элемента (для экрана и экспорта).</summary>
        public static string KindName(EArmElementKind kind)
        {
            switch (kind)
            {
                case EArmElementKind.Izdelie: return "Изделие";
                case EArmElementKind.Karkas: return "Каркас";
                case EArmElementKind.Strizhen: return "Стержень";
                case EArmElementKind.Setka: return "Сетка";
                case EArmElementKind.Zakladnoe: return "Закладное изделие";
                default: return "Не определён";
            }
        }

        /// <summary>
        /// Определяет вид элемента по тексту: заголовку группы спецификации
        /// («Детали», «Стержни», «Каркасы»…) или по имени спецификации
        /// («21_Стм1_Гнутые», «21_Стм1_Прямые», «21_Стм1_Фоновая»).
        /// Возвращает <see cref="EArmElementKind.None"/>, если подсказок нет.
        /// </summary>
        public static EArmElementKind KindFromText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return EArmElementKind.None;

            string t = text.Trim().ToLowerInvariant();

            if (t.IndexOf("закладн", StringComparison.Ordinal) >= 0) return EArmElementKind.Zakladnoe;
            if (t.IndexOf("каркас", StringComparison.Ordinal) >= 0) return EArmElementKind.Karkas;
            if (t.IndexOf("сетк", StringComparison.Ordinal) >= 0) return EArmElementKind.Setka;

            if (t.IndexOf("стерж", StringComparison.Ordinal) >= 0
                || t.IndexOf("прут", StringComparison.Ordinal) >= 0
                || t.IndexOf("прям", StringComparison.Ordinal) >= 0
                || t.IndexOf("фонов", StringComparison.Ordinal) >= 0)
            {
                return EArmElementKind.Strizhen;
            }

            if (t.IndexOf("издел", StringComparison.Ordinal) >= 0
                || t.IndexOf("детал", StringComparison.Ordinal) >= 0
                || t.IndexOf("гнут", StringComparison.Ordinal) >= 0)
            {
                return EArmElementKind.Izdelie;
            }

            return EArmElementKind.None;
        }

        /// <summary>
        /// Приводит класс стали к единому виду: кириллические двойники латинице,
        /// лишние пробелы. «А500С» и «A500C» → «A500C».
        /// </summary>
        public static string NormalizeClass(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;

            string text = value.Trim().ToUpperInvariant();
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                switch (c)
                {
                    case 'А': builder.Append('A'); break;
                    case 'В': builder.Append('B'); break;
                    case 'С': builder.Append('C'); break;
                    case 'Е': builder.Append('E'); break;
                    case 'К': builder.Append('K'); break;
                    case 'М': builder.Append('M'); break;
                    case 'Н': builder.Append('H'); break;
                    case 'О': builder.Append('O'); break;
                    case 'Р': builder.Append('P'); break;
                    case 'Т': builder.Append('T'); break;
                    case 'Х': builder.Append('X'); break;
                    case 'У': builder.Append('Y'); break;
                    default: builder.Append(c); break;
                }
            }

            return builder.ToString().Trim();
        }

        /// <summary>
        /// Имя столбца в экспорте: «⌀12 A500C -И», «⌀16 A500C -К», «⌀8 A240 -И».
        /// Класс стали может быть пустым — тогда «⌀12 -И».
        /// </summary>
        public static string ColumnName(double diameterMm, string steelClass, EArmElementKind kind)
        {
            return ColumnName(diameterMm, steelClass, kind, null);
        }

        internal static string ColumnName(double diameterMm, string steelClass, EArmElementKind kind, bool? splitByKind)
        {
            var builder = new StringBuilder();
            builder.Append(DiameterPrefix);
            builder.Append(diameterMm.ToString("0.##", CultureInfo.InvariantCulture));

            string steel = NormalizeClass(steelClass);
            if (!string.IsNullOrEmpty(steel))
            {
                builder.Append(' ');
                builder.Append(steel);
            }

            if (splitByKind ?? SplitByKind)
            {
                string suffix = KindSuffix(kind);
                if (!string.IsNullOrEmpty(suffix))
                {
                    builder.Append(' ');
                    builder.Append(suffix);
                }
            }

            return builder.ToString();
        }

        /// <summary>
        /// Подпись столбца для позиции без диаметра и класса (каркас, закладная,
        /// «Каркас плоский КР1, L=п.м»): наименование без хвоста «, L=…».
        /// <para>«Каркас плоский КР1, L=п.м» → «Каркас плоский КР1».</para>
        /// </summary>
        public static string CleanColumnLabel(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;

            string text = name.Replace('\u00A0', ' ').Trim();

            int index = text.IndexOf("L=", StringComparison.OrdinalIgnoreCase);
            if (index > 0) text = text.Substring(0, index);

            text = text.Trim().TrimEnd(',', ';', ':', '-', ' ');

            // схлопываем повторные пробелы
            var builder = new StringBuilder(text.Length);
            bool previousSpace = false;
            foreach (char c in text)
            {
                if (c == ' ')
                {
                    if (!previousSpace) builder.Append(c);
                    previousSpace = true;
                }
                else
                {
                    builder.Append(c);
                    previousSpace = false;
                }
            }

            return builder.ToString().Trim();
        }
    }

    #endregion

    #region Один арматурный элемент

    /// <summary>
    /// Один арматурный элемент — позиция спецификации арматуры (аналог <see cref="ECWall"/>).
    /// <para>
    /// Один объект = одна строка спецификации: «12-М1 ⌀12 A500C ГОСТ 34028-2016 L=1980,
    /// кол-во 264, масса ед. 1,77 кг». Масса строки = кол-во × масса ед.
    /// </para>
    /// <para>
    /// <see cref="GetCalcData"/> отдаёт строку для <c>ExcelGroupExporter</c>
    /// (31_ExportToExcellBetter): у каждой строки свой набор столбцов, поэтому
    /// элементы разных диаметров расходятся по разным столбцам
    /// «⌀12 A500C -И», «⌀12 A500C -К» и суммируются в итоговой строке.
    /// </para>
    /// </summary>
    public class ECArmElement : IExportStringDoubleData
    {
        public string Designation { get; set; } = string.Empty;
        internal string ReportMark { get; set; }

        /// <summary>При разборе каркаса количество учитывается один раз.</summary>
        public bool IncludeInQuantityTotals { get; set; } = true;
        #region Данные элемента

        /// <summary>Марка элемента, например «Стм1» (из имени спецификации).</summary>
        public string Mark { get; set; } = string.Empty;

        /// <summary>Имя спецификации-источника, например «21_Стм1_Гнутые».</summary>
        public string ScheduleName { get; set; } = string.Empty;

        /// <summary>Позиция, например «12-М1».</summary>
        public string Position { get; set; } = string.Empty;

        /// <summary>Наименование, например «⌀12 A500C ГОСТ 34028-2016 L=1980».</summary>
        public string Naimenovanie { get; set; } = string.Empty;

        /// <summary>Класс стали, например «A500C».</summary>
        public string SteelClass { get; set; } = string.Empty;

        /// <summary>Стандарт, например «ГОСТ 34028-2016».</summary>
        public string GosT { get; set; } = string.Empty;

        /// <summary>Диаметр, мм.</summary>
        public double DiameterMm { get; set; }

        /// <summary>Длина одного элемента, мм. Для «L=п.м» — 1000 мм.</summary>
        public double LengthMm { get; set; } = 1000.0;

        /// <summary>true — элемент задан в погонных метрах («L=п.м»).</summary>
        public bool IsPerMeter { get; set; }

        /// <summary>Количество, шт (для «п.м» — погонные метры).</summary>
        public double Count { get; set; }

        /// <summary>Масса единицы, кг.</summary>
        public double MassEdKg { get; set; }

        /// <summary>
        /// Готовая масса строки, кг (2 знака). Задаётся, когда масса приходит
        /// из спецификации: тогда ВРС не пересчитывает «кол-во × масса ед.» заново,
        /// а берёт то же число, что и в спецификации — итоги совпадают до копейки.
        /// null — считать как обычно: <see cref="MassAllKg"/> = кол-во × масса ед.
        /// </summary>
        public double? MassOverrideKg { get; set; }

        internal double? PublishedUnitMassKg { get; set; }
        internal double? PublishedTotalMassKg { get; set; }

        /// <summary>Вид элемента (изделие / каркас / стержень / сетка).</summary>
        public EArmElementKind Kind { get; set; } = EArmElementKind.Izdelie;

        internal bool? SplitByKind { get; set; }

        /// <summary>
        /// Позиция без диаметра и класса стали: каркас, закладная деталь и т. п.
        /// («Каркас плоский КР1, L=п.м»). Состав арматуры неизвестен, поэтому
        /// такая позиция считается отдельным типоразмером и получает
        /// собственный столбец по наименованию.
        /// </summary>
        public bool IsNamed { get; set; }

        #endregion

        #region Производные величины

        /// <summary>Длина одного элемента, м.</summary>
        public double LengthM
        {
            get { return LengthMm / 1000.0; }
        }

        /// <summary>Масса всех элементов строки, кг = кол-во × масса ед.</summary>
        public double MassAllKg
        {
            get
            {
                if (MassOverrideKg.HasValue) return Math.Round(MassOverrideKg.Value, 2);
                return Math.Round(Count * MassEdKg, 2);
            }
        }

        /// <summary>Суммарная длина, пог.м = кол-во × длина, м.</summary>
        public double LengthAllM
        {
            get { return Math.Round(Count * LengthM, 2); }
        }

        /// <summary>Масса 1 погонного метра, кг/м.</summary>
        public double MassPerMeterKg
        {
            get { return LengthM > 0 ? MassEdKg / LengthM : 0; }
        }

        /// <summary>
        /// Признак изделия: true — арматурное изделие (столбец «-И»),
        /// false — каркас (столбец «-К»).
        /// </summary>
        public bool IsIzdelie
        {
            get
            {
                return Kind == EArmElementKind.Izdelie
                    || Kind == EArmElementKind.Setka;
            }
            set { Kind = value ? EArmElementKind.Izdelie : EArmElementKind.Karkas; }
        }

        /// <summary>Псевдоним <see cref="IsIzdelie"/> (как в постановке задачи).</summary>
        public bool IsIzdekie
        {
            get { return IsIzdelie; }
            set { IsIzdelie = value; }
        }

        /// <summary>Псевдоним <see cref="Position"/> (как в постановке задачи).</summary>
        public string Pozition
        {
            get { return Position; }
            set { Position = value; }
        }

        /// <summary>Русское название вида элемента.</summary>
        public string KindName
        {
            get { return EArmElementConstants.KindName(Kind); }
        }

        /// <summary>
        /// Имя столбца в ВРС:
        /// «⌀12 A500C -И» — для арматуры с диаметром и классом;
        /// «Каркас плоский КР1» — для позиций без ⌀/класса (отдельный типоразмер).
        /// </summary>
        public string ColumnName
        {
            get
            {
                if (IsNamed || DiameterMm <= 0) return NamedColumnName;
                return EArmElementConstants.ColumnName(DiameterMm, SteelClass, Kind, SplitByKind);
            }
        }

        /// <summary>
        /// Столбец для позиции без ⌀/класса — по наименованию без «, L=…».
        /// Если наименование пустое — по позиции.
        /// </summary>
        public string NamedColumnName
        {
            get
            {
                string label = EArmElementConstants.CleanColumnLabel(Naimenovanie);
                if (string.IsNullOrEmpty(label)) label = EArmElementConstants.CleanColumnLabel(Position);
                return label;
            }
        }

        /// <summary>Масса для столбца <see cref="ColumnName"/>, кг.</summary>
        public double ColumnMassKg
        {
            get { return MassAllKg; }
        }

        /// <summary>Строка пригодна для расчёта.</summary>
        public bool IsValid
        {
            get
            {
                if (Count <= 0 || MassEdKg <= 0) return false;
                if (DiameterMm > 0) return true;
                return IsNamed && !string.IsNullOrEmpty(NamedColumnName);
            }
        }

        /// <summary>Диаметр для показа: «—», если элемент задан без диаметра.</summary>
        public string DiameterText
        {
            get
            {
                return DiameterMm > 0
                    ? DiameterMm.ToString("0.##", CultureInfo.CurrentCulture)
                    : "—";
            }
        }

        /// <summary>Длина для показа: «—», если длина неизвестна.</summary>
        public string LengthText
        {
            get
            {
                return LengthMm > 0
                    ? LengthMm.ToString("0", CultureInfo.CurrentCulture)
                    : "—";
            }
        }

        #endregion

        #region Экспорт (аналог ECWall.GetCalcData)

        public string NameThisClass
        {
            get { return nameof(ECArmElement); }
        }

        public List<ExportElement> _exportElements { get; set; } = null;

        /// <summary>
        /// Строка выгрузки в Excel. Один объект — одна строка листа.
        /// <para>
        /// Кроме «паспортных» столбцов (позиция, наименование, кол-во, масса…)
        /// строка содержит один «свой» столбец «⌀12 A500C -И» с массой —
        /// он и суммируется внизу листа.
        /// </para>
        /// </summary>
        public List<ExportElement> GetCalcData(EExportConfig eExportConfig = EExportConfig.None)
        {
            if (_exportElements != null) { return _exportElements; }

            var data = new List<ExportElement>();
            data.AddRange(
                new List<ExportElement>()
                {
                    new ExportElement("Позиция", Position ?? string.Empty, data),

                    new ExportElement("Наименование", Naimenovanie ?? string.Empty, data),

                    new ExportElement("Марка", Mark ?? string.Empty, data),
                    new ExportElement("Спецификация", ScheduleName ?? string.Empty, data),
                    new ExportElement("Вид элемента", KindName, data),

                    new ExportElement("Класс стали", SteelClass ?? string.Empty, data),
                    new ExportElement("Стандарт", GosT ?? string.Empty, data),

                    new ExportElement("Диаметр, мм", DiameterMm, data) { SumItog = false },
                    new ExportElement("Длина, мм", LengthMm, data) { SumItog = false },

                    new ExportElement("Кол-во, шт", IncludeInQuantityTotals ? Count : 0, data),
                    new ExportElement("Масса ед., кг", MassEdKg, data) { SumItog = false },
                    new ExportElement("Масса, кг", MassAllKg, data),
                    new ExportElement("Итого, пог.м", LengthAllM, data),

                    // Свой столбец строки: именно он делает элементы
                    // разных диаметров/классов/видов разными столбцами.
                    new ExportElement(ColumnName, ColumnMassKg, data),
                }
            );

            _exportElements = data;
            return data;
        }

        #endregion

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0} {1} × {2:0.##} = {3:0.##} кг ({4})",
                Position, ColumnName, Count, MassAllKg, KindName);
        }
    }

    #endregion

    #region Марка элемента (группа арматурных элементов)

    /// <summary>
    /// Марка армирования («Стм1») — группа арматурных элементов.
    /// Экспортируется одной строкой ВРС: столбцы «⌀12 A500C -И» и т. д.,
    /// в конце — всего по марке.
    /// </summary>
    public class ECArmElementMark : IExportStringDoubleData
    {
        public string Mark { get; private set; } = string.Empty;

        /// <summary>Элементы марки.</summary>
        public List<ECArmElement> Elements { get; private set; } = new List<ECArmElement>();

        /// <summary>
        /// Общий (сквозной) порядок столбцов «⌀…», задаётся калькулятором,
        /// чтобы все строки ВРС шли в одном порядке.
        /// </summary>
        public List<string> ColumnsOrder { get; set; } = new List<string>();

        private Dictionary<string, double> _massByColumn;
        private Dictionary<string, double> _massByClass;

        public static ECArmElementMark Create(string mark)
        {
            return new ECArmElementMark { Mark = (mark ?? string.Empty).Trim() };
        }

        public void Add(ECArmElement element)
        {
            if (element == null) return;
            Elements.Add(element);
            _massByColumn = null;
            _massByClass = null;
        }

        #region Итоги

        /// <summary>Масса марки, кг.</summary>
        public double MassTotalKg
        {
            get { return Math.Round(Elements.Sum(x => x.MassAllKg), 2); }
        }

        /// <summary>Количество, шт.</summary>
        public double CountTotal
        {
            get { return Elements.Where(x => x.IncludeInQuantityTotals).Sum(x => x.Count); }
        }

        /// <summary>Суммарная длина, пог.м.</summary>
        public double LengthTotalM
        {
            get { return Math.Round(Elements.Sum(x => x.LengthAllM), 2); }
        }

        /// <summary>Число позиций (строк) в марке.</summary>
        public int PositionCount
        {
            get { return Elements.Count; }
        }

        /// <summary>Масса по столбцам «⌀12 A500C -И» → кг.</summary>
        public Dictionary<string, double> MassByColumn
        {
            get
            {
                if (_massByColumn == null)
                {
                    _massByColumn = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach (var element in Elements)
                    {
                        Accumulate(_massByColumn, element.ColumnName, element.MassAllKg);
                    }
                }
                return _massByColumn;
            }
        }

        /// <summary>Масса по классам стали.</summary>
        public Dictionary<string, double> MassByClass
        {
            get
            {
                if (_massByClass == null)
                {
                    _massByClass = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    foreach (var element in Elements)
                    {
                        Accumulate(_massByClass, element.SteelClass ?? string.Empty, element.MassAllKg);
                    }
                }
                return _massByClass;
            }
        }

        private static void Accumulate(Dictionary<string, double> dict, string key, double value)
        {
            double current;
            if (dict.TryGetValue(key, out current)) dict[key] = current + value;
            else dict[key] = value;
        }

        #endregion

        #region Экспорт

        public string NameThisClass
        {
            get { return nameof(ECArmElementMark); }
        }

        public List<ExportElement> _exportElements { get; set; } = null;

        /// <summary>
        /// Строка ВРС по марке: «Марка элемента», масса по столбцам, «Всего, кг».
        /// </summary>
        public List<ExportElement> GetCalcData(EExportConfig eExportConfig = EExportConfig.None)
        {
            if (_exportElements != null) { return _exportElements; }

            var data = new List<ExportElement>();
            data.AddRange(
                new List<ExportElement>()
                {
                    new ExportElement("Марка элемента", Mark ?? string.Empty, data),
                    new ExportElement("Кол-во, шт", CountTotal, data),
                    new ExportElement("Итого, пог.м", LengthTotalM, data),
                }
            );

            Dictionary<string, double> mass = MassByColumn;
            foreach (string column in GetColumnNames())
            {
                double value;
                if (!mass.TryGetValue(column, out value)) continue;
                data.Add(new ExportElement(column, Math.Round(value, 2), data));
            }

            data.Add(new ExportElement("Всего, кг", MassTotalKg, data));

            _exportElements = data;
            return data;
        }

        /// <summary>
        /// Столбцы марки: сначала в общем порядке, затем «свои» (если общий не задан).
        /// </summary>
        public List<string> GetColumnNames()
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            Dictionary<string, double> mass = MassByColumn;

            foreach (string column in ColumnsOrder)
            {
                if (mass.ContainsKey(column) && seen.Add(column)) names.Add(column);
            }
            foreach (string column in mass.Keys)
            {
                if (seen.Add(column)) names.Add(column);
            }

            return names;
        }

        #endregion
    }

    #endregion
}
