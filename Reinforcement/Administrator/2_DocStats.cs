using System;
using System.Collections.Generic;
using System.Linq;

namespace Reinforcement
{
    /// <summary>Что именно произошло в документе — по данным DocumentChangedEventArgs.</summary>
    public enum EDocStatsOptions
    {
        None = 0,
        Invoker = 1, // от событий апдейтера (DocumentChanged)
        Save = 2,
        Sync = 3,
        CloseRevit = 4,
    }

    /// <summary>
    /// Изменения модели, пришедшие из DocumentChanged. Передаётся в StatUsers.Update,
    /// чтобы считать не «сколько раз пользователь что-то сделал», а сколько объектов
    /// он реально создал / удалил / изменил.
    /// </summary>
    public struct ElementChange
    {
        public int Added;
        public int Deleted;
        public int Modified;
        /// <summary>Созданные элементы по категориям (имя BuiltInCategory). Может быть null.</summary>
        public Dictionary<string, int> AddedCategories;

        public ElementChange(int added, int deleted, int modified,
                             Dictionary<string, int> addedCategories = null)
        {
            Added = added;
            Deleted = deleted;
            Modified = modified;
            AddedCategories = addedCategories;
        }

        public bool IsEmpty
        {
            get { return Added <= 0 && Deleted <= 0 && Modified <= 0; }
        }

        public void Add(ElementChange other)
        {
            Added += other.Added;
            Deleted += other.Deleted;
            Modified += other.Modified;
            if (other.AddedCategories == null) return;
            if (AddedCategories == null)
            {
                AddedCategories = new Dictionary<string, int>(StringComparer.Ordinal);
            }
            foreach (var kv in other.AddedCategories)
            {
                int old;
                AddedCategories.TryGetValue(kv.Key, out old);
                AddedCategories[kv.Key] = old + kv.Value;
            }
        }
    }

    /// <summary>
    /// Статистика одного пользователя по одному документу за один день.
    /// Структура сериализуется в JSON, поэтому:
    ///  • новые поля только добавляем, старые не переименовываем;
    ///  • отсутствующие в старом JSON поля получают значения по умолчанию;
    ///  • вложенные словари имеют ограниченный размер (иначе файл растёт неограниченно).
    /// </summary>
    public class DocStats
    {
        // ================== счётчики действий ==================
        public int TotalOps { get; set; }
        public int SaveCount { get; set; }
        public int SyncCount { get; set; }
        public int CountActiveDoc { get; set; }   // смен активного документа с возвратом

        // ================== время ==================
        public double LastSyncSeconds { get; set; }
        public double LastSaveSeconds { get; set; }

        /// <summary>
        /// Чистое время работы: сумма интервалов между действиями, из которой
        /// выброшены паузы (см. StatUsers.MaxGapSeconds). Раньше сюда попадали
        /// и ночные простои, из-за чего «часы работы» были завышены в 3–5 раз.
        /// </summary>
        public double TotalWorkSeconds { get; set; }
        public double TotalProstoiSeconds { get; set; }

        /// <summary>Среднее время между командами (взвешенное, см. CountAverOps).</summary>
        public double AverSecondsBetweenCommands { get; set; }
        /// <summary>Сколько интервалов учтено в AverSecondsBetweenCommands (для честного среднего).</summary>
        public int CountAverOps { get; set; }

        public double MaxSyncSeconds { get; set; }

        public DateTime FirstSeen { get; set; }
        public DateTime LastSeen { get; set; }
        public DateTime LastSave { get; set; }
        public DateTime LastSync { get; set; }

        // ================== идентификация документа ==================
        public string Guid { get; set; }
        public string CreationGUID { get; set; }
        public string Name { get; set; }

        public int Warnings { get; set; }

        // ================== разрез по командам ==================
        public Dictionary<string, int> CommandHits { get; set; } = new Dictionary<string, int>();
        /// <summary>Клики и время по часам суток: час → (клики, секунды).</summary>
        public Dictionary<int, (int cliks, double time)> CommandHitsHours { get; set; }
            = new Dictionary<int, (int cliks, double time)>();

