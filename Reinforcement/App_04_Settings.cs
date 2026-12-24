using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    /// <summary>
    /// Настройки плагина, общие для всех апдейтеров (заполнение автора, согласования
    /// кубиков, ширины полки выноски).
    ///
    /// <para>
    /// В JSON-файл <c>%APPDATA%\Reinforcement\settings.json</c> сохраняются
    /// параметры ширины полки, выбранный отдел, режимы контроля рабочих наборов и альтернативные пути.
    /// </para>
    /// <para>
    /// Галочки «Заполнять автора», «Заполнять согласование кубиков», «Заполнять № кубика
    /// по Id», «Заполнять ширину полки выноски» и «Все апдейтеры включены» НЕ сохраняются:
    /// при каждом запуске Revit они принимают значения по умолчанию (автор и полка —
    /// включены, согласование кубиков и номер кубика — выключено). Так никто случайно не оставит заполнение
    /// выключенным навсегда: если человек выключил его для разовой работы,
    /// после перезапуска всё снова включено.
    /// </para>
    ///
    /// Чтение — обычные статические свойства (без блокировок): их спрашивают на каждом
    /// обработанном элементе, а bool/double читаются атомарно. Запись — из окна настроек.
    /// </summary>
    public static class PluginSettings
    {
        // ================== значения по умолчанию ==================
        public const bool DefaultFillAuthor = true;
        public const bool DefaultFillCubicApproval = false;
        public const bool DefaultFillShelfWidth = true;
        /// <summary>Не обрабатывать изменения, пришедшие во время синхронизации с центральной моделью.</summary>
        public const bool DefaultSkipDuringSynchronization = true;

        /// <summary>Поправка между GDI+ и отрисовкой Revit (та же, что в FontDiagnostics).</summary>
        public const double DefaultIsoCpeurWidthCorrection = FontDiagnostics.IsoCpeurWidthCorrection;

        /// <summary>Добавка «чтобы полки торчали по бокам» для текста 2,5 мм, мм (по умолчанию 0).</summary>
        public const double DefaultShelfExtra25mm = 0;

        /// <summary>Добавка «чтобы полки торчали по бокам» для текста 3,5 мм, мм (по умолчанию 0).</summary>
        public const double DefaultShelfExtra35mm = 0;

        // ================== сами значения ==================
        // Галочки заполнения — только в памяти, в файл не пишутся (см. описание класса).

        /// <summary>
        /// Заполнять автора (ЕС_Автор / ЕС_Посл Автор).
        /// Не сохраняется в файл: при запуске Revit всегда включено.
        /// </summary>
        public static bool FillAuthor { get; set; } = DefaultFillAuthor;

        /// <summary>
        /// Заполнять (сбрасывать) согласование кубиков-закладных.
        /// Не сохраняется в файл: при запуске Revit всегда выключено (значение по умолчанию).
        /// </summary>
        public static bool FillCubicApproval { get; set; } = DefaultFillCubicApproval;

        /// <summary>
        /// Документы, в которых включено заполнение «№ кубика» = Id.
        /// Настройка живёт только в памяти (в файл не пишется) и у каждого документа
        /// своя: переключение документов её не сбрасывает, а там, где она не включена,
        /// нумерация просто не срабатывает.
        /// </summary>
        private static readonly Dictionary<Document, bool> _cubicNumberDocuments =
            new Dictionary<Document, bool>();

        /// <summary>Включено ли заполнение «№ кубика» = Id для этого документа.</summary>
        public static bool IsCubicNumberEnabled(Document document)
        {
            if (document == null) return false;

            return _cubicNumberDocuments.TryGetValue(document, out bool enabled) && enabled;
        }

        /// <summary>Включить/выключить нумерацию для конкретного документа.</summary>
        public static void SetCubicNumberForDocument(bool enabled, Document document)
        {
            if (document == null) return;

            try
            {
                if (!document.IsValidObject) return;
            }
            catch
            {
                return;
            }

            _cubicNumberDocuments[document] = enabled;
        }

        /// <summary>Документ закрывается — забываем его настройку.</summary>
        public static void ForgetCubicNumberDocument(Document document)
        {
            if (document == null) return;

            _cubicNumberDocuments.Remove(document);
        }

        /// <summary>
        /// Заполнять ширину полки выноски.
        /// Не сохраняется в файл: при запуске Revit всегда включено.
        /// </summary>
        public static bool FillShelfWidth { get; set; } = DefaultFillShelfWidth;

        /// <summary>
        /// Не апдейтить элементы, изменения которых пришли во время синхронизации
        /// с центральной моделью (вкладка «Общие», под «Все апдейтеры включены»).
        /// Не сохраняется в файл: при запуске Revit всегда выключено.
        /// </summary>
        public static bool SkipDuringSynchronization { get; set; } = DefaultSkipDuringSynchronization;

        /// <summary>
        /// Рабочий набор пользователя — его отдел (<see cref="EUserOtdel"/>).
        /// Сохраняется в файл: человек выбирает отдел один раз в настройках, и дальше
        /// при запуске Revit берётся именно это значение, а не догадка по логину.
        /// <see cref="EUserOtdel.None"/> означает «ещё не выбрано».
        /// </summary>
        public static EUserOtdel UserOtdel { get; set; } = EUserOtdel.None;

        /// <summary>Показывать предупреждения и для наборов, о которых уже предупреждали.</summary>
        public static bool AlwaysCheckWorksets { get; set; }

        /// <summary>
        /// Через 10 минут после предупреждения забывать, какие рабочие наборы уже показывались,
        /// чтобы при следующем добавлении элемента снова предупредить.
        /// Не сохраняется в файл: при запуске Revit всегда включено.
        /// </summary>
        public static bool RemindEvery10Minutes { get; set; } = true;

        /// <summary>Проверять добавленные элементы до первого нарушения.</summary>
        public static bool CheckAllAddedElements { get; set; }

        /// <summary>Папка, в которой непосредственно лежит Reinforcement.dll.</summary>
        public static string AlternativePluginFolder { get; set; } = string.Empty;

        /// <summary>Папка, в которой непосредственно лежит UpdaterENS.exe.</summary>
        public static string AlternativeUpdaterFolder { get; set; } = string.Empty;

        /// <summary>Запасная общая папка для данных плагина.</summary>
        public static string AlternativeMainFolder { get; set; } = App_Folders.DefaultMainFolder;

        internal static bool TryNormalizeFolderPath(string value, out string normalized)
        {
            normalized = string.Empty;
            string path = (value ?? string.Empty).Trim().Trim('"').Trim();
            if (path.Length == 0) return true;

            try
            {
                string root = Path.GetPathRoot(path);
                if (root == null || root.Length <= 2) return false;

                normalized = Path.GetFullPath(path);
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (PathTooLongException) { return false; }
        }

        // Числовые настройки подбора — сохраняются в файл.

        /// <summary>Коэффициент поправки ширины текста (MeasureString → Revit).</summary>
        public static double IsoCpeurWidthCorrection { get; set; } = DefaultIsoCpeurWidthCorrection;

        /// <summary>Добавка для шрифта 2,5 мм, мм.</summary>
        public static double ShelfExtra25mm { get; set; } = DefaultShelfExtra25mm;

        /// <summary>Добавка для шрифта 3,5 мм, мм.</summary>
        public static double ShelfExtra35mm { get; set; } = DefaultShelfExtra35mm;

        // ================== файл ==================
        private static readonly object _ioLock = new object();

        /// <summary>Полный путь к файлу настроек.</summary>
        public static string FilePath
        {
            get
            {
                try
                {
                    // App_Folders.FolderTemp == %APPDATA%; если он ещё не инициализирован,
                    // берём путь сами (иначе получился бы относительный «Reinforcement\…»)
                    string appData = App_Folders.FolderTemp;
                    if (string.IsNullOrEmpty(appData))
                        appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

                    return Path.Combine(Path.Combine(appData, "Reinforcement"), "settings.json");
                }
                catch
                {
                    return null;
                }
            }
        }
        /// <summary>
        /// чтение при первоз запуске
        /// </summary>
        static PluginSettings()
        {
            // читаем один раз при первом обращении (в т.ч. из апдейтера, до открытия окна)
            Reload();
        }

        /// <summary>
        /// Перечитать сохранённые настройки отдела, контроля, путей и числовых параметров.
        /// Галочки заполнения и напоминание раз в 10 минут не читаются: они живут только в памяти.
        /// </summary>
        public static void Reload()
        {
            lock (_ioLock)
            {
                try
                {
                    string path = FilePath;
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

                    string json = File.ReadAllText(path);
                    if (string.IsNullOrWhiteSpace(json)) return;

                    var data = JsonSerializer.Deserialize<Data>(json, Options);
                    if (data == null) return;

                    // галочки заполнения (FillAuthor / FillCubicApproval / FillShelfWidth)
                    // намеренно не читаются: при запуске Revit они всегда по умолчанию
                    UserOtdel = UserOtdelInfo.IsKnown(data.UserOtdel)
                        ? data.UserOtdel
                        : EUserOtdel.None;
                    AlwaysCheckWorksets = data.AlwaysCheckWorksets;
                    CheckAllAddedElements = data.CheckAllAddedElements;
                    TryNormalizeFolderPath(data.AlternativeUpdateRoot, out string updateRoot);
                    TryNormalizeFolderPath(data.AlternativePluginFolder ??
                        App_Folders.GetUpdateSubfolder(updateRoot, App_Folders.PluginFolderName), out string pluginFolder);
                    TryNormalizeFolderPath(data.AlternativeUpdaterFolder ??
                        App_Folders.GetUpdateSubfolder(updateRoot, App_Folders.UpdaterFolderName), out string updaterFolder);
                    AlternativePluginFolder = pluginFolder;
                    AlternativeUpdaterFolder = updaterFolder;
                    TryNormalizeFolderPath(data.AlternativeMainFolder, out string mainFolder);
                    AlternativeMainFolder = mainFolder.Length == 0 ? App_Folders.DefaultMainFolder : mainFolder;
                    IsoCpeurWidthCorrection = ClampCorrection(data.IsoCpeurWidthCorrection);
                    ShelfExtra25mm = ClampExtra(data.ShelfExtra25mm);
                    ShelfExtra35mm = ClampExtra(data.ShelfExtra35mm);
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                }
            }
        }

        /// <summary>
        /// Записать в файл отдел, режимы контроля, пути и числовые настройки подбора.
        /// Галочки заполнения и напоминание раз в 10 минут в файл не попадают — они сбрасываются при запуске Revit.
        /// </summary>
        public static bool Save()
        {
            lock (_ioLock)
            {
                try
                {
                    string path = FilePath;
                    if (string.IsNullOrEmpty(path)) return false;

                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    var data = new Data
                    {
                        // рабочий набор: None в файле не пишем — пусть будет «не выбрано»
                        UserOtdel = UserOtdelInfo.IsKnown(UserOtdel)
                            ? UserOtdel
                            : EUserOtdel.None,
                        AlwaysCheckWorksets = AlwaysCheckWorksets,
                        CheckAllAddedElements = CheckAllAddedElements,
                        // округляем, иначе в файле появляется 1,1499999999999999
                        IsoCpeurWidthCorrection = Math.Round(ClampCorrection(IsoCpeurWidthCorrection), 6),
                        ShelfExtra25mm = Math.Round(ClampExtra(ShelfExtra25mm), 3),
                        ShelfExtra35mm = Math.Round(ClampExtra(ShelfExtra35mm), 3),
                        AlternativePluginFolder = AlternativePluginFolder,
                        AlternativeUpdaterFolder = AlternativeUpdaterFolder,
                        AlternativeMainFolder = AlternativeMainFolder
                    };

                    File.WriteAllText(path, JsonSerializer.Serialize(data, Options));
                    return true;
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    return false;
                }
            }
        }

        /// <summary>
        /// Вернуть значения по умолчанию. Галочки заполнения при этом станут как при
        /// запуске Revit; числовые настройки в файл попадут после <see cref="Save"/>.
        /// </summary>
        public static void ResetToDefaults()
        {
            FillAuthor = DefaultFillAuthor;
            FillCubicApproval = DefaultFillCubicApproval;
            _cubicNumberDocuments.Clear();
            FillShelfWidth = DefaultFillShelfWidth;
            SkipDuringSynchronization = DefaultSkipDuringSynchronization;
            IsoCpeurWidthCorrection = DefaultIsoCpeurWidthCorrection;
            ShelfExtra25mm = DefaultShelfExtra25mm;
            ShelfExtra35mm = DefaultShelfExtra35mm;
        }

        private static double ClampCorrection(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return DefaultIsoCpeurWidthCorrection;
            if (value < 0.5) return 0.5;
            if (value > 2.0) return 2.0;
            return value;
        }

        private static double ClampExtra(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0;
            if (value < 0) return 0;
            if (value > 20) return 20;
            return value;
        }

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            WriteIndented = true,
            // enum пишем строкой ("KR", "AR", "Engineer"): файл читается глазами,
            // а числа при добавлении новых значений в enum легко перепутать.
            // Чтение чисел конвертер тоже поддерживает — старый файл не сломается.
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>
        /// Сохранённые настройки отдела, контроля, путей и числовых параметров.
        /// Галочек заполнения и напоминания раз в 10 минут здесь нет — они всегда берутся по умолчанию при старте Revit.
        /// Старые файлы с лишними полями читаются нормально: неизвестные поля игнорируются.
        /// </summary>
        public class Data
        {
            /// <summary>
            /// Выбранный рабочий набор (отдел). В старых файлах поля нет — тогда
            /// остаётся <see cref="EUserOtdel.None"/>, и отдел определяется по логину.
            /// </summary>
            public EUserOtdel UserOtdel { get; set; } = EUserOtdel.None;

            public bool AlwaysCheckWorksets { get; set; }
            public bool CheckAllAddedElements { get; set; }

            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string AlternativeUpdateRoot { get; set; } // Старый формат файла.
            public string AlternativePluginFolder { get; set; }
            public string AlternativeUpdaterFolder { get; set; }
            public string AlternativeMainFolder { get; set; } = App_Folders.DefaultMainFolder;

            public double IsoCpeurWidthCorrection { get; set; } = DefaultIsoCpeurWidthCorrection;
            public double ShelfExtra25mm { get; set; } = DefaultShelfExtra25mm;
            public double ShelfExtra35mm { get; set; } = DefaultShelfExtra35mm;
        }
    }

    /// <summary>Единый список отделов и их обозначений в моделях и рабочих наборах.</summary>
    public static class UserOtdelInfo
    {
        public sealed class Option
        {
            internal Option(EUserOtdel value, string name, string hint, params string[] marks)
            {
                Value = value;
                Name = name;
                Hint = hint;
                Marks = marks;
            }

            public EUserOtdel Value { get; }
            public string Name { get; }
            public string Hint { get; }
            internal IReadOnlyList<string> Marks { get; }
        }

        private static readonly Dictionary<EUserOtdel, Option> Options = CreateOptions();
        private static readonly Dictionary<string, EUserOtdel> DepartmentsByMark = Options.Values
            .SelectMany(option => option.Marks.Select(mark => new { Mark = mark, option.Value }))
            .ToDictionary(entry => entry.Mark, entry => entry.Value, StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<Option> All { get; } = Options.Values.OrderBy(option => option.Value).ToList().AsReadOnly();

        private static Dictionary<EUserOtdel, Option> CreateOptions()
        {
            var options = new[]
            {
                new Option(EUserOtdel.KR, "КР — конструктив", "Конструктивные решения.", "КР"),
                new Option(EUserOtdel.AR, "АР — архитектура", "Архитектурные решения.", "АР"),
                new Option(EUserOtdel.OV, "ОВ — отопление и вентиляция", "Отопление и вентиляция.", "ОВ"),
                new Option(EUserOtdel.VK, "ВК — водоснабжение и канализация", "Водоснабжение и канализация.", "ВК"),
                new Option(EUserOtdel.EL, "ЭОМ — электроснабжение", "Электроснабжение и электроосвещение. В модели могут встречаться обозначения ЭОМ и ЭЛ.", "ЭЛ", "ЭОМ"),
                new Option(EUserOtdel.SS, "СС — сети связи", "Сети связи.", "СС"),
                new Option(EUserOtdel.GP, "ГП — генплан", "Генеральный план и благоустройство.", "ГП"),
                new Option(EUserOtdel.TX, "ТХ — технология", "Технологические решения.", "ТХ"),
                new Option(EUserOtdel.PTO, "ПТО — производственно-технический отдел", "Подготовка и сопровождение производства работ.", "ПТО"),
                new Option(EUserOtdel.Smetchik, "Сметный отдел", "Сметная документация.", "СМЕТА", "СМЕТЫ", "СМЕТЧИК", "СМЕТНЫЙ"),
                new Option(EUserOtdel.Zakazchik, "Заказчик", "Представитель заказчика.", "ЗАКАЗЧИК"),
                new Option(EUserOtdel.Buhgalter, "Бухгалтерия", "Бухгалтерский учёт.", "БУХ", "БУХГАЛТЕР", "БУХГАЛТЕРИЯ"),
                new Option(EUserOtdel.IT, "ИТ — информационные технологии", "Информационные технологии и поддержка.", "ИТ", "IT"),
            }.ToDictionary(option => option.Value);

            foreach (EUserOtdel value in Enum.GetValues(typeof(EUserOtdel)))
            {
                if (value == EUserOtdel.None || value == EUserOtdel.Engineer || options.ContainsKey(value)) continue;
                options.Add(value, new Option(value, value.ToString(), "Отдел для контроля рабочих наборов.", value.ToString()));
            }

            return options;
        }

        public static bool IsSelectable(EUserOtdel value) => Options.ContainsKey(value);

        // Engineer может остаться в старых настройках и означает, что отдел нужно уточнить.
        public static bool IsKnown(EUserOtdel value) => value == EUserOtdel.Engineer || IsSelectable(value);

        public static bool IsUndefined(EUserOtdel value) => !IsSelectable(value);

        public static string GetName(EUserOtdel value)
        {
            if (Options.TryGetValue(value, out var option)) return option.Name;
            return value == EUserOtdel.Engineer ? "инженер (отдел не уточнён)" : "не выбран";
        }

        internal static EUserOtdel GetDepartmentByMark(string token)
        {
            if (string.IsNullOrEmpty(token)) return EUserOtdel.None;
            if (DepartmentsByMark.TryGetValue(token, out var department)) return department;

            // Цифровой индекс допустим, например «КР2» или «ОВ1».
            int length = token.Length;
            while (length > 0 && char.IsDigit(token[length - 1])) length--;
            return length < token.Length && DepartmentsByMark.TryGetValue(token.Substring(0, length), out department)
                ? department : EUserOtdel.None;
        }
    }
}
