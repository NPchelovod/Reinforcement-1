using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using System.Text.Json;
using Autodesk.Revit.DB;
using System.Data;
namespace Reinforcement
{
    public partial class StatLoad
    {
        // Что именно строить
        public ReportKind Kind { get; set; } = ReportKind.UsersPerFilePerDay;
        public DataTable GetDataTable()
        {
            switch (Kind)
            {
                case ReportKind.UsersPerFilePerDay:
                    return BuildUsersPerFilePerDay();
                case ReportKind.ClicksPerFilePerDay:
                    return BuildClicksPerFilePerDay();
                case ReportKind.UsersPerDay:
                    return BuildUsersPerDay();
                case ReportKind.FilesPerUser:
                    return BuildFilesPerUser();
                case ReportKind.UsersPluginVersion:
                    return BuildUsersPluginVersion();
                default:
                    return new DataTable();
            }

        }

        /// <summary>
        /// «Пользователь — дата плагина»: главная таблица проверки версий.
        /// Строится из тех же файлов статистики, что и остальные отчёты,
        /// поэтому сортировка/фильтр/выгрузка в окне работают одинаково.
        /// </summary>
        private DataTable BuildUsersPluginVersion()
        {
            var report = PluginVersions.BuildReport(LookUsersList);
            LastPluginReport = report;
            return PluginVersions.ToTable(report);
        }

        /// <summary>Отчёт о версиях, построенный последним (для сводки в окне).</summary>
        public PluginVersionsReport LastPluginReport { get; private set; }

        // ==== Методы построения таблиц ====

        private DataTable BuildUsersPerFilePerDay()
        {
            var table = new DataTable();
            table.Columns.Add("Дата", typeof(DateTime));

            var files = FilterFiles().ToList();
            var columns = AddFileColumns(table, files);
            table.Columns.Add("Итого", typeof(int));

            //var allDates = files
            //    .SelectMany(f => f.Value.DatesProjectCountUsers.Keys)
            //    .Distinct()
            //    .OrderBy(d => d);

            var allDates = files
        .SelectMany(f => f.Value.DatesProjectCountUsers.Keys)
        .Select(d => d.Date)          // ← на всякий случай
        .Distinct()
        .OrderBy(d => d);

            foreach (var date in allDates)
            {
                var row = table.NewRow();
                row["Дата"] = date;

                int total = 0;
                foreach (var kv in columns)
                {
                    kv.Value.DatesProjectCountUsers.TryGetValue(date, out int count);
                    row[kv.Key] = count;
                    total += count;
                }
                row["Итого"] = total;
                table.Rows.Add(row);
            }

            return table;
        }

        private DataTable BuildClicksPerFilePerDay()
        {
            var table = new DataTable();
            table.Columns.Add("Дата", typeof(DateTime));

            var files = FilterFiles().ToList();
            var columns = AddFileColumns(table, files);
            table.Columns.Add("Итого", typeof(int));

            //var allDates = files
            //    .SelectMany(f => f.Value.DatesProjectCountClick.Keys)
            //    .Distinct()
            //    .OrderBy(d => d);
            var allDates = files
            .SelectMany(f => f.Value.DatesProjectCountUsers.Keys)
            .Select(d => d.Date)          // ← на всякий случай
            .Distinct()
            .OrderBy(d => d);
            foreach (var date in allDates)
            {
                var row = table.NewRow();
                row["Дата"] = date;

                int total = 0;
                foreach (var kv in columns)
                {
                    kv.Value.DatesProjectCountClick.TryGetValue(date, out int count);
                    row[kv.Key] = count;
                    total += count;
                }
                row["Итого"] = total;
                table.Rows.Add(row);
            }

            return table;
        }

        private DataTable BuildUsersPerDay()
        {
            var table = new DataTable();
            table.Columns.Add("Дата", typeof(DateTime));

            var files = FilterFiles().ToList();

            var allUsers = files
                .SelectMany(f => f.Value.UserNames)
                .Distinct()
                .OrderBy(u => u)
                .ToList();

            foreach (var user in allUsers)
                table.Columns.Add(user, typeof(int));

            var allDates = files
                .SelectMany(f => f.Value.DatesUsers.Keys)
                .Distinct()
                .OrderBy(d => d);

            foreach (var date in allDates)
            {
                var row = table.NewRow();
                row["Дата"] = date;

                foreach (var user in allUsers)
                {
                    bool worked = files.Any(f =>
                        f.Value.DatesUsers.TryGetValue(date, out var set) &&
                        set.Contains(user));
                    row[user] = worked ? 1 : 0;
                }
                table.Rows.Add(row);
            }

            return table;
        }

