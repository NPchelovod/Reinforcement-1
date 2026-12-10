using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Кэш чтения параметров по имени: «как прочитать параметр X у элемента типа T».
    ///
    /// <para>
    /// Зачем. <c>LookupParameter</c> ищет параметр по строке и на каждом элементе делает
    /// это заново. В поиске («Найти») такое разрешение выполнялось на каждый фильтр
    /// для каждого элемента модели, а если параметра у элемента нет — ещё и полным
    /// перебором всех его параметров с нормализацией имён. На большой модели это
    /// десятки миллионов сравнений строк.
    /// </para>
    ///
    /// <para>
    /// Что делает. Результат разрешения имени запоминается на пару (тип элемента, имя):
    /// как именно читать — по GUID общего параметра, по <see cref="Definition"/> или по
    /// <see cref="BuiltInParameter"/>. Дальше остаётся один-два
    /// <c>get_Parameter(...)</c> вместо десятка <c>LookupParameter</c>.
    /// <b>Отрицательный результат тоже кэшируется</b>: если у типа параметра нет,
    /// следующие элементы этого типа уже не платят за полный перебор.
    /// </para>
    ///
    /// <para>
    /// Как пользоваться в любом процессе:
    /// <code>
    /// var cache = ParameterCache.For(doc);          // общий кэш на документ
    /// string mark = cache.GetValue(el, "Марка");
    /// bool?  spec = cache.GetYesNo(el, "• Учет в спецификации");
    /// </code>
    /// Нужен отдельный, независимый кэш (например, на один проход) — создавайте
    /// <c>new ParameterCache(doc)</c> и не забывайте <see cref="Clear"/>.
    /// </para>
    ///
    /// <para>
    /// Потокобезопасности нет намеренно: Revit API однопоточный, все вызовы идут
    /// из главного потока. Общий кэш <see cref="For"/> защищён блокировкой только
    /// на момент выдачи экземпляра.
    /// </para>
    ///
    /// <para>
    /// Важно: кэш живёт в пределах одного <see cref="Document"/>. Если параметры
    /// на элементе поменялись (тип переименовали, параметр добавили), кэш можно
    /// сбросить вызовом <see cref="Clear"/> — иначе для такого типа сохранится
    /// устаревший «параметра нет».
    /// </para>
    /// </summary>
    public sealed class ParameterCache
    {
        // ======================= общий кэш на документ =======================
        private static readonly object _sharedLock = new object();
        private static ParameterCache _shared;

        /// <summary>
        /// Общий кэш для документа. Документ сменился — кэш пересоздаётся.
        /// </summary>
        public static ParameterCache For(Document doc)
        {
            if (doc == null) return null;

            lock (_sharedLock)
            {
                if (_shared == null || !_shared.IsFor(doc))
                    _shared = new ParameterCache(doc);

                return _shared;
            }
        }

        /// <summary>Сбросить общий кэш (например, после массового изменения параметров).</summary>
        public static void ResetShared()
        {
            lock (_sharedLock)
            {
                _shared = null;
            }
        }

        // =============================== данные ===============================

        private readonly Document _doc;

        /// <summary>Элемент типа по Id типа: <c>doc.GetElement(typeId)</c> — самый частый вызов.</summary>
        private readonly Dictionary<long, Element> _typeElements = new Dictionary<long, Element>();

        /// <summary>Как читать параметр для конкретного типа.</summary>
        private readonly Dictionary<ParamKey, ParamAccess> _access = new Dictionary<ParamKey, ParamAccess>();

        /// <summary>Имя параметра → нормализованное имя (без префикса, пробелов, в нижнем регистре).</summary>
        private readonly Dictionary<string, string> _normalizedNames =
            new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Имя параметра → варианты написания с префиксами ФОП.</summary>
        private readonly Dictionary<string, string[]> _variants =
            new Dictionary<string, string[]>(StringComparer.Ordinal);

        public ParameterCache(Document doc)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        }

        public Document Document => _doc;

        public bool IsFor(Document doc) => ReferenceEquals(_doc, doc);

        /// <summary>Сбросить всё, что накопилось (документ тот же).</summary>
        public void Clear()
        {
            _typeElements.Clear();
            _access.Clear();
            _normalizedNames.Clear();
            _variants.Clear();
        }

        // ============================ чтение ============================

        /// <summary>Параметр по имени: на элементе, затем на его типе. null — нет или пуст.</summary>
        public Parameter Find(Element el, string name)
        {
            if (el == null || string.IsNullOrEmpty(name)) return null;
            if (!ReferenceEquals(SafeDocument(el), _doc)) return null;   // элемент из другого документа

            Element typeEl = GetTypeElement(el);
            long typeKey = GetTypeKey(el);

            var key = new ParamKey(typeKey, NormalizeName(name));

            ParamAccess cached;
            if (_access.TryGetValue(key, out cached))
            {
                if (!cached.Found) return null;

                Parameter fast = Apply(el, typeEl, cached);
                if (fast != null) return fast;

                // Не совпало — параметр переименовали или поменяли привязку.
                // Разрешаем заново и обновляем запись (один раз, дальше снова быстро).
            }

            ParamAccess resolved = Resolve(el, typeEl, name);
            _access[key] = resolved;

            return resolved.Found ? Apply(el, typeEl, resolved) : null;
        }

        /// <summary>Значение параметра строкой; null — параметра нет или он пуст.</summary>
        public string GetValue(Element el, string name) => ReadValueOrNull(Find(el, name));

        /// <summary>Значение «да/нет»; null — параметра нет или значение не распознано.</summary>
        public bool? GetYesNo(Element el, string name)
        {
            Parameter p = Find(el, name);
            if (p == null) return null;

            try
            {
                if (p.StorageType == StorageType.Integer)
                    return p.AsInteger() != 0;
            }
            catch { }

            return ParseYesNo(ReadValueOrNull(p));
        }

        /// <summary>
        /// Элемент типа для элемента: кэшируется по Id типа, потому что
        /// <c>doc.GetElement(el.GetTypeId())</c> вызывался по несколько раз на элемент.
        /// </summary>
        public Element GetTypeElement(Element el)
        {
            if (el == null) return null;

            ElementId typeId;
            try { typeId = el.GetTypeId(); }
            catch { return null; }

            if (typeId == null || typeId == ElementId.InvalidElementId) return null;

            long key = typeId.Value;

            Element cached;
            if (_typeElements.TryGetValue(key, out cached)) return cached;

            Element typeEl = null;
            try { typeEl = _doc.GetElement(typeId); }
            catch { }

            _typeElements[key] = typeEl;
            return typeEl;
        }

        public int CachedTypeCount => _typeElements.Count;

        public int CachedAccessCount => _access.Count;

        // ==================== разрешение имени (медленный путь) ====================

        private ParamAccess Resolve(Element el, Element typeEl, string name)
        {
            // 1) общий параметр ФОП по GUID — точнее любого имени
            Guid guid = ArmSpecParameters.GuidOf(name);
            if (guid != Guid.Empty &&
                (HasUsableValue(GetParameterSafe(el, guid)) ||
                 HasUsableValue(GetParameterSafe(typeEl, guid))))
            {
                return new ParamAccess { Found = true, Guid = guid };
            }

            // 2) по имени с вариантами префиксов ФОП
            foreach (string variant in VariantsOf(name))
            {
                Parameter p = el.LookupParameter(variant);
                if (HasUsableValue(p))
                    return new ParamAccess { Found = true, Definition = p.Definition };

                p = typeEl?.LookupParameter(variant);
                if (HasUsableValue(p))
                    return new ParamAccess { Found = true, Definition = p.Definition };
            }

            // 3) стандартный параметр Revit
            BuiltInParameter bip = MapNameToBuiltIn(name);
            if (bip != BuiltInParameter.INVALID &&
                (HasUsableValue(GetParameterSafe(el, bip)) ||
                 HasUsableValue(GetParameterSafe(typeEl, bip))))
            {
                return new ParamAccess { Found = true, Bip = bip };
            }

            // 4) последний шанс: поиск по нормализованному имени среди всех параметров
            string target = NormalizeName(name);
            if (target.Length > 0)
            {
                Parameter found = FindByNormalizedName(el.Parameters, target);
                if (found != null)
                    return new ParamAccess { Found = true, Definition = found.Definition };

                found = FindByNormalizedName(typeEl?.Parameters, target);
                if (found != null)
                    return new ParamAccess { Found = true, Definition = found.Definition };
            }

            // параметра у этого типа нет — запомним это, чтобы больше не искать
            return new ParamAccess { Found = false };
        }

        /// <summary>Быстрое применение уже найденного способа чтения: экземпляр, затем тип.</summary>
        private static Parameter Apply(Element el, Element typeEl, ParamAccess access)
        {
            if (access.Guid != Guid.Empty)
            {
                Parameter p = GetParameterSafe(el, access.Guid);
                if (HasUsableValue(p)) return p;

                p = GetParameterSafe(typeEl, access.Guid);
                if (HasUsableValue(p)) return p;
            }

            if (access.Definition != null)
            {
                Parameter p = GetParameterSafe(el, access.Definition);
                if (HasUsableValue(p)) return p;

                p = GetParameterSafe(typeEl, access.Definition);
                if (HasUsableValue(p)) return p;
            }

            if (access.Bip != BuiltInParameter.INVALID)
            {
                Parameter p = GetParameterSafe(el, access.Bip);
                if (HasUsableValue(p)) return p;

                p = GetParameterSafe(typeEl, access.Bip);
                if (HasUsableValue(p)) return p;
            }

            return null;
        }

        private static Parameter GetParameterSafe(Element el, Guid guid)
        {
            if (el == null) return null;
            try { return el.get_Parameter(guid); } catch { return null; }
        }

        private static Parameter GetParameterSafe(Element el, Definition def)
        {
            if (el == null || def == null) return null;
            try { return el.get_Parameter(def); } catch { return null; }
        }

        private static Parameter GetParameterSafe(Element el, BuiltInParameter bip)
        {
            if (el == null) return null;
            try { return el.get_Parameter(bip); } catch { return null; }
        }

        private Parameter FindByNormalizedName(ParameterSet parameters, string target)
        {
            if (parameters == null || string.IsNullOrEmpty(target)) return null;

            foreach (Parameter p in parameters)
            {
                if (p?.Definition == null) continue;
                if (NormalizeName(p.Definition.Name) != target) continue;
                if (HasUsableValue(p)) return p;
            }
            return null;
        }

        // ============================ ключи и имена ============================

        /// <summary>
        /// Ключ «тип элемента». У элементов без типа (аннотации, линии) — категория,
        /// чтобы кэш не смешивал разные наборы параметров.
        /// </summary>
        private static long GetTypeKey(Element el)
        {
            try
            {
                ElementId typeId = el.GetTypeId();
                if (typeId != null && typeId != ElementId.InvalidElementId)
                    return typeId.Value;
            }
            catch { }

            try
            {
                ElementId categoryId = el.Category?.Id;
                if (categoryId != null && categoryId != ElementId.InvalidElementId)
                    return -(categoryId.Value + 1);
            }
            catch { }

            return 0L;
        }

        private static Document SafeDocument(Element el)
        {
            try { return el.Document; } catch { return null; }
        }

        private string[] VariantsOf(string name)
        {
            string[] cached;
            if (_variants.TryGetValue(name, out cached)) return cached;

            cached = BuildVariants(name);
            _variants[name] = cached;
            return cached;
        }

        private static string[] BuildVariants(string name)
        {
            string key = name.Trim();
            string bare = WithoutPrefix(key);

            // порядок важен: сначала точное имя, потом без префикса, потом с префиксами
            return bare == key
                ? new[] { key, "◦ " + bare, "• " + bare, "* " + bare, "*" + bare }
                : new[] { key, bare, "◦ " + bare, "• " + bare, "* " + bare, "*" + bare };
        }

        /// <summary>Нормализованное имя с кэшем: без префикса, пробелов и регистра.</summary>
        public string NormalizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            string cached;
            if (_normalizedNames.TryGetValue(name, out cached)) return cached;

            string normalized = NormalizeNameCore(name);
            _normalizedNames[name] = normalized;
            return normalized;
        }

        public static string NormalizeNameCore(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            string text = name.Trim(TrimChars);
            if (text.Length > 1 && "◦•*".IndexOf(text[0]) >= 0)
                text = text.Substring(1);

            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>Имя без префикса ФОП: «• Марка элемента» → «Марка элемента».</summary>
        public static string WithoutPrefix(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;

            string text = name.Trim();
            if (text.Length > 1 && "◦•*".IndexOf(text[0]) >= 0)
                return text.Substring(1).TrimStart();
            return text;
        }

        /// <summary>Стандартные параметры Revit, которые ищутся по BuiltInParameter.</summary>
        public static BuiltInParameter MapNameToBuiltIn(string name)
        {
            switch (name?.Trim().ToLowerInvariant())
            {
                case "марка":
                case "марка элемента":
                    return BuiltInParameter.ALL_MODEL_MARK;
                case "марка типоразмера":
                    return BuiltInParameter.ALL_MODEL_TYPE_MARK;
                case "описание":
                    return BuiltInParameter.ALL_MODEL_DESCRIPTION;
                case "комментарии":
                    return BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS;
                default:
                    return BuiltInParameter.INVALID;
            }
        }

        // ============================ значения ============================

        private static readonly char[] TrimChars = new[]
        {
            ' ', '\t', '\r', '\n', '\f', '\v',
            '\u00A0', '\uFEFF', '\u200B', '\u200C', '\u200D', '\u2060'
        };

        /// <summary>Значение параметра как строка; null — параметра нет или он пуст.</summary>
        public static string ReadValueOrNull(Parameter p)
        {
            if (p == null || !p.HasValue) return null;

            try
            {
                StorageType storage = p.StorageType;
                if (storage == StorageType.String)
                {
                    string text = SafeTrim(p.AsString());
                    return text.Length == 0 ? null : text;
                }

                if (storage == StorageType.Integer || storage == StorageType.Double)
                {
                    string formatted = SafeTrim(p.AsValueString());
                    if (formatted.Length > 0) return formatted;
                }

                switch (storage)
                {
                    case StorageType.Integer:
                        return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double:
                        return p.AsDouble().ToString(CultureInfo.InvariantCulture);
                    case StorageType.ElementId:
                        ElementId id = p.AsElementId();
                        return id == null || id == ElementId.InvalidElementId
                            ? null
                            : id.Value.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Есть ли у параметра пригодное значение. Пустая строка считается отсутствием:
        /// иначе фильтр «содержит» по пустому значению вёл бы себя странно.
        /// </summary>
        public static bool HasUsableValue(Parameter p)
        {
            if (p == null || !p.HasValue) return false;
            if (p.StorageType != StorageType.String) return true;

            try { return SafeTrim(p.AsString()).Length > 0; }
            catch { return false; }
        }

        public static string SafeTrim(string s)
            => string.IsNullOrEmpty(s) ? (s ?? "") : s.Trim(TrimChars);

        /// <summary>«да/нет» из строки. null — не распознано.</summary>
        public static bool? ParseYesNo(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            switch (text.Trim().ToLowerInvariant())
            {
                case "да":
                case "yes":
                case "true":
                case "1":
                case "y":
                    return true;
                case "нет":
                case "no":
                case "false":
                case "0":
                case "n":
                    return false;
                default:
                    return null;
            }
        }

        // ============================ служебное ============================

        /// <summary>Ключ кэша: тип элемента + нормализованное имя параметра.</summary>
        private struct ParamKey : IEquatable<ParamKey>
        {
            private readonly long _typeKey;
            private readonly string _name;

            public ParamKey(long typeKey, string name)
            {
                _typeKey = typeKey;
                _name = name;
            }

            public bool Equals(ParamKey other)
                => _typeKey == other._typeKey &&
                   string.Equals(_name, other._name, StringComparison.Ordinal);

            public override bool Equals(object obj) => obj is ParamKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (_typeKey.GetHashCode() * 397) ^ (_name?.GetHashCode() ?? 0);
                }
            }
        }

        /// <summary>Найденный способ чтения параметра.</summary>
        private struct ParamAccess
        {
            public bool Found;
            public Guid Guid;
            public Definition Definition;
            public BuiltInParameter Bip;
        }
    }
}
