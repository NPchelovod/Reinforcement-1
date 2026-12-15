using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using static Reinforcement.SnapshotChooser;

namespace Reinforcement
{
    public class MemorySnapshot
    {
        public DateTime Date { get; set; }
        public string UserName { get; set; }
        public string NameDocument { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public HashSet<long> ElementIds { get; set; } = new HashSet<long>();

        public override string ToString()
        {
            string core = $"{Date:yyyy-MM-dd HH:mm}  |  {UserName,-20}  |  элементов: {ElementIds.Count}";
            return string.IsNullOrWhiteSpace(Label)
                ? core
                : $"[{Label}]  " + core;
        }
    }

    public class ElementMemory
    {
        //если нет директории - сохраняет во временную
        public static string PrimaryPath => Path.Combine(App_Folders.FolderMain, "RezervCopy", "MemoryViews");

        public static string FolderName = "MemoryViews";

        public long ViewId { get; set; }
        public string ViewUniqueId { get; set; }
        public string NameSheet { get; set; }
        public string NameDocument { get; set; }
        public DateTime DateLastSave { get; set; }

        public List<MemorySnapshot> Snapshots { get; set; } = new List<MemorySnapshot>();

        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true
        };

        public static string GetPath()
        {
            if (Directory.Exists(PrimaryPath))
                return PrimaryPath;

            string path = App_Folders.TargetPluginDir;
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                return null;

            path = Path.Combine(path, FolderName);
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>Старый путь: {viewId}.json — только чтение/совместимость.</summary>
        public static string LegacyFilePath(long viewId)
        {
            string dir = GetPath();
            if (string.IsNullOrEmpty(dir))
                return null;

            return Path.Combine(dir, viewId + ".json");
        }

        /// <summary>
        /// Новый путь: {имя документа}_{viewId}.json.
        /// Имя документа нужно, чтобы одинаковые ElementId из разных проектов
        /// не перекрывали друг друга.
        /// </summary>
        public static string FilePath(Document doc, long viewId)
        {
            string dir = GetPath();
            if (string.IsNullOrEmpty(dir))
                return null;

            return Path.Combine(dir, GetDocumentKey(doc) + "_" + viewId + ".json");
        }

        /// <summary>Совместимость со старым кодом: путь прежнего формата.</summary>
        public static string FilePath(long viewId) => LegacyFilePath(viewId);

        /// <summary>
        /// Ищет существующий файл памяти: сначала новый формат, затем старый
        /// {viewId}.json (только если в нём записан тот же документ).
        /// </summary>
        public static string FindExistingPath(Document doc, long viewId)
        {
            string newPath = FilePath(doc, viewId);
            if (!string.IsNullOrEmpty(newPath) && File.Exists(newPath))
                return newPath;

            string legacy = LegacyFilePath(viewId);
            if (string.IsNullOrEmpty(legacy) || !File.Exists(legacy))
                return null;

            if (!IsLegacyForDocument(doc, legacy))
                return null;

            return legacy;
        }

        /// <summary>Относится ли старый {viewId}.json к текущему документу.</summary>
        public static bool IsLegacyForDocument(Document doc, string path)
        {
            try
            {
                string currentTitle = doc?.Title ?? string.Empty;
                string currentName = GetDocumentName(doc);

                if (string.IsNullOrWhiteSpace(currentTitle) && string.IsNullOrWhiteSpace(currentName))
                    return true;

                string json = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(json)) return false;

                ElementMemory data = JsonSerializer.Deserialize<ElementMemory>(json, Options);
                if (data == null) return false;

                string name = data.NameDocument;
                if (string.IsNullOrWhiteSpace(name) && data.Snapshots != null)
                {
                    MemorySnapshot last = data.Snapshots.LastOrDefault();
                    if (last != null) name = last.NameDocument;
                }

                // Совсем старые файлы могли не хранить имя документа — их не отбрасываем.
                if (string.IsNullOrWhiteSpace(name)) return true;

                name = name.Trim();

                // Старые записи хранили doc.Title (иногда с суффиксом _Пользователь),
                // новые — чистое имя файла из пути. Принимаем оба варианта.
                return string.Equals(name, currentTitle.Trim(), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, currentName.Trim(), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Копирует старый файл в новый формат, не удаляя старый.</summary>
        public static void TryMigrateLegacy(string legacyPath, string newPath)
        {
            try
            {
                if (string.IsNullOrEmpty(legacyPath) || string.IsNullOrEmpty(newPath)) return;
                if (!File.Exists(legacyPath) || File.Exists(newPath)) return;
                File.Copy(legacyPath, newPath, overwrite: false);
            }
            catch
            {
                // миграция не критична: старый файл всё равно читается
            }
        }

        /// <summary>
        /// Имя документа для файла памяти: берём из пути (DocInfo.Name —
        /// имя файла без расширения и без суффикса «_Пользователь»), а не doc.Title.
        /// </summary>
        public static string GetDocumentName(Document doc)
        {
            string name = null;

            try
            {
                DocumentInfo info = RevitAPIDoc.GetDocumentInfo(doc);
                if (info != null)
                {
                    name = info.Name;
                    if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(info.FileName))
                        name = Path.GetFileNameWithoutExtension(info.FileName);
                }
            }
            catch
            {
            }

            if (string.IsNullOrWhiteSpace(name))
                name = doc?.Title;

            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileNameWithoutExtension(doc?.PathName ?? string.Empty);

            return name ?? string.Empty;
        }

        internal static string GetDocumentKey(Document doc)
        {
            return SanitizeFileName(GetDocumentName(doc));
        }

        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "document";

            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            string result = new string(chars).Trim();

            if (result.Length > 80)
                result = result.Substring(0, 80).Trim();

            return result.Length == 0 ? "document" : result;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class MemoryViewSave : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = RevitAPI.UiDocument;
            if (uidoc == null) return Result.Cancelled;

            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            if (view == null) return Result.Succeeded;

            long viewIdValue = view.Id.Value;
            if (viewIdValue <= 0) return Result.Succeeded;

            if (!MemoryViewService.Supports(view))
            {
                TaskDialog.Show("Сохранение вида", "Откройте графический вид или сохраните виды листа через «Слепки видов».");
                return Result.Cancelled;
            }
            var currentIds = MemoryViewService.CollectVisibleIds(doc, view);

            ElementMemory em = GetElementMemory(doc, viewIdValue);

            var last = em.Snapshots.LastOrDefault();
            if (last != null && last.ElementIds.SetEquals(currentIds))
            {
                TaskDialog.Show("Сохранение вида",
                    $"Состояние вида «{view.Name}» не изменилось с последнего снимка.\n" +
                    $"Снимок от {last.Date:yyyy-MM-dd HH:mm} ({last.UserName}), элементов: {last.ElementIds.Count}.\n" +
                    "Новая запись не создавалась.");
                return Result.Succeeded;
            }

            SnapshotLabelResult labelResult = SnapshotLabelDialog.Ask(
                view.Name, ElementMemory.GetDocumentName(doc), currentIds.Count);

            if (labelResult.IsCancelled)
                return Result.Cancelled;

            string label = labelResult.Label;

            try
            {
                if (!MemoryViewService.SaveSnapshot(doc, view, label, currentIds))
                {
                    TaskDialog.Show("Сохранение вида", "Последний снимок уже соответствует состоянию вида.");
                    return Result.Succeeded;
                }
                em = GetElementMemory(doc, viewIdValue);
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }

            TaskDialog dialog = new TaskDialog("Сохранение вида")
            {
                MainInstruction = "Состояние вида сохранено",
                MainContent =
                    $"Вид: {view.Name}\n" +
                    $"Документ: {ElementMemory.GetDocumentName(doc)}\n" +
                    (string.IsNullOrWhiteSpace(label) ? "" : $"Название: {label}\n") +
                    $"Элементов сохранено: {currentIds.Count}\n" +
                    $"Снимок № {em.Snapshots.Count} от {DateTime.Now:yyyy-MM-dd HH:mm}\n",
                CommonButtons = TaskDialogCommonButtons.Ok,
                ExpandedContent = em.Snapshots.Count == 1
                    ? "Это первый снимок для данного вида."
                    : $"Всего снимков для вида: {em.Snapshots.Count}.\n" +
                      $"Предыдущий: {em.Snapshots[em.Snapshots.Count - 2].Date:yyyy-MM-dd HH:mm} " +
                      $"({em.Snapshots[em.Snapshots.Count - 2].UserName})."
            };
            dialog.Show();

            return Result.Succeeded;
        }

        public static ElementMemory GetElementMemory(Document doc, long viewId)
        {
            string target = ElementMemory.FindExistingPath(doc, viewId);
            if (string.IsNullOrEmpty(target) || !File.Exists(target))
                return new ElementMemory { ViewId = viewId };

            ElementMemory data = ReadMemoryFile(target, viewId);

            // Старый {viewId}.json прочитан — копируем в новый формат,
            // чтобы в следующий раз не зависеть от совпадения имён.
            string legacy = ElementMemory.LegacyFilePath(viewId);
            if (!string.IsNullOrEmpty(legacy)
                && string.Equals(target, legacy, StringComparison.OrdinalIgnoreCase))
            {
                ElementMemory.TryMigrateLegacy(legacy, ElementMemory.FilePath(doc, viewId));
            }

            return data;
        }

        /// <summary>Старый вход без документа: читает только {viewId}.json.</summary>
        public static ElementMemory GetElementMemory(long viewId)
        {
            string target = ElementMemory.LegacyFilePath(viewId);
            if (string.IsNullOrEmpty(target) || !File.Exists(target))
                return new ElementMemory { ViewId = viewId };

            return ReadMemoryFile(target, viewId);
        }

        internal static ElementMemory ReadMemoryFile(string target, long viewId)
        {
            try
            {
                string json = File.ReadAllText(target);
                if (string.IsNullOrWhiteSpace(json))
                    return new ElementMemory { ViewId = viewId };

                var data = JsonSerializer.Deserialize<ElementMemory>(json, ElementMemory.Options);
                if (data == null) return new ElementMemory { ViewId = viewId };
                if (data.Snapshots == null) data.Snapshots = new List<MemorySnapshot>();
                data.Snapshots.RemoveAll(snapshot => snapshot == null);
                foreach (var snapshot in data.Snapshots)
                    if (snapshot.ElementIds == null) snapshot.ElementIds = new HashSet<long>();
                return data;
            }
            catch
            {
                return new ElementMemory { ViewId = viewId };
            }
        }
    }

