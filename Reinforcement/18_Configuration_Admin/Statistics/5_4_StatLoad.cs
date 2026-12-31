using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Autodesk.Revit.UI;
using System.Text.Json;
using Autodesk.Revit.DB;
namespace Reinforcement
{
    public partial class StatLoad
    {
        public List<StatElement> LookUsersList { get; set; } = new List<StatElement>();
        public bool ServerOnly { get; set; } = true;
        public int DaysBack { get; set; } = 100;
        public int DaysFreshBack { get; set; } = 0;
        public bool IncludeHistory { get; }
        public int ArchiveFilesCount { get; private set; }
        public int DuplicateFilesCount { get; private set; }
        public DateTime DateTimeNow { get; } = DateTime.Today;
        public DateTime From => DaysBack > 0 ? DateTimeNow.AddDays(1 - DaysBack) : DateTime.MinValue;
        public DateTime To => DateTimeNow.AddDays(-DaysFreshBack);
        public string Period => DaysBack > 0 ? $"{From:dd.MM.yyyy} – {To:dd.MM.yyyy}" : $"по {To:dd.MM.yyyy} включительно";
        public IEnumerable<IGrouping<string, StatElement>> Users =>
            LookUsersList.GroupBy(s => s.UserName, StringComparer.OrdinalIgnoreCase);

        public StatLoad(bool serverOnly = true, int daysBack = 100, int daysFreshBack = 0,
            string folderPath = null, bool includeHistory = true)
        {
            IncludeHistory = includeHistory;
            ServerOnly = serverOnly;
            DaysBack = daysBack;
            DaysFreshBack = daysFreshBack;

            LoadFiles(folderPath);
            GetFilesProgress();
            GetStatistics();
            BuildAnalytics();
        }

        /// <summary>Профили пользователей (сводные метрики) — по ним строятся номинации.</summary>
        public List<UserActivityProfile> Profiles { get; private set; } = new List<UserActivityProfile>();
        /// <summary>Готовые номинации («создатель», «копирователь», «рассеянный» …).</summary>
        public List<NominationResult> Nominations { get; private set; } = new List<NominationResult>();

        /// <summary>
        /// Считает профили и номинации по уже загруженным файлам.
        /// Отдельный метод: окно может пересчитать, не перечитывая диск.
        /// </summary>
        public void BuildAnalytics()
        {
            Profiles = StatNominations.BuildProfiles(LookUsersList);
            Nominations = StatNominations.Build(Profiles);
        }

        /// <summary>Текстовый отчёт по номинациям — то, что видно в окне статистики.</summary>
        public string GetNominationsReport()
        {
            if (Nominations == null || Nominations.Count == 0)
                return "Нет данных для номинаций.";
            return StatNominations.ToText(Nominations);
        }
        public string FolderPathStatistics;

        /// <summary>Сколько JSON-файлов реально прочитано (для статуса в окне).</summary>
        public int LoadedFilesCount { get; private set; }
        /// <summary>Сколько файлов не удалось прочитать / они пустые.</summary>
        public int SkippedFilesCount { get; private set; }
        /// <summary>Последняя причина пропуска файла — чтобы было видно, почему данных нет.</summary>
        public string LastLoadError { get; private set; }
        /// <summary>Есть ли что показывать.</summary>
        public bool HasData
        {
            get { return LookUsersList != null && LookUsersList.Count > 0 && DictFileDataLook != null && DictFileDataLook.Count > 0; }
        }

        public bool LoadFiles(string folderPath = null)
        {
            LookUsersList = new List<StatElement>();
            LoadedFilesCount = ArchiveFilesCount = DuplicateFilesCount = 0;
            SkippedFilesCount = 0;
            LastLoadError = null;
            FolderPathStatistics = null;

            // Явно заданная папка (например, из теста или с другого диска).
            if (!string.IsNullOrEmpty(folderPath))
            {
                LoadFromFolder(folderPath);
                return LookUsersList.Count > 0;
            }

            // Основная папка — сетевая (Y:). Если диск недоступен,
            // статистика копится в локальной временной папке.
            string primary = App_Folders.FolderStatistics;
            string temp = App_Folders.FolderStatisticsTemp;

            string primaryError = null;
            if (!string.IsNullOrEmpty(primary))
            {
                LoadFromFolder(primary);
                if (LoadedFilesCount > 0) return LookUsersList.Count > 0;
                primaryError = LastLoadError;
            }

            if (!string.IsNullOrEmpty(temp) &&
                !string.Equals(temp.TrimEnd('\\'), (primary ?? string.Empty).TrimEnd('\\'),
                               StringComparison.OrdinalIgnoreCase))
            {
                LoadFromFolder(temp);
                if (LoadedFilesCount > 0) return LookUsersList.Count > 0;
            }

            LastLoadError = primaryError
                ?? "Нет пригодных файлов статистики ни в основной папке, ни во временной.";
            return false;
        }

