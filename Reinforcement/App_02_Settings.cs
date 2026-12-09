using System;
using System.IO;
using System.Text.Json;

namespace Reinforcement
{
    /// <summary>
    /// Настройки плагина, общие для всех апдейтеров (заполнение автора, согласования
    /// кубиков, ширины полки выноски).
    ///
    /// <para>
    /// В JSON-файл <c>%APPDATA%\Reinforcement\settings.json</c> сохраняются ТОЛЬКО
    /// числовые настройки подбора (коэффициент ширины полки и добавки к шрифтам) —
    /// их долго подбирать, и они должны переживать перезапуск Revit.
    /// </para>
    /// <para>
    /// Галочки «Заполнять автора», «Заполнять согласование кубиков», «Заполнять ширину
    /// полки выноски» и «Все апдейтеры включены» НЕ сохраняются: при каждом запуске
    /// Revit они принимают значения по умолчанию (автор и полка — включены,
    /// согласование кубиков — выключено). Так никто случайно не оставит заполнение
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
        public const bool DefaultSkipDuringSynchronization = false;

        /// <summary>Поправка между GDI+ и отрисовкой Revit (та же, что в FontDiagnostics).</summary>
        public const double DefaultIsoCpeurWidthCorrection = FontDiagnostics.IsoCpeurWidthCorrection;

        /// <summary>Добавка «чтобы полки торчали по бокам» для текста 2,5 мм, мм.</summary>
        public const double DefaultShelfExtra25mm = 2.5;

        /// <summary>Добавка «чтобы полки торчали по бокам» для текста 3,5 мм, мм.</summary>
        public const double DefaultShelfExtra35mm = 1.5;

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

        static PluginSettings()
        {
            // читаем один раз при первом обращении (в т.ч. из апдейтера, до открытия окна)
            Reload();
        }

        /// <summary>
        /// Перечитать с диска ЧИСЛОВЫЕ настройки (если файла нет — остаются значения
        /// по умолчанию). Галочки заполнения не читаются: они живут только в памяти.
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
        /// Записать в файл только числовые настройки подбора.
        /// Галочки заполнения в файл не попадают — они сбрасываются при запуске Revit.
        /// </summary>
        public static void Save()
        {
            lock (_ioLock)
            {
                try
                {
                    string path = FilePath;
                    if (string.IsNullOrEmpty(path)) return;

                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    var data = new Data
                    {
                        // округляем, иначе в файле появляется 1,1499999999999999
                        IsoCpeurWidthCorrection = Math.Round(ClampCorrection(IsoCpeurWidthCorrection), 6),
                        ShelfExtra25mm = Math.Round(ClampExtra(ShelfExtra25mm), 3),
                        ShelfExtra35mm = Math.Round(ClampExtra(ShelfExtra35mm), 3)
                    };

                    File.WriteAllText(path, JsonSerializer.Serialize(data, Options));
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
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
            WriteIndented = true
        };

        /// <summary>
        /// Что лежит в файле настроек: только числовые параметры подбора.
        /// Галочек заполнения здесь нет — они всегда берутся по умолчанию при старте Revit.
        /// Старые файлы с лишними полями читаются нормально: неизвестные поля игнорируются.
        /// </summary>
        public class Data
        {
            public double IsoCpeurWidthCorrection { get; set; } = DefaultIsoCpeurWidthCorrection;
            public double ShelfExtra25mm { get; set; } = DefaultShelfExtra25mm;
            public double ShelfExtra35mm { get; set; } = DefaultShelfExtra35mm;
        }
    }
}
