using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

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
        public string JournalContextFile;
        public string FutureBimPrevious;
        public string FutureBim;
        public string FutureBimUpdater;
    }

    internal sealed class AuditLog : IDisposable
    {
        private readonly string folder;
        private readonly int processId;
        private StreamWriter writer;
        private readonly LogPublisher publisher;
        private string currentUser;
        private string session;
        private int batch;

        /// <summary>Путь к локальному TSV-файлу этого сеанса.</summary>
        public string LocalFile { get; private set; }

        /// <summary>Общая папка для публикации (может быть null).</summary>
        public string SharedFolder { get; private set; }

        public AuditLog(string sharedFolder, string localFolder = null)
        {
            folder = localFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Reinforcement", "ApprovalAudit", "Logs");
            Directory.CreateDirectory(folder);
            using (var process = Process.GetCurrentProcess()) processId = process.Id;
            SharedFolder = sharedFolder;
            if (!string.IsNullOrWhiteSpace(sharedFolder) &&
                !string.Equals(Path.GetFullPath(sharedFolder).TrimEnd('\\', '/'), folder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                publisher = new LogPublisher(folder, sharedFolder);
        }

        public string ContextPath(string batch) { return Path.Combine(folder, batch + ".journal.txt"); }

        private StreamWriter GetWriter()
        {
            if (writer != null) return writer;
            var stream = new FileStream(LocalFile, FileMode.CreateNew, FileAccess.Write,
                FileShare.Read | FileShare.Delete);
            writer = new StreamWriter(stream, new UTF8Encoding(true)) { AutoFlush = true };
            writer.WriteLine(string.Join("\t", new[] {
                "utc", "batch", "event", "computer", "model_session", "model", "central_model", "revit_user", "origin",
                "operation", "transactions", "journal_command_hint", "journal_command_utc", "revit_journal", "journal_context_file",
                "futurebim_last_seen", "futurebim_current", "futurebim_updater", "id_before", "id_after", "unique_id_before",
                "unique_id_after", "cube_number_before", "cube_number_after", "flags_AR_KR_IOS_before", "flags_AR_KR_IOS_after",
                "family_before", "family_after", "type_before", "type_after", "type_id_before", "type_id_after",
                "position_mm_before", "position_mm_after", "detail"
            }));
            return writer;
        }

        public string NextBatch(string revitUser = null)
        {
            string user = string.IsNullOrWhiteSpace(revitUser) ? currentUser ?? Environment.UserName : revitUser.Trim();
            if (session == null || !string.Equals(currentUser, user, StringComparison.Ordinal))
            {
                if (writer != null) writer.Dispose();
                writer = null;
                string prefix = new string(user.Take(48).Select(c =>
                    char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '@' ? c : '_').ToArray()).Trim('_');
                if (prefix.Length == 0) prefix = "UnknownUser";
                currentUser = user;
                session = prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture) + "-" +
                    Environment.MachineName + "-" + processId.ToString(CultureInfo.InvariantCulture) + "-" +
                    Guid.NewGuid().ToString("N").Substring(0, 12);
                LocalFile = Path.Combine(folder, session + ".tsv");
                batch = 0;
            }
            return session + "-" + (++batch).ToString(CultureInfo.InvariantCulture);
        }

        public void Write(AuditContext context, string kind, CubeState before = null, CubeState after = null, string detail = null)
        {
            string[] cells = {
                Timestamp(context.Time), context.Batch, kind, Environment.MachineName, context.ModelSession, context.Model,
                context.CentralModel, context.RevitUser, context.Origin, context.Operation, context.Transactions,
                context.Command == null ? null : context.Command.Text,
                context.Command == null ? null : Timestamp(context.Command.Time), context.JournalPath, context.JournalContextFile, context.FutureBimPrevious,
                context.FutureBim, context.FutureBimUpdater, Id(before), Id(after), before == null ? null : before.UniqueId,
                after == null ? null : after.UniqueId, before == null ? null : before.Number, after == null ? null : after.Number,
                before == null ? null : before.Flags, after == null ? null : after.Flags, before == null ? null : before.Family,
                after == null ? null : after.Family, before == null ? null : before.Type, after == null ? null : after.Type,
                TypeId(before), TypeId(after), Position(before), Position(after), detail
            };
            GetWriter().WriteLine(string.Join("\t", cells.Select(Escape)));
        }

        /// <summary>Сбросить локальный файл на диск (AutoFlush уже включён, но для явной выгрузки).</summary>
        public void Flush()
        {
            if (writer != null) writer.Flush();
        }

        /// <summary>Немедленно скопировать локальный файл в общую папку, не дожидаясь таймера.</summary>
        public void PublishNow()
        {
            if (publisher != null) publisher.PublishNow();
        }

        private static string Timestamp(DateTimeOffset time) { return time.UtcDateTime.ToString("o", CultureInfo.InvariantCulture); }
        private static string Id(CubeState cube) { return cube == null ? null : cube.Id.ToString(CultureInfo.InvariantCulture); }
        private static string TypeId(CubeState cube) { return cube == null ? null : cube.TypeId.ToString(CultureInfo.InvariantCulture); }
        private static string Position(CubeState cube) { return cube == null || cube.Position == null ? null : cube.Position.ToString(); }

        private static string Escape(string value)
        {
            if (value == null) return string.Empty;
            return value.Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
        }

        public void Dispose()
        {
            try { if (writer != null) writer.Dispose(); }
            finally { if (publisher != null) publisher.Dispose(); }
        }
    }
}
