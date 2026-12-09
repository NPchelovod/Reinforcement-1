using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Reinforcement
{
    /// <summary>
    /// Диагностика шрифта, которым считается «ширина полки» выноски.
    ///
    /// Зачем: ширина полки = MeasureString(текст, ISOCPEUR) × поправка. Текст берётся
    /// из модели и на всех машинах одинаковый, кегль определяется именем типа
    /// (2.5 / 3.5 мм), а вот ШРИФТ под именем «ISOCPEUR» на каждом ПК может оказаться
    /// своим — или вообще подставиться другим (если ISOCPEUR не установлен).
    /// Масштаб экрана при этом ни при чём: при 96, 120 и 144 dpi результат совпадает
    /// до третьего знака, потому что и кегль, и единицы измерения — миллиметры.
    ///
    /// Поэтому при расхождении «ширина полки на ноутбуке ≠ на ПК» сравнивать надо
    /// ровно эту строку из лога обоих компьютеров:
    ///   {Пользователь}_{ПК}.errors.log  в Y:\...\_statistics\_errors\
    ///
    /// Класс намеренно не зависит от Revit API — его можно вызывать и проверять отдельно.
    /// </summary>
    public static class FontDiagnostics
    {
        /// <summary>Поправка между GDI+ и отрисовкой Revit (должна совпадать с апдейтером).</summary>
        public const double IsoCpeurWidthCorrection = 1.092557;

        public const string RequestedFamily = "ISOCPEUR";

        /// <summary>Контрольная строка: одинаковая на всех машинах, чтобы цифры были сравнимы.</summary>
        public const string ControlText = "Плита перекрытия П-1";

        private static int _logged;   // 0 — ещё не писали в этой сессии

        /// <summary>
        /// Один раз за сессию пишет в общий лог строку с параметрами измерения.
        /// Никогда не бросает исключений.
        /// </summary>
        public static void LogOnce(float heightMm)
        {
            if (Interlocked.Exchange(ref _logged, 1) != 0) return;

            try
            {
                AppErrors.LogInfo(BuildLine(heightMm));
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        /// <summary>
        /// Ширина строки в миллиметрах — тем же способом, что и в апдейтере ширины полки
        /// (GDI+, шрифт ISOCPEUR, кегль в миллиметрах, без переносов).
        /// 0 — если шрифт недоступен или измерить не удалось.
        /// </summary>
        public static double MeasureTextMm(string text, float heightMm)
        {
            string family;
            return MeasureTextMm(text, heightMm, out family);
        }

        /// <summary>То же, но возвращает ещё и имя семейства, которое реально взял GDI+.</summary>
        public static double MeasureTextMm(string text, float heightMm, out string resolvedFamily)
        {
            resolvedFamily = "?";
            if (string.IsNullOrEmpty(text)) return 0;

            try
            {
                using (var bmp = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.PageUnit = GraphicsUnit.Millimeter;
                    using (var font = new Font(RequestedFamily, heightMm, FontStyle.Regular, GraphicsUnit.Millimeter))
                    {
                        resolvedFamily = font.FontFamily.Name;

                        var format = (StringFormat)StringFormat.GenericTypographic.Clone();
                        format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                        return g.MeasureString(text, font, new PointF(0, 0), format).Width;
                    }
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return 0;
            }
        }

        /// <summary>Ширина полки: ширина текста × поправка + добавка, мм.</summary>
        public static double ShelfWidthMm(string text, float heightMm, double correction, double extra)
        {
            double textMm = MeasureTextMm(text, heightMm);
            if (textMm <= 0) return 0;
            return textMm * correction + extra;
        }

        /// <summary>Строка диагностики (вынесена отдельно, чтобы её можно было проверить тестом).</summary>
        public static string BuildLine(float heightMm)
        {
            string resolved;
            double controlMm = MeasureTextMm(ControlText, heightMm, out resolved);

            bool substituted = !string.Equals(resolved, RequestedFamily, StringComparison.OrdinalIgnoreCase);

            var sb = new StringBuilder(320);
            sb.Append("FONT-DIAG | плагин: ").Append(PluginBuildText());
            sb.Append(" | DPI экрана: ").Append(ScreenDpi());
            sb.Append(" | запрошен \"").Append(RequestedFamily).Append("\", GDI+ взял \"").Append(resolved).Append('"');
            if (substituted) sb.Append(" (ПОДСТАНОВКА ДРУГОГО ШРИФМА!)");
            sb.Append(" | файл шрифта: ").Append(FontFileInfo());
            sb.Append(" | контроль \"").Append(ControlText).Append("\" @ ").Append(Format(heightMm))
              .Append(" мм = ").Append(Format(controlMm)).Append(" мм");

            if (controlMm > 0)
            {
                // показываем фактическую ширину с учётом текущей настройки коэффициента
                sb.Append(" → ширина полки ")
                  .Append(Format(controlMm * PluginSettings.IsoCpeurWidthCorrection)).Append(" мм");
            }

            return sb.ToString();
        }

        private static string Format(double value)
        {
            return value.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string PluginBuildText()
        {
            try
            {
                DateTime date = App_Folders.DatePluginDll;
                return date == DateTime.MinValue ? "дата неизвестна" : date.ToString("dd.MM.yyyy HH:mm");
            }
            catch { return "дата неизвестна"; }
        }

        /// <summary>Разрешение экрана в точках на дюйм — только для полноты картины в логе.</summary>
        private static int ScreenDpi()
        {
            try
            {
                IntPtr dc = CreateDC("DISPLAY", null, null, IntPtr.Zero);
                if (dc == IntPtr.Zero) return -1;
                try { return GetDeviceCaps(dc, LogPixelsX); }
                finally { DeleteDC(dc); }
            }
            catch { return -1; }
        }

        /// <summary>
        /// Файл, зарегистрированный в Windows как семейство «ISOCPEUR»:
        /// имя, размер и дата. Разные файлы = разные начертания = разная ширина полки.
        /// </summary>
        public static string FontFileInfo()
        {
            try
            {
                foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"))
                    {
                        if (key == null) continue;

                        foreach (string name in key.GetValueNames())
                        {
                            // «ISOCPEUR (TrueType)» → семейство «ISOCPEUR»;
                            // ISOCPEUR_0.6 / ISOCPEUR-RegularREV / ISOCPEUR Italic — это другие шрифты
                            string family = name;
                            int brace = name.IndexOf(" (", StringComparison.Ordinal);
                            if (brace > 0) family = name.Substring(0, brace);
                            if (!string.Equals(family, RequestedFamily, StringComparison.OrdinalIgnoreCase)) continue;

                            string value = key.GetValue(name) as string;
                            if (string.IsNullOrEmpty(value)) continue;

                            return DescribeFontFile(value);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }

            return "не зарегистрирован";
        }

        private static string DescribeFontFile(string registryValue)
        {
            try
            {
                // В реестре либо «isocpeur.ttf», либо полный путь к файлу в папке программы
                string path = registryValue;
                if (!Path.IsPathRooted(path))
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), registryValue);

                if (!File.Exists(path)) return registryValue;

                var fi = new FileInfo(path);
                return fi.Name + ", " + fi.Length + " Б, " + fi.LastWriteTime.ToString("dd.MM.yyyy");
            }
            catch
            {
                return registryValue;
            }
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateDC(string driver, string device, string output, IntPtr initData);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int index);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        private const int LogPixelsX = 88;
    }
}
