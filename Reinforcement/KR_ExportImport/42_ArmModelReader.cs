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
    /// Скорость: параметры типа читаются один раз на типоразмер и кэшируются,
    /// поиск идёт по GUID из ФОП (быстрее, чем по строке). Внутренняя арматура
    /// каркаса («ЕС_m10 А500С») тоже берётся с типа.
    /// </para>
    /// </summary>
    public static class ArmModelReader
    {
        /// <summary>«ЕС_m10 А500С», «ЕС_m 6 А240», «ЕС_M12 A500C».</summary>
        private static readonly Regex InnerMassRegex = new Regex(
            @"^\s*ЕС_m\s*(?<diam>\d{1,3}(?:[.,]\d+)?)\s*(?<cls>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Категории арматуры. В проекте — только 2D «Детали»
        /// (OST_DetailComponents).
        /// </summary>
        public static BuiltInCategory[] Categories =
        {
            BuiltInCategory.OST_DetailComponents,
        };

        /// <summary>Данные, прочитанные с типоразмера (кэшируются по типу).</summary>
        internal sealed class TypeInfo
        {
            public string ElementType = string.Empty;
            public string ElementMark = string.Empty;
            public string SteelClass = string.Empty;
            public string Manufacturer = string.Empty;
            public string Naimenovanie = string.Empty;
            public double DiameterMm;
            public double LengthMm;
            public double MassKg;
            public double Quantity;
            public bool Included = true;

            /// <summary>
            /// Параметры «типа» привязаны к экземпляру (бывает у части семейств):
            /// тогда читаем их с экземпляра, а не с типа.
            /// </summary>
            public bool BoundToInstance;

            public List<ArmInnerMass> InnerMasses = new List<ArmInnerMass>();
        }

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
            var typeCache = new Dictionary<long, TypeInfo>();
            var typeElementCache = new Dictionary<long, Element>();

            int total = 0;
            int done = 0;
            int withoutMark = 0;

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
                        armElement = ReadElement(doc, element, typeCache, typeElementCache);
                    }
                    catch
                    {
                        armElement = null;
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
                        data.Warnings.Add(string.Format(
                            "Загрузка прервана: прочитано {0} из {1}.", done, total));
                        break;
                    }
                }

                if (progress != null) progress(done, total);
            }
            catch (Exception ex)
            {
                data.Warnings.Add("Ошибка чтения арматуры: " + ex.Message);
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

        /// <summary>
        /// Читает один элемент «Детали» (с кэшем по типоразмеру).
        /// </summary>
        internal static ArmSpecElement ReadElement(
            Document doc, Element element,
            Dictionary<long, TypeInfo> typeCache = null,
            Dictionary<long, Element> typeElementCache = null)
        {
            if (element == null) return null;

            long typeId = 0;
            Element type = null;
            try
            {
                ElementId id = element.GetTypeId();
                if (id != null && id != ElementId.InvalidElementId)
                {
                    typeId = id.Value;
                    if (typeElementCache != null && typeElementCache.TryGetValue(typeId, out type))
                    {
                        // из кэша
                    }
                    else
                    {
                        type = doc != null ? doc.GetElement(id) : null;
                        if (typeElementCache != null) typeElementCache[typeId] = type;
                    }
                }
            }
            catch
            {
                type = null;
            }

            TypeInfo info;
            if (typeCache == null || !typeCache.TryGetValue(typeId, out info))
            {
                info = ReadTypeInfo(type);
                if (typeCache != null) typeCache[typeId] = info;
            }

            bool karkas = ArmSpecGroupNames.IsKarkas(
                ArmSpecGroupNames.FromElementType(info.ElementType));

            var result = new ArmSpecElement
            {
                ElementId = element.Id == null ? 0 : element.Id.Value,
                UniqueId = SafeUniqueId(element),

                ConstructionMark = ArmParamReader.ReadString(element, type, ArmSpecParameters.ConstructionMark),
                AssemblyMark = ArmParamReader.ReadString(element, type, ArmSpecParameters.AssemblyMark),
                Section = ArmParamReader.ReadString(element, type, ArmSpecParameters.Section),

                AssemblyCount = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.AssemblyCount),
                ConstructionCount = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.ConstructionCount),

                ElementType = info.ElementType,
                ElementMark = info.ElementMark,
                SteelClass = info.SteelClass,
                DiameterMm = info.DiameterMm,
                LengthMm = info.LengthMm,
                MassKg = info.MassKg,
                Quantity = info.Quantity,
                Included = info.Included,
                InnerMasses = info.InnerMasses,
            };

            // Редкий случай: в семействе те же параметры привязаны к экземпляру
            if (info.BoundToInstance)
            {
                result.ElementType = ArmParamReader.ReadString(element, type, ArmSpecParameters.ElementType);
                result.ElementMark = ArmParamReader.ReadString(element, type, ArmSpecParameters.ElementMark);
                result.SteelClass = EArmElementConstants.NormalizeClass(
                    ArmParamReader.ReadString(element, type, ArmSpecParameters.SteelClass));
                result.DiameterMm = ArmParamReader.ReadLengthMm(element, type, ArmSpecParameters.Diameter);
                result.LengthMm = ArmParamReader.ReadLengthMm(element, type, ArmSpecParameters.Length);
                result.MassKg = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.Mass);
                result.Quantity = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.Quantity);
                result.Included = ArmParamReader.ReadYesNo(element, type, ArmSpecParameters.IncludeInSpec);

                karkas = ArmSpecGroupNames.IsKarkas(
                    ArmSpecGroupNames.FromElementType(result.ElementType));
            }

            // «Номер проекта» и «Число» нужны только каркасам — не тратим на них
            // строковый поиск у каждой детали
            if (karkas)
            {
                result.ProjectNumber = ArmParamReader.ReadString(element, type, ArmSpecParameters.ProjectNumber);
                result.Number = ArmParamReader.ReadNumber(element, type, ArmSpecParameters.Number);
            }

            // Наименование: ADSK_Наименование обычно на типе — на экземпляре смотрим,
            // только если на типе пусто
            string naimenovanie = info.Naimenovanie;
            if (string.IsNullOrWhiteSpace(naimenovanie))
            {
                naimenovanie = ArmParamReader.ReadString(element, type, ArmSpecParameters.Naimenovanie);
            }
            result.Name = naimenovanie;

            // «Изготовитель» — если не нашли на типе, пробуем на экземпляре
            result.Manufacturer = string.IsNullOrWhiteSpace(info.Manufacturer)
                ? ArmParamReader.ReadString(element, type, ArmSpecParameters.Manufacturer)
                : info.Manufacturer;

            // «Число» (у каркасов продавливания/балконных), иначе «• Количество»
            if (result.Number <= 0) result.Number = info.Quantity;
            if (result.Number <= 0) result.Number = result.ConstructionCount;

            // Внутренняя арматура: обычно на типе; если там пусто и это каркас —
            // смотрим параметры экземпляра
            if ((result.InnerMasses == null || result.InnerMasses.Count == 0) && karkas)
            {
                result.InnerMasses = ReadInnerMasses(element, null);
            }

            return result;
        }

        private static TypeInfo ReadTypeInfo(Element type)
        {
            var info = new TypeInfo();
            if (type == null) return info;

            info.ElementType = ArmParamReader.ReadString(type, null, ArmSpecParameters.ElementType);
            info.ElementMark = ArmParamReader.ReadString(type, null, ArmSpecParameters.ElementMark);
            info.SteelClass = EArmElementConstants.NormalizeClass(
                ArmParamReader.ReadString(type, null, ArmSpecParameters.SteelClass));
            info.Manufacturer = ArmParamReader.ReadString(type, null, ArmSpecParameters.Manufacturer);
            info.Naimenovanie = ArmParamReader.ReadString(type, null, ArmSpecParameters.Naimenovanie);

            info.DiameterMm = ArmParamReader.ReadLengthMm(type, null, ArmSpecParameters.Diameter);
            info.LengthMm = ArmParamReader.ReadLengthMm(type, null, ArmSpecParameters.Length);
            info.MassKg = ArmParamReader.ReadNumber(type, null, ArmSpecParameters.Mass);
            info.Quantity = ArmParamReader.ReadNumber(type, null, ArmSpecParameters.Quantity);
            info.Included = ArmParamReader.ReadYesNo(type, null, ArmSpecParameters.IncludeInSpec);

            info.InnerMasses = ReadInnerMasses(null, type);

            // если «Тип элемента» на типе не нашёлся — похоже, в этом семействе
            // параметры привязаны к экземпляру
            info.BoundToInstance = string.IsNullOrEmpty(info.ElementType);
            return info;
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

                if (name.IndexOf(ArmSpecParameters.InnerMassPrefix,
                        StringComparison.OrdinalIgnoreCase) != 0)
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

                double mass = ArmParamReader.ReadParameterNumber(parameter);
                if (mass <= 0) continue;

                result.Add(new ArmInnerMass
                {
                    ParameterName = name,
                    DiameterMm = diameter,
                    SteelClass = steelClass,
                    MassKg = Math.Round(mass, 3),
                });
            }

            return result;
        }
    }
}