    internal static class MemoryViewService
    {
        internal static bool Supports(View view) => view != null && !view.IsTemplate &&
            !(view is ViewSheet) && !(view is ViewSchedule) && view.AreGraphicsOverridesAllowed() &&
            FilteredElementCollector.IsViewValidForElementIteration(view.Document, view.Id);

        internal static HashSet<long> CollectVisibleIds(Document doc, View view)
        {
            bool temporary = view.IsTemporaryHideIsolateActive();
            return new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(element => !element.IsHidden(view) && (!temporary ||
                    view.IsElementVisibleInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate, element.Id)))
                .Select(element => element.Id.Value).ToHashSet();
        }

        internal static bool SaveSnapshot(Document doc, View view, string label, HashSet<long> ids = null,
            DateTime? date = null)
        {
            if (!Supports(view)) throw new InvalidOperationException("Этот вид не поддерживает сохранение видимости.");
            ids = ids ?? CollectVisibleIds(doc, view);
            long viewId = view.Id.Value;
            string path = ElementMemory.FilePath(doc, viewId);
            if (string.IsNullOrEmpty(path)) throw new IOException("Папка слепков недоступна.");

            // Два сеанса Revit могут сохранять в один сетевой архив.
            using (LockFile(path))
            {
                string previousPath = ElementMemory.FindExistingPath(doc, viewId);
                var memory = previousPath == null ? new ElementMemory { ViewId = viewId } :
                    JsonSerializer.Deserialize<ElementMemory>(File.ReadAllText(previousPath), ElementMemory.Options);
                if (memory == null || !MatchesView(memory, view))
                    throw new InvalidOperationException("Файл памяти относится к другому виду или повреждён.");

                if (memory.Snapshots == null) memory.Snapshots = new List<MemorySnapshot>();
                memory.Snapshots.RemoveAll(snapshot => snapshot == null);
                var previous = memory.Snapshots.OrderByDescending(snapshot => snapshot.Date).FirstOrDefault();
                if (previous?.ElementIds?.SetEquals(ids) == true) return false;

                memory.ViewId = viewId;
                memory.ViewUniqueId = view.UniqueId;
                memory.NameSheet = view.Name;
                memory.NameDocument = ElementMemory.GetDocumentName(doc);
                memory.DateLastSave = date ?? DateTime.Now;
                memory.Snapshots.Add(new MemorySnapshot
                {
                    Date = memory.DateLastSave, UserName = App_Folders.UserName, NameDocument = memory.NameDocument,
                    Label = label?.Trim(), ElementIds = ids
                });
                WriteFile(path, memory);
                return true;
            }
        }