        // HistoryName добавляет даты, причину и при совпадениях порядковый номер.
        // У hardSize обе даты означают день переноса. Период проверяем по JSON.
        private static readonly Regex HistoryName = new Regex(
            @"^(?<source>.+)_\d{4}_\d{1,2}_\d{1,2}To\d{4}_\d{1,2}_\d{1,2}_(?:maxSize|hardSize)(?:_\d+)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool IsServer(string path) =>
            path.StartsWith("RSN", StringComparison.OrdinalIgnoreCase);

        private List<FileInfo> FindFiles(string folder, bool archive)
        {
            try
            {
                return new DirectoryInfo(folder).GetFiles("*.json", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => f.LastWriteTimeUtc).ToList();
            }
            catch (DirectoryNotFoundException) when (archive)
            {
                return new List<FileInfo>(); // ротации ещё не было
            }
            catch (Exception ex)
            {
                LastLoadError = "Не удалось прочитать папку " + folder + ": " + ex.Message;
                return new List<FileInfo>();
            }
        }

        private void LoadFromFolder(string folderPath)
        {
            var bySource = new Dictionary<string, StatElement>(StringComparer.OrdinalIgnoreCase);
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Сначала архивы по времени записи, затем текущие файлы. Так откат
            // версии плагина на рабочем ПК не маскируется более новой сборкой из архива.
            void Read(FileInfo file, bool archive)
            {
                string source = Path.GetFileNameWithoutExtension(file.Name);
                if (archive)
                {
                    var match = HistoryName.Match(source);
                    if (!match.Success) return; // в том числе jsonError и dataError
                    source = match.Groups["source"].Value;
                }
                try
                {
                    StatElement part;
                    string fingerprint;
                    // MoveToHistory копирует файл перед удалением. Одинаковые копии
                    // одной записи не суммируем. Разные части одного дня складываем.
                    using (var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                        FileShare.Read | FileShare.Delete, 65536, FileOptions.SequentialScan))
                    using (var hash = SHA256.Create())
                    using (var stream = new CryptoStream(input, hash, CryptoStreamMode.Read))
                    {
                        part = JsonSerializer.Deserialize<StatElement>(stream, RevitAPI.Options);
                        fingerprint = source + ":" + BitConverter.ToString(hash.Hash);
                    }
                    if (part?.DictDateDocStats == null || !part.DictDateDocStats.Any(d =>
                        d.Value != null && d.Value.Values.Any(doc => doc != null)))
                        throw new InvalidDataException("Нет данных DictDateDocStats.");
                    if (!seen.Add(fingerprint))
                    {
                        DuplicateFilesCount++;
                        return;
                    }
                    if (!bySource.TryGetValue(source, out var target))
                    {
                        int split = source.LastIndexOf('_');
                        target = new StatElement { UserName = split > 0 ? source.Substring(0, split) : source };
                        bySource.Add(source, target);
                    }
                    if (!string.IsNullOrWhiteSpace(part.UserName)) target.UserName = part.UserName.Trim();
                    if (part.UserOtdel != EUserOtdel.None) target.UserOtdel = part.UserOtdel;
                    target.VersionName = part.VersionName;
                    target.DatePluginDll = part.DatePluginDll;
                    AppendActivity(target, part);
                    LoadedFilesCount++;
                    if (archive) ArchiveFilesCount++;
                }
                catch (Exception ex)
                {
                    SkippedFilesCount++;
                    LastLoadError = file.Name + ": " + ex.Message;
                }
            }

            if (IncludeHistory)
                foreach (var file in FindFiles(Path.Combine(folderPath, WriteAndRead<StatElement>.DefaultHistoryFolder), true))
                    Read(file, true);
            foreach (var file in FindFiles(folderPath, false)) Read(file, false);

            foreach (var item in bySource.Values.Where(s => s.DictDateDocStats.Count > 0))
            {
                if (names.TryGetValue(item.UserName, out var name)) item.UserName = name;
                else names.Add(item.UserName, item.UserName);
                LookUsersList.Add(item);
            }
            if (LoadedFilesCount > 0) FolderPathStatistics = folderPath;
        }

        // Один отбор для таблиц, текста, номинаций и HTML. Не храним в памяти
        // целиком архив за все годы и не клонируем каждый документ при слиянии.
        private void AppendActivity(StatElement target, StatElement part)
        {
            foreach (var day in part.DictDateDocStats)
            {
                var date = day.Key.Date;
                if (date < From || date > To || day.Value == null) continue;
                foreach (var pair in day.Value)
                {
                    var doc = pair.Value;
                    if (doc == null || (ServerOnly && !IsServer(pair.Key))) continue;
                    if (!target.DictDateDocStats.TryGetValue(date, out var docs))
                        target.DictDateDocStats[date] = docs = new Dictionary<string, DocStats>();

                    // Старые записи иногда содержат явные null вместо пустых словарей.
                    if (doc.CommandHitsHours == null) doc.CommandHitsHours = new Dictionary<int, (int, double)>();
                    if (doc.ActiveViews == null) doc.ActiveViews = new Dictionary<string, ViewStat>();
                    foreach (var view in doc.ActiveViews.ToList())
                    {
                        if (view.Value == null) doc.ActiveViews.Remove(view.Key);
                        else if (view.Value.CommandHitsHours == null)
                            view.Value.CommandHitsHours = new Dictionary<int, (int, double)>();
                    }
                    if (docs.TryGetValue(pair.Key, out var existing)) existing.Merge(doc);
                    else docs.Add(pair.Key, doc);
                }
            }
        }

