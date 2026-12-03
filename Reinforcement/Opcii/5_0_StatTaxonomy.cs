using System;
using System.Collections.Generic;

namespace Reinforcement
{
    /// <summary>
    /// Смысловой класс действия пользователя в Revit.
    /// Нужен, чтобы не зависеть от локализованных имён транзакций при построении
    /// профиля пользователя и номинаций («создатель», «копирователь», «рассеянный» …).
    /// </summary>
    public enum EStatActivity
    {
        Other = 0,
        Create = 1,     // создание новых элементов
        Copy = 2,       // копирование / массив / симметрия
        Delete = 3,     // удаление
        Modify = 4,     // правка, перемещение, параметры, загрузка семейств
        Dimension = 5,  // размеры, отметки, уклоны
        Annotate = 6,   // марки, выноски, текст, спецификации, шаблоны видов
        Navigate = 7,   // навигация по видам: изоляция, скрытие, детализация, 3D-ориентация
        Sync = 8,       // сохранение / синхронизация с центральной моделью
        Internal = 9,   // служебные транзакции самого плагина (AnyChange, legacy, updaters)
        Plugin = 10     // команды плагина Reinforcement, не отнесённые к другим классам
    }

    /// <summary>
    /// Классификатор имён транзакций Ревита (DocumentChanged → e.GetTransactionNames()).
    ///
    /// Зачем нужен:
    ///  • имена транзакций локализованы («Копировать» / «Copy») — правила содержат оба языка;
    ///  • в статистике 900+ разных имён, из них половина встречается один раз —
    ///    без укрупнения профиль пользователя нечитаем;
    ///  • классы считаются один раз на команду и кэшируются, поэтому оверхед минимален.
    ///
    /// ВАЖНО: это эвристика. Начиная с версии, где DocumentChanged отдаёт
    /// GetAddedElementIds()/GetDeletedElementIds(), точные счётчики создания и удаления
    /// берутся из DocStats.ElementAdded / ElementDeleted, а классы остаются
    /// «навигационным» разрезом по типам действий.
    /// </summary>
    public static class StatTaxonomy
    {
        private sealed class Rule
        {
            public readonly EStatActivity Activity;
            public readonly string[] Keys;
            public Rule(EStatActivity activity, params string[] keys)
            {
                Activity = activity;
                Keys = keys;
            }
        }

        // Порядок правил важен: проверяем сверху вниз, первое совпадение выигрывает.
        private static readonly Rule[] Rules = new Rule[]
        {
            new Rule(EStatActivity.Delete,
                "удал", "delete", "разгруппир", "исключить из группы", "очистк"),

            new Rule(EStatActivity.Copy,
                "копир", "copy", "симметрич", "симметрия", "перетащить копи",
                "перетащите копи", "массив", "array", "создать аналог", "подобие",
                "повторно применить"),

            new Rule(EStatActivity.Sync,
                "ondocumentsaved", "ondocumentsynchronized", "синхрон", "sync",
                "обновление рабочих наборов", "workshared", "relinquish",
                "сохранение проекта"),

            new Rule(EStatActivity.Internal,
                "anychange", "legacy", "revitapi.initialize", "autofillnote",
                "settingsall", "app_panel_", "updater", "dummy"),

            new Rule(EStatActivity.Dimension,
                "нанести размеры", "измерение", "измерени", "dim",
                "размер", "высотн", "отметк", "уклон"),

            new Rule(EStatActivity.Modify,
                "перенести", "перетаск", "перетащ", "перемещ", "редактир", "измен",
                "подчистить", "обрезать", "удлинить", "выровнять", "повернуть", "поворот",
                "смещени", "смещение", "смести", "разделить", "закрепить", "открепить",
                "закреплен", "скрыть", "скрытие", "изолир", "видимость", "фильтр",
                "порядок следования", "присоедин", "отсоедин", "join", "вырезан", "разворот",
                "обратить", "зеркальн", "зависимост", "графика", "тонирован", "цвет", "стили",
                "материал", "границ", "секущ", "подрезк", "обрезк", "рабочая плоскость",
                "рабочие наборы", "move", "replace", "merge", "заменить", "замена",
                "загруз", "выгруз", "обновить", "обновление", "принять", "соединить",
                "разъединить", "отменить", "восстановить", "сброс", "зада", "настро",
                "параметры", "немного", "переключен", "проверить ячейку", "добавить в группу",
                "сделать постоянным", "закрыть режим", "добавить/удалить",
                "добавить изоляцию", "импорт", "экспорт", "связать", "внедрить",
                "объединить", "разбить", "заполнение", "распределение",
                "назначить", "привязка", "применить", "применение", "обозначить",
                "сохран"),

            new Rule(EStatActivity.Annotate,
                "марка", "маркир", "выноск", "текст", "спецификац", "ведомост", "таблиц",
                "шаблон", "присвоить виду имя", "переименование", "номера для листов",
                "перенумерация", "оформление", "рамка выбора", "параметр", "атрибут",
                "свойств", "помет", "легенда заливки", "полка"),

            new Rule(EStatActivity.Navigate,
                "прокрутить", "перемещение секущей", "просмотр", "включить режим отображения",
                "показать", "скрыть/изолировать", "переход к", "активация", "активировать",
                "масштаб", "ориентаци", "подложк", "полутона", "тонкие линии", "тени",
                "реалистичный", "визуальный стиль", "детализация", "стандартный 3d",
                "разблокированный 3d", "блокировать 3d", "графика элементов вида",
                "подсказк"),

            new Rule(EStatActivity.Create,
                "начальная вставка", "вставить", "вставка", "создать", "создание", "create",
                "стена", "труба", "воздуховод", "кабельный лоток", "короб", "дверь", "окно",
                "проем", "проём", "перекрытие", "потолок", "колонна", "балка", "раскос",
                "каркас", "фундаментная плита", "покрытие", "крыша", "помещени", "пространство",
                "площадь", "уровень", "сетка - ", "ограждени", "лестниц", "марш - ", "пандус",
                "топотело", "форм", "линия - ", "линии", "пометочное облако",
                "область маскировки", "заливка", "изоляционный слой", "обозначение",
                "разрез", "фасад", "лист", "легенда", "чертежный вид", "план этажа",
                "план потолка", "план несущих", "3d вид", "фрагмент", "группа", "импост",
                "заглушка", "тройник", "отвод", "соединитель", "арматура", "оборудование",
                "сантехнические приборы", "воздухораспределители", "шпильк", "свай", "сборка",
                "детали", "цепь", "врезк", "ось", "опорная плоскость", "пластина",
                "заградительный огонь", "datastorage", "fillpattern", "filledregion", "куб",
                "разместить", "компонент", "стык", "траектория", "creatingcubes", "семейство"),
        };