        /// <summary>
        ///Профиль действий по классам EStatActivity (ключ — имя класса: "Create", "Copy" …).
        ///Именно он даёт номинации «создатель» / «копирователь» / «оформитель».
        /// </summary>
        public Dictionary<string, int> ActivityHits { get; set; } = new Dictionary<string, int>();

        // ================== точные изменения модели ==================
        /// <summary>Создано элементов (по GetAddedElementIds, без транзитных).</summary>
        public long ElementAdded { get; set; }
        /// <summary>Удалено элементов (по GetDeletedElementIds).</summary>
        public long ElementDeleted { get; set; }
        /// <summary>Изменено элементов (по GetModifiedElementIds, без добавленных).</summary>
        public long ElementModified { get; set; }

        /// <summary>Созданные элементы по категориям — только топ, чтобы файл не распухал.</summary>
        public Dictionary<string, int> AddedCategories { get; set; } = new Dictionary<string, int>();

        // ================== сеансы работы с документом ==================
        /// <summary>Число сеансов (непрерывная работа; пауза &gt; MaxGapSeconds начинает новый).</summary>
        public int SessionCount { get; set; }
        /// <summary>Сеансы, в которых сделано меньше StatUsers.EmptySessionOps действий («зашёл и вышел»).</summary>
        public int EmptySessionCount { get; set; }
        /// <summary>Сеансы, в которых сделано меньше StatUsers.ShortSessionOps действий.</summary>
        public int ShortSessionCount { get; set; }
        public double TotalSessionSeconds { get; set; }
        public double MaxSessionSeconds { get; set; }

        // ================== визиты на виды ==================
        /// <summary>Визитов на вид короче StatUsers.ShortViewVisitSeconds — «перещёлкивание».</summary>
        public int ViewVisitShort { get; set; }
        /// <summary>Визитов дольше StatUsers.LongViewVisitSeconds — сосредоточенная работа.</summary>
        public int ViewVisitLong { get; set; }
        public double MaxViewVisitSeconds { get; set; }

        // ================== повествование ==================
        /// <summary>Первая и последняя команда за день — «с чего начинает и чем заканчивает».</summary>
        public string FirstCommand { get; set; }
        public string LastCommand { get; set; }

        public Dictionary<string, ViewStat> ActiveViews { get; set; } = new Dictionary<string, ViewStat>();

        public bool CloseRevit { get; set; } = false;

        // ================== производные ==================
        /// <summary>Доля действий класса в профиле (0..1).</summary>
        public double Share(EStatActivity activity)
        {
            if (ActivityHits == null || ActivityHits.Count == 0) return 0;
            int total = 0, value = 0;
            string key = activity.ToString();
            foreach (var kv in ActivityHits)
            {
                if (StatTaxonomy.IsProfiled(ParseActivity(kv.Key))) total += kv.Value;
                if (kv.Key == key) value = kv.Value;
            }
            return total <= 0 ? 0 : (double)value / total;
        }

        public static EStatActivity ParseActivity(string key)
        {
            if (string.IsNullOrEmpty(key)) return EStatActivity.Other;
            EStatActivity result;
            return Enum.TryParse(key, out result) ? result : EStatActivity.Other;
        }