        public void GetFilesProgress()
        {
            DictFileDataLook = new Dictionary<string, FileDataLook>();
            foreach (var user in LookUsersList)
            foreach (var day in user.DictDateDocStats)
            foreach (var doc in day.Value)
            {
                if (!DictFileDataLook.TryGetValue(doc.Key, out var model))
                    DictFileDataLook.Add(doc.Key, model = new FileDataLook(doc.Key));
                model.AddData(user.UserName, day.Key, doc.Value.TotalOps);
            }
        }

        public Dictionary<string, FileDataLook> DictFileDataLook = new Dictionary<string, FileDataLook>();

        public void GetStatistics()
        {
            if (string.IsNullOrEmpty(FolderPathStatistics))
            {
                return;
            }

            //иначе тут собираем статистику с одной стороны по проектам, с другой - по пользователям
            // (сводные профили и номинации считаются в BuildAnalytics)
        }

    }

    public class FileDataLook
    {
        public string FolderProject;
        public string FileName;
        //даты когда пользователи пользовались проектом
        public Dictionary<DateTime, int> DatesProjectCountUsers = new Dictionary<DateTime, int>();
        public Dictionary<DateTime, int> DatesProjectCountClick = new Dictionary<DateTime, int>();

        //даты и пользователи которые пользовались проектом
        public Dictionary<DateTime, HashSet<string>> DatesUsers = new Dictionary<DateTime, HashSet<string>>();

        public HashSet<string> UserNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> UserOps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public FileDataLook(string folderProject)
        {
            FolderProject = folderProject;
            FileName = GetDisplayFileName(folderProject);
        }

        /// <summary>Ключ записей, у которых нет документа (например, работа до сохранения).</summary>
        public const string NoDocumentKey = "<no-document>";
        public const string NoDocumentName = "(без документа)";

        /// <summary>
        /// Читаемое имя файла проекта. Через Path.GetFileName делать нельзя:
        /// в статистике встречаются ключи «&lt;no-document&gt;», а на них
        /// Path.GetFileName падает с ArgumentException («недопустимые знаки»),
        /// и окно статистики вообще не открывалось.
        /// </summary>
        public static string GetDisplayFileName(string key)
        {
            if (string.IsNullOrEmpty(key)) return NoDocumentName;
            if (string.Equals(key, NoDocumentKey, StringComparison.OrdinalIgnoreCase)) return NoDocumentName;

            try
            {
                return Path.GetFileNameWithoutExtension(key);
            }
            catch
            {
                // Ручной разбор: не зависит от проверок Path на недопустимые знаки.
                int i = key.LastIndexOfAny(new[] { '/', '\\' });
                string name = i >= 0 ? key.Substring(i + 1) : key;
                int dot = name.LastIndexOf('.');
                if (dot > 0) name = name.Substring(0, dot);
                return string.IsNullOrEmpty(name) ? NoDocumentName : name;
            }
        }

        public void AddData(string userName, DateTime dateTime, int useInt)
        {
            UserOps.TryGetValue(userName, out int previous);
            UserOps[userName] = previous + useInt;
            DatesProjectCountClick.TryGetValue(dateTime, out int value);
            DatesProjectCountClick[dateTime] = value + useInt;

            UserNames.Add(userName);
            if (!DatesUsers.TryGetValue(dateTime, out var hu))
            {
                hu = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                DatesUsers[dateTime] = hu;
            }
            hu.Add(userName);
            DatesProjectCountUsers[dateTime] = hu.Count;
        }
    }

    // ============================================================================
    //  ВЕРСИИ ПЛАГИНА ПО ПОЛЬЗОВАТЕЛЯМ («даты плагина»)
    //
    //  В каждом файле статистики (User_MACHINE.json) лежит строка VersionName:
    //      «Плагин от: 4 дек 2026, 16:27, ПК_KVinogradov_KVINOGRADOV»
    //  и точная дата PluginDate. По ним видно, кто работает на старой версии
    //  плагина, а кто на самой свежей.
    //
    //  Работает и со старыми файлами: если PluginDate нет, дата разбирается
    //  из строки VersionName.
    // ============================================================================

    /// <summary>Одна запись файла статистики (пользователь + ПК) с версией плагина.</summary>
    public class PluginVersionRow
    {
        public string UserName { get; set; } = "";
        public string Machine { get; set; } = "";
        /// <summary>Строка версии ровно как в JSON: «Плагин от: 4 дек 2026, 16:27, ПК_…».</summary>
        public string VersionText { get; set; } = "";

        /// <summary>Дата сборки плагина. DateTime.MinValue — версия неизвестна.</summary>
        public DateTime PluginDate { get; set; }

        /// <summary>Последний день работы по этому файлу статистики.</summary>
        public DateTime LastActivity { get; set; }

