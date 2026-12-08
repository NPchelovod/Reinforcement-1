using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevitApprovalAudit
{
    internal sealed class ApprovalAudit : IDisposable
    {
        /// <summary>
        /// Текущий экземпляр мониторинга — чтобы команда «Выгрузить статистику»
        /// могла обратиться к нему из IExternalCommand.
        /// </summary>
        internal static ApprovalAudit Current { get; private set; }

        private readonly UIControlledApplication ui;
        private readonly AuditLog log;
        private readonly string startupDetail;
        private readonly Dictionary<int, ModelSession> models = new Dictionary<int, ModelSession>();
        private readonly Dictionary<int, int> closing = new Dictionary<int, int>();
        private DateTimeOffset nextIdleRead;
        private int nextModel;
        private bool startWritten;

        private sealed class ModelSession
        {
            public string Id;
            public Dictionary<long, CubeState> Cubes;
            public FutureBimStatus FutureBim;
            public bool Synchronizing;
            public bool Reloading;
            public readonly ReplacementFinder Replacements = new ReplacementFinder();

            public string Origin { get { return Reloading ? "RELOAD_LATEST" : Synchronizing ? "SYNCHRONIZE" : "LOCAL"; } }
        }

        public ApprovalAudit(UIControlledApplication ui)
        {
            this.ui = ui;
            string sharedFolder = null;
            string configError = null;
            try { sharedFolder = ReadSharedFolder(); }
            catch (IOException ex) { configError = ex.Message; }
            catch (UnauthorizedAccessException ex) { configError = ex.Message; }
            catch (ArgumentException ex) { configError = ex.Message; }
            catch (NotSupportedException ex) { configError = ex.Message; }
            startupDetail = configError == null
                ? (string.IsNullOrEmpty(sharedFolder) ? "local only" : "shared_folder=" + sharedFolder)
                : "local only; configuration: " + configError;
            log = new AuditLog(sharedFolder);
            Current = this;
            try
            {
                var application = ui.ControlledApplication;
                application.DocumentOpened += OnOpened;
                application.DocumentClosing += OnClosing;
                application.DocumentClosed += OnClosed;
                application.DocumentChanged += OnChanged;
                application.DocumentSynchronizingWithCentral += OnSynchronizing;
                application.DocumentSynchronizedWithCentral += OnSynchronized;
                application.DocumentReloadingLatest += OnReloading;
                application.DocumentReloadedLatest += OnReloaded;
                ui.Idling += OnIdling;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>
        /// Папка публикации по умолчанию. Используется, если рядом с DLL нет
        /// ApprovalAuditFolder.txt (или он пустой). Локальная копия пишется всегда.
        /// Кириллица задана \u-escape, чтобы путь не зависел от кодировки .cs-файла.
        /// Y:\Revit\_ЕС BIM_Плагин\0_Разработчику\_statistics\_cubics
        /// </summary>
        private const string DefaultSharedFolder =
            "Y:\\Revit\\_\u0415\u0421 BIM_\u041f\u043b\u0430\u0433\u0438\u043d\\0_\u0420\u0430\u0437\u0440\u0430\u0431\u043e\u0442\u0447\u0438\u043a\u0443\\_statistics\\_cubics";

        private static string ReadSharedFolder()
        {
            var assembly = typeof(ApprovalAudit).Assembly;
            string dllFolder = Path.GetDirectoryName(assembly.Location);
            string configFile = Path.Combine(dllFolder, "ApprovalAuditFolder.txt");

            // Явный файл рядом с DLL имеет приоритет; если его нет или он пустой —
            // публикуем в папку по умолчанию (без встроенного ресурса).
            if (File.Exists(configFile))
            {
                string configured = Environment.ExpandEnvironmentVariables(File.ReadAllText(configFile).Trim());
                if (configured.Length == 0) return DefaultSharedFolder;

                if (!Path.IsPathRooted(configured) || (configured.Length < 3 || (!configured.StartsWith("\\\\", StringComparison.Ordinal) &&
                    (configured[1] != ':' || (configured[2] != '\\' && configured[2] != '/')))))
                    throw new ArgumentException("ApprovalAuditFolder.txt must contain an absolute folder path.");

                return Path.GetFullPath(configured);
            }

            return DefaultSharedFolder;
        }

        public void Dispose()
        {
            if (ReferenceEquals(Current, this)) Current = null;

            var application = ui.ControlledApplication;
            application.DocumentOpened -= OnOpened;
            application.DocumentClosing -= OnClosing;
            application.DocumentClosed -= OnClosed;
            application.DocumentChanged -= OnChanged;
            application.DocumentSynchronizingWithCentral -= OnSynchronizing;
            application.DocumentSynchronizedWithCentral -= OnSynchronized;
            application.DocumentReloadingLatest -= OnReloading;
            application.DocumentReloadedLatest -= OnReloaded;
            ui.Idling -= OnIdling;
            log.Dispose();
        }

        /// <summary>
        /// Выгрузка статистики по команде: перечитывает кубики, пишет срез
        /// (EXPORT + SNAPSHOT по каждому кубику), сбрасывает локальный TSV на диск
        /// и сразу публикует его в общую папку — не дожидаясь таймера/выхода из Revit.
        /// </summary>
        public string ExportSnapshot(UIApplication app, Document document)
        {
            if (app != null) WriteStart(app.Application.Username);
            var documents = new List<Document>();
            if (document != null)
            {
                documents.Add(document);
            }
            else if (app != null)
            {
                foreach (Document doc in app.Application.Documents)
                    documents.Add(doc);
            }

            int cubesWritten = 0;

            foreach (Document doc in documents)
            {
                if (doc == null || !doc.IsValidObject || doc.IsFamilyDocument) continue;

                ModelSession state = GetModel(doc);
                if (state == null) continue;

                // Перечитываем модель: снимок должен быть актуальным на момент команды.
                Dictionary<long, CubeState> cubes = CubeReader.ReadModel(doc);
                state.Cubes = cubes;

                FutureBimStatus monitor = FutureBimStatus.Read(doc);
                AuditContext context = Context(doc, state, "MANUAL_EXPORT", "ExportSnapshot", null, monitor);
                log.Write(context, "EXPORT", detail: "cubes=" + cubes.Count);

                foreach (CubeState cube in cubes.Values)
                {
                    log.Write(context, "SNAPSHOT", null, cube);
                    cubesWritten++;
                }

                state.FutureBim = monitor;
            }

            log.Flush();
            log.PublishNow();

            var text = new System.Text.StringBuilder();
            text.AppendLine("Выгружено кубиков: " + cubesWritten.ToString(CultureInfo.InvariantCulture));
            text.AppendLine("Локальный файл: " + log.LocalFile);
            if (!string.IsNullOrEmpty(log.SharedFile))
                text.AppendLine("Общая папка: " + log.SharedFile);

            return text.ToString();
        }

        private void OnOpened(object sender, DocumentOpenedEventArgs args)
        {
            Safely("DocumentOpened", () => { if (args.Status == RevitAPIEventStatus.Succeeded) GetModel(args.Document); });
        }

        private void OnClosing(object sender, DocumentClosingEventArgs args)
        {
            Safely("DocumentClosing", () => closing[args.DocumentId] = args.Document.GetHashCode());
        }

        private void OnClosed(object sender, DocumentClosedEventArgs args)
        {
            Safely("DocumentClosed", () =>
            {
                int key;
                if (!closing.TryGetValue(args.DocumentId, out key)) return;
                closing.Remove(args.DocumentId);
                if (args.Status == RevitAPIEventStatus.Succeeded) models.Remove(key);
            });
        }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < nextIdleRead) return;
            nextIdleRead = now.AddSeconds(5);
            var app = sender as UIApplication;
            if (app == null) return;

            Safely("Idling", () =>
            {
                WriteStart(app.Application.Username);
                foreach (Document document in app.Application.Documents)
                {
                    Safely("Idle document", () =>
                    {
                        var state = GetModel(document);
                        if (state == null || state.Cubes.Count == 0) return;
                        var monitor = FutureBimStatus.Read(document);
                        if (monitor.SameAs(state.FutureBim)) return;
                        var context = Context(document, state, state.Origin, "Idling", null, monitor);
                        log.Write(context, "FUTUREBIM_STATE");
                        state.FutureBim = monitor;
                    });
                }
            });
        }

        private void OnChanged(object sender, DocumentChangedEventArgs args)
        {
            Safely("DocumentChanged", () =>
            {
                var document = args.GetDocument();
                var state = GetModel(document);
                if (state == null) return;

                var added = args.GetAddedElementIds();
                var deleted = new HashSet<long>(args.GetDeletedElementIds().Select(x => x.Value));
                var modified = args.GetModifiedElementIds();
                var affected = new HashSet<long>(added.Concat(modified).Select(x => x.Value));
                affected.UnionWith(deleted);
                if (affected.Count == 0) return;

                // A type reload or change can affect an instance whose own ID was absent from the event.
                var related = new HashSet<long>(affected);
                foreach (var cube in state.Cubes.Values)
                {
                    if (affected.Contains(cube.TypeId) || affected.Contains(cube.FamilyId)) related.Add(cube.Id);
                }

                var changes = new List<CubeChange>();
                foreach (long id in related)
                {
                    CubeState before;
                    state.Cubes.TryGetValue(id, out before);
                    var element = document.GetElement(new ElementId(id));
                    var after = CubeReader.Read(element as FamilyInstance);
                    CubeChange.Compare(changes, before, after, element == null || deleted.Contains(id));
                    if (after != null) state.Cubes[id] = after;
                    else if (before != null) state.Cubes.Remove(id);
                }

                string operation = args.Operation.ToString();
                bool undoOrRedo = operation.IndexOf("Undo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    operation.IndexOf("Redo", StringComparison.OrdinalIgnoreCase) >= 0;
                if (undoOrRedo) state.Replacements.Clear();
                if (changes.Count > 0)
                {
                    var names = args.GetTransactionNames();
                    Record(document, state, state.Origin, operation, names == null ? null : string.Join(" | ", names), changes);
                }
                if (undoOrRedo) state.Replacements.Clear();
            });
        }

        private void OnSynchronizing(object sender, DocumentSynchronizingWithCentralEventArgs args)
        { Safely("Synchronizing", () => BeginShared(args.Document, false)); }

        private void OnSynchronized(object sender, DocumentSynchronizedWithCentralEventArgs args)
        { Safely("Synchronized", () => EndShared(args.Document, false, args.Status)); }

        private void OnReloading(object sender, DocumentReloadingLatestEventArgs args)
        { Safely("Reloading latest", () => BeginShared(args.Document, true)); }

        private void OnReloaded(object sender, DocumentReloadedLatestEventArgs args)
        { Safely("Reloaded latest", () => EndShared(args.Document, true, args.Status)); }

        private void BeginShared(Document document, bool reload)
        {
            var state = GetModel(document);
            if (state == null) return;
            if (state.Origin == "LOCAL") state.Replacements.Clear();
            if (reload) state.Reloading = true;
            else state.Synchronizing = true;
            if (state.Cubes.Count == 0) return;
            var monitor = FutureBimStatus.Read(document);
            log.Write(Context(document, state, SharedOrigin(reload), "Begin", null, monitor), "SHARED_BEGIN");
            state.FutureBim = monitor;
        }

        private void EndShared(Document document, bool reload, RevitAPIEventStatus status)
        {
            var state = GetModel(document);
            if (state == null) return;
            try
            {
                var after = CubeReader.ReadModel(document);
                var changes = new List<CubeChange>();
                foreach (long id in state.Cubes.Keys.Concat(after.Keys).Distinct())
                {
                    CubeState previous;
                    CubeState current;
                    state.Cubes.TryGetValue(id, out previous);
                    after.TryGetValue(id, out current);
                    CubeChange.Compare(changes, previous, current, previous != null && current == null && document.GetElement(new ElementId(id)) == null);
                }
                bool relevant = state.Cubes.Count > 0 || after.Count > 0;
                state.Cubes = after;
                if (!relevant) return;
                string origin = SharedOrigin(reload);
                if (changes.Count > 0) Record(document, state, origin, "End/" + status, null, changes);
                var monitor = FutureBimStatus.Read(document);
                log.Write(Context(document, state, origin, "End/" + status, null, monitor), "SHARED_END");
                state.FutureBim = monitor;
            }
            finally
            {
                if (reload) state.Reloading = false;
                else state.Synchronizing = false;
                if (state.Origin == "LOCAL") state.Replacements.Clear();
            }
        }

        private static string SharedOrigin(bool reload) { return reload ? "RELOAD_LATEST" : "SYNCHRONIZE"; }

        private ModelSession GetModel(Document document)
        {
            if (document == null || !document.IsValidObject || document.IsFamilyDocument || document.IsLinked) return null;
            int key = document.GetHashCode();
            ModelSession state;
            if (models.TryGetValue(key, out state)) return state;

            state = new ModelSession
            {
                Id = (++nextModel).ToString(CultureInfo.InvariantCulture),
                Cubes = CubeReader.ReadModel(document),
                FutureBim = FutureBimStatus.Read(document)
            };
            models.Add(key, state);
            if (state.Cubes.Count > 0)
            {
                var context = Context(document, state, "OPEN", "Baseline", null, state.FutureBim);
                log.Write(context, "BASELINE", detail: "cubes=" + state.Cubes.Count);
            }
            return state;
        }

        private void Record(Document document, ModelSession state, string origin, string operation,
            string transactions, List<CubeChange> changes)
        {
            var monitor = FutureBimStatus.Read(document);
            var context = Context(document, state, origin, operation, transactions, monitor);
            context.Command = JournalReader.ReadRecent(context.JournalPath, context.Time);
            if (origin == "LOCAL" && context.Command != null)
            {
                // Some Revit 2024 worksharing providers report the transaction without the phase events.
                string hint = context.Command.Text;
                if (hint.IndexOf("ID_FILE_SAVE_TO_MASTER", StringComparison.OrdinalIgnoreCase) >= 0)
                    context.Origin = "SYNCHRONIZE_HINT";
                else if (hint.IndexOf("RELOAD_LATEST", StringComparison.OrdinalIgnoreCase) >= 0)
                    context.Origin = "RELOAD_LATEST_HINT";
            }
            var replacements = state.Replacements.Observe(changes, context.Time, context.Batch);
            CaptureJournal(document, context);
            foreach (var change in changes.Concat(replacements))
                log.Write(context, change.Kind, change.Before, change.After, change.Detail);
            state.FutureBim = monitor;
            log.Flush();
        }

        /// <summary>
        /// Пишет в журнал Revit маркер и сразу сохраняет контекст в JSON:
        /// строка changes будет ссылаться на журнал по batch.
        /// </summary>
        private void CaptureJournal(Document document, AuditContext context)
        {
            List<string> lines = null;
            long position = JournalReader.GetPosition(context.JournalPath);

            if (position >= 0)
            {
                string marker = "ApprovalAudit batch=" + context.Batch;
                try
                {
                    document.Application.WriteJournalComment(marker, true);

                    JournalWindow window = JournalReader.ReadWindow(context.JournalPath, position, marker);
                    lines = window == null
                        ? JournalReader.ReadTailLines(context.JournalPath, 40)
                        : JournalReader.Compact(window.Lines);
                }
                catch (Exception)
                {
                    // Журнал может быть недоступен — изменение всё равно попадёт в JSON.
                }
            }

            log.AddJournal(context.Batch, lines ?? new List<string>());
        }

        private AuditContext Context(Document document, ModelSession state, string origin, string operation,
            string transactions, FutureBimStatus monitor)
        {
            string central = null;
            if (document.IsWorkshared)
            {
                try
                {
                    var path = document.GetWorksharingCentralModelPath();
                    if (path != null) central = ModelPathUtils.ConvertModelPathToUserVisiblePath(path);
                }
                catch (Exception) { }
            }
            var app = document.Application;
            string user = app.Username;
            WriteStart(user);
            return new AuditContext
            {
                Batch = log.NextBatch(user),
                ModelSession = state.Id,
                Model = string.IsNullOrEmpty(document.PathName) ? document.Title : document.PathName,
                CentralModel = central,
                RevitUser = user,
                Origin = origin,
                Operation = operation,
                Transactions = transactions,
                JournalPath = app.RecordingJournalFilename,
                FutureBimPrevious = state.FutureBim.State,
                FutureBim = monitor.State,
                FutureBimUpdater = monitor.Updater
            };
        }

        private void WriteStart(string user)
        {
            if (startWritten) return;
            log.Write(new AuditContext { Batch = log.NextBatch(user), RevitUser = user }, "START", detail: startupDetail);
            startWritten = true;
        }

        private void Safely(string operation, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                try { log.Write(new AuditContext { Batch = log.NextBatch(), Operation = operation }, "ERROR", detail: ex.Message); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