        internal static FileStream LockFile(string path) =>
            new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        internal static void WriteFile(string path, ElementMemory memory)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(memory, ElementMemory.Options));
                if (File.Exists(path)) File.Replace(tmp, path, null, true);
                else File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        internal static bool MatchesView(ElementMemory memory, View view) =>
            (memory.ViewId <= 0 || memory.ViewId == view.Id.Value) &&
            (string.IsNullOrEmpty(memory.ViewUniqueId) || memory.ViewUniqueId == view.UniqueId);

        internal static (List<ElementId> Hide, List<ElementId> Unhide) PlanRestore(
            Document doc, View view, MemorySnapshot snapshot, HashSet<long> selected = null)
        {
            if (!Supports(view)) throw new InvalidOperationException("Этот вид не поддерживает восстановление видимости.");
            if (snapshot?.ElementIds == null) throw new InvalidOperationException("В слепке отсутствует список элементов.");
            var keep = snapshot.ElementIds;
            var hide = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(el => !keep.Contains(el.Id.Value) && selected?.Contains(el.Id.Value) != true &&
                    !MemoryViewRestore.IsTwoD(el) && el.CanBeHidden(view) && !el.IsHidden(view))
                .Select(el => el.Id).ToList();
            var unhide = keep.Where(id => selected?.Contains(id) != true)
                .Select(id => doc.GetElement(new ElementId(id)))
                .Where(el => el != null && !MemoryViewRestore.IsTwoD(el) && el.IsHidden(view))
                .Select(el => el.Id).ToList();
            return (hide, unhide);
        }