        /// <summary>Складывает метрики из другого DocStats в этот.</summary>
        public void Merge(DocStats other)
        {
            if (other == null) return;

            // --- среднее время между командами: честное взвешенное по числу интервалов ---
            if (AverSecondsBetweenCommands <= 0)
            {
                AverSecondsBetweenCommands = other.AverSecondsBetweenCommands;
                CountAverOps = other.CountAverOps;
            }
            else if (other.AverSecondsBetweenCommands > 0)
            {
                long n1 = Math.Max(0, CountAverOps);
                long n2 = Math.Max(0, other.CountAverOps);
                if (n1 + n2 == 0)
                {
                    AverSecondsBetweenCommands = (AverSecondsBetweenCommands + other.AverSecondsBetweenCommands) / 2.0;
                }
                else
                {
                    AverSecondsBetweenCommands =
                        (AverSecondsBetweenCommands * n1 + other.AverSecondsBetweenCommands * n2) / (n1 + n2);
                }
                CountAverOps = (int)Math.Min(int.MaxValue, n1 + n2);
            }

            TotalOps += other.TotalOps;
            SaveCount += other.SaveCount;
            SyncCount += other.SyncCount;
            LastSyncSeconds = Math.Max(LastSyncSeconds, other.LastSyncSeconds);
            LastSaveSeconds = Math.Max(LastSaveSeconds, other.LastSaveSeconds);
            TotalWorkSeconds += other.TotalWorkSeconds;
            TotalProstoiSeconds += other.TotalProstoiSeconds;
            MaxSyncSeconds = Math.Max(MaxSyncSeconds, other.MaxSyncSeconds);

            if (FirstSeen == default || (other.FirstSeen != default && other.FirstSeen < FirstSeen))
                FirstSeen = other.FirstSeen;
            if (other.LastSeen > LastSeen) LastSeen = other.LastSeen;
            if (other.LastSave > LastSave) LastSave = other.LastSave;
            if (other.LastSync > LastSync) LastSync = other.LastSync;

            if (string.IsNullOrEmpty(Guid)) Guid = other.Guid;
            if (string.IsNullOrEmpty(CreationGUID)) CreationGUID = other.CreationGUID;
            if (string.IsNullOrEmpty(Name)) Name = other.Name;
            if (string.IsNullOrEmpty(FirstCommand)) FirstCommand = other.FirstCommand;
            if (!string.IsNullOrEmpty(other.LastCommand)) LastCommand = other.LastCommand;

            CountActiveDoc += other.CountActiveDoc;

            // --- элементы ---
            ElementAdded += other.ElementAdded;
            ElementDeleted += other.ElementDeleted;
            ElementModified += other.ElementModified;
            MergeCounters(AddedCategories, other.AddedCategories);

            // --- классы действий ---
            MergeCounters(ActivityHits, other.ActivityHits);

            // --- сеансы и визиты ---
            SessionCount += other.SessionCount;
            EmptySessionCount += other.EmptySessionCount;
            ShortSessionCount += other.ShortSessionCount;
            TotalSessionSeconds += other.TotalSessionSeconds;
            MaxSessionSeconds = Math.Max(MaxSessionSeconds, other.MaxSessionSeconds);
            ViewVisitShort += other.ViewVisitShort;
            ViewVisitLong += other.ViewVisitLong;
            MaxViewVisitSeconds = Math.Max(MaxViewVisitSeconds, other.MaxViewVisitSeconds);

            // --- команды ---
            MergeCounters(CommandHits, other.CommandHits);
            foreach (var kv in other.CommandHitsHours)
            {
                (int cliks, double time) v;
                CommandHitsHours.TryGetValue(kv.Key, out v);
                CommandHitsHours[kv.Key] = (v.cliks + kv.Value.cliks, v.time + kv.Value.time);
            }

            // --- виды ---
            foreach (var kv in other.ActiveViews)
            {
                ViewStat existing;
                if (ActiveViews.TryGetValue(kv.Key, out existing))
                    existing.Merge(kv.Value);
                else
                    ActiveViews[kv.Key] = kv.Value.Clone();
            }

            if (other.Warnings > 0) Warnings = Math.Max(Warnings, other.Warnings);
        }

        private static void MergeCounters(Dictionary<string, int> target, Dictionary<string, int> source)
        {
            if (target == null || source == null) return;
            foreach (var kv in source)
            {
                int v;
                target.TryGetValue(kv.Key, out v);
                target[kv.Key] = v + kv.Value;
            }
        }

