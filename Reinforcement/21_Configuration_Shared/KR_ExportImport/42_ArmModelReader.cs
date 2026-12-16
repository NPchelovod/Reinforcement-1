using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Чтение арматурных элементов конструкции из модели Revit.
    /// <para>
    /// Арматура — только 2D-элементы: категория «Детали»
    /// (<see cref="BuiltInCategory.OST_DetailComponents"/>). Фильтр по
    /// «◦ Марка конструкции»; «• Учет в спецификации» учитывается при построении.
    /// </para>
    /// <para>
    /// Читаются экземпляры и типоразмеры, а также оформленные спецификации Revit.
    /// Параметры «ЕС_m…» читаются у экземпляра и его типа.
    /// </para>
    /// </summary>
    public static class ArmModelReader
    {
        /// <summary>«ЕС_m10 А500С», «ЕС_m 6 А240», «ЕС_M12 A500C».</summary>
        private static readonly Regex InnerMassRegex = new Regex(
            @"^\s*[ЕE][СC]_m\s*(?<diam>\d{1,3}(?:[.,]\d+)?)\s*(?<cls>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ScheduleCopySuffix = new Regex(
            @"\s+(?:копия|copy)(?:\s+\d+)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Категории арматуры. В проекте — только 2D «Детали»
        /// (OST_DetailComponents).
        /// </summary>
        public static BuiltInCategory[] Categories =
        {
            BuiltInCategory.OST_DetailComponents,
        };

        /// <summary>
        /// Собирает все элементы арматуры и список доступных марок конструкций.
        /// </summary>
        /// <param name="doc">Документ.</param>
        /// <param name="progress">Прогресс (прочитано, всего) — можно null.</param>
        /// <param name="cancel">Проверка отмены: true — прервать чтение.</param>
        public static ArmSpecificationData LoadFromDocument(
            Document doc, Action<int, int> progress = null, Func<bool> cancel = null)
        {
            var data = new ArmSpecificationData();
            if (doc == null)
            {
                data.IsComplete = false;
                data.Warnings.Add("Нет открытого документа Revit.");
                return data;
            }

            try
            {
                data.DocumentTitle = doc.Title;
            }
            catch
            {
                data.DocumentTitle = string.Empty;
            }

            var marks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var typeElementCache = new Dictionary<long, Element>();

            int total = 0;
            int done = 0;
            int withoutMark = 0;
            int readErrors = 0;
            bool cancelled = false;

            try
            {
                FilteredElementCollector collector = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(Categories))
                    .WhereElementIsNotElementType();

                try
                {
                    total = collector.GetElementCount();
                }
                catch
                {
                    total = 0;
                }

                if (progress != null) progress(0, total);

                foreach (Element element in collector)
                {
                    done++;

                    ArmSpecElement armElement;
                    try
                    {
                        armElement = ReadElement(doc, element, typeElementCache);
                    }
                    catch
                    {
                        armElement = null;
                        readErrors++;
                    }

                    if (armElement != null)
                    {
                        if (string.IsNullOrWhiteSpace(armElement.ConstructionMark))
                        {
                            withoutMark++;
                        }
                        else
                        {
                            data.Elements.Add(armElement);
                            marks.Add(armElement.ConstructionMark.Trim());
                        }
                    }

                    if (progress != null && done % 250 == 0) progress(done, total);

                    if (cancel != null && done % 250 == 0 && cancel())
                    {
                        cancelled = true;
                        data.Warnings.Add(string.Format(
                            "Загрузка прервана: прочитано {0} из {1}.", done, total));
                        break;
                    }
                }

                if (progress != null) progress(done, total);
            }
            catch (Exception ex)
            {
                data.IsComplete = false;
                data.Warnings.Add("Ошибка чтения арматуры: " + ex.Message);
            }

            if (readErrors > 0)
                data.Warnings.Add($"Не удалось прочитать деталей: {readErrors}.");

            if (!cancelled && (cancel == null || !cancel()))
            {
                try
                {
                    IndexPublishedSchedules(doc, data);
                }
                catch (Exception ex)
                {
                    data.IsComplete = false;
                    data.Warnings.Add("Не удалось прочитать список спецификаций Revit. " + ex.Message);
                }
                marks.UnionWith(data.PublishedViews.Keys);
            }
            else
            {
                data.IsComplete = false;
            }

            data.ConstructionMarks = marks
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            data.Sections = data.Elements
                .Select(x => (x.Section ?? string.Empty).Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (total == 0)
            {
                data.Warnings.Add("В категории «Детали» (OST_DetailComponents) нет элементов.");
            }
            else if (data.Elements.Count == 0)
            {
                data.Warnings.Add(string.Format(
                    "Просмотрено деталей: {0}, но ни у одной не заполнена «{1}».",
                    total, ArmSpecParameters.ConstructionMark));
            }
            else if (withoutMark > 0)
            {
                data.Warnings.Add(string.Format(
                    "Пропущено деталей без «{0}»: {1}.",
                    ArmSpecParameters.ConstructionMark, withoutMark));
            }

            return data;
        }

        internal static ArmSpecElement ReadElement(
            Document doc, Element element, Dictionary<long, Element> typeElementCache = null, string constructionMark = null)
        {
            Element type = null;
            ElementId typeId = element.GetTypeId();
            if (typeId != ElementId.InvalidElementId
                && (typeElementCache == null || !typeElementCache.TryGetValue(typeId.Value, out type)))
            {
                type = doc.GetElement(typeId);
                if (typeElementCache != null) typeElementCache[typeId.Value] = type;
            }

            var result = new ArmSpecElement
            {
                ConstructionMark = constructionMark ?? ArmParamReader.ReadString(element, type, ArmSpecParameters.ConstructionMark),
            };
            if (string.IsNullOrWhiteSpace(result.ConstructionMark)) return result;

            result.ElementId = element.Id.Value;
            result.UniqueId = SafeUniqueId(element);
            result.AssemblyMark = ArmParamReader.ReadString(element, type, ArmSpecParameters.AssemblyMark);
            result.Section = ArmParamReader.ReadString(element, type, ArmSpecParameters.Section);
            result.AssemblyCount = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.AssemblyCount, 1);
            result.ConstructionCount = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.ConstructionCount);
            result.ElementType = ArmParamReader.ReadString(element, type, ArmSpecParameters.ElementType);
            result.ElementMark = ArmParamReader.ReadString(element, type, ArmSpecParameters.ElementMark);
            result.SteelClass = EArmElementConstants.NormalizeClass(
                ArmParamReader.ReadString(element, type, ArmSpecParameters.SteelClass));
            result.DiameterMm = Math.Round(ArmParamReader.ReadLengthMm(element, type, ArmSpecParameters.Diameter), 3);
            result.LengthMm = ArmParamReader.ReadLengthMm(element, type, ArmSpecParameters.Length);
            result.Quantity = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.Quantity);
            result.Included = ArmParamReader.ReadYesNo(element, type, ArmSpecParameters.IncludeInSpec);
            result.Name = ArmParamReader.ReadString(element, type, ArmSpecParameters.Naimenovanie);
            result.Manufacturer = ArmParamReader.ReadString(element, type, ArmSpecParameters.Manufacturer);

            EArmSpecGroup group = ArmSpecGroupNames.FromElementType(result.ElementType);

            // «Тип элемента» может быть пустым или нестандартным (диафрагмы жёсткости «Дж»):
            // каркас распознаём по составу «ЕС_m…» — такие параметры есть только у каркасов.
            if (group == EArmSpecGroup.None || ArmSpecGroupNames.IsKarkas(group))
            {
                result.InnerMasses = ReadInnerMasses(element, type);
                if (group == EArmSpecGroup.None && result.HasInnerMasses)
                    group = EArmSpecGroup.Supporting;
            }
            result.Group = group;

            if (ArmSpecGroupNames.IsKarkas(group))
            {
                result.ProjectNumber = ArmParamReader.ReadString(element, type, ArmSpecParameters.ProjectNumber);
                if (result.ProjectNumber.Length == 0) result.ProjectNumber = doc.ProjectInformation.Number;

                result.Number = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.Number, 1);
                if (group == EArmSpecGroup.Supporting)
                    result.Quantity = ArmParamReader.ReadNumber(element, null, "◦ Количество", result.Quantity);
            }

            // Для каркасов, колонн и диафрагм масса берётся с экземпляра «◦ Масса»;
            // у балконных и остальных — по общему правилу «• Масса».
            Parameter mass = group == EArmSpecGroup.Supporting
                             || group == EArmSpecGroup.Punching
                             || group == EArmSpecGroup.Column
                             || group == EArmSpecGroup.Diaphragm
                ? ArmParamReader.Find(element, type, "◦ Масса")
                : ArmParamReader.Find(element, type, ArmSpecParameters.Mass);
            result.MassKg = ArmParamReader.ReadInUnits(mass, UnitTypeId.Kilograms);
            return result;
        }

        internal static void IndexPublishedSchedules(Document doc, ArmSpecificationData data)
        {
            var placed = new HashSet<long>(new FilteredElementCollector(doc)
                .OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>()
                .Where(instance => !instance.IsTitleblockRevisionSchedule)
                .Select(instance => instance.ScheduleId.Value));

            var marks = data.Elements
                .Select(x => (x.ConstructionMark ?? string.Empty).Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var schedulesByMark = new Dictionary<string, List<(EArmSpecGroup Group, long ViewId, string Name)>>(
                StringComparer.OrdinalIgnoreCase);

            // Группа по модели: для марок «Дж»/колонн спецификация может называться просто «Каркасы»,
            // поэтому уточняем группу по типу элементов («Диафрагма», «Колонна»).
            var markGroups = new Dictionary<string, EArmSpecGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (ArmSpecElement element in data.Elements)
            {
                if (element == null) continue;
                string elementMark = (element.ConstructionMark ?? string.Empty).Trim();
                if (elementMark.Length == 0) continue;

                EArmSpecGroup elementGroup = ArmSpecGroupNames.ForElement(element);
                if (!ArmSpecGroupNames.IsKarkas(elementGroup)) continue;
                if (!markGroups.ContainsKey(elementMark)) markGroups[elementMark] = elementGroup;
            }

            foreach (ViewSchedule view in new FilteredElementCollector(doc)
                         .OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>()
                         .Where(v => !v.IsTemplate && !v.IsTitleblockRevisionSchedule)
                         .Where(v => v.Definition.CategoryId.Value == (long)BuiltInCategory.OST_DetailComponents))
            {
                string name;
                try { name = view.Name ?? string.Empty; }
                catch { continue; }
                if (name.Length == 0) continue;

                // Наши спецификации называются с номера: «21_АРМ_Дж1_Каркасы», «21_Пм1_4. Гнутые».
                if (!char.IsDigit(name[0])) continue;

                // Марка по имени — это дёшево. Тело спецификации (дорогое чтение
                // GetTableData/GetCellText) читаем ТОЛЬКО когда имя неоднозначно:
                // «Дж4» и «Дж4*» — одна марка является префиксом другой.
                string mark = ArmScheduleNames.MatchMarkByName(name, marks);
                if (string.IsNullOrEmpty(mark))
                {
                    // В имени марки нет — как раньше, по строгому шаблону.
                    mark = ArmScheduleNames.MarkFromLegacyName(name);
                }
                else if (IsAmbiguousMark(mark, marks))
                {
                    mark = MatchMarkFromBody(view, marks) ?? mark;
                }
                if (string.IsNullOrEmpty(mark)) continue;

                EArmSpecGroup group = ArmScheduleNames.GroupFromScheduleName(name);

                // Не спецификация арматуры (нет ни номера группы, ни вида арматуры) — пропускаем.
                if (group == EArmSpecGroup.None) continue;

                // Уточняем «каркасную» группу по модели: диафрагма это или колонна.
                if (group == EArmSpecGroup.Supporting
                    && markGroups.TryGetValue(mark, out EArmSpecGroup modelGroup))
                {
                    group = modelGroup;
                }

                if (!schedulesByMark.TryGetValue(mark, out var list))
                    schedulesByMark[mark] = list = new List<(EArmSpecGroup, long, string)>();
                list.Add((group, view.Id.Value, name));
            }

            foreach (var mark in schedulesByMark)
            {
                var candidates = mark.Value.Where(item => placed.Contains(item.ViewId)).ToList();
                if (candidates.Count == 0)
                    candidates = mark.Value.Where(item => !ScheduleCopySuffix.IsMatch(item.Name)).ToList();
                if (candidates.Count == 0) continue;

                data.PublishedViews[mark.Key] = candidates
                    .GroupBy(item => item.Group)
                    .SelectMany(group =>
                    {
                        var originals = group.Where(item => !ScheduleCopySuffix.IsMatch(item.Name)).ToList();
                        return originals.Count > 0
                            ? (IEnumerable<(EArmSpecGroup Group, long ViewId, string Name)>)originals
                            : group;
                    })
                    .OrderBy(item => item.Group)
                    .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        /// <summary>
        /// Марка неоднозначна, если другая марка начинается с неё же: «Дж4» и «Дж4*».
        /// Только в этом случае читаем тело спецификации (это заметно дороже имени).
        /// </summary>
        private static bool IsAmbiguousMark(string mark, IEnumerable<string> marks)
        {
            if (string.IsNullOrEmpty(mark) || marks == null) return false;

            foreach (string other in marks)
            {
                if (string.IsNullOrEmpty(other)) continue;
                if (string.Equals(other, mark, StringComparison.OrdinalIgnoreCase)) continue;
                if (other.StartsWith(mark, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Марка из тела спецификации: в шапке группы Revit пишет «Дж1» / «Дж4*».
        /// Надёжнее имени «21_АРМ_Дж4__Каркасы», где марок может быть несколько.
        /// </summary>
        private static string MatchMarkFromBody(ViewSchedule view, IEnumerable<string> marks)
        {
            var known = new HashSet<string>(marks, StringComparer.OrdinalIgnoreCase);
            if (known.Count == 0) return null;

            TableSectionData body;
            try
            {
                body = view.GetTableData().GetSectionData(SectionType.Body);
            }
            catch
            {
                return null;
            }
            if (body == null) return null;

            // Шапка группы — в первых строках тела; больше читать не нужно.
            int rows = Math.Min(body.NumberOfRows, 6);
            int columns = Math.Min(body.NumberOfColumns, 10);

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    string text;
                    try
                    {
                        text = view.GetCellText(SectionType.Body,
                            body.FirstRowNumber + r, body.FirstColumnNumber + c);
                    }
                    catch { continue; }

                    if (text == null) continue;
                    text = text.Trim();
                    if (text.Length == 0) continue;
                    if (known.Contains(text)) return text;
                }
            }
            return null;
        }

        internal static void LoadPublishedRows(Document doc, ArmSpecificationData data, IEnumerable<string> marks)
        {
            foreach (string mark in marks)
            {
                if (data.PublishedRows.ContainsKey(mark) || !data.PublishedViews.TryGetValue(mark, out var views)) continue;

                var rows = new List<ArmSpecRow>();
                data.PublishedRows.Add(mark, rows);

                var frames = data.Elements.Where(x => x.Included
                    && string.Equals(mark, x.ConstructionMark, StringComparison.OrdinalIgnoreCase)
                    && ArmSpecGroupNames.IsKarkas(ArmSpecGroupNames.ForElement(x))).ToList();
                try
                {
                    foreach (var item in views)
                    {
                        var view = (ViewSchedule)doc.GetElement(new ElementId(item.ViewId));
                        var elements = SteelConsumptionCalculator.ParseSchedule(view, data.Warnings);
                        rows.AddRange(ArmSpecificationBuilder.FromSchedule(
                            mark, item.Group, elements, frames));
                    }
                }
                catch (Exception ex)
                {
                    rows.Clear();
                    data.Warnings.Add($"{mark}: не удалось прочитать комплект спецификаций Revit. {ex.Message}");
                }
            }
        }

        private static string SafeUniqueId(Element element)
        {
            try
            {
                return element.UniqueId ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>
        /// Внутренняя арматура каркаса: параметры «ЕС_m{диаметр} {класс}».
        /// </summary>
        public static List<ArmInnerMass> ReadInnerMasses(Element instance, Element type)
        {
            var result = new List<ArmInnerMass>();

            foreach (Parameter parameter in ArmParamReader.AllParameters(instance, type))
            {
                string name;
                try
                {
                    name = parameter.Definition.Name ?? string.Empty;
                }
                catch
                {
                    continue;
                }

                Match match = InnerMassRegex.Match(name);
                if (!match.Success) continue;

                double diameter;
                if (!double.TryParse(match.Groups["diam"].Value.Replace(',', '.'),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out diameter))
                {
                    continue;
                }
                if (diameter <= 0) continue;

                string steelClass = EArmElementConstants.NormalizeClass(match.Groups["cls"].Value);

                double mass = ArmParamReader.ReadInUnits(parameter, UnitTypeId.Kilograms);
                if (mass <= 0 || string.IsNullOrEmpty(steelClass)) continue;

                result.Add(new ArmInnerMass
                {
                    ParameterName = name,
                    DiameterMm = diameter,
                    SteelClass = steelClass,
                    MassKg = mass,
                });
            }

            return result;
        }
    }

    /// <summary>
    /// Разбор имени спецификации арматуры: «21_АРМ_Дж1_Каркасы», «21_Пм1_4. Гнутые».
    /// Без Revit API — можно проверять отдельно от модели.
    /// </summary>
    internal static class ArmScheduleNames
    {
        private static readonly Regex LegacyName = new Regex(
            @"^\d+_(?<mark>.+)_(?:(?<group>[1-6])\.\s*\S.*|(?<kind>Гнутые|Фоновая|Прямые))$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Марка по вхождению в имя («21_АРМ_Дж1_Каркасы» содержит «Дж1»).</summary>
        public static string MatchMarkByName(string scheduleName, IEnumerable<string> marks)
        {
            if (string.IsNullOrEmpty(scheduleName) || marks == null) return null;

            string best = null;
            foreach (string mark in marks)
            {
                if (string.IsNullOrWhiteSpace(mark)) continue;
                if (scheduleName.IndexOf(mark, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (best == null || mark.Length > best.Length) best = mark;
            }
            return best;
        }

        /// <summary>Старое правило: «21_Пм1_4. Гнутые» → «Пм1» (для марок без элементов).</summary>
        public static string MarkFromLegacyName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            Match match = LegacyName.Match(name);
            return match.Success ? match.Groups["mark"].Value : null;
        }

        /// <summary>Группа по имени спецификации: «4. Гнутые», «Каркасы», «Продавливания»…</summary>
        public static EArmSpecGroup GroupFromScheduleName(string name)
        {
            if (string.IsNullOrEmpty(name)) return EArmSpecGroup.None;

            Match match = Regex.Match(name, @"(?:^|_)(?<group>[1-6])\.\s*\S");
            if (match.Success)
            {
                int value;
                if (int.TryParse(match.Groups["group"].Value, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out value)
                    && value >= 1 && value <= 6)
                {
                    return (EArmSpecGroup)value;
                }
            }

            string lower = name.ToLowerInvariant();
            if (lower.IndexOf("продавл", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Punching;
            if (lower.IndexOf("балкон", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Balcony;
            if (lower.IndexOf("поддерж", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Supporting;
            if (lower.IndexOf("диафрагм", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Diaphragm;
            if (lower.IndexOf("колонн", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Column;
            if (lower.IndexOf("каркас", StringComparison.Ordinal) >= 0) return EArmSpecGroup.Supporting;
            if (lower.IndexOf("гнут", StringComparison.Ordinal) >= 0) return EArmSpecGroup.BentDetail;
            if (lower.IndexOf("фонов", StringComparison.Ordinal) >= 0) return EArmSpecGroup.BackgroundBar;
            if (lower.IndexOf("прям", StringComparison.Ordinal) >= 0) return EArmSpecGroup.StraightBar;
            return EArmSpecGroup.None;
        }
    }
}