        internal static (int Hidden, int Unhidden) ApplyRestore(View view,
            (List<ElementId> Hide, List<ElementId> Unhide) plan, bool unhide) =>
            (ApplyVisibility(plan.Hide, view.HideElements), unhide ? ApplyVisibility(plan.Unhide, view.UnhideElements) : 0);

        private static int ApplyVisibility(List<ElementId> ids, Action<ICollection<ElementId>> apply)
        {
            if (ids.Count == 0) return 0;
            try
            {
                apply(ids);
                return ids.Count;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }

            int applied = 0;
            foreach (var id in ids)
            {
                try { apply(new[] { id }); applied++; }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            return applied;
        }

        internal static MemoryCatalog LoadCatalog(Document doc)
        {
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(Supports).ToDictionary(view => view.Id.Value);
            var sheets = new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>()
                .Where(sheet => !sheet.IsPlaceholder)
                .OrderBy(sheet => sheet.SheetNumber, StringComparer.CurrentCultureIgnoreCase)
                .Select(sheet => new MemorySheetRow(sheet, views)).ToArray();
            var placements = sheets.SelectMany(sheet => sheet.ViewIds.Select(id => new { id, sheet }))
                .ToLookup(item => item.id, item => item.sheet);
            var files = new Dictionary<long, (string Path, bool Legacy)>();
            string folder = ElementMemory.GetPath();
            string prefix = ElementMemory.GetDocumentKey(doc) + "_";
            if (folder != null)
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*.json"))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    bool legacy = !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    if (!long.TryParse(legacy ? name : name.Substring(prefix.Length), out long id) || !views.ContainsKey(id))
                        continue;
                    if (!legacy || !files.ContainsKey(id)) files[id] = (path, legacy);
                }
            }
            var rows = new List<MemorySnapshotRow>();
            foreach (var file in files)
            {
                long id = file.Key;
                var view = views[id];
                if (file.Value.Legacy && !ElementMemory.IsLegacyForDocument(doc, file.Value.Path)) continue;
                var memory = MemoryViewSave.ReadMemoryFile(file.Value.Path, id);
                if (!MatchesView(memory, view)) continue;
                string placementsText = string.Join(", ", placements[id].Select(sheet => sheet.Number));
                rows.AddRange(memory.Snapshots.Select(snapshot => new MemorySnapshotRow(view, placementsText, snapshot)));
            }
            return new MemoryCatalog(folder, sheets, rows.OrderByDescending(row => row.Date).ThenBy(row => row.ViewName).ToArray());
        }

        internal static (int Saved, int Unchanged, string[] Errors) SaveViews(Document doc, IEnumerable<View> views, string label)
        {
            int saved = 0, unchanged = 0;
            var errors = new List<string>();
            DateTime date = DateTime.Now;
            foreach (var view in views)
            {
                try
                {
                    if (SaveSnapshot(doc, view, label, date: date)) saved++;
                    else unchanged++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException ||
                    ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    errors.Add($"«{view.Name}»: {ex.Message}");
                }
            }
            return (saved, unchanged, errors.ToArray());
        }

        internal static (int Deleted, int Missing, string[] Errors) DeleteRows(
            Document doc, string archiveFolder, MemorySnapshotRow[] rows)
        {
            CheckArchiveFolder(archiveFolder);
            int deleted = 0, missing = 0;
            var errors = new List<string>();
            foreach (var group in rows.GroupBy(row => row.ViewId))
            {
                var row = group.First();
                try
                {
                    int removed = EditViewArchive(doc, archiveFolder, row, memory =>
                    {
                        int count = 0;
                        foreach (var selected in group)
                        {
                            int index = FindSnapshotIndex(memory, selected.Snapshot);
                            if (index < 0) continue;
                            memory.Snapshots.RemoveAt(index);
                            count++;
                        }
                        if (count > 0)
                            memory.DateLastSave = memory.Snapshots.Where(snapshot => snapshot != null)
                                .Select(snapshot => snapshot.Date).DefaultIfEmpty().Max();
                        return count;
                    });
                    deleted += removed;
                    missing += group.Count() - removed;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException ||
                    ex is InvalidOperationException || ex is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    errors.Add($"«{row.ViewName}»: {ex.Message}");
                }
            }
            return (deleted, missing, errors.ToArray());
        }

        internal static bool RenameSnapshot(Document doc, string archiveFolder, MemorySnapshotRow row, string label)
        {
            CheckArchiveFolder(archiveFolder);
            return EditViewArchive(doc, archiveFolder, row, memory =>
            {
                int index = FindSnapshotIndex(memory, row.Snapshot);
                if (index < 0) return 0;
                memory.Snapshots[index].Label = label;
                return 1;
            }) == 1;
        }

        private static void CheckArchiveFolder(string archiveFolder)
        {
            if (string.IsNullOrEmpty(archiveFolder) ||
                !string.Equals(archiveFolder, ElementMemory.GetPath(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Папка архива изменилась или недоступна. Обновите список слепков.");
        }

        private static int EditViewArchive(Document doc, string archiveFolder, MemorySnapshotRow row,
            Func<ElementMemory, int> edit)
        {
            long viewId = row.ViewId;
            var view = doc.GetElement(new ElementId(viewId)) as View;
            if (view == null || view.UniqueId != row.ViewUniqueId)
                throw new InvalidOperationException("Вид больше недоступен. Обновите список.");

            string path = Path.Combine(archiveFolder, ElementMemory.GetDocumentKey(doc) + "_" + viewId + ".json");
            using (LockFile(path))
            {
                string source = path;
                if (!File.Exists(source))
                {
                    source = Path.Combine(archiveFolder, viewId + ".json");
                    if (!File.Exists(source) || !ElementMemory.IsLegacyForDocument(doc, source)) return 0;
                }

                var memory = JsonSerializer.Deserialize<ElementMemory>(File.ReadAllText(source), ElementMemory.Options);
                if (memory == null || !MatchesView(memory, view))
                    throw new InvalidOperationException("Файл памяти относится к другому виду или повреждён.");

                int changed = edit(memory);
                if (changed > 0)
                {
                    memory.ViewId = viewId;
                    memory.ViewUniqueId = view.UniqueId;
                    // Пустой архив нового формата предотвращает возврат записей из старого файла.
                    WriteFile(path, memory);
                }
                return changed;
            }
        }

        private static int FindSnapshotIndex(ElementMemory memory, MemorySnapshot snapshot) =>
            memory.Snapshots?.FindIndex(candidate => candidate != null &&
                candidate.Date == snapshot.Date && candidate.UserName == snapshot.UserName &&
                candidate.NameDocument == snapshot.NameDocument && candidate.Label == snapshot.Label &&
                (candidate.ElementIds?.SetEquals(snapshot.ElementIds) ?? snapshot.ElementIds.Count == 0)) ?? -1;

        internal static (int Views, int Hidden, int Unhidden, int Skipped) RestoreRows(Document doc, MemorySnapshotRow[] rows)
        {
            if (rows.GroupBy(row => row.ViewId).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Выберите по одному слепку для каждого вида.");
            var plans = rows.Select(row =>
            {
                var view = doc.GetElement(new ElementId(row.ViewId)) as View;
                if (view?.UniqueId != row.ViewUniqueId)
                    throw new InvalidOperationException($"Вид «{row.ViewName}» больше недоступен. Обновите список.");
                return (View: view, Plan: PlanRestore(doc, view, row.Snapshot));
            }).ToArray();
            int changed = 0, hidden = 0, unhidden = 0, skipped = 0;
            if (plans.All(item => item.Plan.Hide.Count == 0 && item.Plan.Unhide.Count == 0))
                return (0, 0, 0, 0);
            using (var transaction = new Transaction(doc, "Память видов: восстановить слепки"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Не удалось начать восстановление.");
                foreach (var item in plans)
                {
                    var counts = ApplyRestore(item.View, item.Plan, true);
                    hidden += counts.Hidden;
                    unhidden += counts.Unhidden;
                    skipped += item.Plan.Hide.Count + item.Plan.Unhide.Count - counts.Hidden - counts.Unhidden;
                    if (counts.Hidden + counts.Unhidden > 0) changed++;
                }
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit не сохранил изменения видимости.");
            }
            return (changed, hidden, unhidden, skipped);
        }
    }

    internal sealed class MemoryCatalog
    {
        internal readonly string ArchiveFolder;
        internal readonly MemorySheetRow[] Sheets;
        internal readonly MemorySnapshotRow[] Rows;

        internal MemoryCatalog(string archiveFolder, MemorySheetRow[] sheets, MemorySnapshotRow[] rows)
        {
            ArchiveFolder = archiveFolder;
            Sheets = sheets;
            Rows = rows;
        }
    }

    internal sealed class MemorySheetRow
    {
        internal readonly long Id;
        internal readonly string Number;
        internal readonly HashSet<long> ViewIds;
        public string Title { get; }

        internal MemorySheetRow(ViewSheet sheet, Dictionary<long, View> supportedViews)
        {
            Id = sheet.Id.Value;
            Number = sheet.SheetNumber;
            Title = $"{Number} — {sheet.Name}";
            ViewIds = sheet.GetAllPlacedViews().Select(id => id.Value).Where(supportedViews.ContainsKey).ToHashSet();
        }
    }

    internal sealed class MemorySnapshotRow
    {
        internal readonly long ViewId;
        internal readonly string ViewUniqueId;
        internal readonly MemorySnapshot Snapshot;
        public string ViewName { get; }
        public string Sheets { get; }
        public DateTime Date => Snapshot.Date;
        public string User => Snapshot.UserName;
        public string Label => Snapshot.Label;
        public int Count => Snapshot.ElementIds.Count;

        internal MemorySnapshotRow(View view, string sheets, MemorySnapshot snapshot)
        {
            ViewId = view.Id.Value;
            ViewUniqueId = view.UniqueId;
            ViewName = view.Name;
            Sheets = sheets;
            Snapshot = snapshot;
        }
    }

    // ---------------------------------------------------------------------
    //  ВОССТАНОВЛЕНИЕ СОСТОЯНИЯ ВИДА (скрытие «лишних» элементов)
    // ---------------------------------------------------------------------
    [Transaction(TransactionMode.Manual)]
    public class MemoryViewCorrect : IExternalCommand
    {
        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null) return Result.Cancelled;

            Document doc = uidoc.Document;
            View view = doc.ActiveView;
            if (view == null) return Result.Succeeded;

            long viewIdValue = view.Id.Value;
            if (viewIdValue <= 0) return Result.Succeeded;

            if (view is ViewSheet || view is ViewSchedule)
            {
                TaskDialog.Show("Восстановление вида",
                    "На листах и спецификациях скрытие элементов недоступно.");
                return Result.Succeeded;
            }

            ElementMemory em = MemoryViewSave.GetElementMemory(doc, viewIdValue);
            if (em.Snapshots == null || em.Snapshots.Count == 0)
            {
                TaskDialog.Show("Восстановление вида",
                    "Для этого вида ещё не сохранялось состояние.");
                return Result.Succeeded;
            }

            var selectedIds = uidoc.Selection.GetElementIds()
                .Select(i => i.Value).ToHashSet();

            MemorySnapshot snapshot;
            if (em.Snapshots.Count == 1)
            {
                snapshot = em.Snapshots[0];
            }
            else
            {
                snapshot = SnapshotChooser.Choose(em, doc, viewIdValue);
                if (snapshot == null) return Result.Cancelled;
            }

            if (snapshot.ElementIds == null)
                snapshot.ElementIds = new HashSet<long>();
            HashSet<long> keepIds = snapshot.ElementIds;

            // ---- NEW: предложить добавить выделенные элементы в память снимка ----
            int addedToMemory = 0;
            var selectedNotInSnapshot = selectedIds
                .Where(id => !keepIds.Contains(id))
                .ToList();

            if (selectedNotInSnapshot.Count > 0)
            {
                TaskDialog addDialog = new TaskDialog("Добавление в память вида")
                {
                    MainInstruction = "Добавить выделенные элементы в память снимка?",
                    MainContent =
                        $"В текущем выделении {selectedNotInSnapshot.Count} элем., " +
                        "которых нет в выбранном снимке.\n\n" +
                        $"Да — добавить их в снимок от " +
                        $"{snapshot.Date:yyyy-MM-dd HH:mm} ({snapshot.UserName}).\n" +
                        "Нет — оставить снимок без изменений.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };

                if (addDialog.Show() == TaskDialogResult.Yes)
                {
                    foreach (long id in selectedNotInSnapshot)
                        keepIds.Add(id);

                    SnapshotChooser.SaveMemory(em, doc, viewIdValue);
                    addedToMemory = selectedNotInSnapshot.Count;
                }
            }
            // ---- /NEW ----

            var plan = MemoryViewService.PlanRestore(doc, view, snapshot, selectedIds);
            var toHide = plan.Hide;
            var toUnhide = plan.Unhide;

            if (toHide.Count == 0 && toUnhide.Count == 0)
            {
                string nothingReport = "";
                if (addedToMemory > 0)
                    nothingReport += $"Добавлено в память снимка: {addedToMemory}.\n";
                nothingReport += "Все элементы соответствуют сохранённому состоянию.";

                TaskDialog.Show("Восстановление вида", nothingReport);
                return Result.Succeeded;
            }

            // ---- 3. Спрашиваем про скрытые из снимка ----
            bool doUnhide = false;
            if (toUnhide.Count > 0)
            {
                TaskDialog askDialog = new TaskDialog("Восстановление вида")
                {
                    MainInstruction =
                        $"Восстановить {toUnhide.Count} скрытых элементов?",
                    MainContent =
                        "В сохранённом снимке эти элементы были видимы, " +
                        "а сейчас они скрыты.\n\n" +
                        $"Да — сделать видимыми {toUnhide.Count} элем.\n" +
                        "Нет — оставить их скрытыми.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.Yes
                };
                doUnhide = askDialog.Show() == TaskDialogResult.Yes;
            }

            if (toHide.Count == 0 && !doUnhide)
            {
                string skipReport = "";
                if (addedToMemory > 0)
                    skipReport += $"Добавлено в память снимка: {addedToMemory}.\n";
                skipReport +=
                    $"Скрывать нечего.\n" +
                    $"Скрытых элементов из снимка: {toUnhide.Count} — по вашему выбору оставлены скрытыми.\n" +
                    $"Снимок: {snapshot.Date:yyyy-MM-dd HH:mm} ({snapshot.UserName}).";

                TaskDialog.Show("Восстановление вида", skipReport);
                return Result.Succeeded;
            }

            int hiddenCount = 0;
            int unhiddenCount = 0;

            using (Transaction t = new Transaction(doc, "Восстановление вида по памяти"))
            {
                t.Start();
                try
                {
                    (hiddenCount, unhiddenCount) = MemoryViewService.ApplyRestore(view, plan, doUnhide);
                    t.Commit();
                }
                catch (Exception ex)
                {
                    t.RollBack();
                    message = ex.Message;
                    return Result.Failed;
                }
            }

            // ---- 4. Отчёт ----
            string report = "";
            if (addedToMemory > 0)
                report += $"Добавлено в память снимка: {addedToMemory}.\n";
            if (hiddenCount > 0)
                report += $"Скрыто элементов: {hiddenCount}.\n";
            if (unhiddenCount > 0)
                report += $"Восстановлено видимость: {unhiddenCount}.\n";

            if (doUnhide && toUnhide.Count > 0 && unhiddenCount < toUnhide.Count)
            {
                report +=
                    $"Не удалось показать: {toUnhide.Count - unhiddenCount} " +
                    "(скрыты категорией, фильтром или рабочей группой).\n";
            }

            report += $"Снимок: {snapshot.Date:yyyy-MM-dd HH:mm} ({snapshot.UserName}).";
            if (!string.IsNullOrWhiteSpace(snapshot.NameDocument))
                report += $"\nДокумент: {snapshot.NameDocument}";

            TaskDialog.Show("Восстановление вида", report);

            return Result.Succeeded;
        }
    }

    // ---------------------------------------------------------------------
    //  Диалог выбора снимка
    // ---------------------------------------------------------------------
    internal static class SnapshotChooser
    {
        public static MemorySnapshot Choose(ElementMemory memory, Document doc, long viewId)
        {
            MemorySnapshot result = null;
            var snapshots = memory.Snapshots ?? new List<MemorySnapshot>();

            var window = new Window
            {
                Title = "Выбор сохранённого состояния вида",
                Width = 620,
                Height = 400,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize
            };

            var grid = new System.Windows.Controls.Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var hint = new TextBlock
            {
                Text = "Выделите строку и нажмите Delete, чтобы удалить снимок из файла памяти вида.",
                Margin = new Thickness(8, 8, 8, 4),
                Foreground = System.Windows.Media.Brushes.DimGray,
                FontStyle = FontStyles.Italic,
                TextWrapping = TextWrapping.Wrap
            };
            System.Windows.Controls.Grid.SetRow(hint, 0);
            grid.Children.Add(hint);

            var listBox = new ListBox { Margin = new Thickness(8, 0, 8, 0) };
            System.Windows.Controls.Grid.SetRow(listBox, 1);
            grid.Children.Add(listBox);

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(6)
            };
            System.Windows.Controls.Grid.SetRow(panel, 2);
            grid.Children.Add(panel);

            var ok = new Button
            {
                Content = "Восстановить",
                Width = 120,
                Margin = new Thickness(4),
                IsDefault = true
            };
            var cancel = new Button
            {
                Content = "Отмена",
                Width = 90,
                Margin = new Thickness(4),
                IsCancel = true
            };
            panel.Children.Add(ok);
            panel.Children.Add(cancel);

            void RefreshList()
            {
                listBox.Items.Clear();
                foreach (var s in snapshots)
                {
                    listBox.Items.Add(new ListBoxItem
                    {
                        Content = s.ToString(),
                        ToolTip =
                            $"Дата: {s.Date:yyyy-MM-dd HH:mm}\n" +
                            $"Автор: {s.UserName}\n" +
                            $"Документ: {(string.IsNullOrWhiteSpace(s.NameDocument) ? "<не сохранён>" : s.NameDocument)}\n" +
                            $"Элементов: {s.ElementIds.Count}" +
                            (string.IsNullOrWhiteSpace(s.Label) ? "" : $"\nНазвание: {s.Label}")
                    });
                }
                if (snapshots.Count > 0)
                    listBox.SelectedIndex = snapshots.Count - 1;
                ok.IsEnabled = snapshots.Count > 0;
            }
            RefreshList();

            window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Delete) return;
                int idx = listBox.SelectedIndex;
                if (idx < 0 || idx >= snapshots.Count) return;

                var toRemove = snapshots[idx];
                var confirm = MessageBox.Show(window,
                    $"Удалить снимок от {toRemove.Date:yyyy-MM-dd HH:mm} ({toRemove.UserName})?\n\n" +
                    "Изменение будет немедленно записано в файл памяти вида. Действие необратимо.",
                    "Удаление снимка",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);

                e.Handled = true;
                if (confirm != MessageBoxResult.Yes) return;

                snapshots.RemoveAt(idx);
                memory.Snapshots = snapshots;
                SaveMemory(memory, doc, viewId);
                RefreshList();

                if (snapshots.Count == 0)
                {
                    MessageBox.Show(window,
                        "Все снимки для этого вида удалены. Файл памяти вида стёрт.",
                        "Удаление снимков",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    window.DialogResult = false;
                    window.Close();
                }
            };

            ok.Click += (s, e) =>
            {
                if (listBox.SelectedIndex >= 0 && listBox.SelectedIndex < snapshots.Count)
                    result = snapshots[listBox.SelectedIndex];
                window.DialogResult = true;
                window.Close();
            };
            cancel.Click += (s, e) =>
            {
                window.DialogResult = false;
                window.Close();
            };

            window.Content = grid;
            window.ShowDialog();

            return result;
        }

        /// <summary>
        /// Перезаписывает JSON-файл памяти вида. Если снимков не осталось — удаляет файл.
        /// Сделан public, чтобы MemoryViewCorrect мог сохранять изменения после
        /// добавления в память выделенных элементов.
        /// </summary>
        public static void SaveMemory(ElementMemory memory, Document doc, long viewId)
        {
            string path = ElementMemory.FilePath(doc, viewId);
            if (string.IsNullOrEmpty(path)) return;

            try
            {
                if (memory.Snapshots == null || memory.Snapshots.Count == 0)
                {
                    if (File.Exists(path)) File.Delete(path);

                    // Если снимки удалены из старого файла — убираем и его,
                    // но только когда он относится к текущему документу.
                    string legacy = ElementMemory.LegacyFilePath(viewId);
                    if (!string.IsNullOrEmpty(legacy)
                        && File.Exists(legacy)
                        && ElementMemory.IsLegacyForDocument(doc, legacy))
                    {
                        try { File.Delete(legacy); } catch { }
                    }

                    return;
                }

                using (MemoryViewService.LockFile(path))
                    MemoryViewService.WriteFile(path, memory);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Не удалось сохранить изменения в файл памяти вида:\n" + ex.Message,
                    "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    // ---------------------------------------------------------------------
    //  Диалог ввода названия снимка
    // ---------------------------------------------------------------------
    internal sealed class SnapshotLabelResult
    {
        public bool IsCancelled { get; private set; }
        public string Label { get; private set; }

        public static SnapshotLabelResult Cancel()
            => new SnapshotLabelResult { IsCancelled = true };

        public static SnapshotLabelResult Ok(string label)
            => new SnapshotLabelResult { Label = label };
    }

    internal static class SnapshotLabelDialog
    {
        public static SnapshotLabelResult Ask(
            string viewName, string docTitle, int elementCount, Window owner = null, string initialLabel = null)
        {
            SnapshotLabelResult result = SnapshotLabelResult.Cancel();

            var window = new Window
            {
                Title = "Название слепка",
                Width = 480,
                Height = 220,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };

            if (owner != null) window.Owner = owner;

            var grid = new System.Windows.Controls.Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var info = new TextBlock
            {
                Margin = new Thickness(10, 10, 10, 4),
                TextWrapping = TextWrapping.Wrap,
                Text =
                    $"Вид: {viewName}\n" +
                    $"Документ: {docTitle}\n" +
                    $"Элементов: {elementCount}"
            };
            System.Windows.Controls.Grid.SetRow(info, 0);
            grid.Children.Add(info);

            var prompt = new TextBlock
            {
                Text = "Название / примечание (необязательно):",
                Margin = new Thickness(10, 6, 10, 2)
            };
            System.Windows.Controls.Grid.SetRow(prompt, 1);
            grid.Children.Add(prompt);

            var textBox = new System.Windows.Controls.TextBox
            {
                Margin = new Thickness(10, 0, 10, 8),
                VerticalAlignment = VerticalAlignment.Top,
                AcceptsReturn = false,
                MaxLength = 120,
                Text = initialLabel ?? string.Empty
            };
            System.Windows.Controls.Grid.SetRow(textBox, 2);
            grid.Children.Add(textBox);

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(6)
            };
            System.Windows.Controls.Grid.SetRow(panel, 3);
            grid.Children.Add(panel);

            var ok = new Button
            {
                Content = "Сохранить",
                Width = 110,
                Margin = new Thickness(4),
                IsDefault = true
            };
            var skip = new Button
            {
                Content = "Без названия",
                Width = 130,
                Margin = new Thickness(4)
            };
            var cancel = new Button
            {
                Content = "Отмена",
                Width = 90,
                Margin = new Thickness(4),
                IsCancel = true
            };
            panel.Children.Add(ok);
            panel.Children.Add(skip);
            panel.Children.Add(cancel);

            ok.Click += (s, e) =>
            {
                string text = (textBox.Text ?? "").Trim();
                result = SnapshotLabelResult.Ok(string.IsNullOrEmpty(text) ? null : text);
                window.DialogResult = true;
                window.Close();
            };
            skip.Click += (s, e) =>
            {
                result = SnapshotLabelResult.Ok(null);
                window.DialogResult = true;
                window.Close();
            };
            cancel.Click += (s, e) =>
            {
                result = SnapshotLabelResult.Cancel();
                window.DialogResult = false;
                window.Close();
            };

            window.Content = grid;
            window.Loaded += (s, e) =>
            {
                textBox.Focus();
                textBox.SelectAll();
            };
            window.ShowDialog();

            return result;
        }
    }
}