        public int Clicks { get; set; }
        public int Files { get; set; }
        public int Days { get; set; }

        /// <summary>Версия отстала от самой свежей (заполняется при сборке отчёта).</summary>
        public bool Outdated { get; set; }

        /// <summary>На сколько дней версия отстала от самой свежей (0 — актуальна).</summary>
        public int LagDays { get; set; }

        public bool HasPluginDate
        {
            get { return PluginDate != DateTime.MinValue; }
        }

        /// <summary>Сколько дней прошло с последней активности (0 — работал сегодня).</summary>
        public int DaysSinceActivity
        {
            get
            {
                if (LastActivity == DateTime.MinValue) return -1;
                int days = (DateTime.Now.Date - LastActivity.Date).Days;
                return days < 0 ? 0 : days;
            }
        }
    }

    /// <summary>Одна дата сборки плагина и все, у кого она стоит.</summary>
    public class PluginVersionGroup
    {
        /// <summary>Дата сборки; DateTime.MinValue — «дата неизвестна».</summary>
        public DateTime Date { get; set; }

        public List<PluginVersionRow> Rows { get; } = new List<PluginVersionRow>();

        public int Count { get { return Rows.Count; } }

        /// <summary>«8 дек 2026, 16:27» или «дата неизвестна».</summary>
        public string DateText
        {
            get { return Date == DateTime.MinValue ? "дата неизвестна" : PluginVersions.FormatPluginDate(Date); }
        }

        /// <summary>Список «Пользователь (ПК)» через запятую.</summary>
        public string UsersText
        {
            get
            {
                var parts = new List<string>();
                foreach (PluginVersionRow row in Rows)
                {
                    string name = string.IsNullOrEmpty(row.Machine)
                        ? row.UserName
                        : row.UserName + " (" + row.Machine + ")";
                    parts.Add(name);
                }
                return string.Join(", ", parts);
            }
        }
    }

    /// <summary>Готовый отчёт о версиях плагина: строки + «эталонная» свежая версия.</summary>
    public class PluginVersionsReport
    {
        public List<PluginVersionRow> Rows { get; } = new List<PluginVersionRow>();

        /// <summary>Записи, сгруппированные по дате сборки плагина (свежие — сверху).</summary>
        public List<PluginVersionGroup> Groups { get; } = new List<PluginVersionGroup>();

        /// <summary>Строка по исходному StatElement — чтобы подписать пользователей в других отчётах.</summary>
        public Dictionary<StatElement, PluginVersionRow> RowsByStat { get; }
            = new Dictionary<StatElement, PluginVersionRow>();

        /// <summary>Самая свежая дата плагина среди загруженных файлов (и моей версии).</summary>
        public DateTime Freshest { get; set; }

        /// <summary>Дата плагина, которая запущена у меня сейчас.</summary>
        public DateTime LocalPluginDate { get; set; }

        public int Outdated { get; set; }
        public int Unknown { get; set; }

        public int Actual
        {
            get { return Rows.Count - Outdated - Unknown; }
        }

        /// <summary>У других пользователей есть версия новее моей — пора обновляться.</summary>
        public bool HasNewerThanLocal
        {
            get
            {
                return Freshest != DateTime.MinValue &&
                       LocalPluginDate != DateTime.MinValue &&
                       PluginVersions.TrimToMinute(Freshest) > PluginVersions.TrimToMinute(LocalPluginDate);
            }
        }

        public string FreshestText
        {
            get { return PluginVersions.FormatPluginDate(Freshest); }
        }
    }

    public static class PluginVersions
    {
        /// <summary>Как начинается строка версии в JSON.</summary>
        public const string VersionPrefix = "Плагин от:";

        /// <summary>Разделитель перед именем ПК в строке версии.</summary>
        public const string MachinePrefix = ", ПК_";

        private static readonly CultureInfo Ru = CreateRuCulture();

        private static CultureInfo CreateRuCulture()
        {
            try { return CultureInfo.GetCultureInfo("ru-RU"); }
            catch { return CultureInfo.CurrentCulture; }
        }

        // ========================================================================
        //  РАЗБОР СТРОКИ ВЕРСИИ
        // ========================================================================

        /// <summary>Имя ПК из строки версии: «…, ПК_KVinogradov_KVINOGRADOV» → «KVinogradov_KVINOGRADOV».</summary>
        public static string ParseMachine(string versionText)
        {
            if (string.IsNullOrEmpty(versionText)) return "";

            int i = versionText.LastIndexOf(MachinePrefix, StringComparison.OrdinalIgnoreCase);
            if (i >= 0) return versionText.Substring(i + MachinePrefix.Length).Trim();

            // Файлы, записанные до появления имени ПК в строке версии, выглядят так:
            // «Плагин от: 13 ноя 2026, 16:44». Раньше здесь брался последний «, » и
            // в колонку «ПК» попадало время «16:44».
            int pk = versionText.IndexOf("ПК_", StringComparison.OrdinalIgnoreCase);
            if (pk >= 0) return versionText.Substring(pk + 3).Trim();

            return "";
        }

