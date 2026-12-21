using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    #region Группы спецификации

    /// <summary>
    /// Группы спецификации арматуры конструкции (порядок как в ведомости).
    /// </summary>
    public enum EArmSpecGroup
    {
        None = 0,

        /// <summary>1. Каркасы поддерживающие («Тип элемента» = Поддерживающий).</summary>
        Supporting = 1,

        /// <summary>2. Каркасы продавливания («Тип элемента» = Продавливание).</summary>
        Punching = 2,

        /// <summary>3. Балконные каркасы («Тип элемента» = Балкон).</summary>
        Balcony = 3,

        /// <summary>4. Детали — гнутые стержни («Тип элемента» = 10-Гнутый стержень).</summary>
        BentDetail = 4,

        /// <summary>5. Стержни — фоновая (погонная) арматура («01-Фоновая арматура»).</summary>
        BackgroundBar = 5,

        /// <summary>6. Стержни — прямые («02-Прямой стержень»).</summary>
        StraightBar = 6,

        /// <summary>Тип элемента не распознан — показываем отдельной группой, чтобы не терять.</summary>
        Other = 7,

        /// <summary>8. Колонны («Тип элемента» = Колонна).</summary>
        Column = 8,

        /// <summary>9. Диафрагмы жёсткости («Тип элемента» = Диафрагма, марки «Дж…»).</summary>
        Diaphragm = 9,
    }

    public static class ArmSpecGroupNames
    {
        /// <summary>Заголовок группы для экрана и экспорта.</summary>
        public static string Get(EArmSpecGroup group)
        {
            switch (group)
            {
                case EArmSpecGroup.Supporting: return "1. Каркасы поддерживающие";
                case EArmSpecGroup.Punching: return "2. Каркасы продавливания";
                case EArmSpecGroup.Balcony: return "3. Балконные каркасы";
                case EArmSpecGroup.BentDetail: return "4. Детали (гнутые стержни)";
                case EArmSpecGroup.BackgroundBar: return "5. Стержни (фоновая арматура)";
                case EArmSpecGroup.StraightBar: return "6. Стержни (прямые)";
                case EArmSpecGroup.Other: return "7. Прочее";
                case EArmSpecGroup.Column: return "8. Колонны";
                case EArmSpecGroup.Diaphragm: return "9. Диафрагмы жёсткости";
                default: return "—";
            }
        }

        /// <summary>Каркас ли это (масса может раскладываться на внутреннюю арматуру).</summary>
        public static bool IsKarkas(EArmSpecGroup group)
        {
            return group == EArmSpecGroup.Supporting
                || group == EArmSpecGroup.Punching
                || group == EArmSpecGroup.Balcony
                || group == EArmSpecGroup.Column
                || group == EArmSpecGroup.Diaphragm;
        }

        /// <summary>Группа по значению параметра «Тип элемента».</summary>
        public static EArmSpecGroup FromElementType(string elementType)
        {
            if (string.IsNullOrWhiteSpace(elementType)) return EArmSpecGroup.None;

            string text = elementType.Trim().ToLowerInvariant();

            if (text.IndexOf("поддерж", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Supporting;
            if (text.IndexOf("продавл", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Punching;
            if (text.IndexOf("балкон", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Balcony;
            if (text.IndexOf("диафрагм", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Diaphragm;
            if (text.IndexOf("колонн", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Column;
            if (text.IndexOf("гнут", StringComparison.Ordinal) >= 0) return EArmSpecGroup.BentDetail;
            if (text.IndexOf("фонов", StringComparison.Ordinal) >= 0) return EArmSpecGroup.BackgroundBar;
            if (text.IndexOf("прям", StringComparison.Ordinal) >= 0) return EArmSpecGroup.StraightBar;

            // «Каркас пространственный», «Каркас плоский» — тоже каркас.
            if (text.IndexOf("каркас", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Supporting;

            return EArmSpecGroup.None;
        }

        /// <summary>
        /// Группа элемента: сохранённая при чтении или вычисленная по «Тип элемента».
        /// <para>
        /// Для диафрагм жёсткости «Дж» параметр «Тип элемента» может быть пуст —
        /// такие элементы определяются как каркасы по наличию состава «ЕС_m…».
        /// </para>
        /// </summary>
        public static EArmSpecGroup ForElement(ArmSpecElement element)
        {
            if (element == null) return EArmSpecGroup.None;
            if (element.Group != EArmSpecGroup.None) return element.Group;

            EArmSpecGroup group = FromElementType(element.ElementType);
            if (group == EArmSpecGroup.None && element.HasInnerMasses)
                group = EArmSpecGroup.Supporting;

            return group;
        }
    }

    #endregion

    #region Внутренняя арматура каркаса

    /// <summary>
    /// Строка внутреннего расхода арматуры каркаса — параметр «ЕС_m10 А500С» = 9,45 кг.
    /// <para>
    /// Каркас — деталь (семейство) с параметрами вида «ЕС_m{диаметр} {класс}»,
    /// в которых лежит масса арматуры этого диаметра и класса внутри каркаса.
    /// </para>
    /// </summary>
    public class ArmInnerMass
    {
        /// <summary>Имя параметра, откуда взято значение («ЕС_m10 А500С»).</summary>
        public string ParameterName { get; set; } = string.Empty;

        /// <summary>Диаметр, мм.</summary>
        public double DiameterMm { get; set; }

        /// <summary>Класс стали («A500C»).</summary>
        public string SteelClass { get; set; } = string.Empty;

        /// <summary>Масса арматуры в одном каркасе, кг.</summary>
        public double MassKg { get; set; }

        /// <summary>Имя столбца ВРС: «⌀10 A500C -К».</summary>
        public string ColumnName
        {
            get
            {
                return EArmElementConstants.ColumnName(DiameterMm, SteelClass, EArmElementKind.Karkas, true);
            }
        }

        public override string ToString()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0}: ⌀{1:0.##} {2} = {3:0.###} кг", ParameterName, DiameterMm, SteelClass, MassKg);
        }
    }

    #endregion

    #region Элемент арматуры из проекта

    /// <summary>
    /// Один арматурный элемент проекта (категория «Детали», OST_DetailComponents)
    /// со всеми параметрами, которые нужны для спецификации.
    /// <para>
    /// Заполняется <see cref="ArmModelReader"/> из Revit; при тестах и отладке
    /// можно собрать вручную — вся расчётная логика работает без Revit API.
    /// </para>
    /// </summary>
    public class ArmSpecElement
    {
        /// <summary>Id элемента Revit.</summary>
        public long ElementId { get; set; }

        /// <summary>Уникальный Id (для отладки).</summary>
        public string UniqueId { get; set; } = string.Empty;

        // ---------- Параметры, по которым фильтруем и группируем ----------

        /// <summary>«Марка конструкции» — Пм1.</summary>
        public string ConstructionMark { get; set; } = string.Empty;

        /// <summary>«Марка элемента» — КР1, 10-Ск1, 10-п.м.</summary>
        public string ElementMark { get; set; } = string.Empty;

        /// <summary>
        /// «Тип элемента» — Поддерживающий, Продавливание, 10-Гнутый стержень…
        /// </summary>
        public string ElementType { get; set; } = string.Empty;

        /// <summary>
        /// Группа спецификации, определённая при чтении модели.
        /// Заполняется в <see cref="ArmModelReader"/>: если «Тип элемента» пуст
        /// (например, диафрагмы жёсткости «Дж»), каркас распознаётся по составу
        /// «ЕС_m…» — такие параметры есть только у каркасов.
        /// </summary>
        public EArmSpecGroup Group { get; set; } = EArmSpecGroup.None;

        /// <summary>«Учет в спецификации» (если параметр есть).</summary>
        public bool Included { get; set; } = true;

        // ---------- Данные для строки спецификации ----------

        /// <summary>«Раздел».</summary>
        public string Section { get; set; } = string.Empty;

        /// <summary>«Марка сборки».</summary>
        public string AssemblyMark { get; set; } = string.Empty;

        /// <summary>«ADSK_Наименование».</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>«Номер проекта».</summary>
        public string ProjectNumber { get; set; } = string.Empty;

        /// <summary>«Изготовитель» (обычно ГОСТ).</summary>
        public string Manufacturer { get; set; } = string.Empty;

        /// <summary>«Диаметр», мм.</summary>
        public double DiameterMm { get; set; }

        /// <summary>«Класс стали».</summary>
        public string SteelClass { get; set; } = string.Empty;

        /// <summary>«Длина», мм.</summary>
        public double LengthMm { get; set; }

        /// <summary>«Количество».</summary>
        public double Quantity { get; set; }

        /// <summary>«Число» (у каркасов продавливания и балконных).</summary>
        public double Number { get; set; }

        /// <summary>«Количество сборок» (◦, экземпляр).</summary>
        public double AssemblyCount { get; set; } = 1;

        /// <summary>«Количество конструкций» (◦, экземпляр) — сколько таких конструкций в проекте.</summary>
        public double ConstructionCount { get; set; }

        /// <summary>«Масса» единицы, кг.</summary>
        public double MassKg { get; set; }

        /// <summary>Внутренняя арматура каркаса (параметры «ЕС_m…»).</summary>
        public List<ArmInnerMass> InnerMasses { get; set; } = new List<ArmInnerMass>();

        /// <summary>Сумма внутренней арматуры каркаса, кг.</summary>
        public double InnerMassTotalKg
        {
            get { return Math.Round(InnerMasses.Where(x => x != null).Sum(x => x.MassKg), 3); }
        }

        /// <summary>Есть ли у каркаса разложенная внутренняя арматура.</summary>
        public bool HasInnerMasses
        {
            get { return InnerMasses.Any(x => x != null && x.MassKg > 0); }
        }

        public override string ToString()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0} | {1} | {2:0.##} × {3:0.###} кг",
                ElementType, ElementMark, Quantity, MassKg);
        }
    }

    #endregion

    #region Строка спецификации

    /// <summary>
    /// Строка спецификации арматуры по правилам Revit-ведомости.
    /// </summary>
    public class ArmSpecRow
    {
        /// <summary>Группа (1…6).</summary>
        public EArmSpecGroup Group { get; set; }

        /// <summary>Заголовок группы.</summary>
        public string GroupName
        {
            get { return ArmSpecGroupNames.Get(Group); }
        }

        /// <summary>Марка конструкции, к которой относится строка.</summary>
        public string ConstructionMark { get; set; } = string.Empty;

        public string ScheduleName { get; set; } = string.Empty;
        internal double? PublishedQuantity { get; set; }
        internal double? PublishedUnitMassKg { get; set; }
        internal double? PublishedTotalMassKg { get; set; }

        /// <summary>Позиция.</summary>
        public string Position { get; set; } = string.Empty;

        /// <summary>Обозначение.</summary>
        public string Designation { get; set; } = string.Empty;

        /// <summary>Наименование.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Количество (шт для изделий, м для погонной арматуры).</summary>
        public double Count { get; set; }

        /// <summary>Единица измерения количества.</summary>
        public string Unit { get; set; } = "шт";

        /// <summary>Масса единицы, кг (для погонной — кг/м).</summary>
        public double MassEdKg { get; set; }

        /// <summary>Масса строки, кг.</summary>
        public double MassKg { get; set; }

        /// <summary>Элемент-источник.</summary>
        public ArmSpecElement Source { get; set; }

        public override string ToString()
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "{0,-40} {1,-12} × {2:0.##} {3} = {4:0.##} кг",
                Name, Position, Count, Unit, MassKg);
        }
    }

    #endregion

    #region Данные проекта для окна

    /// <summary>
    /// Настройки построения спецификации (вкладка «Настройки»).
    /// </summary>
    public class ArmSpecSettings
    {
        /// <summary>
        /// «Если есть спецификации, собирать со спецификации» (галочка на вкладке «Настройки»).
        /// <para>
        /// true  — если в проекте есть оформленные спецификации Revit для выбранных марок,
        ///         строки берутся из них (позиции, обозначения, порядок и масса как в Revit);
        /// false — спецификация всегда считается по параметрам деталей, как будто
        ///         оформленных спецификаций в проекте нет.
        /// </para>
        /// </summary>
        public bool UsePublishedSpecs { get; set; } = true;

        /// <summary>Брать только элементы с «• Учет в спецификации» = Да.</summary>
        public bool OnlyIncluded { get; set; } = true;

        /// <summary>Умножать количество на «◦ Количество конструкций».</summary>
        public bool UseConstructionCount { get; set; }

        /// <summary>Суффикс в обозначении: «Раздел» + суффикс + «Марка элемента».</summary>
        public string DesignationSuffix { get; set; } = ".И-";

        /// <summary>ВРС: разбирать каркасы на внутреннюю арматуру (ЕС_m…).</summary>
        public bool SplitKarkasOnVrs { get; set; } = true;

        public ArmSpecSettings Clone()
        {
            return new ArmSpecSettings
            {
                UsePublishedSpecs = UsePublishedSpecs,
                OnlyIncluded = OnlyIncluded,
                UseConstructionCount = UseConstructionCount,
                DesignationSuffix = DesignationSuffix,
                SplitKarkasOnVrs = SplitKarkasOnVrs,
            };
        }
    }

    /// <summary>
    /// Всё, что нужно окну: список марок конструкций и арматурные элементы.
    /// </summary>
    public class ArmSpecificationData
    {
        internal bool IsComplete { get; set; } = true;
        internal double DetailReadSeconds { get; set; }
        internal double ScheduleIndexSeconds { get; set; }

        /// <summary>Доступные марки конструкций («Пм1», «Стм1»…).</summary>
        public List<string> ConstructionMarks { get; set; } = new List<string>();

        /// <summary>Доступные разделы («КЖ0», «КЖ1»…).</summary>
        public List<string> Sections { get; set; } = new List<string>();

        /// <summary>Все арматурные элементы проекта (по всем маркам).</summary>
        public List<ArmSpecElement> Elements { get; set; } = new List<ArmSpecElement>();

        public Dictionary<string, List<ArmSpecRow>> PublishedRows { get; } =
            new Dictionary<string, List<ArmSpecRow>>(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<string, List<(EArmSpecGroup Group, long ViewId, string Name)>> PublishedViews { get; } =
            new Dictionary<string, List<(EArmSpecGroup Group, long ViewId, string Name)>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Предупреждения чтения модели.</summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>Заголовок документа (для подписи окна).</summary>
        public string DocumentTitle { get; set; } = string.Empty;

        public bool HasData
        {
            get { return (Elements != null && Elements.Count > 0) || PublishedViews.Count > 0 || PublishedRows.Count > 0; }
        }
    }

    /// <summary>
    /// Марка конструкции в списке выбора (галочки в настройках).
    /// </summary>
    public class ArmMarkItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _isChecked;

        /// <summary>Марка («Пм1»).</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Сколько деталей этой марки в модели.</summary>
        public int Count { get; set; }

        /// <summary>Подпись в списке: «Пм1  (46)».</summary>
        public string DisplayName
        {
            get { return Count > 0 ? string.Format("{0}  ({1})", Name, Count) : Name; }
        }

        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                var handler = PropertyChanged;
                if (handler != null) handler(this, new System.ComponentModel.PropertyChangedEventArgs("IsChecked"));
            }
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    #endregion
}