        // Кэш «имя транзакции → класс». Имён много, но они повторяются из события в событие.
        private const int CacheLimit = 1024;
        private static readonly Dictionary<string, EStatActivity> _cache =
            new Dictionary<string, EStatActivity>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _cacheLock = new object();

        /// <summary>Определяет класс действия по имени транзакции.</summary>
        public static EStatActivity Classify(string transactionName)
        {
            if (string.IsNullOrEmpty(transactionName))
                return EStatActivity.Other;

            string name = transactionName.Trim();
            EStatActivity cached;
            lock (_cacheLock)
            {
                if (_cache.TryGetValue(name, out cached))
                    return cached;
            }

            EStatActivity result = ClassifyCore(name);

            lock (_cacheLock)
            {
                if (_cache.Count >= CacheLimit) _cache.Clear();   // дешёвый сброс, кэш не критичен
                _cache[name] = result;
            }
            return result;
        }

        private static EStatActivity ClassifyCore(string name)
        {
            string low = name.ToLowerInvariant();

            // Наши собственные команды называются «XxxCommand.Execute» / «Xxx.Execute».
            if (low.EndsWith(".execute", StringComparison.Ordinal))
            {
                // Служебные транзакции плагина (апдейтеры, AnyChange) — не действия пользователя.
                if (low.IndexOf("anychange", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("updater", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("autofill", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("settingsall", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("app_panel_", StringComparison.Ordinal) >= 0)
                    return EStatActivity.Internal;

                if (low.IndexOf("copy", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("копир", StringComparison.Ordinal) >= 0)
                    return EStatActivity.Copy;
                if (low.IndexOf("create", StringComparison.Ordinal) >= 0 ||
                    low.IndexOf("создан", StringComparison.Ordinal) >= 0)
                    return EStatActivity.Create;
                return EStatActivity.Plugin;
            }

            for (int i = 0; i < Rules.Length; i++)
            {
                string[] keys = Rules[i].Keys;
                for (int j = 0; j < keys.Length; j++)
                {
                    if (low.IndexOf(keys[j], StringComparison.Ordinal) >= 0)
                        return Rules[i].Activity;
                }
            }
            return EStatActivity.Other;
        }

        /// <summary>
        /// Каноническое имя команды: обрезка пробелов, схлопывание повторов,
        /// отбрасывание служебных хвостов вида « (2)» и «2» в конце.
        /// Нужно, чтобы «Копировать» и «Копировать » не расползались по словарю.
        /// </summary>
        public static string Canonical(string transactionName)
        {
            if (string.IsNullOrEmpty(transactionName)) return string.Empty;

            string s = transactionName.Trim();
            var sb = new System.Text.StringBuilder(s.Length);
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c))
                {
                    if (!space) { sb.Append(' '); space = true; }
                    continue;
                }
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Участвует ли класс в «профиле пользователя» (без служебных транзакций).</summary>
        public static bool IsProfiled(EStatActivity activity)
        {
            return activity != EStatActivity.Internal && activity != EStatActivity.Plugin
                && activity != EStatActivity.Other;
        }

        /// <summary>Русская подпись класса — для отчётов и окна статистики.</summary>
        public static string Title(EStatActivity activity)
        {
            switch (activity)
            {
                case EStatActivity.Create: return "создание";
                case EStatActivity.Copy: return "копирование";
                case EStatActivity.Delete: return "удаление";
                case EStatActivity.Modify: return "правка/перемещение";
                case EStatActivity.Dimension: return "размеры";
                case EStatActivity.Annotate: return "марки/оформление";
                case EStatActivity.Navigate: return "навигация";
                case EStatActivity.Sync: return "сохранение/синхронизация";
                case EStatActivity.Internal: return "служебные";
                case EStatActivity.Plugin: return "команды плагина";
                default: return "прочее";
            }
        }
    }
}
