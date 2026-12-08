using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace RevitApprovalAudit
{
    internal sealed class AuditContext
    {
        public DateTimeOffset Time = DateTimeOffset.UtcNow;
        public string Batch;
        public string ModelSession;
        public string Model;
        public string CentralModel;
        public string RevitUser;
        public string Origin;
        public string Operation;
        public string Transactions;
        public JournalCommand Command;
        public string JournalPath;
        public string FutureBimPrevious;
        public string FutureBim;
        public string FutureBimUpdater;
    }

    /// <summary>
    /// Хранилище сеанса в одном JSON-файле. Классы JsonSession/JsonCubeChange
    /// сериализуются Newtonsoft.Json и могут быть десериализованы обратно:
    /// <c>JsonConvert.DeserializeObject&lt;JsonSession&gt;(json)</c>.
    /// Журналы лежат в JsonSession.Journals как <c>Dictionary&lt;batch, string&gt;</c>.
    /// </summary>
    internal sealed class AuditLog : IDisposable
    {
        private readonly object sync = new object();
        private readonly string localFolder;
        private readonly string sharedFolder;
        private readonly int processId;
        private readonly Timer timer;

        private string currentUser;
        private string session;
        private int batch;
        private bool dirty;
        private bool dirtyShared;
        private bool hasCubeChanges;
        private DateTime lastSharedSave = DateTime.MinValue;
        private JsonSession data;
        private string localFile;
        private string sharedFile;

        /// <summary>Локальный путь к JSON-файлу текущего сеанса.</summary>
        public string LocalFile { get { return localFile; } }

        /// <summary>Путь к JSON-файлу в общей папке (может быть null).</summary>
        public string SharedFile { get { return sharedFile; } }

        /// <summary>Корень общей папки (может быть null).</summary>
        public string SharedFolder { get { return sharedFolder; } }

        /// <summary>Имя сеанса (оно же имя JSON-файла без расширения).</summary>
        public string SessionName { get { return session; } }

        public AuditLog(string sharedFolder, string localFolder = null)
        {
            this.localFolder = localFolder ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Reinforcement", "ApprovalAudit", "Json");
            this.sharedFolder = sharedFolder;
            Directory.CreateDirectory(this.localFolder);
            using (var process = Process.GetCurrentProcess()) processId = process.Id;
            timer = new Timer(Tick, null, 1000, 1000);
        }

        /// <summary>Начать новый пакет (транзакцию). При смене пользователя — новый файл.</summary>
        public string NextBatch(string revitUser = null)
        {
            string user = string.IsNullOrWhiteSpace(revitUser)
                ? currentUser ?? Environment.UserName
                : revitUser.Trim();

            if (session == null || !string.Equals(currentUser, user, StringComparison.Ordinal))
            {
                currentUser = user;
                string prefix = new string(user.Take(48).Select(c =>
                    char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '@' ? c : '_').ToArray()).Trim('_');
                if (prefix.Length == 0) prefix = "UnknownUser";

                session = prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" +
                    Environment.MachineName + "-" + processId.ToString(CultureInfo.InvariantCulture) + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 12);
                batch = 0;

                localFile = Path.Combine(this.localFolder, session + ".json");
                sharedFile = string.IsNullOrEmpty(this.sharedFolder)
                    ? null
                    : Path.Combine(this.sharedFolder, session + ".json");

                data = new JsonSession
                {
                    Session = session,
                    User = user,
                    Computer = Environment.MachineName,
                    StartedUtc = NowIso()
                };

                lock (sync)
                {
                    hasCubeChanges = false;
                    dirty = true;
                    dirtyShared = true;
                }
            }

            return session + "-" + (++batch).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Добавить журнал (список строк) для пакета. Вызывается до записи изменений,
        /// чтобы в changes уже была ссылка на готовый журнал.
        /// </summary>
        public void AddJournal(string batchId, List<string> lines)
        {
            if (string.IsNullOrEmpty(batchId)) return;

            lock (sync)
            {
                data.Journals[batchId] = lines == null || lines.Count == 0
                    ? string.Empty
                    : string.Join("\n", lines);
                dirty = true;
                dirtyShared = true;
            }
        }

        /// <summary>Добавить событие/изменение кубика в JSON.</summary>
        public void Write(AuditContext context, string kind, CubeState before = null, CubeState after = null, string detail = null)
        {
            if (session == null) NextBatch(context == null ? null : context.RevitUser);
            if (context == null) return;

            var change = new JsonCubeChange
            {
                Batch = context.Batch,
                Journal = context.Batch,
                Utc = Iso(context.Time),
                Event = kind,
                Operation = context.Operation,
                Transactions = context.Transactions,
                Origin = context.Origin,
                User = context.RevitUser,
                Model = context.Model,
                CentralModel = context.CentralModel,
                JournalCommand = context.Command == null ? null : context.Command.Text,
                CubeId = after != null ? after.Id : (before != null ? before.Id : (long?)null),
                UniqueId = after != null ? after.UniqueId : (before != null ? before.UniqueId : null),
                Number = after != null ? after.Number : (before != null ? before.Number : null),
                Family = after != null ? after.Family : (before != null ? before.Family : null),
                Type = after != null ? after.Type : (before != null ? before.Type : null),
                TypeId = after != null ? after.TypeId : (before != null ? before.TypeId : (long?)null),
                FlagsBefore = before == null ? null : before.Flags,
                FlagsAfter = after == null ? null : after.Flags,
                PositionBeforeMm = before == null || before.Position == null ? null : before.Position.ToString(),
                PositionAfterMm = after == null || after.Position == null ? null : after.Position.ToString(),
                Detail = detail
            };

            lock (sync)
            {
                data.Changes.Add(change);
                data.UpdatedUtc = NowIso();
                if (!string.IsNullOrEmpty(context.Model)) data.Model = context.Model;
                if (!string.IsNullOrEmpty(context.CentralModel)) data.CentralModel = context.CentralModel;

                if (!data.Journals.ContainsKey(context.Batch))
                    data.Journals[context.Batch] = string.Empty;

                // Файл создаём только когда реально изменился кубик
                // (before/after заполнены), а не на START/BASELINE/открытии Revit.
                if (before != null || after != null) hasCubeChanges = true;

                dirty = true;
                dirtyShared = true;
            }
        }

        /// <summary>Сбросить локальный JSON на диск сейчас (таймер и так сохранит).</summary>
        public void Flush()
        {
            SaveLocal();
        }

        /// <summary>Немедленно сохранить и локально, и в общую папку (команда выгрузки).</summary>
        public void PublishNow()
        {
            SaveLocal();
            SaveShared(force: true);
        }

        private void Tick(object state)
        {
            SaveLocal();
            SaveShared(force: false);
        }

        private void SaveLocal()
        {
            string json;
            string path;
            lock (sync)
            {
                if (!hasCubeChanges || !dirty || localFile == null || data == null) return;
                json = JsonConvert.SerializeObject(data, Formatting.Indented);
                path = localFile;
                dirty = false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch (IOException) { lock (sync) dirty = true; }
            catch (UnauthorizedAccessException) { lock (sync) dirty = true; }
        }

        private void SaveShared(bool force)
        {
            string json;
            string path;
            lock (sync)
            {
                if (!hasCubeChanges || !dirtyShared || sharedFile == null || data == null) return;
                if (!force && DateTime.UtcNow - lastSharedSave < TimeSpan.FromSeconds(5)) return;
                json = JsonConvert.SerializeObject(data, Formatting.Indented);
                path = sharedFile;
                dirtyShared = false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, json, new UTF8Encoding(false));
                lock (sync) lastSharedSave = DateTime.UtcNow;
            }
            catch (IOException) { lock (sync) dirtyShared = true; }
            catch (UnauthorizedAccessException) { lock (sync) dirtyShared = true; }
            catch (NotSupportedException) { lock (sync) dirtyShared = true; }
        }

        private static string NowIso()
        {
            return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        }

        private static string Iso(DateTimeOffset time)
        {
            return time.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            timer.Dispose();
            SaveLocal();
            SaveShared(force: true);

            lock (sync)
            {
                dirty = false;
                dirtyShared = false;
            }
        }
    }

    /// <summary>Корневой объект JSON-файла сеанса. Можно десериализовать целиком.</summary>
    public sealed class JsonSession
    {
        [JsonProperty("schema")] public int Schema = 1;
        [JsonProperty("session")] public string Session;
        [JsonProperty("user")] public string User;
        [JsonProperty("computer")] public string Computer;
        [JsonProperty("model")] public string Model;
        [JsonProperty("centralModel")] public string CentralModel;
        [JsonProperty("startedUtc")] public string StartedUtc;
        [JsonProperty("updatedUtc")] public string UpdatedUtc;

        [JsonProperty("changes")] public List<JsonCubeChange> Changes = new List<JsonCubeChange>();

        // Важно: журналы идут последними в файле.
        // Ключ — batch (он же journal в changes), значение — текст журнала строкой.
        [JsonProperty("journals")] public Dictionary<string, string> Journals =
            new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>Одно изменение кубика (или событие). Поле Journal — ключ в JsonSession.Journals.</summary>
    public sealed class JsonCubeChange
    {
        [JsonProperty("batch")] public string Batch;
        [JsonProperty("journal")] public string Journal;
        [JsonProperty("utc")] public string Utc;
        [JsonProperty("event")] public string Event;
        [JsonProperty("operation")] public string Operation;
        [JsonProperty("transactions")] public string Transactions;
        [JsonProperty("origin")] public string Origin;
        [JsonProperty("user")] public string User;
        [JsonProperty("model")] public string Model;
        [JsonProperty("centralModel")] public string CentralModel;
        [JsonProperty("journalCommand")] public string JournalCommand;
        [JsonProperty("cubeId")] public long? CubeId;
        [JsonProperty("uniqueId")] public string UniqueId;
        [JsonProperty("number")] public string Number;
        [JsonProperty("family")] public string Family;
        [JsonProperty("type")] public string Type;
        [JsonProperty("typeId")] public long? TypeId;
        [JsonProperty("flagsBefore")] public string FlagsBefore;
        [JsonProperty("flagsAfter")] public string FlagsAfter;
        [JsonProperty("positionBeforeMm")] public string PositionBeforeMm;
        [JsonProperty("positionAfterMm")] public string PositionAfterMm;
        [JsonProperty("detail")] public string Detail;
    }
}
