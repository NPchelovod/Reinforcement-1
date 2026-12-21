using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Имена параметров проекта (ровно как в файле общих параметров — ФОП)
    /// и их GUID.
    /// <para>
    /// В ФОП имя параметра записано вместе с префиксом: «◦ …» — параметр
    /// экземпляра, «• …» — параметр типа. GUID берём из ФОП: поиск по GUID
    /// заметно быстрее, чем по строке.
    /// </para>
    /// </summary>
    public static class ArmSpecParameters
    {
        // ---------- Параметры экземпляра (◦) ----------
        public const string ConstructionMark = "◦ Марка конструкции";
        public const string AssemblyMark = "◦ Марка сборки";
        public const string Section = "◦ Раздел";
        public const string AssemblyCount = "◦ Количество сборок";
        public const string ConstructionCount = "◦ Количество конструкций";
        public const string Directory = "◦ Директория";
        public const string SpecAssembly = "◦ Специфицировать сборку";

        // ---------- Параметры типа (•) ----------
        public const string ElementType = "• Тип элемента";
        public const string ElementMark = "• Марка элемента";
        public const string IncludeInSpec = "• Учет в спецификации";
        public const string Quantity = "• Количество";
        public const string Mass = "• Масса";
        public const string Diameter = "• Диаметр";
        public const string Length = "• Длина";
        public const string SteelClass = "• Класс стали";
        public const string Step = "• Шаг";

        // ---------- Не из ФОП (стандартные/семейные) ----------
        public const string Naimenovanie = "ADSK_Наименование";
        public const string ProjectNumber = "Номер проекта";
        public const string Manufacturer = "Изготовитель";
        public const string Number = "Число";

        /// <summary>Суффикс в обозначении по умолчанию (меняется в настройках окна).</summary>
        public const string DefaultDesignationSuffix = ".И-";

        /// <summary>Префикс параметров внутренней арматуры каркаса: «ЕС_m10 А500С».</summary>
        public const string InnerMassPrefix = "ЕС_m";

        public const string UnitMeter = "м";
        public const string UnitPiece = "шт";
        public const string PerMeterSuffix = "L=п.м";

        /// <summary>GUID параметров из ФОП.</summary>
        private static readonly Dictionary<string, Guid> GuidMap =
            new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
            {
                { ConstructionMark, new Guid("468bb38b-9b41-4292-b1a4-040d0661e3d9") },
                { AssemblyMark, new Guid("cd7db892-707a-45b0-9ed5-30c00608cc17") },
                { Section, new Guid("22c659e7-53b7-42b6-b73c-839c152b907b") },
                { AssemblyCount, new Guid("547c19a3-d346-46c9-98a4-8f654d9544f4") },
                { ConstructionCount, new Guid("70c22f40-0106-49af-8d80-67aa4a225b85") },
                { Directory, new Guid("f3ce110c-806b-4581-82fa-17fe5fd900b2") },
                { SpecAssembly, new Guid("783d1539-6871-4d03-837d-f0ea3901dbca") },

                { ElementType, new Guid("4c8d6b4e-568d-4612-aea0-0c516cf5df95") },
                { ElementMark, new Guid("8347a5e9-432c-47ef-a624-529e2a53ac98") },
                { IncludeInSpec, new Guid("c1bbdf86-4ac4-4f8a-bbb5-a758ee01476d") },
                { Quantity, new Guid("7f51e722-f864-4418-b49e-421f9d03ba8d") },
                { Mass, new Guid("d4c5ff99-907d-4e5d-b7f7-c1dda6c281fd") },
                { Diameter, new Guid("76c63204-ece6-484d-86f9-47db4bb54c33") },
                { Length, new Guid("a7882f51-c705-4302-b61e-4ac8824cb399") },
                { SteelClass, new Guid("b4eb339e-ea72-49c4-8ccf-6e65dd728081") },
                { Step, new Guid("acae287d-14c7-4bd9-a57b-3824537b182b") },
            };

        /// <summary>GUID параметра по имени; Guid.Empty — если параметр не из ФОП.</summary>
        public static Guid GuidOf(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Guid.Empty;

            Guid guid;
            return GuidMap.TryGetValue(name, out guid) ? guid : Guid.Empty;
        }

        /// <summary>Убирает префикс «◦ » / «• » из имени.</summary>
        public static string WithoutPrefix(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            return "◦•*".IndexOf(name[0]) >= 0 ? name.Substring(1).TrimStart() : name;
        }
    }

    /// <summary>
    /// Масса 1 погонного метра арматуры по таблице из инструкции.
    /// </summary>
    public static class ArmRebarMass
    {
        private static readonly Dictionary<double, double> Table = new Dictionary<double, double>
        {
            { 3, 0.055 }, { 4, 0.098 }, { 5, 0.153 }, { 6, 0.222 },
            { 8, 0.395 }, { 10, 0.617 }, { 12, 0.888 }, { 14, 1.208 },
            { 16, 1.578 }, { 18, 1.998 }, { 20, 2.465 }, { 22, 2.984 },
            { 25, 3.85 }, { 28, 4.83 }, { 32, 6.31 }, { 36, 7.99 }, { 40, 9.865 },
        };

        /// <summary>Масса 1 м, кг/м.</summary>
        public static double KgPerMeter(double diameterMm)
        {
            if (diameterMm <= 0) return 0;

            double value;
            if (Table.TryGetValue(Math.Round(diameterMm, 6), out value)) return value;

            return Math.Round(EArmElementConstants.MassPerMeterKg(diameterMm), 4);
        }
    }

    /// <summary>
    /// Чтение параметров Revit: быстрый путь по GUID из ФОП, затем по имени
    /// (с префиксом и без), с экземпляра и с типа.
    /// </summary>
    public static class ArmParamReader
    {
        /// <summary>Параметр по имени: GUID → имя как в ФОП → имя без префикса.</summary>
        public static Parameter Find(Element instance, Element type, string name) =>
            Find(instance, type, name, null);

        internal static Parameter Find(Element instance, Element type, string name, TypeParameterLookup typeLookup)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            Guid guid = ArmSpecParameters.GuidOf(name);
            if (guid != Guid.Empty)
            {
                Parameter byGuid = GetByGuid(instance, guid) ??
                    (typeLookup == null ? GetByGuid(type, guid) : typeLookup.ByGuid(guid));
                if (byGuid != null && byGuid.HasValue) return byGuid;
            }

            foreach (string variant in NameVariants(name))
            {
                Parameter parameter = Lookup(instance, variant);
                if (parameter != null && parameter.HasValue) return parameter;
                parameter = typeLookup == null ? Lookup(type, variant) : typeLookup.ByName(variant);
                if (parameter != null && parameter.HasValue) return parameter;
            }

            return null;
        }

        internal sealed class TypeParameterLookup
        {
            private readonly Element _type;
            private readonly Dictionary<Guid, Parameter> _byGuid = new Dictionary<Guid, Parameter>();
            private readonly Dictionary<string, Parameter> _byName = new Dictionary<string, Parameter>(StringComparer.Ordinal);

            internal TypeParameterLookup(Element type)
            {
                _type = type;
            }

            internal Parameter ByGuid(Guid guid)
            {
                if (_byGuid.TryGetValue(guid, out Parameter parameter)) return parameter;
                parameter = GetByGuid(_type, guid);
                _byGuid.Add(guid, parameter);
                return parameter;
            }

            internal Parameter ByName(string name)
            {
                if (_byName.TryGetValue(name, out Parameter parameter)) return parameter;
                parameter = Lookup(_type, name);
                _byName.Add(name, parameter);
                return parameter;
            }
        }

        private static IEnumerable<string> NameVariants(string name)
        {
            yield return name;

            string bare = ArmSpecParameters.WithoutPrefix(name);
            foreach (string variant in new[] { bare, "◦ " + bare, "• " + bare, "* " + bare, "*" + bare })
            {
                if (variant != name) yield return variant;
            }
        }

        private static Parameter GetByGuid(Element element, Guid guid)
        {
            if (element == null || guid == Guid.Empty) return null;
            try
            {
                return element.get_Parameter(guid);
            }
            catch
            {
                return null;
            }
        }

        private static Parameter Lookup(Element element, string name)
        {
            if (element == null || string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                return element.LookupParameter(name);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Строковое значение параметра.</summary>
        public static string ReadString(Element instance, Element type, string name) =>
            ReadParameterString(Find(instance, type, name));

        internal static string ReadParameterString(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return string.Empty;

            try
            {
                if (parameter.StorageType == StorageType.String)
                {
                    return (parameter.AsString() ?? string.Empty).Trim();
                }
                return (parameter.AsValueString() ?? string.Empty).Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        /// <summary>Числовое значение параметра (без пересчёта единиц).</summary>
        public static double ReadNumber(Element instance, Element type, string name, double fallback = 0)
        {
            Parameter parameter = Find(instance, type, name);
            return ReadParameterNumber(parameter, fallback);
        }

        /// <summary>Число из готового параметра.</summary>
        public static double ReadParameterNumber(Parameter parameter, double fallback = 0)
        {
            if (parameter == null || !parameter.HasValue) return fallback;

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.Integer:
                        return parameter.AsInteger();
                    case StorageType.Double:
                        return parameter.AsDouble();
                    case StorageType.String:
                        double value;
                        string text = (parameter.AsString() ?? string.Empty)
                            .Replace(',', '.').Trim();
                        if (double.TryParse(text, NumberStyles.Float,
                                CultureInfo.InvariantCulture, out value))
                        {
                            return value;
                        }
                        return fallback;
                    default:
                        return fallback;
                }
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>
        /// Длина в миллиметрах. Параметр типа «Длина» в Revit хранится в футах —
        /// пересчитываем; обычное число (мм) возвращаем как есть.
        /// </summary>
        public static double ReadLengthMm(Element instance, Element type, string name, double fallback = 0)
        {
            return ReadInUnits(Find(instance, type, name), UnitTypeId.Millimeters, fallback);
        }

        internal static double ReadInUnits(Parameter parameter, ForgeTypeId units, double fallback = 0)
        {
            double value = ReadParameterNumber(parameter, fallback);
            if (parameter == null || !parameter.HasValue || parameter.StorageType != StorageType.Double)
                return value;

            try
            {
                ForgeTypeId spec = parameter.Definition.GetDataType();
                if (!UnitUtils.IsMeasurableSpec(spec) || spec.Equals(SpecTypeId.Number)) return value;
                return UnitUtils.IsValidUnit(spec, units)
                    ? UnitUtils.ConvertFromInternalUnits(value, units)
                    : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        /// <summary>Да/нет параметра «• Учет в спецификации». Нет параметра — «да».</summary>
        public static bool ReadYesNo(Element instance, Element type, string name) =>
            ReadParameterYesNo(Find(instance, type, name));

        internal static bool ReadParameterYesNo(Parameter parameter)
        {
            if (parameter == null || !parameter.HasValue) return true;

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.Integer:
                        return parameter.AsInteger() != 0;
                    case StorageType.String:
                        string text = (parameter.AsString() ?? string.Empty).Trim().ToLowerInvariant();
                        return text == "да" || text == "yes" || text == "1" || text == "true" || text == "y";
                    default:
                        return true;
                }
            }
            catch
            {
                return true;
            }
        }

        /// <summary>Все параметры экземпляра и типа (без повторов по имени).</summary>
        public static IEnumerable<Parameter> AllParameters(Element instance, Element type)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<Parameter>();

            foreach (Element element in new[] { instance, type })
            {
                if (element == null) continue;

                ParameterSet parameters;
                try
                {
                    parameters = element.Parameters;
                }
                catch
                {
                    continue;
                }
                if (parameters == null) continue;

                foreach (Parameter parameter in parameters)
                {
                    if (parameter == null || !parameter.HasValue || parameter.Definition == null) continue;
                    if (!seen.Add(parameter.Definition.Name)) continue;
                    result.Add(parameter);
                }
            }

            return result;
        }
    }
}