        /// <summary>Дата-часть строки версии: «4 дек 2026, 16:27».</summary>
        public static string ParseVersionDateText(string versionText)
        {
            if (string.IsNullOrEmpty(versionText)) return "";

            string s = versionText.Trim();
            if (s.StartsWith(VersionPrefix, StringComparison.OrdinalIgnoreCase))
                s = s.Substring(VersionPrefix.Length);

            int i = s.IndexOf(MachinePrefix, StringComparison.OrdinalIgnoreCase);
            if (i > 0) s = s.Substring(0, i);

            return s.Trim().TrimEnd(',', ' ').Trim();
        }

        /// <summary>
        /// Разбирает дату сборки плагина из строки версии.
        /// Написание месяца зависит и от культуры машины («дек» / «Dec»), и от версии
        /// .NET (в .NET Framework — «дек», в .NET Core/ICU — «дек.»), поэтому сначала
        /// пробуем обычные форматы, а потом сопоставляем месяц по таблице названий.
        /// </summary>
        public static DateTime ParsePluginDate(string versionText)
        {
            string s = ParseVersionDateText(versionText);
            if (string.IsNullOrEmpty(s)) return DateTime.MinValue;

            string[] formats =
            {
                "d MMM yyyy, HH:mm", "dd MMM yyyy, HH:mm",
                "d MMMM yyyy, HH:mm", "dd MMMM yyyy, HH:mm",
                "d MMM yyyy HH:mm", "dd MMM yyyy HH:mm",
                "dd.MM.yyyy HH:mm", "dd.MM.yyyy, HH:mm",
                "yyyy-MM-dd HH:mm"
            };

            CultureInfo[] cultures =
            {
                Ru,
                CultureInfo.CurrentCulture,
                CultureInfo.InvariantCulture
            };

            foreach (CultureInfo culture in cultures)
            {
                foreach (string format in formats)
                {
                    DateTime parsed;
                    if (DateTime.TryParseExact(s, format, culture, DateTimeStyles.None, out parsed))
                        return parsed;
                }
            }

            // Ручной разбор — не зависит от данных культуры конкретной версии .NET.
            DateTime manual;
            if (TryParseByMonthName(s, out manual)) return manual;

            DateTime relaxed;
            if (DateTime.TryParse(s, Ru, DateTimeStyles.None, out relaxed)) return relaxed;
            if (DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out relaxed)) return relaxed;

            return DateTime.MinValue;
        }

        /// <summary>Разбор строки вида «4 дек 2026, 16:27» по таблице названий месяцев.</summary>
        private static bool TryParseByMonthName(string text, out DateTime result)
        {
            result = DateTime.MinValue;

            string[] parts = text.Replace(',', ' ')
                                 .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) return false;

            int day, year, month, hour, minute;
            if (!int.TryParse(parts[0], out day)) return false;
            if (!int.TryParse(parts[2], out year)) return false;
            if (!MonthTokens.TryGetValue(NormalizeMonth(parts[1]), out month)) return false;

            string[] time = parts[3].Split(':');
            if (time.Length < 2) return false;
            if (!int.TryParse(time[0], out hour)) return false;
            if (!int.TryParse(time[1], out minute)) return false;

            if (day < 1 || day > 31 || month < 1 || month > 12) return false;
            if (year < 1900 || year > 2200 || hour < 0 || hour > 23 || minute < 0 || minute > 59) return false;

            try
            {
                result = new DateTime(year, month, day, hour, minute, 0);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Названия месяцев (12→1) без точек и в нижнем регистре: «дек», «дек.» → «дек».</summary>
        private static readonly Dictionary<string, int> MonthTokens = BuildMonthTokens();

        private static Dictionary<string, int> BuildMonthTokens()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var cultures = new List<CultureInfo> { Ru, CultureInfo.CurrentCulture, CultureInfo.InvariantCulture };
            try { cultures.Add(CultureInfo.GetCultureInfo("en-US")); }
            catch { }

            foreach (CultureInfo culture in cultures)
            {
                if (culture == null) continue;
                DateTimeFormatInfo format;
                try { format = culture.DateTimeFormat; }
                catch { continue; }
                if (format == null) continue;

                AddMonthNames(map, format.AbbreviatedMonthNames);
                AddMonthNames(map, format.AbbreviatedMonthGenitiveNames);
                AddMonthNames(map, format.MonthNames);
                AddMonthNames(map, format.MonthGenitiveNames);
            }

            // Страховка: именно эти сокращения реально встречаются в строках VersionName.
            string[] ruShort = { "янв", "фев", "мар", "апр", "май", "июн", "июл", "авг", "сен", "окт", "ноя", "дек" };
            for (int i = 0; i < ruShort.Length; i++) map[NormalizeMonth(ruShort[i])] = i + 1;

            string[] enShort = { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };
            for (int i = 0; i < enShort.Length; i++) map[NormalizeMonth(enShort[i])] = i + 1;

            return map;
        }