        private DataTable BuildFilesPerUser()
        {
            var table = new DataTable();
            table.Columns.Add("Пользователь", typeof(string));

            var files = FilterFiles().ToList();
            var columns = AddFileColumns(table, files);
            table.Columns.Add("Итого", typeof(int));

            var allUsers = files
                .SelectMany(f => f.Value.UserNames)
                .Distinct()
                .OrderBy(u => u)
                .ToList();

            foreach (var user in allUsers)
            {
                var row = table.NewRow();
                row["Пользователь"] = user;

                int total = 0;
                foreach (var kv in columns)
                {
                    int sum = 0;
                    foreach (var dkv in kv.Value.DatesProjectCountClick)
                    {
                        if (kv.Value.DatesUsers.TryGetValue(dkv.Key, out var set) &&
                            set.Contains(user))
                        {
                            sum += dkv.Value / Math.Max(1, set.Count);
                        }
                    }
                    row[kv.Key] = sum;
                    total += sum;
                }
                row["Итого"] = total;
                table.Rows.Add(row);
            }

            return table;
        }

        // ==== Вспомогательное ====

        /// <summary>
        /// Сколько файлов (документов) выводить столбцами. 564 документа — это 564 столбца,
        /// DataGrid такое не переваривает. По умолчанию показываем самые «тяжёлые» файлы.
        /// </summary>
        public int MaxFileColumns { get; set; } = 40;

        /// <summary>Сколько документов было всего и сколько попало в таблицу.</summary>
        public int LastTotalFiles { get; private set; }
        public int LastShownFiles { get; private set; }

        private IEnumerable<KeyValuePair<string, FileDataLook>> FilterFiles()
        {
            foreach (var kv in DictFileDataLook)
            {
                if (ServerOnly && !kv.Key.StartsWith(PrefixServer))
                    continue;
                yield return kv;
            }
        }

        /// <summary>Оставляет самые «нагруженные» файлы: по сумме кликов.</summary>
        private List<KeyValuePair<string, FileDataLook>> TopFiles(
            List<KeyValuePair<string, FileDataLook>> files)
        {
            LastTotalFiles = files.Count;
            var ordered = files
                .OrderByDescending(kv => kv.Value.DatesProjectCountClick.Values.Sum())
                .ThenBy(kv => kv.Value.FileName)
                .ToList();

            int limit = MaxFileColumns <= 0 ? ordered.Count : MaxFileColumns;
            var top = ordered.Take(limit).ToList();
            LastShownFiles = top.Count;
            return top;
        }

        /// <summary>Имя столбца: без символов, ломающих привязку DataGrid.</summary>
        private static string SafeColumnName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Файл";
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c == '[' || c == ']') sb.Append('(');
                else if (char.IsControl(c)) sb.Append(' ');
                else sb.Append(c);
            }
            string result = sb.ToString().Trim();
            return result.Length == 0 ? "Файл" : result;
        }

        private Dictionary<string, FileDataLook> AddFileColumns(
            DataTable table,
            List<KeyValuePair<string, FileDataLook>> files)
        {
            var map = new Dictionary<string, FileDataLook>();
            int idx = 0;

            foreach (var kv in TopFiles(files))
            {
                // FileDataLook.FileName уже безопасно посчитан (без Path.GetFileName)
                string shortName = kv.Value.FileName;
                if (string.IsNullOrEmpty(shortName))
                    shortName = "Файл" + idx;
                idx++;

                string baseName = SafeColumnName(shortName);
                string columnName = baseName;
                int suffix = 2;
                while (table.Columns.Contains(columnName))
                    columnName = baseName + " (" + (suffix++) + ")";

                table.Columns.Add(columnName, typeof(int));
                map[columnName] = kv.Value;
            }

            return map;
        }
    }
}