        /// <summary>Полная копия (нужна для слияния «прошлое + текущее» без ссылок).</summary>
        public DocStats Clone()
        {
            var viewsCopy = new Dictionary<string, ViewStat>(ActiveViews.Count);
            foreach (var kv in ActiveViews)
                viewsCopy[kv.Key] = kv.Value.Clone();

            return new DocStats
            {
                TotalOps = TotalOps,
                SaveCount = SaveCount,
                SyncCount = SyncCount,
                CountActiveDoc = CountActiveDoc,
                LastSyncSeconds = LastSyncSeconds,
                LastSaveSeconds = LastSaveSeconds,
                TotalWorkSeconds = TotalWorkSeconds,
                TotalProstoiSeconds = TotalProstoiSeconds,
                AverSecondsBetweenCommands = AverSecondsBetweenCommands,
                CountAverOps = CountAverOps,
                MaxSyncSeconds = MaxSyncSeconds,
                FirstSeen = FirstSeen,
                LastSeen = LastSeen,
                LastSave = LastSave,
                LastSync = LastSync,
                Guid = Guid,
                CreationGUID = CreationGUID,
                Name = Name,
                Warnings = Warnings,
                CommandHits = new Dictionary<string, int>(CommandHits),
                CommandHitsHours = new Dictionary<int, (int cliks, double time)>(CommandHitsHours),
                ActivityHits = new Dictionary<string, int>(ActivityHits),
                ElementAdded = ElementAdded,
                ElementDeleted = ElementDeleted,
                ElementModified = ElementModified,
                AddedCategories = new Dictionary<string, int>(AddedCategories),
                SessionCount = SessionCount,
                EmptySessionCount = EmptySessionCount,
                ShortSessionCount = ShortSessionCount,
                TotalSessionSeconds = TotalSessionSeconds,
                MaxSessionSeconds = MaxSessionSeconds,
                ViewVisitShort = ViewVisitShort,
                ViewVisitLong = ViewVisitLong,
                MaxViewVisitSeconds = MaxViewVisitSeconds,
                FirstCommand = FirstCommand,
                LastCommand = LastCommand,
                ActiveViews = viewsCopy,
                CloseRevit = CloseRevit,
            };
        }
    }

    /// <summary>Статистика по одному виду внутри документа.</summary>
    public class ViewStat
    {
        public string NameView { get; set; }
        public int ViewId { get; set; }
        public string NameSheet { get; set; }
        public string NumSheet { get; set; }
        public int IdSheet { get; set; }
        public DateTime FirstSeen { get; set; }
        public DateTime LastSeen { get; set; }
        public DateTime DateInSheet { get; set; }

        public int TotalOps { get; set; }
        public int CountActiveView { get; set; }   // визитов на вид
        public double TotalWorkSeconds { get; set; }

        /// <summary>Визитов короче StatUsers.ShortViewVisitSeconds.</summary>
        public int VisitsShort { get; set; }
        /// <summary>Визитов дольше StatUsers.LongViewVisitSeconds.</summary>
        public int VisitsLong { get; set; }
        public double MaxVisitSeconds { get; set; }

        /// <summary>
        /// Искали ли уже лист, на котором размещён вид. Раньше дорогой
        /// FilteredElementCollector по всем Viewport'ам запускался на каждом действии,
        /// пока вид не найден на листе (а виды на листе не размещают вовсе).
        /// </summary>
        public bool SheetLookupTried { get; set; }

        public Dictionary<int, (int cliks, double time)> CommandHitsHours { get; set; }
            = new Dictionary<int, (int cliks, double time)>();

        public void Merge(ViewStat other)
        {
            if (other == null) return;
            TotalOps += other.TotalOps;

            if (FirstSeen == default || (other.FirstSeen != default && other.FirstSeen < FirstSeen))
                FirstSeen = other.FirstSeen;
            if (other.LastSeen > LastSeen) LastSeen = other.LastSeen;

            if (other.DateInSheet != DateTime.MinValue &&
                (DateInSheet == DateTime.MinValue || other.DateInSheet < DateInSheet))
            {
                DateInSheet = other.DateInSheet;
            }

            TotalWorkSeconds += other.TotalWorkSeconds;
            CountActiveView += other.CountActiveView;
            VisitsShort += other.VisitsShort;
            VisitsLong += other.VisitsLong;
            MaxVisitSeconds = Math.Max(MaxVisitSeconds, other.MaxVisitSeconds);
            SheetLookupTried |= other.SheetLookupTried;

            if (string.IsNullOrEmpty(NameSheet) || NameSheet == "None") NameSheet = other.NameSheet;
            if (string.IsNullOrEmpty(NumSheet) || NumSheet == "None")
            {
                NumSheet = other.NumSheet;
                IdSheet = other.IdSheet;
            }
            if (string.IsNullOrEmpty(NameView)) NameView = other.NameView;
            if (ViewId < 1) ViewId = other.ViewId;

            foreach (var kv in other.CommandHitsHours)
            {
                (int cliks, double time) v;
                CommandHitsHours.TryGetValue(kv.Key, out v);
                CommandHitsHours[kv.Key] = (v.cliks + kv.Value.cliks, v.time + kv.Value.time);
            }
        }

