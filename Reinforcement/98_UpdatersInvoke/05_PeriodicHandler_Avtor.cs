using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    // ===== Тип параметра автора =====
    public enum AuthorParamType
    {
        Author,     // ЕС_Автор
        CoAuthor    // ЕС_Посл Автор
    }
    public partial class PeriodicHandler
    {
        /// <summary>
        /// Заполнять автора (ЕС_Автор / ЕС_Посл Автор).
        /// Значение хранится в настройках плагина (вкладка «Заполнения»), поэтому
        /// настройка сохраняется между запусками Revit.
        /// </summary>
        public static bool RegWriterAvtor
        {
            get { return PluginSettings.FillAuthor; }
            set { PluginSettings.FillAuthor = value; }
        }

        
        public const string NameAvtor = "ЕС_Автор";
        public const string NameSoAvtor = "ЕС_Посл Автор";
        public const int MaxCoAuthorsLength = 200;
        public static bool longAvtors = true;

        // ===== Типы изменения (бывшие "нов"/"гео"/"мод") =====
        public const string ChangeTypeNew = "нов";
        public const string ChangeTypeGeom = "гео";
        public const string ChangeTypeMod = "мод";

        // ===== Кэш определений параметров по типу =====
        // Definition один на документ, поэтому его можно переиспользовать
        // между элементами через element.get_Parameter(def) — это быстрее LookupParameter.
        private static readonly Dictionary<AuthorParamType, Definition> _paramDefCache
            = new Dictionary<AuthorParamType, Definition>();

        /// <summary>Сбросить кэш перед проходом по элементам.</summary>
        public static void ResetParameterCache()
        {
            _paramDefCache.Clear();
        }

        private static string GetParamName(AuthorParamType type)
        {
            switch (type)
            {
                case AuthorParamType.Author: return NameAvtor;
                case AuthorParamType.CoAuthor: return NameSoAvtor;
                default: throw new ArgumentOutOfRangeException(nameof(type));
            }
        }
        /// <summary>
        /// Универсальный доступ к параметру автора/соавтора.
        /// Первый элемент (или элемент, у которого параметр отсутствует) —
        /// через LookupParameter, остальные — через закэшированный Definition.
        /// </summary>
        private static Parameter GetAuthorParameter(Element element, AuthorParamType type)
        {
            if (element == null) return null;

            Definition cachedDef;
            if (_paramDefCache.TryGetValue(type, out cachedDef) && cachedDef != null)
            {
                Parameter byDef = element.get_Parameter(cachedDef);
                if (byDef != null) return byDef;
                // Параметр не привязан к категории этого элемента —
                // не кэшируем дальше, попробуем имя (вдруг у элемента особый случай).
            }

            Parameter p = element.LookupParameter(GetParamName(type));
            if (p != null)
                _paramDefCache[type] = p.Definition;

            return p;
        }


        private static void AuthorWriter(DateTime dateTime, Document doc, bool istNewElement, Element element, ETypeChangeEl eTypeChangeEl)
        {
            // настройка «Заполнять автора» из окна настроек (вкладка «Заполнения»)
            if (!RegWriterAvtor) return;

            // 1. Автор — через универсальный метод
            Parameter authorParam = GetAuthorParameter(element, AuthorParamType.Author);
            if (authorParam == null || authorParam.IsReadOnly) return;

            // 2. Соавтор — тем же методом
            Parameter coAuthorParam = GetAuthorParameter(element, AuthorParamType.CoAuthor);

            string authorValue = authorParam.AsString();

            string commandName;
            if (eTypeChangeEl == ETypeChangeEl.AddedElements || istNewElement)
                commandName = ChangeTypeNew;
            else if (eTypeChangeEl == ETypeChangeEl.GeomModifiedElements)
                commandName = ChangeTypeGeom;
            else
                commandName = ChangeTypeMod;

            bool setSoavt = false;
            bool emptyAvtor = string.IsNullOrEmpty(authorValue);

            if (emptyAvtor || istNewElement)
            {
                string newAuthorValue = new AuthorEntry(_userName, _nowDate, commandName).ToString();
                SetParam(authorParam, newAuthorValue);
                SetParam(coAuthorParam, newAuthorValue);
                setSoavt = true;
            }

            if (!setSoavt && coAuthorParam != null)
            {
                string pastCoAuthors = coAuthorParam.AsString();
                string newCoAuthors = BuildNewCoAuthors(pastCoAuthors, commandName);
                SetParam(coAuthorParam, newCoAuthors);
            }
        }

        public static bool SetParam(Parameter param, string value)
        {
            if (param == null) return false;
            string pastValue = param.AsString();
            if (!string.IsNullOrEmpty(pastValue) && pastValue == value) return false;
            param.Set(value);
            return true;
        }

        private static string BuildNewCoAuthors(string pastValue, string comand)
        {
            var newEntry = new AuthorEntry(_userName, _nowDate, comand);

            if (!longAvtors) return newEntry.ToString();

            // 1) Разбор существующей строки
            var entries = new List<AuthorEntry>();
            if (!string.IsNullOrEmpty(pastValue))
            {
                foreach (var part in pastValue.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (AuthorEntry.TryParse(part, out var e))
                        entries.Add(e);
                }
            }

            // 2) Защита от рекурсии: уже есть ровно этот автор в этот же час
            if (entries.Any(e => e.Name == newEntry.Name && e.Date == newEntry.Date))
                return pastValue;

            // 3) Дедуп в пределах того же дня
            entries.RemoveAll(e => e.Name == newEntry.Name && e.IsSameDayAs(newEntry));

            // 4) Точная дедупликация по строке
            var seen = new HashSet<string>();
            entries = entries.Where(e => seen.Add(e.ToString())).ToList();

            // 5) Свежая — в начало
            entries.Insert(0, newEntry);

            string result = SerializeEntries(entries);
            if (result.Length <= MaxCoAuthorsLength) return result;

            // 6) Длинно — сначала схлопываем подряд идущих авторов
            entries = CollapseConsecutiveSameAuthor(entries);
            result = SerializeEntries(entries);

            // 7) Всё равно длинно — удаляем старые записи по приоритету типа:
            //    сначала без типа (самые старые), затем «мод», потом «гео»,
            //    и только в конце «нов». Свежая запись (индекс 0) не удаляется.
            entries = TrimByChangeTypePriority(entries);
            result = SerializeEntries(entries);

            return result;
        }

        /// <summary>
        /// Удаляет старые записи, пока строка длиннее лимита. Приоритет удаления:
        /// пустой тип (-1) → «мод» (0) → «гео» (1) → «нов» (2).
        /// Внутри одного типа сначала удаляются самые старые записи (с конца списка).
        /// Запись с индексом 0 — только что добавленная — не трогается.
        /// </summary>
        private static List<AuthorEntry> TrimByChangeTypePriority(List<AuthorEntry> entries)
        {
            if (entries == null || entries.Count <= 1) return entries;

            int[] rankOrder = { -1, 0, 1, 2 };

            foreach (int rank in rankOrder)
            {
                for (int i = entries.Count - 1; i >= 1; i--)
                {
                    if (SerializeEntries(entries).Length <= MaxCoAuthorsLength)
                        return entries;

                    if (GetChangeTypeRank(entries[i].ChangeType) != rank)
                        continue;

                    entries.RemoveAt(i);
                }

                if (SerializeEntries(entries).Length <= MaxCoAuthorsLength)
                    return entries;
            }

            return entries;
        }

        /// <summary>
        /// Схлопывает подряд идущие записи одного автора.
        /// При слиянии сохраняется наиболее значимый тип изменения:
        ///     нов(2) &gt; гео(1) &gt; мод(0) &gt; пусто(-1).
        /// То есть «мод» выбрасывается в первую очередь, «гео» — во вторую,
        /// «нов» — только в последнюю.
        /// </summary>
        private static List<AuthorEntry> CollapseConsecutiveSameAuthor(List<AuthorEntry> entries)
        {
            if (entries.Count <= 1) return entries;

            var result = new List<AuthorEntry>(entries.Count) { entries[0] };
            for (int i = 1; i < entries.Count; i++)
            {
                var prev = result[result.Count - 1];
                var cur = entries[i];

                if (cur.Name == prev.Name)
                {
                    // Один автор подряд — сливаем в одну запись.
                    // Дата берётся у более новой (prev), тип — самый значимый из двух.
                    string mergedType = PickStrongerChangeType(prev.ChangeType, cur.ChangeType);
                    result[result.Count - 1] = new AuthorEntry(prev.Name, prev.Date, mergedType);
                    continue;
                }
                result.Add(cur);
            }
            return result;
        }

        private static string PickStrongerChangeType(string a, string b)
        {
            int ra = GetChangeTypeRank(a);
            int rb = GetChangeTypeRank(b);

            if (ra >= rb) return string.IsNullOrEmpty(a) ? null : a;
            return string.IsNullOrEmpty(b) ? null : b;
        }

        /// <summary>Вес типа изменения: нов=2, гео=1, мод=0, пусто=-1.</summary>
        private static int GetChangeTypeRank(string changeType)
        {
            if (string.IsNullOrEmpty(changeType)) return -1;
            switch (changeType)
            {
                case ChangeTypeNew: return 2;
                case ChangeTypeGeom: return 1;
                case ChangeTypeMod: return 0;
                default: return -1;
            }
        }

        private static string SerializeEntries(List<AuthorEntry> entries)
            => string.Join(", ", entries.Select(e => e.ToString()));
    }

    /// <summary>
    /// Одна запись в поле «соавтор»:
    ///   Name_dd.MM.yy.HH          — без типа
    ///   Name_dd.MM.yy.HH_type     — с типом изменения (1–2 символа)
    /// </summary>
    public class AuthorEntry
    {
        public string Name { get; set; }
        public string Date { get; set; }   // dd.MM.yy.HH
        public string ChangeType { get; set; }   // может быть null/пусто

        public AuthorEntry() { }
        public AuthorEntry(string name, string date, string changeType)
        {
            Name = name;
            Date = date;
            ChangeType = string.IsNullOrWhiteSpace(changeType) ? null : changeType.Trim();
        }

        public override string ToString()
            => string.IsNullOrEmpty(ChangeType)
                ? $"{Name}_{Date}"
                : $"{Name}_{Date}_{ChangeType}";

        private static readonly System.Text.RegularExpressions.Regex DateRegex =
            new System.Text.RegularExpressions.Regex(@"^\d{2}\.\d{2}\.\d{2}\.\d{2}$");

        public static bool TryParse(string s, out AuthorEntry entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();

            var parts = s.Split('_');
            if (parts.Length < 2) return false;

            int dateIdx;
            string changeType = null;

            if (DateRegex.IsMatch(parts[parts.Length - 1]))
            {
                dateIdx = parts.Length - 1;
            }
            else if (parts.Length >= 3 && DateRegex.IsMatch(parts[parts.Length - 2]))
            {
                dateIdx = parts.Length - 2;
                changeType = parts[parts.Length - 1];
            }
            else
            {
                return false;
            }

            string name = string.Join("_", parts.Take(dateIdx));
            if (string.IsNullOrEmpty(name)) return false;

            entry = new AuthorEntry(name, parts[dateIdx], changeType);
            return true;
        }

        public bool IsSameDayAs(AuthorEntry other)
        {
            if (other == null) return false;
            if (string.IsNullOrEmpty(Date) || string.IsNullOrEmpty(other.Date)) return false;
            if (Date.Length < 8 || other.Date.Length < 8) return false;
            return string.CompareOrdinal(Date, 0, other.Date, 0, 8) == 0;
        }
    }
}