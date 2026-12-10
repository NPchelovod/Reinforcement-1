using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Reinforcement
{
    /// <summary>
    /// Один файл статистики одного пользователя (может содержать несколько машин:
    /// «User_MACHINE.json»). Структура — дни → документы → DocStats.
    /// </summary>
    public class StatElement : IJsonStorable<StatElement>
    {
        // ==== Данные ==== они идут в файл записи
        /// <summary>
        /// Имя пользователя. Изначально пустое: раньше здесь стояло
        /// `= App_Folders.UserName`, и старые файлы статистики (без поля UserName)
        /// после чтения показывались как файлы ТОГО, КТО СМОТРИТ СТАТИСТИКУ.
        /// Имя проставляет StatUsers при создании записи, а StatLoad — по имени файла.
        /// </summary>
        public string UserName { get; set; } = "";

        /// <summary>
        /// Строка версии плагина на момент записи файла:
        /// «Плагин от: 4 дек 2026, 16:27, ПК_KVinogradov_KVINOGRADOV».
        /// </summary>
        /// <remarks>
        /// ВАЖНО: это ДОЛЖНО быть обычное (записываемое) свойство. Раньше здесь было
        /// `public string VersionName => SettingsWindow.GetDatePluginText;` — только для чтения.
        /// System.Text.Json при десериализации такие свойства пропускает, поэтому у всех
        /// прочитанных файлов статистики возвращалась версия ТЕКУЩЕГО плагина, и отчёт
        /// «у кого какая дата плагина» показывал у всех свою же дату.
        /// Значение проставляется при записи файла — см. <see cref="ApplyCurrentVersion"/>.
        /// </remarks>
        public string VersionName { get; set; } = "";

        /// <summary>Точная дата сборки плагина, которым записан файл (DateTime.MinValue — неизвестна).</summary>
        public DateTime DatePluginDll { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Рабочий набор (отдел) пользователя на момент записи файла: КР, АР, ОВ, ВК, ЭЛ, СС…
        /// <see cref="EUserOtdel.None"/> — отдел ещё не выбран; старые файлы статистики
        /// приходят без этого поля и тоже читаются как None.
        /// </summary>
        /// <remarks>
        /// Пишется строкой («KR»), а не числом: файл статистики читают глазами, а номера
        /// значений в enum легко перепутать. Числа из старых или правленых руками
        /// файлов конвертер тоже понимает.
        /// Проставляется в <see cref="ApplyCurrentVersion"/> и переносится в
        /// <see cref="Merge"/> по тому же правилу, что и версия плагина.
        /// </remarks>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public EUserOtdel UserOtdel { get; set; } = EUserOtdel.None;

        public DateTime DateDay { get; set; } = DateTime.Now;//дата текущего дня
        public Dictionary<DateTime, Dictionary<string, DocStats>> DictDateDocStats { get; set; }
            = new Dictionary<DateTime, Dictionary<string, DocStats>>();
        public WritePerfStats WriteStats { get; set; } = new WritePerfStats();

        public int Count()
        {
            return DictDateDocStats.Count;
        }

        /// <summary>
        /// Складывает «прошлый» словарь в текущий. Используется и при чтении файла,
        /// и при откате неудачной записи.
        /// </summary>
        public void Merge(StatElement other)
        {
            if (other == null) return;

            // Версию плагина переносим из «другого» файла: он записан текущей сборкой.
            ApplyVersionFrom(other);

            // Отдел переносим по тому же правилу: файл, записанный последним,
            // и показывает, в каком отделе человек работает сейчас.
            if (other.UserOtdel != EUserOtdel.None)
                UserOtdel = other.UserOtdel;

            // Старые файлы могли быть без UserName — подставляем имя, чтобы оно попало в JSON.
            if (string.IsNullOrEmpty(UserName) && !string.IsNullOrEmpty(other.UserName))
                UserName = other.UserName;

            //прошлый словарь данных
            var pastDict = other.DictDateDocStats;// этот словарь маленький в сравнении с текущим тут только 2.5 часа памяти
            if (pastDict == null || pastDict.Count == 0) return;

            // 3. Складываем в текущее
            foreach (var dateEntry in pastDict)
            {
                var dateKey = dateEntry.Key;

                if (DictDateDocStats.TryGetValue(dateKey, out var targetDocs))
                {
                    foreach (var dk in dateEntry.Value)
                    {
                        if (targetDocs.TryGetValue(dk.Key, out var target))
                            target.Merge(dk.Value);
                        else
                            targetDocs[dk.Key] = dk.Value.Clone();
                    }
                }
                else
                {
                    // копируем через Clone, чтобы не тащить ссылки из other
                    var copy = new Dictionary<string, DocStats>(dateEntry.Value.Count);
                    foreach (var dk in dateEntry.Value)
                        copy[dk.Key] = dk.Value.Clone();
                    DictDateDocStats[dateKey] = copy;
                }
            }
            DictDateDocStats = ReorderByDateDesc(DictDateDocStats);
            // при слиянии past с текущим — после основного merge
            if (other.WriteStats != null)
                WriteStats.Merge(other.WriteStats);
        }

        /// <summary>
        /// Проставляет версию плагина, которая СЕЙЧАС запущена. Вызывается перед записью
        /// файла статистики, поэтому в каждом файле лежит дата сборки плагина того
        /// пользователя и ПК, которые записали его последними.
        /// </summary>
        public void ApplyCurrentVersion()
        {
            try
            {
                // Отдел от даты сборки не зависит — проставляем его всегда.
                UserOtdel = App.EUserOtdel;

                // Если дату сборки плагина определить не удалось — не пишем «01.01.0001»,
                // лучше оставить то, что уже есть в файле.
                if (App_Folders.DatePluginDll == DateTime.MinValue) return;

                VersionName = SettingsWindow.GetDatePluginText;
                DatePluginDll = App_Folders.DatePluginDll;
            }
            catch
            {
                // не смогли определить версию — файл не должен из-за этого не записаться
            }
        }

        /// <summary>
        /// Переносит версию плагина из другого файла статистики.
        /// Правило простое: файл, который писался последним, и отражает текущую
        /// версию плагина у пользователя (даже если он откатился на старую сборку).
        /// Старые файлы вообще не содержат <see cref="DatePluginDll"/> — в них
        /// версия берётся из строки <see cref="VersionName"/>.
        /// </summary>
        private void ApplyVersionFrom(StatElement other)
        {
            if (other == null) return;

            if (other.DatePluginDll != DateTime.MinValue)
            {
                DatePluginDll = other.DatePluginDll;
                if (!string.IsNullOrEmpty(other.VersionName)) VersionName = other.VersionName;
                return;
            }

            if (string.IsNullOrEmpty(VersionName) && !string.IsNullOrEmpty(other.VersionName))
                VersionName = other.VersionName;
        }

        public DateTime DateStart()
        {
            if (DictDateDocStats.Count > 0)
            {
                return DictDateDocStats.Keys.Min();
            }
            return DateTime.Now;
        }
        public DateTime DateEnd()
        {
            if (DictDateDocStats.Count > 0)
            {
                return DictDateDocStats.Keys.Max();
            }
            return DateTime.Now;
        }
        /// <summary>
        /// Пересобирает словарь так, чтобы ключи-даты шли по убыванию.
        /// В .NET Framework Dictionary перечисляется в порядке вставки,
        /// поэтому JSON получит «сегодня → прошлое».
        /// </summary>
        private static Dictionary<DateTime, Dictionary<string, DocStats>> ReorderByDateDesc(
            Dictionary<DateTime, Dictionary<string, DocStats>> source)
        {
            if (source == null || source.Count <= 1) return source;

            var ordered = new Dictionary<DateTime, Dictionary<string, DocStats>>(source.Count);
            foreach (var kv in source.OrderByDescending(x => x.Key))
                ordered[kv.Key] = kv.Value;   // значения не клонируем — ссылки те же
            return ordered;
        }
    }

    /// <summary>
    /// Сборщик статистики. Точки входа:
    ///  • <see cref="Update"/> — транзакция пользователя (DocumentChanged), Save/Sync, закрытие Revit;
    ///  • <see cref="Flush"/> — запись накопленного на диск.
    ///
    /// Смена активного вида по умолчанию считается ПРЯМО В Update (по разнице видов между
    /// командами) — без подписки на событие Revit. Если когда-нибудь понадобится точное
    /// время «на виде», можно дополнительно вызвать <see cref="OnViewActivated"/> из
    /// подписки на UIApplication.ViewActivated — тогда счётчик переключений оттуда
    /// автоматически заменит оценку по командам (флаг _viewEventActive).
    ///
    /// Что изменилось по сравнению с прежней версией:
    ///  1. Точные счётчики созданных/удалённых/изменённых элементов (ElementChange).
    ///  2. Классификация действий по смыслу (StatTaxonomy) — не зависит от локализации.
    ///  3. Время работы не раздувается ночными простоями (MaxGapSeconds).
    ///  4. Сеансы работы и «пустые заходы» в проект — основа номинации «наблюдатель».
    ///  5. Запись файла вынесена из-под lock: интерфейс Revit не ждёт диск.
    /// </summary>
    public static class StatUsers
    {
        public static StatElement _statElement = NewStatElement();
        private static WriteAndRead<StatElement> writeAndRead = null;
        public static bool SborStat = true;

        /// <summary>Новая запись статистики: имя пользователя задаём явно.</summary>
        private static StatElement NewStatElement()
        {
            var element = new StatElement();
            try { element.UserName = App_Folders.UserName; }
            catch { }

            // Отдел на момент создания записи. При каждом сохранении файла его всё равно
            // перезапишет ApplyCurrentVersion, но пусть поле будет заполнено сразу.
            try { element.UserOtdel = App.EUserOtdel; }
            catch { }

            return element;
        }

        // ================== настройки измерения ==================
        /// <summary>Пауза, после которой начинается новый сеанс работы (и не идёт в рабочее время).</summary>
        public const double MaxGapSeconds = 20 * 60;
        /// <summary>Максимальная длительность одного визита на вид — защита от «забыл открытым».</summary>
        public const double MaxViewVisitSeconds = 6 * 3600;
        /// <summary>Визит короче этого — «перещёлкивание» видов.</summary>
        public const double ShortViewVisitSeconds = 30;
        /// <summary>Визит дольше этого — сосредоточенная работа на виде.</summary>
        public const double LongViewVisitSeconds = 5 * 60;
        /// <summary>Сеанс с меньшим числом действий считается «пустым заходом».</summary>
        public const int EmptySessionOps = 10;
        public const int ShortSessionOps = 25;
        /// <summary>Сколько добавленных элементов разбирать по категориям за одно событие.</summary>
        public const int MaxCategoryScan = 40;
        public static bool CollectElementCategories = true;

        // ================== служебное ==================
        private static void InitializationWriteAndRead()
        {
            if (writeAndRead != null) { return; }
            writeAndRead = new WriteAndRead<StatElement>(App_Folders.FolderStatistics, App_Folders.FolderStatisticsTemp, $"{App_Folders.UserName_MachineName}.json");
        }

        private static int _inUpdate;
        private static int _inFlush;
        private static readonly object _lock = new object();
        private static readonly TimeSpan ThrottleWindow = TimeSpan.FromMilliseconds(300);
        private static readonly TimeSpan ViewThrottleWindow = TimeSpan.FromMilliseconds(120);
        private static readonly TimeSpan _flushInterval = TimeSpan.FromHours(3.5);

        public static DateTime Now = DateTime.Now;

        private static DateTime _pastDateProcessStat = DateTime.MinValue;
        private static DateTime _pastDateFlush = DateTime.MinValue;
        private static int _hour = 0;
        private static DocStats _pastDocStat = null;
        private static ViewStat _pastViewStat = null;

        // визит на вид (используется только если подключено событие ViewActivated)
        private static ViewStat _viewStat = null;
        private static DocStats _viewDocStat = null;
        private static Document _viewDoc = null;
        private static ElementId _viewId = ElementId.InvalidElementId;
        private static DateTime _viewVisitStart = DateTime.MinValue;
        private static DateTime _pastViewActivate = DateTime.MinValue;
        /// <summary>true, когда кто-то реально вызвал OnViewActivated (подписка на событие включена).</summary>
        private static volatile bool _viewEventActive = false;

        // сеанс работы с документом
        private static DocStats _sessionDocStat = null;
        private static DateTime _sessionStart = DateTime.MinValue;
        private static DateTime _sessionLast = DateTime.MinValue;
        private static int _sessionOps = 0;

        // отложенные изменения модели (если Update вызвали рекурсивно)
        private static readonly object _pendingLock = new object();
        private static ElementChange _pendingChange;
        private static Document _pendingDoc = null;
        private static bool _hasPendingChange = false;

        // ============================================================================
        //  ТОЧКИ ВХОДА
        // ============================================================================

        /// <summary>
        /// Основной вход: действие пользователя в документе.
        /// </summary>
        /// <param name="explicitCommandName">Имя транзакции; null — определить по стеку.</param>
        /// <param name="commandType">Тип события (обычно Invoker).</param>
        /// <param name="change">Изменения модели из DocumentChanged (может отсутствовать).</param>
        /// <param name="changeDoc">Документ, к которому относится change.</param>
        public static void Update(string explicitCommandName = null, EDocStatsOptions commandType = 0,
                                  ElementChange? change = null, Document changeDoc = null)
        {
            if (!SborStat) return;

            // Изменения модели помним всегда, даже если сработает троттлинг или рекурсия.
            if (change.HasValue && !change.Value.IsEmpty)
                RememberChange(changeDoc, change.Value);

            // Пытаемся "занять" флаг: если уже 1 — значит кто-то внутри, выходим
            if (Interlocked.CompareExchange(ref _inUpdate, 1, 0) != 0)
            {
                return;
            }

            try
            {
                lock (_lock)
                {
                    Now = DateTime.Now;
                    _hour = Now.Hour;

                    // Счётчики элементов применяем ДО проверки троттлинга, иначе
                    // «создатель» недосчитается объектов при частых изменениях.
                    DrainPendingChange();

                    if ((Now - _pastDateProcessStat) < ThrottleWindow)
                    {
                        //по времени слишком частые друг за другом идущие изменения - не реагируем
                        return;
                    }
                    _pastDateProcessStat = Now;
                    ProcessStat(explicitCommandName, commandType);
                }

                //запись статистики
                if (Now - _pastDateFlush > _flushInterval)
                {
                    Flush();
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _inUpdate, 0);
            }
        }

        // ============================================================================
        //  ИЗМЕНЕНИЯ МОДЕЛИ (ElementChange)
        // ============================================================================

        private static void RememberChange(Document doc, ElementChange change)
        {
            lock (_pendingLock)
            {
                if (_hasPendingChange && !ReferenceEquals(_pendingDoc, doc))
                {
                    // разные документы в одном пакете — не смешиваем, начинаем заново
                    _pendingChange = change;
                    _pendingDoc = doc;
                    _hasPendingChange = true;
                    return;
                }
                _pendingChange.Add(change);
                _pendingDoc = doc;
                _hasPendingChange = true;
            }
        }

        /// <summary>Переносит накопленные изменения модели в статистику документа.</summary>
        private static void DrainPendingChange()
        {
            ElementChange change;
            Document doc;
            lock (_pendingLock)
            {
                if (!_hasPendingChange) return;
                change = _pendingChange;
                doc = _pendingDoc;
                _pendingChange = new ElementChange();
                _pendingDoc = null;
                _hasPendingChange = false;
            }
            ApplyChange(doc, change);
        }

        private static void ApplyChange(Document doc, ElementChange change)
        {
            if (doc == null || change.IsEmpty) return;
            try
            {
                DocStats docStat = GetOrCreateDocStat(doc, Now);
                if (docStat == null) return;

                docStat.ElementAdded += change.Added;
                docStat.ElementDeleted += change.Deleted;
                docStat.ElementModified += change.Modified;

                if (change.AddedCategories != null && change.AddedCategories.Count > 0)
                {
                    foreach (var kv in change.AddedCategories)
                    {
                        int old;
                        docStat.AddedCategories.TryGetValue(kv.Key, out old);
                        docStat.AddedCategories[kv.Key] = old + kv.Value;
                    }
                    TrimAddedCategories(docStat.AddedCategories);
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        private const int MaxCategoryKeys = 40;
        /// <summary>
        /// Держим в словаре не больше 40 категорий, остальное — «прочее»:
        /// иначе у активного пользователя файл растёт от одних категорий.
        /// </summary>
        private static void TrimAddedCategories(Dictionary<string, int> cats)
        {
            if (cats == null || cats.Count <= MaxCategoryKeys) return;

            var ordered = cats.OrderByDescending(x => x.Value).ToList();
            cats.Clear();
            for (int i = 0; i < MaxCategoryKeys - 1; i++)
                cats[ordered[i].Key] = ordered[i].Value;

            int other = 0;
            for (int i = MaxCategoryKeys - 1; i < ordered.Count; i++)
                other += ordered[i].Value;
            if (other > 0)
            {
                int old;
                cats.TryGetValue("прочее", out old);
                cats["прочее"] = old + other;
            }
        }

        /// <summary>
        /// Собирает ElementChange из аргументов DocumentChanged. Разбор по категориям
        /// ограничен (MaxCategoryScan), чтобы не тормозить массовые операции.
        /// </summary>
        public static ElementChange BuildChange(Document doc,
            ICollection<ElementId> added, ICollection<ElementId> deleted, ICollection<ElementId> modified)
        {
            var change = new ElementChange();
            if (added != null) change.Added = added.Count;
            if (deleted != null) change.Deleted = deleted.Count;
            if (modified != null) change.Modified = modified.Count;

            if (!CollectElementCategories || doc == null || added == null || added.Count == 0)
                return change;
            if (added.Count > MaxCategoryScan * 5) return change;   // массовая операция — не разбираем

            Dictionary<string, int> cats = null;
            int scanned = 0;
            foreach (ElementId id in added)
            {
                if (scanned++ >= MaxCategoryScan) break;
                string key = null;
                try
                {
                    Element el = doc.GetElement(id);
                    if (el != null && el.Category != null)
                    {
                        try { key = el.Category.BuiltInCategory.ToString(); }
                        catch { key = el.Category.Name; }
                    }
                }
                catch { }
                if (string.IsNullOrEmpty(key)) key = "без категории";

                if (cats == null) cats = new Dictionary<string, int>(StringComparer.Ordinal);
                int v;
                cats.TryGetValue(key, out v);
                cats[key] = v + 1;
            }
            change.AddedCategories = cats;
            return change;
        }

        // ============================================================================
        //  ОСНОВНАЯ ОБРАБОТКА КОМАНДЫ
        // ============================================================================

        private static void ProcessStat(string explicitCommandName, EDocStatsOptions commandType)
        {
            //запись статистики
            string key = explicitCommandName ?? GetCallerName(commandType);
            if (string.IsNullOrEmpty(key))
            {
                return;
            }
            key = StatTaxonomy.Canonical(key);

            if (commandType == EDocStatsOptions.CloseRevit)
            {
                //так как документ к тому времени бывает == null;
                if (_pastDocStat != null)
                {
                    _pastDocStat.CloseRevit = true;
                    _pastDocStat.LastSeen = Now;
                }
                CloseSession(Now);
                CloseViewVisit(Now);
                return;
            }
            // ActiveUIDocument == null — штатная ситуация (между документами,
            // в событиях открытия/закрытия). Не считаем её ошибкой.
            if (!RevitAPI.IsInitialized) return;
            UIDocument uidoc = RevitAPI.UiApplication.ActiveUIDocument;
            if (uidoc == null) return;
            Document doc = uidoc.Document;
            if (doc == null) return;
            DocStats docStat = GetOrCreateDocStat(doc, Now);
            if (docStat == null) return;

            ProcessWriterDocStat(docStat, key, commandType);//статистика всего документа для пользователя
            ProcessWriterViewStat(docStat, doc, uidoc, key);//статистика по виду
        }

        /// <summary>Находит (или создаёт) запись текущего дня и документа.</summary>
        private static DocStats GetOrCreateDocStat(Document doc, DateTime now)
        {
            if (doc == null) return null;

            DocumentInfo info = RevitAPIDoc.GetDocumentInfo(doc);
            if (info == null) return null;
            string pathDoc = info.GetPathKey();
            if (string.IsNullOrEmpty(pathDoc)) return null;

            DateTime dateDay = now.Date;
            Dictionary<string, DocStats> docStats;
            if (!_statElement.DictDateDocStats.TryGetValue(dateDay, out docStats))
            {
                docStats = new Dictionary<string, DocStats>();
                _statElement.DictDateDocStats[dateDay] = docStats;
            }

            DocStats docStat;
            if (!docStats.TryGetValue(pathDoc, out docStat))
            {
                docStat = new DocStats
                {
                    FirstSeen = now,
                    Name = info.Name,
                    Guid = info.ProjectUniqueId,
                    CreationGUID = info.CreationGuid,
                    Warnings = info.WarningsCount,
                };
                docStats[pathDoc] = docStat;
            }

            return docStat;
        }

        private const int _secondsRazbrosTimeCommandMax = 20;
        private const double _kratProstoiTime = 3.0;//во сколько раз больше по времени между командами чтобы считать за простой

        private static void ProcessWriterDocStat(DocStats docStat, string key, EDocStatsOptions commandType)
        {
            //запись характеристик документа
            if (ReferenceEquals(_pastDocStat, docStat))
            {
                double stepTime = (Now - docStat.LastSeen).TotalSeconds;
                if (stepTime < 0)
                {
                    stepTime = 0;
                }

                if (stepTime > MaxGapSeconds)
                {
                    // Долгая пауза: это не работа, а простой. Сеанс закрываем —
                    // иначе «сеанс» растянется на обед и на ночь.
                    docStat.TotalProstoiSeconds += stepTime;
                    CloseSession(Now);
                    StartSession(docStat, Now);
                }
                else
                {
                    double asp = docStat.AverSecondsBetweenCommands;
                    bool pause = asp > 0 && stepTime > _kratProstoiTime * asp;
                    bool firstMeasurement = asp <= 0;

                    if (pause || (firstMeasurement && stepTime > _kratProstoiTime * 60))
                        docStat.TotalProstoiSeconds += stepTime;   // пауза, но сеанс не бросаем
                    else
                        docStat.TotalWorkSeconds += stepTime;

                    if (firstMeasurement)
                    {
                        // самое первое измерение по документу
                        docStat.AverSecondsBetweenCommands = stepTime;
                        docStat.CountAverOps = 1;
                    }
                    else if (!pause && stepTime < asp + _secondsRazbrosTimeCommandMax &&
                             docStat.CountAverOps < int.MaxValue)
                    {
                        // Среднее обновляем только по «нормальным» интервалам:
                        // выбросы (переключился на почту, ушёл на обед) его не портят.
                        int n = docStat.CountAverOps;
                        docStat.AverSecondsBetweenCommands = (asp * n + stepTime) / (n + 1);
                        docStat.CountAverOps = n + 1;
                    }
                }
            }
            else
            {
                // другой документ/день — новый сеанс
                CloseSession(Now);
                _pastViewStat = null;//сбрасываем вид: в другом документе свои виды
                _pastDocStat = docStat;
                docStat.CountActiveDoc++;
                StartSession(docStat, Now);
            }

            //всегда может оказаться последним сеансом
            docStat.LastSeen = Now;
            docStat.TotalOps++;                                   // ← общий счётчик действий
            _sessionOps++;

            if (string.IsNullOrEmpty(docStat.FirstCommand)) docStat.FirstCommand = key;
            docStat.LastCommand = key;

            EStatActivity activity = StatTaxonomy.Classify(key);
            string actKey = activity.ToString();
            int actHits;
            docStat.ActivityHits.TryGetValue(actKey, out actHits);
            docStat.ActivityHits[actKey] = actHits + 1;

            // разрез по именам команд
            int cmdHits;
            docStat.CommandHits.TryGetValue(key, out cmdHits);
            docStat.CommandHits[key] = cmdHits + 1;

            //почасовая характеристика для оценки
            (int cliks, double time) cmdHitsH;
            docStat.CommandHitsHours.TryGetValue(_hour, out cmdHitsH);
            docStat.CommandHitsHours[_hour] = (cmdHitsH.cliks + 1, cmdHitsH.time);

            if (commandType != 0)
            {
                switch (commandType)
                {
                    case (EDocStatsOptions.OnDocumentSaved):
                        docStat.SaveCount++;
                        docStat.LastSaveSeconds = InvokersHistory.SecondSaveModel;
                        docStat.LastSave = DateTime.Now;
                        break;
                    case (EDocStatsOptions.OnDocumentSynchronized):
                        docStat.SyncCount++;
                        docStat.LastSaveSeconds = InvokersHistory.SecondSinhronModel;
                        docStat.LastSync = DateTime.Now;
                        docStat.MaxSyncSeconds = Math.Max(docStat.MaxSyncSeconds, InvokersHistory.SecondSinhronModel);
                        break;
                    case (EDocStatsOptions.CloseRevit):
                        docStat.CloseRevit = true;
                        break;
                    default:
                        break;
                }
            }
        }

        // ============================================================================
        //  СЕАНСЫ
        // ============================================================================

        private static void StartSession(DocStats docStat, DateTime now)
        {
            _sessionDocStat = docStat;
            _sessionStart = now;
            _sessionLast = now;
            _sessionOps = 0;
        }
        private static void CloseSession(DateTime now)
        {
            if (_sessionDocStat == null) return;

            double seconds = (now - _sessionStart).TotalSeconds;
            if (seconds < 0) seconds = 0;

            _sessionDocStat.SessionCount++;
            if (_sessionOps < EmptySessionOps) _sessionDocStat.EmptySessionCount++;
            else if (_sessionOps < ShortSessionOps) _sessionDocStat.ShortSessionCount++;

            _sessionDocStat.TotalSessionSeconds += seconds;
            if (seconds > _sessionDocStat.MaxSessionSeconds)
                _sessionDocStat.MaxSessionSeconds = seconds;

            _sessionDocStat = null;
            _sessionOps = 0;
        }

        // ============================================================================
        //  СТАТИСТИКА ПО ВИДУ
        // ============================================================================

        private const string None = "None";

        private static void ProcessWriterViewStat(DocStats docStat, Document doc, UIDocument uiDoc, string key)
        {
            //запись характеристик вида
            View activeView = uiDoc.ActiveView;
            if (activeView == null) return;

            string viewName = activeView.Name;
            if (string.IsNullOrEmpty(viewName)) viewName = None;

            //добавка активного вида для статистики оч полезно знать сколько времени надо для создания вида и тд
            if (!docStat.ActiveViews.TryGetValue(viewName, out var viewData) || viewData == null)
            {
                int viewIntId;
                try { viewIntId = (int)activeView.Id.Value; } catch { viewIntId = 0; }
                viewData = new ViewStat
                {
                    NameView = viewName,
                    ViewId = viewIntId,
                    FirstSeen = Now,
                    LastSeen = Now,
                };
                docStat.ActiveViews[viewName] = viewData;
            }

            // Если событие ViewActivated НЕ подключено — считаем переключения здесь,
            // по разнице активного вида между двумя командами. Это та же методика,
            // по которой собраны все прошлые данные, поэтому сравнение остаётся корректным.
            // Минус: переключение без последующего изменения модели не попадёт в счётчик.
            if (!_viewEventActive)
            {
                if (!ReferenceEquals(_pastViewStat, viewData))
                {
                    viewData.CountActiveView++;
                    _pastViewStat = viewData;
                }
                else if (viewData.LastSeen != default(DateTime))
                {
                    double step = (Now - viewData.LastSeen).TotalSeconds;
                    if (step > 0 && step <= MaxGapSeconds)
                    {
                        viewData.TotalWorkSeconds += step;
                        if (step > viewData.MaxVisitSeconds) viewData.MaxVisitSeconds = step;
                    }
                }
            }

            viewData.TotalOps++;
            viewData.LastSeen = Now;

            (int cliks, double time) cmdHitsH;
            viewData.CommandHitsHours.TryGetValue(_hour, out cmdHitsH);
            viewData.CommandHitsHours[_hour] = (cmdHitsH.cliks + 1, cmdHitsH.time);

            // Привязка вида к листу — один раз на вид, а не на каждое действие.
            if (!viewData.SheetLookupTried)
            {
                viewData.SheetLookupTried = true;
                TryBindViewToSheet(viewData, activeView, doc);
            }
        }

        /// <summary>
        /// ОПЦИОНАЛЬНО: точные визиты на вид. Вызывать из подписки на
        /// UIApplication.ViewActivated, если нужна настоящая длительность визита.
        /// Пока подписки нет — метод не вызывается и ничего не стоит.
        /// При первом вызове счётчики переключений переходят на этот источник,
        /// и оценка по командам отключается, чтобы не было двойного счёта.
        /// </summary>
        public static void OnViewActivated(Document doc, View view)
        {
            if (!SborStat || doc == null || view == null) return;

            try
            {
                DateTime now = DateTime.Now;
                if ((now - _pastViewActivate) < ViewThrottleWindow) return;
                if (ReferenceEquals(doc, _viewDoc) && view.Id == _viewId)
                {
                    // тот же вид (событие приходит и на диалоги/перерисовки)
                    _pastViewActivate = now;
                    if (_viewStat != null && now > _viewStat.LastSeen) _viewStat.LastSeen = now;
                    return;
                }
                _pastViewActivate = now;
                _viewEventActive = true;

                DocStats docStat;
                lock (_lock)
                {
                    docStat = GetOrCreateDocStat(doc, now);
                }
                if (docStat == null) return;

                string viewName = string.IsNullOrEmpty(view.Name) ? None : view.Name;

                lock (_lock)
                {
                    // 1. Закрываем предыдущий визит
                    CloseViewVisit(now);

                    // 2. Открываем новый
                    ViewStat viewStat;
                    if (!docStat.ActiveViews.TryGetValue(viewName, out viewStat) || viewStat == null)
                    {
                        int viewIntId;
                        try { viewIntId = (int)view.Id.Value; } catch { viewIntId = 0; }
                        viewStat = new ViewStat
                        {
                            NameView = viewName,
                            ViewId = viewIntId,
                            FirstSeen = now,
                            LastSeen = now,
                        };
                        docStat.ActiveViews[viewName] = viewStat;
                    }

                    viewStat.CountActiveView++;
                    viewStat.LastSeen = now;
                    _viewStat = viewStat;
                    _viewDocStat = docStat;
                    _viewDoc = doc;
                    _viewId = view.Id;
                    _viewVisitStart = now;
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        private static void CloseViewVisit(DateTime now)
        {
            if (_viewStat == null || _viewDocStat == null) return;

            double seconds = (now - _viewVisitStart).TotalSeconds;
            if (seconds < 0) seconds = 0;
            if (seconds > MaxViewVisitSeconds) seconds = MaxViewVisitSeconds;

            _viewStat.TotalWorkSeconds += seconds;
            if (seconds > _viewStat.MaxVisitSeconds) _viewStat.MaxVisitSeconds = seconds;
            if (seconds < ShortViewVisitSeconds) _viewStat.VisitsShort++;
            else if (seconds > LongViewVisitSeconds) _viewStat.VisitsLong++;

            if (seconds < ShortViewVisitSeconds) _viewDocStat.ViewVisitShort++;
            else if (seconds > LongViewVisitSeconds) _viewDocStat.ViewVisitLong++;
            if (seconds > _viewDocStat.MaxViewVisitSeconds)
                _viewDocStat.MaxViewVisitSeconds = seconds;

            _viewStat = null;
            _viewDocStat = null;
        }

        /// <summary>
        /// Пытается понять, на каком листе размещён вид. Дорогой перебор Viewport'ов
        /// выполняется ровно один раз для вида.
        /// </summary>
        private static void TryBindViewToSheet(ViewStat viewData, View activeView, Document doc)
        {
            if (!string.IsNullOrEmpty(viewData.NameSheet) && viewData.NameSheet != None) return;

            try
            {
                string sheetName = None;
                string sheetNum = None;
                int sheetId = 0;

                ViewSheet sheet = activeView as ViewSheet;
                if (sheet != null)
                {
                    if (!string.IsNullOrEmpty(sheet.Name)) sheetName = sheet.Name;
                    if (!string.IsNullOrEmpty(sheet.SheetNumber)) sheetNum = sheet.SheetNumber;
                    sheetId = (int)activeView.Id.Value;
                }
                else
                {
                    var param = activeView.get_Parameter(BuiltInParameter.VIEWPORT_SHEET_NAME);
                    if (param != null && param.HasValue)
                    {
                        string n = param.AsString();
                        if (!string.IsNullOrEmpty(n)) sheetName = n;

                        var numParam = activeView.get_Parameter(BuiltInParameter.VIEWPORT_SHEET_NUMBER);
                        if (numParam != null && numParam.HasValue)
                        {
                            string num = numParam.AsString();
                            if (!string.IsNullOrEmpty(num)) sheetNum = num;
                        }

                        Viewport vp = new FilteredElementCollector(doc)
                            .OfClass(typeof(Viewport))
                            .Cast<Viewport>()
                            .FirstOrDefault(v => v.ViewId == activeView.Id);

                        if (vp != null)
                        {
                            ElementId sheetElemId = vp.SheetId;
                            sheetId = (int)sheetElemId.Value;

                            ViewSheet owner = doc.GetElement(sheetElemId) as ViewSheet;
                            if (owner != null)
                            {
                                if (!string.IsNullOrEmpty(owner.Name)) sheetName = owner.Name;
                                if (!string.IsNullOrEmpty(owner.SheetNumber)) sheetNum = owner.SheetNumber;
                            }
                        }
                        else
                        {
                            sheetId = (int)activeView.Id.Value;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(sheetName) && sheetName != None)
                {
                    viewData.DateInSheet = Now;
                    viewData.NumSheet = sheetNum;
                    viewData.NameSheet = sheetName;
                    viewData.IdSheet = sheetId;
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
        }

        // ============================================================================
        //  ЗАПИСЬ
        // ============================================================================

        /// <summary>
        /// Записывает накопленное на диск. Сам ввод-вывод выполняется ВНЕ lock,
        /// поэтому интерфейс Revit не ждёт диск. При неудаче данные возвращаются в буфер.
        /// </summary>
        public static void Flush()
        {
            //при закрытии ревита эта команда вызывается напрямую
            if (Interlocked.CompareExchange(ref _inFlush, 1, 0) != 0) return;
            try
            {
                InitializationWriteAndRead();
                if (writeAndRead == null) { AppErrors.LogError(new Exception("InitializationWriteAndRead()")); return; }

                StatElement snapshot;
                lock (_lock)
                {
                    Now = DateTime.Now;      // дата могла смениться, пока данные копились
                    DrainPendingChange();
                    CloseSession(Now);
                    CloseViewVisit(Now);

                    _pastDateFlush = DateTime.Now;
                    if (_statElement.Count() == 0) return;

                    snapshot = _statElement;
                    // в файл пишем дату сборки плагина, которым работаем СЕЙЧАС
                    snapshot.ApplyCurrentVersion();
                    _statElement = NewStatElement();

                    _pastDocStat = null;
                    _pastViewStat = null;
                }

                bool ok = writeAndRead.Flush(snapshot);
                if (ok)
                {
                    _statElement.WriteStats.Add(writeAndRead.LastSerializeMs, writeAndRead.LastIoMs);
                }
                else
                {
                    // запись не удалась — возвращаем данные в буфер, чтобы не потерять
                    lock (_lock)
                    {
                        _statElement.Merge(snapshot);
                    }
                }

                UpdaterCheck.GetResult();

                // ошибки тоже выгружаем
                AppErrors.FlushErrorsToLog();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _inFlush, 0);
            }
        }

        // ============================================================================
        //  ОПРЕДЕЛЕНИЕ ИМЕНИ КОМАНДЫ
        // ============================================================================

        /// <summary>
        /// Пытается определить, кто вызвал Update, по стеку.
        /// Идём по кадрам и ищем первый «наш» тип: жёсткий frames[4] возвращал null
        /// при другой вложенности, и действие молча терялось.
        /// </summary>
        private static string GetCallerName(EDocStatsOptions commandType)
        {
            try
            {
                var st = new StackTrace(false);
                var frames = st.GetFrames();
                if (frames == null) return null;

                for (int i = 2; i < frames.Length; i++)   // 0..1 — сам StatUsers
                {
                    var method = frames[i].GetMethod();
                    if (method == null || method.DeclaringType == null) continue;

                    Type type = method.DeclaringType;
                    string ns = type.Namespace ?? string.Empty;
                    if (!ns.StartsWith("Reinforcement", StringComparison.Ordinal)) continue;
                    if (type == typeof(StatUsers)) continue;
                    if (method.Name.StartsWith("<", StringComparison.Ordinal)) continue;  // лямбда

                    return type.Name + "." + method.Name;
                }

                // Резерв: историческое поведение (frames[3]/[4]).
                for (int i = 3; i <= 4 && i < frames.Length; i++)
                {
                    var method = frames[i].GetMethod();
                    if (method != null && method.DeclaringType != null)
                        return method.DeclaringType.Name + "." + method.Name;
                }
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
            }
            return null;
        }
    }
}
