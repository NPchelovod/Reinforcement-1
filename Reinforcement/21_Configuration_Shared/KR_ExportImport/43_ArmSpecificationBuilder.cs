using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Reinforcement
{
    /// <summary>
    /// Построение спецификации арматуры конструкции по правилам ведомости:
    /// 6 групп, свои «Позиция / Обозначение / Наименование / Количество / Масса».
    /// <para>
    /// Работает на <see cref="ArmSpecElement"/>, поэтому не требует Revit API
    /// и может быть проверено на тестовых данных.
    /// </para>
    /// </summary>
    public static class ArmSpecificationBuilder
    {
        /// <summary>Элементы выбранной марки конструкции.</summary>
        public static List<ArmSpecElement> FilterByMark(
            IEnumerable<ArmSpecElement> elements, string constructionMark)
        {
            if (elements == null) return new List<ArmSpecElement>();

            if (string.IsNullOrWhiteSpace(constructionMark))
            {
                return elements.Where(x => x != null).ToList();
            }

            string key = constructionMark.Trim();
            return elements
                .Where(x => x != null
                    && string.Equals((x.ConstructionMark ?? string.Empty).Trim(), key,
                        StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>
        /// Элементы по нескольким маркам конструкций и (необязательно) разделу.
        /// Пустой список марок — пустой результат (нужно явно выбрать марки).
        /// </summary>
        public static List<ArmSpecElement> FilterElements(
            IEnumerable<ArmSpecElement> elements,
            IEnumerable<string> constructionMarks,
            string section)
        {
            if (elements == null) return new List<ArmSpecElement>();

            var marks = new HashSet<string>(
                (constructionMarks ?? Enumerable.Empty<string>())
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Select(x => x.Trim()),
                StringComparer.OrdinalIgnoreCase);

            if (marks.Count == 0) return new List<ArmSpecElement>();

            string sectionKey = (section ?? string.Empty).Trim();

            return elements
                .Where(x => x != null
                    && marks.Contains((x.ConstructionMark ?? string.Empty).Trim())
                    && (sectionKey.Length == 0
                        || string.Equals((x.Section ?? string.Empty).Trim(), sectionKey,
                            StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        /// <summary>
        /// Спецификация по элементам с настройками по умолчанию.
        /// </summary>
        public static List<ArmSpecRow> Build(
            IEnumerable<ArmSpecElement> elements, List<string> warnings = null)
        {
            return Build(elements, new ArmSpecSettings(), warnings);
        }

        internal static List<ArmSpecRow> BuildSelection(
            ArmSpecificationData data, List<string> marks, string section,
            ArmSpecSettings settings, bool usePublished, List<string> warnings,
            ISet<string> excludedSchedules = null)
        {
            var rows = new List<ArmSpecRow>();
            foreach (string mark in marks)
            {
                if (usePublished && data.PublishedRows.TryGetValue(mark, out List<ArmSpecRow> published)
                    && published.Count > 0)
                {
                    var selected = published.Where(row => excludedSchedules == null
                        || !excludedSchedules.Contains(row.ScheduleName)).ToList();
                    bool duplicates = selected.GroupBy(row => row.Group).Any(group =>
                        group.Select(row => row.ScheduleName).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any());
                    if (!duplicates)
                    {
                        rows.AddRange(selected);
                        continue;
                    }
                    AddWarning(warnings, $"{mark}: выбрано несколько спецификаций одной группы. Расчёт по параметрам деталей.");
                }
                else if (usePublished)
                    AddWarning(warnings, $"{mark}: оформленные спецификации Revit не найдены. Расчёт по параметрам деталей.");
                var elements = FilterElements(data.Elements, new[] { mark }, section);
                rows.AddRange(Build(elements, settings, warnings));
            }
            return rows.OrderBy(row => row.Group)
                .ThenBy(row => row.ConstructionMark, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static List<ArmSpecRow> FromSchedule(
            string mark, EArmSpecGroup group, IEnumerable<ECArmElement> entries, IEnumerable<ArmSpecElement> modelFrames)
        {
            // Каркасы ищем по всем «каркасным» группам: у диафрагм «Дж» тип элемента
            // может не совпадать с группой из имени спецификации, а позиция (КП1) — та же.
            var frames = modelFrames
                .Where(x => ArmSpecGroupNames.IsKarkas(ArmSpecGroupNames.ForElement(x)))
                .ToLookup(x => x.ElementMark, StringComparer.OrdinalIgnoreCase);

            return entries.Select(entry =>
            {
                var candidates = frames[entry.Position].ToList();
                var profiles = candidates.GroupBy(InnerSignature, StringComparer.Ordinal).ToList();
                var row = new ArmSpecRow
                {
                    Group = group,
                    ConstructionMark = mark,
                    ScheduleName = entry.ScheduleName,
                    Position = entry.Position,
                    Designation = entry.Designation,
                    Name = entry.Naimenovanie,
                    Count = entry.Count,
                    PublishedQuantity = entry.Count,
                    PublishedUnitMassKg = entry.PublishedUnitMassKg,
                    PublishedTotalMassKg = entry.PublishedTotalMassKg,
                    Unit = entry.IsPerMeter ? ArmSpecParameters.UnitMeter : ArmSpecParameters.UnitPiece,
                    MassEdKg = entry.MassEdKg,
                    Source = new ArmSpecElement
                    {
                        DiameterMm = entry.DiameterMm,
                        SteelClass = entry.SteelClass,
                        LengthMm = entry.LengthMm,
                        MassKg = entry.MassEdKg,
                        InnerMasses = profiles.Count == 1
                            ? profiles[0].First().InnerMasses
                            : new List<ArmInnerMass>(),
                    },
                };

                NormalizeVisibleValues(row);
                return row;
            }).ToList();
        }

        /// <summary>
        /// Спецификация по элементам: строки, сгруппированные и отсортированные
        /// по «Марке элемента» (порядок групп — 1…6).
        /// </summary>
        public static List<ArmSpecRow> Build(
            IEnumerable<ArmSpecElement> elements, ArmSpecSettings settings, List<string> warnings = null)
        {
            var rows = new List<ArmSpecRow>();
            if (elements == null) return rows;

            settings = settings ?? new ArmSpecSettings();

            foreach (ArmSpecElement element in elements)
            {
                if (element == null) continue;

                if (!element.Included && settings.OnlyIncluded)
                {
                    AddWarning(warnings, string.Format(
                        "{0}: «{1}» = нет — в спецификацию не включено.",
                        element.ElementMark, ArmSpecParameters.IncludeInSpec));
                    continue;
                }

                EArmSpecGroup group = ArmSpecGroupNames.ForElement(element);
                if (group == EArmSpecGroup.None)
                {
                    group = EArmSpecGroup.Other;
                    AddWarning(warnings, string.Format(
                        "{0}: «{1}» — неизвестный тип элемента, отнесён в «Прочее».",
                        element.ElementMark, element.ElementType));
                }

                ArmSpecRow row = BuildRow(group, element, settings, warnings);
                if (row != null) rows.Add(row);
            }

            rows = MergeEqualRows(rows);

            return rows
                .OrderBy(r => (int)r.Group)
                .ThenBy(r => r.ConstructionMark ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Source.ElementMark, ElementMarkComparer)
                .ThenBy(r => r.Name ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        #region Строка

        private static ArmSpecRow BuildRow(
            EArmSpecGroup group, ArmSpecElement element, ArmSpecSettings settings, List<string> warnings)
        {
            var row = new ArmSpecRow
            {
                Group = group,
                Source = element,
                ConstructionMark = (element.ConstructionMark ?? string.Empty).Trim(),
            };

            double diameter = element.DiameterMm;
            string suffix = settings.DesignationSuffix ?? ArmSpecParameters.DefaultDesignationSuffix;

            switch (group)
            {
                // 1. Каркасы поддерживающие
                case EArmSpecGroup.Supporting:
                    row.Position = element.ElementMark;
                    row.Designation = Concat(element.Section, suffix, element.ElementMark);
                    row.Name = Join(element.Name,
                        string.IsNullOrEmpty(element.AssemblyMark) ? element.ElementMark : element.AssemblyMark)
                        + ", " + ArmSpecParameters.PerMeterSuffix;
                    row.Count = element.Quantity;
                    row.Unit = ArmSpecParameters.UnitMeter;
                    row.MassEdKg = element.MassKg;
                    break;

                // 8. Колонны: обозначение с номером проекта, наименование по марке сборки
                case EArmSpecGroup.Column:
                    row.Position = element.ElementMark;
                    row.Designation = Concat(element.ProjectNumber, element.Section,
                        suffix, element.AssemblyMark);
                    row.Name = Join(element.Name, element.AssemblyMark);
                    row.Count = element.Quantity;
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;

                // 9. Диафрагмы жёсткости («Дж»): как колонны, но без номера проекта
                case EArmSpecGroup.Diaphragm:
                    row.Position = element.ElementMark;
                    row.Designation = Concat(element.Section, suffix, element.AssemblyMark);
                    row.Name = Join(element.Name, element.AssemblyMark);
                    row.Count = element.Quantity;
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;

                // 2. Каркасы продавливания / 3. Балконные каркасы
                case EArmSpecGroup.Punching:
                case EArmSpecGroup.Balcony:
                    row.Position = element.ElementMark;
                    row.Designation = Concat(element.ProjectNumber, element.Section,
                        suffix, element.AssemblyMark);
                    row.Name = Join(element.Name, element.AssemblyMark);
                    row.Count = element.Number > 0 ? element.Number : element.Quantity;
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;

                // 4. Детали (гнутые стержни)
                case EArmSpecGroup.BentDetail:
                    row.Position = DiameterPosition(diameter, element.ElementMark);
                    row.Designation = string.Empty;
                    row.Name = RebarName(diameter, element.SteelClass, element.Manufacturer,
                        element.LengthMm > 0 ? "L=" + element.LengthMm.ToString("0") : ArmSpecParameters.PerMeterSuffix,
                        element);
                    row.Count = element.Quantity * AssemblyFactor(element.AssemblyCount);
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;

                // 5. Стержни (фоновая арматура) — количество в погонных метрах
                case EArmSpecGroup.BackgroundBar:
                    row.Position = DiameterPosition(diameter, element.ElementMark);
                    row.Designation = string.Empty;
                    row.Name = RebarName(diameter, element.SteelClass, element.Manufacturer,
                        ArmSpecParameters.PerMeterSuffix, element);
                    row.Count = element.LengthMm / 1000.0 * element.Quantity * Math.Max(0, element.AssemblyCount);
                    row.Unit = ArmSpecParameters.UnitMeter;
                    row.MassEdKg = ArmRebarMass.KgPerMeter(diameter);
                    break;

                // 6. Стержни (прямые)
                case EArmSpecGroup.StraightBar:
                    row.Position = DiameterPosition(diameter,
                        element.LengthMm > 0 ? element.LengthMm.ToString("0") : element.ElementMark);
                    row.Designation = string.Empty;
                    row.Name = RebarName(diameter, element.SteelClass, element.Manufacturer,
                        element.LengthMm > 0 ? "L=" + element.LengthMm.ToString("0") : ArmSpecParameters.PerMeterSuffix,
                        element);
                    row.Count = element.Quantity * Math.Max(0, element.AssemblyCount);
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;

                // Тип не распознан — показываем как штучное изделие
                default:
                    row.Position = string.IsNullOrEmpty(element.ElementMark)
                        ? element.ElementId.ToString(CultureInfo.InvariantCulture)
                        : element.ElementMark;
                    row.Designation = Concat(element.ProjectNumber, element.Section,
                        suffix, element.AssemblyMark);
                    row.Name = Join(element.Name, element.AssemblyMark);
                    row.Count = element.Quantity > 0 ? element.Quantity : element.Number;
                    row.Unit = ArmSpecParameters.UnitPiece;
                    row.MassEdKg = element.MassKg;
                    break;
            }

            // «Количество конструкций» — множитель (настройка, по умолчанию выключена)
            if (settings.UseConstructionCount && element.ConstructionCount > 0)
            {
                row.Count *= element.ConstructionCount;
            }

            // Приводим строку к тому виду, который видит пользователь, и считаем массу
            // именно от этих чисел (см. NormalizeVisibleValues).
            NormalizeVisibleValues(row);

            if (row.Count <= 0 && row.MassEdKg <= 0)
            {
                AddWarning(warnings, string.Format(
                    "{0}: нет ни количества, ни массы — строка пропущена.", element.ElementMark));
                return null;
            }

            if (row.Count <= 0)
            {
                AddWarning(warnings, string.Format(
                    "{0}: количество = 0 (тип «{1}»).", element.ElementMark, element.ElementType));
            }

            return row;
        }

        /// <summary>
        /// Приводит строку к «виду пользователя» — по этим числам считается масса:
        /// <list type="bullet">
        /// <item>масса единицы — 2 знака: если в спецификации видно 0,62, то и умножаем на 0,62
        ///       (0,617 из параметра/таблицы превращается в 0,62);</item>
        /// <item>погонные метры больше 999 — до целых метров (1500,5 п.м → 1501 п.м);</item>
        /// <item>масса строки = кол-во × масса ед., тоже 2 знака.</item>
        /// </list>
        /// </summary>
        private static void NormalizeVisibleValues(ArmSpecRow row)
        {
            if (row == null) return;

            // именно AwayFromZero: так же округляет Excel/вид таблицы (0,615 → 0,62)
            row.MassEdKg = Math.Round(row.MassEdKg, 2, MidpointRounding.AwayFromZero);

            if (row.Unit == ArmSpecParameters.UnitMeter && row.Count > 999)
                row.Count = Math.Round(row.Count, 0, MidpointRounding.AwayFromZero);

            row.MassKg = Math.Round(row.Count * row.MassEdKg, 2, MidpointRounding.AwayFromZero);
        }

        /// <summary>Склеивает одинаковые строки (та же позиция, наименование и масса).</summary>
        private static List<ArmSpecRow> MergeEqualRows(List<ArmSpecRow> rows)
        {
            var result = new List<ArmSpecRow>();
            var index = new Dictionary<string, ArmSpecRow>(StringComparer.Ordinal);

            foreach (ArmSpecRow row in rows)
            {
                string key = string.Join("|", new[]
                {
                    ((int)row.Group).ToString(CultureInfo.InvariantCulture),
                    row.ConstructionMark ?? string.Empty,
                    row.Position ?? string.Empty,
                    row.Designation ?? string.Empty,
                    row.Name ?? string.Empty,
                    row.Unit ?? string.Empty,
                    row.MassEdKg.ToString("0.######", CultureInfo.InvariantCulture),
                    InnerSignature(row.Source),
                });

                ArmSpecRow existing;
                if (index.TryGetValue(key, out existing))
                {
                    existing.Count += row.Count;
                    // после суммирования погонные метры могли перевалить за 999 —
                    // снова округляем до целых и пересчитываем массу
                    NormalizeVisibleValues(existing);
                    continue;
                }

                index[key] = row;
                result.Add(row);
            }

            return result;
        }

        #endregion

        #region Форматирование

        private static readonly System.Text.RegularExpressions.Regex MarkNumber =
            new System.Text.RegularExpressions.Regex(@"\d+", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly IComparer<string> ElementMarkComparer = Comparer<string>.Create((a, b) =>
            StringComparer.OrdinalIgnoreCase.Compare(
                MarkNumber.Replace(a ?? string.Empty, m => m.Value.PadLeft(12, '0')),
                MarkNumber.Replace(b ?? string.Empty, m => m.Value.PadLeft(12, '0'))));

        private static string InnerSignature(ArmSpecElement source)
        {
            if (source == null || !source.HasInnerMasses) return string.Empty;
            return string.Join(";", source.InnerMasses
                .Where(x => x != null && x.MassKg > 0)
                .GroupBy(x => x.ColumnName, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key + "=" + g.Sum(x => x.MassKg).ToString("G17", CultureInfo.InvariantCulture)));
        }

        /// <summary>«12-М1»: диаметр и марка элемента.</summary>
        public static string DiameterPosition(double diameterMm, string elementMark)
        {
            string diameter = diameterMm > 0
                ? diameterMm.ToString("0.##", CultureInfo.InvariantCulture)
                : string.Empty;

            if (string.IsNullOrWhiteSpace(elementMark)) return diameter;
            if (string.IsNullOrEmpty(diameter)) return elementMark.Trim();

            return diameter + "-" + elementMark.Trim();
        }

        /// <summary>«⌀12 A500C ГОСТ 34028-2016 L=1980».</summary>
        public static string RebarName(
            double diameterMm, string steelClass, string manufacturer, string lengthText,
            ArmSpecElement fallback = null)
        {
            if (diameterMm <= 0)
            {
                if (fallback != null) return Join(fallback.Name, fallback.AssemblyMark);
                return string.IsNullOrEmpty(lengthText) ? string.Empty : lengthText;
            }

            var builder = new StringBuilder();
            builder.Append(EArmElementConstants.DiameterPrefix);
            builder.Append(diameterMm.ToString("0.##", CultureInfo.InvariantCulture));

            if (!string.IsNullOrWhiteSpace(steelClass))
            {
                builder.Append(' ');
                builder.Append(steelClass.Trim());
            }
            if (!string.IsNullOrWhiteSpace(manufacturer))
            {
                builder.Append(' ');
                builder.Append(manufacturer.Trim());
            }
            if (!string.IsNullOrWhiteSpace(lengthText))
            {
                builder.Append(' ');
                builder.Append(lengthText.Trim());
            }

            return builder.ToString();
        }

        /// <summary>Склейка частей через пробел (пустые пропускаются).</summary>
        public static string Join(params string[] parts)
        {
            if (parts == null) return string.Empty;

            var builder = new StringBuilder();
            foreach (string part in parts)
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                if (builder.Length > 0) builder.Append(' ');
                builder.Append(part.Trim());
            }
            return builder.ToString();
        }

        /// <summary>Склейка без разделителя (обозначение: раздел + суффикс + марка).</summary>
        public static string Concat(params string[] parts)
        {
            if (parts == null) return string.Empty;

            var builder = new StringBuilder();
            foreach (string part in parts)
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                builder.Append(part.Trim());
            }
            return builder.ToString();
        }

        /// <summary>«Количество сборок»: 0 трактуем как 1.</summary>
        private static double AssemblyFactor(double assemblyCount)
        {
            return assemblyCount > 0 ? assemblyCount : 1.0;
        }

        private static void AddWarning(List<string> warnings, string text)
        {
            if (warnings != null) warnings.Add(text);
        }

        #endregion

        #region Итоги

        /// <summary>Суммарная масса строк, кг.</summary>
        public static double TotalMassKg(IEnumerable<ArmSpecRow> rows)
        {
            if (rows == null) return 0;
            return Math.Round(rows.Where(r => r != null).Sum(r => r.MassKg), 2);
        }

        /// <summary>Строки по группам (для экспорта в секции).</summary>
        public static List<List<ArmSpecRow>> GroupRows(IEnumerable<ArmSpecRow> rows)
        {
            var result = new List<List<ArmSpecRow>>();
            if (rows == null) return result;

            foreach (var group in rows
                .Where(r => r != null)
                .GroupBy(r => r.Group)
                .OrderBy(g => (int)g.Key))
            {
                result.Add(group.ToList());
            }

            return result;
        }

        #endregion
    }
}