        public ViewStat Clone()
        {
            return new ViewStat
            {
                NameView = NameView,
                NameSheet = NameSheet,
                NumSheet = NumSheet,
                IdSheet = IdSheet,
                FirstSeen = FirstSeen,
                LastSeen = LastSeen,
                DateInSheet = DateInSheet,
                TotalOps = TotalOps,
                TotalWorkSeconds = TotalWorkSeconds,
                ViewId = ViewId,
                CountActiveView = CountActiveView,
                VisitsShort = VisitsShort,
                VisitsLong = VisitsLong,
                MaxVisitSeconds = MaxVisitSeconds,
                SheetLookupTried = SheetLookupTried,
                CommandHitsHours = new Dictionary<int, (int cliks, double time)>(CommandHitsHours),
            };
        }
    }

    /// <summary>Метрики записи файла статистики — нужны, чтобы ловить «залипания» Revit.</summary>
    public class WritePerfStats
    {
        public int Count { get; set; }
        public double LastMs { get; set; }
        public double MinMs { get; set; } = double.MaxValue;
        public double MaxMs { get; set; }
        public double TotalMs { get; set; }
        public DateTime LastWriteUtc { get; set; }

        public double LastSerializeMs { get; set; }
        public double LastIoMs { get; set; }

        public List<double> RecentTotalMs { get; set; } = new List<double>();
        public const int WindowSize = 50;

        public void Add(double serializeMs, double ioMs)
        {
            double totalMs = serializeMs + ioMs;

            Count++;
            LastMs = totalMs;
            LastSerializeMs = serializeMs;
            LastIoMs = ioMs;
            TotalMs += totalMs;
            LastWriteUtc = DateTime.UtcNow;

            if (totalMs < MinMs) MinMs = totalMs;
            if (totalMs > MaxMs) MaxMs = totalMs;

            RecentTotalMs.Add(totalMs);
            if (RecentTotalMs.Count > WindowSize)
                RecentTotalMs.RemoveAt(0);
        }

        public double MedianRecentMs()
        {
            if (RecentTotalMs.Count == 0) return 0;
            var sorted = RecentTotalMs.OrderBy(x => x).ToList();
            return sorted[sorted.Count / 2];
        }

        public double P95RecentMs()
        {
            if (RecentTotalMs.Count == 0) return 0;
            var sorted = RecentTotalMs.OrderBy(x => x).ToList();
            int idx = (int)Math.Ceiling(sorted.Count * 0.95) - 1;
            if (idx < 0) idx = 0;
            if (idx >= sorted.Count) idx = sorted.Count - 1;
            return sorted[idx];
        }

        public void Merge(WritePerfStats other)
        {
            if (other == null) return;

            Count += other.Count;
            TotalMs += other.TotalMs;
            LastMs = other.LastMs > 0 ? other.LastMs : LastMs;
            LastSerializeMs = other.LastSerializeMs > 0 ? other.LastSerializeMs : LastSerializeMs;
            LastIoMs = other.LastIoMs > 0 ? other.LastIoMs : LastIoMs;
            if (other.LastWriteUtc > LastWriteUtc) LastWriteUtc = other.LastWriteUtc;

            if (other.MinMs < MinMs) MinMs = other.MinMs;
            if (other.MaxMs > MaxMs) MaxMs = other.MaxMs;

            if (other.RecentTotalMs != null && other.RecentTotalMs.Count > 0)
                RecentTotalMs = new List<double>(other.RecentTotalMs);
        }

        public WritePerfStats Clone()
        {
            return new WritePerfStats
            {
                Count = Count,
                LastMs = LastMs,
                MinMs = MinMs == double.MaxValue ? 0 : MinMs,
                MaxMs = MaxMs,
                TotalMs = TotalMs,
                LastWriteUtc = LastWriteUtc,
                LastSerializeMs = LastSerializeMs,
                LastIoMs = LastIoMs,
                RecentTotalMs = new List<double>(RecentTotalMs)
            };
        }
    }
}
