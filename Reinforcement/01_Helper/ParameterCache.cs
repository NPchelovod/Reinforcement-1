using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Кэш типоразмеров и вариантов имён параметров для одного документа.
    /// Значения и порядок запасных имён проверяются для каждого экземпляра.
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
    /// <para>Кэш типоразмеров можно сбросить вызовом <see cref="Clear"/>.</para>
    /// </summary>
    public sealed partial class ParameterCache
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

        // =============================== данные ===============================

        private readonly Document _doc;

        /// <summary>Элемент типа по Id типа: <c>doc.GetElement(typeId)</c> — самый частый вызов.</summary>
        private readonly Dictionary<long, Element> _typeElements = new Dictionary<long, Element>();

        /// <summary>Имя параметра → нормализованное имя (без префикса, пробелов, в нижнем регистре).</summary>
        private readonly Dictionary<string, string> _normalizedNames =
            new Dictionary<string, string>(StringComparer.Ordinal);

        private readonly Dictionary<string, ParameterLookup> _lookups =
            new Dictionary<string, ParameterLookup>(StringComparer.Ordinal);

        private readonly HashSet<string> _batchNames;
        private readonly Dictionary<long, Dictionary<string, Parameter>> _batchTypeParameters;
        private readonly Dictionary<string, Parameter> _batchInstanceParameters;
        private Element _batchInstance;

        public ParameterCache(Document doc)
        {
            _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        }

        // Только для одного прохода чтения: найденные параметры остаются действительными
        // в пределах текущего элемента и типоразмеров, пока модель не меняется.
        internal ParameterCache(Document doc, IEnumerable<string> batchNames) : this(doc)
        {
            _batchNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in batchNames)
            {
                string normalized = NormalizeName(name);
                if (normalized.Length > 0) _batchNames.Add(normalized);
            }

            _batchTypeParameters = new Dictionary<long, Dictionary<string, Parameter>>();
            _batchInstanceParameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
        }

        public Document Document => _doc;

        public bool IsFor(Document doc) => _doc.Equals(doc);

        /// <summary>Сбросить всё, что накопилось (документ тот же).</summary>
        public void Clear()
        {
            _typeElements.Clear();
            _normalizedNames.Clear();
            _lookups.Clear();
            _batchInstance = null;
            _batchInstanceParameters?.Clear();
            _batchTypeParameters?.Clear();
        }

        // ============================ чтение ============================

        /// <summary>Параметр по имени: на элементе, затем на его типе. null — нет или пуст.</summary>
        public Parameter Find(Element el, string name)
        {
            if (el == null || string.IsNullOrEmpty(name)) return null;
            if (!IsFor(SafeDocument(el))) return null;

            if (!_lookups.TryGetValue(name, out var lookup))
            {
                lookup = new ParameterLookup
                {
                    Guid = ArmSpecParameters.GuidOf(name),
                    Variants = BuildVariants(name),
                    BuiltIn = MapNameToBuiltIn(name),
                    NormalizedName = NormalizeName(name)
                };
                _lookups.Add(name, lookup);
            }

            return Resolve(el, GetTypeElement(el), lookup);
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
            if (_typeElements.TryGetValue(key, out cached) && cached.IsValidObject) return cached;

            Element typeEl = null;
            try { typeEl = _doc.GetElement(typeId); }
            catch { }

            if (typeEl == null) _typeElements.Remove(key);
            else _typeElements[key] = typeEl;
            return typeEl;
        }

        public int CachedTypeCount => _typeElements.Count;

        public int CachedAccessCount => _lookups.Count;

        // ==================== разрешение имени (медленный путь) ====================


        private Parameter Resolve(Element el, Element typeEl, ParameterLookup lookup)
        {
            if (lookup.Guid != Guid.Empty)
            {
                Parameter parameter = GetParameterSafe(el, lookup.Guid);
                if (HasUsableValue(parameter)) return parameter;

                parameter = GetParameterSafe(typeEl, lookup.Guid);
                if (HasUsableValue(parameter)) return parameter;
            }

            foreach (string variant in lookup.Variants)
            {
                Parameter parameter = el.LookupParameter(variant);
                if (HasUsableValue(parameter)) return parameter;

                parameter = typeEl?.LookupParameter(variant);
                if (HasUsableValue(parameter)) return parameter;
            }

            if (lookup.BuiltIn != BuiltInParameter.INVALID)
            {
                Parameter parameter = GetParameterSafe(el, lookup.BuiltIn);
                if (HasUsableValue(parameter)) return parameter;

                parameter = GetParameterSafe(typeEl, lookup.BuiltIn);
                if (HasUsableValue(parameter)) return parameter;
            }

            if (_batchNames != null && _batchNames.Contains(lookup.NormalizedName))
                return FindBatchParameter(el, typeEl, lookup.NormalizedName);

            return FindByNormalizedName(el.Parameters, lookup.NormalizedName)
                ?? FindByNormalizedName(typeEl?.Parameters, lookup.NormalizedName);
        }

        private Parameter FindBatchParameter(Element element, Element typeElement, string name)
        {
            if (!ReferenceEquals(_batchInstance, element))
            {
                _batchInstanceParameters.Clear();
                ReadBatchParameters(element.Parameters, _batchInstanceParameters);
                _batchInstance = element;
            }

            if (_batchInstanceParameters.TryGetValue(name, out Parameter parameter)) return parameter;
            if (typeElement == null) return null;

            long typeId = typeElement.Id.Value;
            if (!_batchTypeParameters.TryGetValue(typeId, out var typeParameters))
            {
                typeParameters = new Dictionary<string, Parameter>(StringComparer.Ordinal);
                ReadBatchParameters(typeElement.Parameters, typeParameters);
                _batchTypeParameters.Add(typeId, typeParameters);
            }

            typeParameters.TryGetValue(name, out parameter);
            return parameter;
        }

        private void ReadBatchParameters(ParameterSet parameters, Dictionary<string, Parameter> found)
        {
            if (parameters == null) return;

            foreach (Parameter parameter in parameters)
            {
                Definition definition = parameter?.Definition;
                if (definition == null) continue;
                string name = NormalizeName(definition.Name);
                if (!_batchNames.Contains(name) || found.ContainsKey(name) || !HasUsableValue(parameter))
                    continue;

                found.Add(name, parameter);
                if (found.Count == _batchNames.Count) break;
            }
        }

        private static Parameter GetParameterSafe(Element el, Guid guid)
        {
            if (el == null) return null;
            try { return el.get_Parameter(guid); } catch { return null; }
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

        private static Document SafeDocument(Element el)
        {
            try { return el.Document; } catch { return null; }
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

        // ============================ служебное ============================

        private struct ParameterLookup
        {
            public Guid Guid;
            public string[] Variants;
            public BuiltInParameter BuiltIn;
            public string NormalizedName;
        }
    }
}