        private static void AddMonthNames(Dictionary<string, int> map, string[] names)
        {
            if (names == null) return;
            for (int i = 0; i < names.Length && i < 12; i++)
            {
                string key = NormalizeMonth(names[i]);
                if (key.Length == 0) continue;
                if (!map.ContainsKey(key)) map[key] = i + 1;
            }
        }

        private static string NormalizeMonth(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                if (c == '.' || char.IsWhiteSpace(c)) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>Дата без секунд — чтобы «16:27» из старого файла совпадало с «16:27:43» нового.</summary>
        public static DateTime TrimToMinute(DateTime date)
        {
            if (date == DateTime.MinValue) return DateTime.MinValue;
            return new DateTime(date.Year, date.Month, date.Day, date.Hour, date.Minute, 0, date.Kind);
        }

        public static string FormatPluginDate(DateTime date)
        {
            if (date == DateTime.MinValue) return "неизвестна";
            return date.ToString("d MMM yyyy, HH:mm", Ru);
        }

        // ========================================================================
        //  СБОР ОТЧЁТА
        // ========================================================================

        public static PluginVersionsReport BuildReport(IEnumerable<StatElement> statElements)
        {
            var report = new PluginVersionsReport();
            if (statElements == null) return report;

            foreach (StatElement stat in statElements)
            {
                if (stat == null) continue;

                var row = new PluginVersionRow();
                row.UserName = string.IsNullOrEmpty(stat.UserName) ? "(без имени)" : stat.UserName.Trim();
                row.VersionText = stat.VersionName ?? "";
                row.Machine = ParseMachine(row.VersionText);

                // Новые файлы: точная дата. Старые: разбираем строку версии.
                row.PluginDate = stat.DatePluginDll != DateTime.MinValue
                    ? stat.DatePluginDll
                    : ParsePluginDate(row.VersionText);

                FillActivity(row, stat);

                report.Rows.Add(row);
                report.RowsByStat[stat] = row;
            }

            // Старые версии — сверху, чтобы отстающие были сразу видны.
            report.Rows.Sort(CompareRows);

            DateTime fresh = DateTime.MinValue;
            foreach (PluginVersionRow row in report.Rows)
            {
                if (row.HasPluginDate && row.PluginDate > fresh) fresh = row.PluginDate;
            }

            DateTime local = DateTime.MinValue;
            try { local = App_Folders.DatePluginDll.ToLocalTime(); }
            catch { }
            report.LocalPluginDate = local;

            // Эталон — самая свежая из известных версий (своя тоже участвует:
            // иначе, если обновился только я, все остальные выглядели бы «актуальными»).
            if (local > fresh) fresh = local;
            report.Freshest = fresh;

            int outdated = 0, unknown = 0;
            foreach (PluginVersionRow row in report.Rows)
            {
                // флаги считаем сразу — их же используют таблица и подсветка в окне
                row.Outdated = row.HasPluginDate && !IsActual(report, row);
                row.LagDays = LagDays(report, row);

                if (!row.HasPluginDate) unknown++;
                else if (row.Outdated) outdated++;
            }
            report.Outdated = outdated;
            report.Unknown = unknown;

            report.Groups.AddRange(BuildGroups(report.Rows));

            return report;
        }

        /// <summary>
        /// Группирует записи по дате сборки плагина: «8 дек 2026, 16:27 — 2 чел.».
        /// По этому списку сразу видно, сколько людей сидит на каждой версии.
        /// </summary>
        private static List<PluginVersionGroup> BuildGroups(List<PluginVersionRow> rows)
        {
            var groups = new List<PluginVersionGroup>();
            var map = new Dictionary<DateTime, PluginVersionGroup>();

            foreach (PluginVersionRow row in rows)
            {
                DateTime key = row.HasPluginDate
                    ? TrimToMinute(row.PluginDate)
                    : DateTime.MinValue;

                PluginVersionGroup group;
                if (!map.TryGetValue(key, out group))
                {
                    group = new PluginVersionGroup { Date = key };
                    map[key] = group;
                    groups.Add(group);
                }
                group.Rows.Add(row);
            }

            // свежие версии сверху, «дата неизвестна» — в самом конце
            groups.Sort((a, b) =>
            {
                if (a.Date == DateTime.MinValue && b.Date == DateTime.MinValue) return 0;
                if (a.Date == DateTime.MinValue) return 1;
                if (b.Date == DateTime.MinValue) return -1;
                return b.Date.CompareTo(a.Date);
            });

            return groups;
        }

        private static void FillActivity(PluginVersionRow row, StatElement stat)
        {
            if (stat.DictDateDocStats == null || stat.DictDateDocStats.Count == 0) return;

            row.Days = stat.DictDateDocStats.Count;

            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            DateTime last = DateTime.MinValue;
            int clicks = 0;

            foreach (var day in stat.DictDateDocStats)
            {
                if (day.Key > last) last = day.Key;
                if (day.Value == null) continue;

                foreach (var doc in day.Value)
                {
                    if (!string.IsNullOrEmpty(doc.Key)) files.Add(doc.Key);
                    if (doc.Value != null) clicks += doc.Value.TotalOps;
                }
            }

            row.LastActivity = last;
            row.Files = files.Count;
            row.Clicks = clicks;
        }

        private static int CompareRows(PluginVersionRow a, PluginVersionRow b)
        {
            if (a.HasPluginDate != b.HasPluginDate) return a.HasPluginDate ? 1 : -1;

            int cmp = a.PluginDate.CompareTo(b.PluginDate);
            if (cmp != 0) return cmp;

            cmp = string.Compare(a.UserName, b.UserName, StringComparison.CurrentCultureIgnoreCase);
            if (cmp != 0) return cmp;

            return string.Compare(a.Machine, b.Machine, StringComparison.CurrentCultureIgnoreCase);
        }

        // ========================================================================
        //  СРАВНЕНИЕ ВЕРСИЙ
        // ========================================================================

        public static bool IsActual(PluginVersionsReport report, PluginVersionRow row)
        {
            if (report == null || row == null || !row.HasPluginDate) return false;
            if (report.Freshest == DateTime.MinValue) return false;

            return TrimToMinute(row.PluginDate) >= TrimToMinute(report.Freshest);
        }

        /// <summary>На сколько дней версия отстала от самой свежей.</summary>
        public static int LagDays(PluginVersionsReport report, PluginVersionRow row)
        {
            if (report == null || row == null || !row.HasPluginDate) return 0;
            if (report.Freshest == DateTime.MinValue) return 0;

            DateTime freshDay = TrimToMinute(report.Freshest).Date;
            DateTime rowDay = TrimToMinute(row.PluginDate).Date;
            int days = (freshDay - rowDay).Days;
            return days > 0 ? days : 0;
        }

        public static string StatusText(PluginVersionsReport report, PluginVersionRow row)
        {
            if (row == null) return "";
            if (!row.HasPluginDate) return "дата неизвестна";
            if (report == null || report.Freshest == DateTime.MinValue) return "нет эталона";

            if (IsActual(report, row)) return "актуальная";

            int lag = LagDays(report, row);
            return lag > 0 ? "устарела на " + lag + " дн." : "устарела (в тот же день)";
        }

        public static string LagText(PluginVersionsReport report, PluginVersionRow row)
        {
            if (row == null || !row.HasPluginDate) return "—";
            if (report == null || report.Freshest == DateTime.MinValue) return "—";
            if (IsActual(report, row)) return "0";

            int lag = LagDays(report, row);
            return lag > 0 ? lag + " дн." : "в тот же день";
        }

        /// <summary>Подпись версии одного StatElement — для отчёта «По пользователям».</summary>
        public static string DescribeVersion(PluginVersionsReport report, StatElement stat)
        {
            PluginVersionRow row;
            if (report == null || stat == null || !report.RowsByStat.TryGetValue(stat, out row))
                return "неизвестна";

            if (string.IsNullOrEmpty(row.VersionText))
                return "неизвестна (файл старого формата)";

            return row.VersionText + " (" + StatusText(report, row) + ")";
        }

        // ========================================================================
        //  ВЫВОД: ТАБЛИЦА ДЛЯ StatisticsWindow
        // ========================================================================

        /// <summary>
        /// Таблица «Пользователь — дата плагина» для окна статистики и выгрузки.
        /// Первые три колонки отвечают на главный вопрос: у кого какая версия стоит.
        /// </summary>
        public static DataTable ToTable(PluginVersionsReport report)
        {
            var table = new DataTable();
            table.Columns.Add("Пользователь", typeof(string));
            table.Columns.Add("ПК", typeof(string));
            table.Columns.Add("Плагин от", typeof(DateTime));
            table.Columns.Add("Статус", typeof(string));
            // в имени нет запятой: DataView.Sort (сортировка по клику на заголовок)
            // не принимает запятую в имени столбца и бросает исключение
            table.Columns.Add("Отставание дн.", typeof(int));
            table.Columns.Add("Последняя активность", typeof(DateTime));
            table.Columns.Add("Дней без активности", typeof(int));
            table.Columns.Add("Дней", typeof(int));
            table.Columns.Add("Файлов", typeof(int));
            table.Columns.Add("Кликов", typeof(int));
            table.Columns.Add("Устарела", typeof(bool));
            table.Columns.Add("Версия (как в файле)", typeof(string));

            if (report == null) return table;

            foreach (PluginVersionRow row in report.Rows)
            {
                DataRow r = table.NewRow();

                r["Пользователь"] = row.UserName ?? "";
                r["ПК"] = row.Machine ?? "";
                r["Плагин от"] = row.HasPluginDate ? (object)row.PluginDate : DBNull.Value;
                r["Статус"] = StatusText(report, row);
                r["Отставание дн."] = row.HasPluginDate ? (object)row.LagDays : DBNull.Value;

                r["Последняя активность"] = row.LastActivity == DateTime.MinValue
                    ? (object)DBNull.Value
                    : row.LastActivity;
                r["Дней без активности"] = row.DaysSinceActivity < 0
                    ? (object)DBNull.Value
                    : row.DaysSinceActivity;

                r["Дней"] = row.Days;
                r["Файлов"] = row.Files;
                r["Кликов"] = row.Clicks;
                r["Устарела"] = row.Outdated;
                r["Версия (как в файле)"] = string.IsNullOrEmpty(row.VersionText) ? "—" : row.VersionText;

                table.Rows.Add(r);
            }

            return table;
        }

        // ========================================================================
        //  ВЫВОД: ТЕКСТ
        // ========================================================================

        public static string ToText(PluginVersionsReport report)
        {
            if (report == null || report.Rows.Count == 0)
                return "Нет загруженных пользователей: версии плагина показывать не для кого.";

            var sb = new StringBuilder();
            sb.AppendLine("=== ДАТЫ ПЛАГИНА ПО ПОЛЬЗОВАТЕЛЯМ ===");
            sb.AppendLine("Записей (пользователь × ПК): " + report.Rows.Count);
            sb.AppendLine("Моя версия: " + CurrentVersionText());
            sb.AppendLine("Самая свежая у пользователей: " + report.FreshestText);
            sb.AppendLine("Актуальных: " + report.Actual + "; устарели: " + report.Outdated + "; без даты: " + report.Unknown);

            if (report.HasNewerThanLocal)
                sb.AppendLine("! У вас версия старше, чем у других: обновите плагин.");
            if (report.Unknown > 0)
                sb.AppendLine("Файлы без даты записаны старой версией плагина: в них ещё не было поля VersionName.");

            // ---- сколько человек на каждой версии ----
            if (report.Groups.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("--- СКОЛЬКО ЧЕЛОВЕК НА КАЖДОЙ ВЕРСИИ ---");
                foreach (PluginVersionGroup group in report.Groups)
                {
                    sb.AppendLine(Pad(group.DateText, 22) + " — " + group.Count + " чел.: " + group.UsersText);
                }
            }

            // ---- подробная таблица ----
            sb.AppendLine();
            const int wUser = 24, wPc = 24, wDate = 22, wLag = 16;
            sb.AppendLine(Pad("Пользователь", wUser) + " | " + Pad("ПК", wPc) + " | " +
                          Pad("Плагин от", wDate) + " | " + Pad("Отставание", wLag) + " | " +
                          "Последняя активность");
            sb.AppendLine(new string('-', wUser + wPc + wDate + wLag + 3 * 3 + 20));

            foreach (PluginVersionRow row in report.Rows)
            {
                string plugin = row.HasPluginDate ? FormatPluginDate(row.PluginDate) : "неизвестна";
                string activity = row.LastActivity == DateTime.MinValue
                    ? "—"
                    : row.LastActivity.ToString("dd.MM.yyyy HH:mm", Ru);

                sb.AppendLine(Pad(row.UserName, wUser) + " | " + Pad(row.Machine, wPc) + " | " +
                              Pad(plugin, wDate) + " | " + Pad(LagText(report, row), wLag) + " | " + activity);
            }

            var outdated = report.Rows
                .Where(r => r.HasPluginDate && !IsActual(report, r))
                .ToList();

            if (outdated.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("--- ОТСТАЮТ ОТ САМОЙ СВЕЖЕЙ ВЕРСИИ ---");
                foreach (PluginVersionRow row in outdated)
                {
                    sb.AppendLine(row.UserName + (string.IsNullOrEmpty(row.Machine) ? "" : " (ПК " + row.Machine + ")") +
                                  ": " + FormatPluginDate(row.PluginDate) + " — " + StatusText(report, row));
                }
            }

            // ---- сомнительные данные: давно не писали, версия могла смениться ----
            var stale = report.Rows
                .Where(r => r.DaysSinceActivity > StaleActivityDays)
                .OrderByDescending(r => r.DaysSinceActivity)
                .ToList();

            if (stale.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("--- ДАВНО НЕ ПИСАЛИ В СТАТИСТИКУ (версия могла измениться) ---");
                foreach (PluginVersionRow row in stale)
                {
                    string activity = row.LastActivity == DateTime.MinValue
                        ? "активности нет"
                        : row.LastActivity.ToString("dd.MM.yyyy", Ru) + " (" + row.DaysSinceActivity + " дн. назад)";
                    sb.AppendLine(row.UserName + (string.IsNullOrEmpty(row.Machine) ? "" : " (ПК " + row.Machine + ")") +
                                  ": " + activity + "; плагин " +
                                  (row.HasPluginDate ? FormatPluginDate(row.PluginDate) : "неизвестен"));
                }
            }

            return sb.ToString();
        }

        /// <summary>После скольких дней без активности версия в файле считается «возможно устаревшей».</summary>
        public const int StaleActivityDays = 14;

        private static string CurrentVersionText()
        {
            try { return SettingsWindow.GetDatePluginText; }
            catch { return "неизвестна"; }
        }

        private static string Pad(string text, int width)
        {
            if (string.IsNullOrEmpty(text)) text = "";
            if (text.Length > width) return text.Substring(0, Math.Max(0, width - 1)) + "…";
            return text.PadRight(width);
        }
    }
}
