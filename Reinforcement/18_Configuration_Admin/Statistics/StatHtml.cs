using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Reinforcement
{
    public partial class StatLoad
    {
        private DataTable BuildUserTable()
        {
            var table = new DataTable();
            table.Columns.Add("Пользователь");
            table.Columns.Add("Дней", typeof(int));
            table.Columns.Add("Моделей", typeof(int));
            table.Columns.Add("Операций", typeof(long));
            table.Columns.Add("Активность ч", typeof(double));
            table.Columns.Add("Создано", typeof(long));
            table.Columns.Add("Изменено", typeof(long));
            table.Columns.Add("Удалено", typeof(long));
            table.Columns.Add("Сохранений", typeof(long));
            table.Columns.Add("Синхронизаций", typeof(long));
            table.Columns.Add("Последний день", typeof(DateTime));

            foreach (var user in Users)
            {
                var days = user.SelectMany(pc => pc.DictDateDocStats).ToList();
                var models = days.SelectMany(day => day.Value).ToList();
                var docs = models.Select(item => item.Value).ToList();
                table.Rows.Add(user.Key, days.Select(day => day.Key).Distinct().Count(),
                    models.Select(item => item.Key).Distinct().Count(), docs.Sum(d => (long)d.TotalOps),
                    Math.Round(docs.Sum(d => d.TotalWorkSeconds) / 3600, 2),
                    docs.Sum(d => d.ElementAdded), docs.Sum(d => d.ElementModified),
                    docs.Sum(d => d.ElementDeleted), docs.Sum(d => (long)d.SaveCount),
                    docs.Sum(d => (long)d.SyncCount), days.Max(day => day.Key));
            }
            table.DefaultView.Sort = "Операций DESC, Пользователь ASC";
            return table.DefaultView.ToTable();
        }
    }

    public static class StatHtml
    {
        public static void Save(StatLoad load, string path)
        {
            if (load == null || !load.HasData) throw new InvalidOperationException("Нет данных для отчёта.");
            string template;
            using (var stream = typeof(StatHtml).Assembly.GetManifestResourceStream("Reinforcement.StatReport.html"))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                template = reader.ReadToEnd();

            // Идентификатор различает одноимённые модели. Полные пути, компьютеры,
            // команды и содержимое видов не нужны автономной странице.
            var models = new List<string>();
            var ids = new Dictionary<string, int>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var model in load.DictFileDataLook)
            {
                string label = model.Value.FileName;
                string unique = label;
                int index = 2;
                while (!used.Add(unique)) unique = label + " (" + index++ + ")";
                ids.Add(model.Key, models.Count);
                models.Add(unique);
            }

            var users = load.Users.OrderBy(u => u.Key).ToList();
            var rows = users.SelectMany((user, i) => user.SelectMany(pc => pc.DictDateDocStats
                .SelectMany(day => day.Value.Select(model =>
                {
                    var d = model.Value;
                    return new
                    {
                        user = i, model = ids[model.Key],
                        day = day.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ops = d.TotalOps, seconds = d.TotalWorkSeconds, saves = d.SaveCount,
                        syncs = d.SyncCount, added = d.ElementAdded, modified = d.ElementModified,
                        deleted = d.ElementDeleted
                    };
                }))));
            var payload = new
            {
                period = load.Period, server = load.ServerOnly, history = load.IncludeHistory,
                files = load.LoadedFilesCount, archives = load.ArchiveFilesCount,
                skipped = load.SkippedFilesCount, warning = load.LastLoadError != null,
                generated = DateTime.Now.ToString("dd.MM.yyyy HH:mm"),
                users = users.Select(u => u.Key), models, rows
            };
            // Стандартный кодировщик экранирует <, > и & даже внутри имени.
            // RevitAPI.Options с UnsafeRelaxedJsonEscaping здесь применять нельзя.
            string json = JsonSerializer.Serialize(payload);
            File.WriteAllText(path, template.Replace("<!--STAT_DATA-->", json), new UTF8Encoding(false));
        }
    }
}