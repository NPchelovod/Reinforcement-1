using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Reinforcement
{
    public static class App_History
    {
        /// <summary>
        /// Описание выпуска, которое записывается при запуске новой сборки у автора.
        /// </summary>
        public const string CurrentVersion = "Кнопка поиска еще лучше - может выбирать родительский элемент| Переименование скоб и тп|Чуть улучшена статистика удаляемых обьектов";



        private const string UnknownChanges = "Отличия новой версии от вашей неизвестны";
        private const string VersionFileName = "Отличия версий.json";

        public static UpdateStructVersion NewVersion { get; private set; }
        public static UpdateStructVersion OurVersion { get; private set; }
        public static UpdateAllVersion UpdateAllVersion { get; private set; } = new UpdateAllVersion();

        public static UpdaterCheck.CheckResult ReadData()
        {
            var check = UpdaterCheck.CheckForUpdates();
            ReadData(check);
            return check;
        }

        public static string GetUpdate(UpdaterCheck.CheckResult check)
        {
            ReadData(check);
            return string.IsNullOrWhiteSpace(NewVersion?.Message) ? UnknownChanges : NewVersion.Message;
        }

        private static bool ReadData(UpdaterCheck.CheckResult check)
        {
            var history = ReadHistory(check.SourceRoot);
            UpdateAllVersion = history ?? new UpdateAllVersion();
            OurVersion = FindVersionFor(check.CurrentDateUtc);
            NewVersion = check.HasUpdate ? FindVersionFor(check.NewestSourceDateUtc) : null;
            return history != null;
        }

        private static UpdateAllVersion ReadHistory(string root)
        {
            if (string.IsNullOrEmpty(root)) return new UpdateAllVersion();

            try
            {
                string json = File.ReadAllText(Path.Combine(root, VersionFileName));
                var history = JsonSerializer.Deserialize<UpdateAllVersion>(json, RevitAPI.Options);
                return history?.UpdateStructVersion == null ? null : history;
            }
            catch (FileNotFoundException) { return new UpdateAllVersion(); }
            catch (DirectoryNotFoundException) { return new UpdateAllVersion(); }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return null;
            }
        }

        private static UpdateStructVersion FindVersionFor(DateTime dllTimeUtc)
        {
            if (dllTimeUtc == DateTime.MinValue) return null;

            // Старые записи могли храниться в местном времени, новые записываются в UTC.
            return UpdateAllVersion.UpdateStructVersion
                .Where(entry => entry != null && entry.DateTimeDll.ToUniversalTime() == dllTimeUtc)
                .OrderByDescending(entry => entry.WriteInJson)
                .FirstOrDefault();
        }

        public static void WriteOurVersion()
        {
            var check = UpdaterCheck.CheckForUpdates();
            if (!ReadData(check) || !App_Folders.UserIsAvtor || OurVersion != null ||
                check.CurrentDateUtc == DateTime.MinValue || !Directory.Exists(check.SourceRoot))
                return;

            var entries = UpdateAllVersion.UpdateStructVersion.Where(entry => entry != null).ToList();
            var current = new UpdateStructVersion
            {
                NumVersion = entries.Select(entry => entry.NumVersion).DefaultIfEmpty(0).Max() + 1,
                DateTimeDll = check.CurrentDateUtc,
                WriteInJson = DateTime.Now,
                IsAvtor = true,
                Message = CurrentVersion
            };
            entries.Add(current);
            var history = new UpdateAllVersion
            {
                UpdateStructVersion = entries.OrderByDescending(entry => entry.DateTimeDll.ToUniversalTime()).ToList()
            };

            string path = Path.Combine(check.SourceRoot, VersionFileName);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(history, RevitAPI.Options));
                try { File.Replace(tmp, path, null, true); }
                catch (FileNotFoundException) { File.Move(tmp, path); }
                UpdateAllVersion = history;
                OurVersion = current;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch (Exception ex) { AppErrors.LogError(ex); }
            }
        }
    }

    public class UpdateStructVersion
    {
        public int NumVersion { get; set; }
        public DateTime DateTimeDll { get; set; } = DateTime.MinValue;
        public DateTime WriteInJson { get; set; } = DateTime.MinValue;
        public bool IsAvtor { get; set; } = false;
        public string Message { get; set; } = null;

        public string GetMessegeVersion()
        {
            // Разбиваем по '|', убираем пустые части (если есть лишние разделители подряд)
            var parts = (Message ?? string.Empty).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                               .Select(p => p.Trim())        // убираем пробелы по краям
                               .Where(p => !string.IsNullOrEmpty(p));

            // Объединяем с переносом строки (для WPF TextBlock это сработает как \n)
            string formattedMessage = string.Join("\n", parts);

            return $"Версия V_{NumVersion} от {DateTimeDll.ToLocalTime():d MMM yyyy, HH:mm}, Обновлено: {formattedMessage}";

        }
    }

    public class UpdateAllVersion
    {
        // свойство вместо поля — работает без IncludeFields, но с твоими опциями и так ок
        public List<UpdateStructVersion> UpdateStructVersion { get; set; } = new List<UpdateStructVersion>();
    }
}