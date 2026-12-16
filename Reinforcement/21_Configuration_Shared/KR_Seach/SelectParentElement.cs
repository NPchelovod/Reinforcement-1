using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using static Reinforcement.SearchUtils;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public class SelectParentElement : IExternalCommand
    {
        internal static readonly List<ElementSearchSession> Sessions = new List<ElementSearchSession>();

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            RevitAPI.Initialize(commandData);
            Document doc = RevitAPI.Document;
            UIApplication uiApp = commandData.Application;

            CloseInvalidSessions();

            ElementSearchSession session = Sessions.FirstOrDefault(s => s.Document.Equals(doc));
            if (session == null)
            {
                session = new ElementSearchSession(doc, uiApp);
                Sessions.Add(session);
            }

            // Если перед командой что-то выделено — окно сразу ставит галочку
            // «Взять параметры для поиска из выделенного».
            session.OpenWindow(uiApp.MainWindowHandle, HasSelection(uiApp));
            return Result.Succeeded;
        }

        internal static void CloseInvalidSessions()
        {
            foreach (var closed in Sessions.Where(s => s.Document == null || !s.Document.IsValidObject).ToList())
                closed.CloseWindow();
        }

        /// <summary>Есть ли в модели хотя бы один выделенный элемент.</summary>
        private static bool HasSelection(UIApplication uiApp)
        {
            try
            {
                ICollection<ElementId> selected = uiApp?.ActiveUIDocument?.Selection.GetElementIds();
                return selected != null && selected.Count > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    // ===================================================================
    //  Сессия документа
    // ===================================================================
    internal sealed class ElementSearchSession
    {
        public Document Document { get; }
        public UIApplication UiApp { get; }
        public ExternalEvent ExternalEvent { get; private set; }
        public SearchHandler Handler { get; private set; }
        public SearchWindow Window { get; private set; }
        public List<ElementId> LastFoundIds { get; } = new List<ElementId>();

        /// <summary>Сводка последнего поиска (без обращения к Revit API при выгрузке).</summary>
        public SearchBuckets LastBuckets { get; set; }

        public ElementSearchSession(Document doc, UIApplication uiApp)
        {
            Document = doc;
            UiApp = uiApp;
        }

        /// <summary>Поднять следующее событие после обработки ввода в окне.</summary>
        public void RequestNextBatch(SearchHandler handler)
        {
            Window?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Handler != handler || !handler.IsRunning) return;
                if (!TryRaise()) handler.CannotContinue();
            }), DispatcherPriority.Background);
        }

        public void OpenWindow(IntPtr owner, bool takeParamsFromSelection = false)
        {
            if (Window != null)
            {
                if (Window.WindowState == WindowState.Minimized)
                    Window.WindowState = WindowState.Normal;

                Window.PresetFromSelection(takeParamsFromSelection);
                Window.Activate();
                return;
            }

            try
            {
                Handler = new SearchHandler(this);
                ExternalEvent = ExternalEvent.Create(Handler);

                Window = new SearchWindow(this);
                Window.Title += " — " + Document.Title;
                new WindowInteropHelper(Window).Owner = owner;
                Window.Closed += (s, e) => ReleaseWindow();
                Window.PresetFromSelection(takeParamsFromSelection);
                Window.Show();
            }
            catch
            {
                ReleaseWindow();
                throw;
            }
        }

        private void ReleaseWindow()
        {
            var externalEvent = ExternalEvent;
            Window = null;
            ExternalEvent = null;
            Handler = null;
            SelectParentElement.Sessions.Remove(this);
            if (externalEvent == null) return;
            try { externalEvent.Dispose(); }
            catch (Exception ex) { AppErrors.LogError(ex); }
        }

        public void CloseWindow()
        {
            if (Window == null) ReleaseWindow();
            else Window.Close();
        }

        public bool RunSearch(SearchRequest request)
        {
            if (Handler == null || Handler.HasPendingAction) return false;
            Handler.ResetCancel();
            Handler.PendingRequest = request;
            if (TryRaise()) return true;
            Handler.PendingRequest = null;
            return false;
        }
        /// <summary>
        /// Попросить текущий поиск остановиться.
        /// Возвращает true, если обработчик существует (запрос доставлен).
        /// </summary>
        public bool CancelSearch()
        {
            if (Handler == null) return false;
            Handler.RequestCancel();
            return true;
        }
        public bool RunReadSelection()
        {
            if (Handler == null || Handler.HasPendingAction) return false;
            Handler.PendingReadSelection = true;
            if (TryRaise()) return true;
            Handler.PendingReadSelection = false;
            return false;
        }

        /// <summary>
        /// Повторно выделить найденные элементы по Id и перейти на их вид.
        /// Нужно, когда после перехода по видам выделение слетело.
        /// </summary>
        public bool RunShow()
        {
            if (Handler == null || Handler.HasPendingAction) return false;

            Handler.PendingShow = true;
            if (TryRaise()) return true;
            Handler.PendingShow = false;
            return false;
        }

        /// <summary>
        /// Собрать данные для Excel. Чтение параметров выполняется в ExternalEvent
        /// (в контексте Revit), а запись файла — уже в окне, без обращения к API.
        /// </summary>
        public bool RunExport(ElementExportRequest request)
        {
            if (Handler == null || Handler.HasPendingAction) return false;

            Handler.PendingExport = request;
            if (TryRaise()) return true;
            Handler.PendingExport = null;
            return false;
        }

        public bool RunNavigation(SearchViewsRequest request)
        {
            if (Handler == null || Handler.HasPendingAction) return false;
            Handler.PendingNavigation = request;
            if (TryRaise()) return true;
            Handler.PendingNavigation = null;
            return false;
        }

        private bool TryRaise()
        {
            if (ExternalEvent == null) return false;
            try
            {
                ExternalEventRequest status = ExternalEvent.Raise();
                return status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return false;
            }
        }
    }

    // ===================================================================
    //  Запрос и результат поиска
    // ===================================================================
    internal sealed class SearchRequest
    {
        public string FamilyName;
        public string TypeName;

        // ---- именованные фильтры: можно задать несколько сразу, условия складываются по «И»
        public string Section;
        public string ElementMark;
        public string Mark;

        /// <summary>«• Тип элемента» — подстрока в значении параметра.</summary>
        public string TypeElement;

        /// <summary>
        /// Какие из именованных фильтров включены галочками в панели «Фильтры».
        /// Снятая галочка = фильтр не применяется, даже если в поле есть текст.
        /// </summary>
        public bool SectionEnabled = true;
        public bool ElementMarkEnabled = true;
        public bool MarkEnabled = true;
        public bool TypeElementEnabled = true;
        public bool ConstructionMarkEnabled = true;

        /// <summary>По умолчанию галочка снята — как и в окне.</summary>
        public bool LastAuthorEnabled;

        /// <summary>По умолчанию галочка снята — как и в окне.</summary>
        public bool AdskNoteEnabled;

        /// <summary>По умолчанию галочка снята — как и в окне.</summary>
        public bool CommentsEnabled;

        /// <summary>«◦ Марка конструкции» — подстрока в значении параметра.</summary>
        public string ConstructionMark;

        /// <summary>«ЕС_Посл Автор» — подстрока в значении параметра (последний автор).</summary>
        public string LastAuthor;

        /// <summary>«ADSK_Примечание» — подстрока в значении параметра («содержит»).</summary>
        public string AdskNote;

        /// <summary>«Комментарии» (ALL_MODEL_INSTANCE_COMMENTS) — подстрока («содержит»).</summary>
        public string Comments;

        /// <summary>«• Учет в спецификации»: null — все, true — только «да», false — только «нет».</summary>
        public bool? IncludeInSpec;

        /// <summary>Дополнительный фильтр по любому параметру (имя + значение, «содержит»).</summary>
        public string ParameterName;
        public string ParameterValue;

        /// <summary>Второй дополнительный фильтр по любому параметру (условия складываются).</summary>
        public string ParameterName2;
        public string ParameterValue2;

        public bool CurrentViewOnly;
        public bool CurrentSheetOnly;

        /// <summary>
        /// true — имя семейства сравнивать по префиксу: «Кубик_Перекрытие»
        /// найдёт «Кубик_Перекрытие_А», «Кубик_Перекрытие_Б» и т. п.
        /// </summary>
        public bool NameStartsWith;

        /// <summary>true — имя типа (типоразмера) сравнивать по префиксу.</summary>
        public bool TypeNameStartsWith;

        /// <summary>Вернуть текущее выделение как результат (для строк спецификаций).</summary>
        public bool FromSelectionOnly;

        /// <summary>
        /// «Ввод вручную»: ничего не выделяем, ищем по введённым полям
        /// (семейство, тип, фильтры). Просто информативный флаг для отчёта.
        /// </summary>
        public bool ManualInput;

        /// <summary>
        /// Ограничить поиск одной категорией. Заполняется, когда параметры взяты
        /// из выделенного элемента: тогда незачем перебирать всю модель.
        /// <see cref="BuiltInCategory.INVALID"/> — не ограничивать.
        /// </summary>
        public BuiltInCategory Category = BuiltInCategory.INVALID;

        public static SearchRequest FromSelection()
            => new SearchRequest { FromSelectionOnly = true };
    }

    /// <summary>Что удалось прочитать из выделенного элемента.</summary>
    internal sealed class SelectionParams
    {
        public string Family = "";
        public string Type = "";
        public string Section = "";
        public string ElementMark = "";
        public string Mark = "";
        public string ConstructionMark = "";

        /// <summary>Категория выделенного элемента — ею можно сузить весь поиск.</summary>
        public BuiltInCategory Category = BuiltInCategory.INVALID;
    }

    internal sealed class SearchResult
    {
        public List<ElementId> Ids = new List<ElementId>();
        public string Report;

        /// <summary>Готовые группы «лист → вид → семейство/тип» для отчёта и окна выгрузки.</summary>
        public SearchBuckets Buckets;
    }

    // ===================================================================
    //  ExternalEvent-обработчик
    // ===================================================================
    internal sealed class SearchHandler : IExternalEventHandler
    {
        private readonly ElementSearchSession _session;
        public SearchRequest PendingRequest;
        public ElementExportRequest PendingExport;
        public bool PendingShow;
        public bool PendingReadSelection;
        public SearchViewsRequest PendingNavigation;
        public bool HasPendingAction => IsRunning || PendingRequest != null || PendingExport != null ||
            PendingShow || PendingReadSelection || PendingNavigation != null;
        private volatile bool _cancelRequested;
        public void RequestCancel() => _cancelRequested = true;
        public void ResetCancel() => _cancelRequested = false;
        public bool IsCancelled => _cancelRequested;
        public SearchHandler(ElementSearchSession session) { _session = session; }

        public void Execute(UIApplication app)
        {
            if (_session.Handler != this) return;

            if (IsRunning)
            {
                ContinueRun();
                return;
            }

            var request = PendingRequest;
            var export = PendingExport;
            bool show = PendingShow;
            bool readSelection = PendingReadSelection;
            var navigation = PendingNavigation;
            PendingNavigation = null;
            PendingRequest = null;
            PendingExport = null;
            PendingShow = false;
            PendingReadSelection = false;

            if (readSelection)
            {
                ReadSelection(app.ActiveUIDocument);
                return;
            }
            if (export != null)
            {
                CollectExport(export);
                return;
            }
            if (show)
            {
                ShowFoundElements(app.ActiveUIDocument);
                return;
            }
            if (navigation != null)
            {
                Navigate(app.ActiveUIDocument, navigation);
                return;
            }
            if (request == null) return;

            if (!_session.Document.Equals(app.ActiveUIDocument?.Document))
            {
                _session.Window?.ShowStatus("Активируйте модель, для которой открыто это окно поиска.");
                return;
            }

            // «Взять только выделенное» — один быстрый шаг, порции не нужны
            if (_cancelRequested)
            {
                _session.Window?.ShowStatus("Поиск отменён.");
                return;
            }
            if (request.FromSelectionOnly)
            {
                try { ApplyResult(SearchFromSelection(_session.Document, app.ActiveUIDocument)); }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    _session.Window?.ShowStatus("Ошибка чтения выделения: " + ex.Message);
                }
                return;
            }

            _run = new SearchRun { Request = request };
            ContinueRun();
        }

        /// <summary>
        /// Выполнить очередную порцию и вернуть управление окну.
        /// </summary>
        private void ContinueRun()
        {
            if (_run == null) return;

            if (_cancelRequested)
            {
                FinishRun(cancelled: true);
                return;
            }

            bool more;
            try
            {
                more = StepRun();
            }
            catch (OperationCanceledException)
            {
                FinishRun(cancelled: true);
                return;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                FinishRun(cancelled: false, error: "Ошибка поиска: " + ex.Message);
                return;
            }

            if (more)
            {
                if (_run.Stage == ESearchStage.Buckets)
                    _session.Window?.UpdateProgress(_run.BucketIndex, _run.Matched.Count, true);
                else
                    _session.Window?.UpdateProgress(_run.CandidateIndex, _run.Candidates.Count, false);

                _session.RequestNextBatch(this);
                return;
            }

            FinishRun(cancelled: false);
        }

        public void CannotContinue()
            => FinishRun(cancelled: _cancelRequested, error: "Revit не принял следующую порцию поиска. Повторите поиск.");

        /// <summary>Закончить поиск: отмена, ошибка или готовый результат.</summary>
        private void FinishRun(bool cancelled, string error = null)
        {
            SearchRun run = _run;
            _run = null;

            if (run == null) return;

            if (cancelled)
            {
                _session.Window?.ShowStatus("Поиск отменён.");
                return;
            }

            if (!string.IsNullOrEmpty(error))
            {
                _session.Window?.ShowStatus(error);
                return;
            }

            ApplyResult(BuildResult(run));
        }

        /// <summary>Показать результат: выделить найденное в модели и обновить окно.</summary>
        private void ApplyResult(SearchResult result)
        {
            if (result == null) return;

            _session.LastFoundIds.Clear();
            _session.LastFoundIds.AddRange(result.Ids);
            _session.LastBuckets = result.Buckets;

            UIDocument uidoc = _session.UiApp?.ActiveUIDocument;
            bool canSelect = _session.Document.Equals(uidoc?.Document);
            if (canSelect && result.Ids.Count > 0)
            {
                try { uidoc.Selection.SetElementIds(result.Ids); }
                catch (Exception ex) { AppErrors.LogError(ex); }
            }

            _session.Window?.UpdateReport(result.Report, result.Ids.Count, canSelect ? null :
                "Активируйте модель, чтобы выделить результат.");
        }

        /// <summary>
        /// Выделить ранее найденные элементы по Id и показать их на виде.
        /// Если элементы уже удалены — они тихо выпадают из списка.
        /// </summary>
        private void ShowFoundElements(UIDocument uidoc)
        {
            try
            {
                Document doc = _session.Document;
                if (doc == null || !doc.Equals(uidoc?.Document))
                {
                    _session.Window?.ShowStatus("Активируйте модель, для которой открыто это окно поиска.");
                    return;
                }

                // отбрасываем удалённые элементы, чтобы Selection не упал
                var ids = new List<ElementId>();
                foreach (ElementId id in _session.LastFoundIds)
                {
                    if (id == null) continue;
                    if (doc.GetElement(id) == null) continue;
                    ids.Add(id);
                }

                _session.LastFoundIds.Clear();
                _session.LastFoundIds.AddRange(ids);

                if (ids.Count == 0)
                {
                    _session.Window?.ShowDone(0, 0, null);
                    return;
                }

                // 1) Если на текущем виде что-то из найденного есть — не уводим
                //    пользователя с вида: выделяем и приближаем здесь же.
                View activeView = uidoc.ActiveView;
                var inView = GetResultIdsOnView(doc, activeView, ids);

                if (inView.Count > 0)
                {
                    uidoc.Selection.SetElementIds(inView);

                    try { uidoc.ShowElements(inView); }
                    catch (Exception ex) { AppErrors.LogError(ex); }

                    _session.Window?.ShowDone(inView.Count, ids.Count, activeView?.Name);
                    return;
                }

                // 2) На текущем виде найденного нет — переходим на вид первого элемента.
                try
                {
                    uidoc.ShowElements(ids);
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    try { uidoc.ShowElements(ids[0]); }
                    catch (Exception inner) { AppErrors.LogError(inner); }
                }

                View newView = uidoc.ActiveView;
                var inNewView = GetResultIdsOnView(doc, newView, ids);
                if (inNewView.Count > 0) uidoc.Selection.SetElementIds(inNewView);
                _session.Window?.ShowDone(inNewView.Count, ids.Count, newView?.Name);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                _session.Window?.ShowStatus("Не удалось показать найденные элементы.");
            }
        }

        private void Navigate(UIDocument uiDoc, SearchViewsRequest request)
        {
            if (!_session.Document.Equals(uiDoc?.Document))
            {
                _session.Window?.ShowNavigationResult("Активируйте модель, для которой открыто это окно поиска.");
                return;
            }

            try
            {
                string message = ElementViewNavigation.Navigate(uiDoc, request, out var rowViews);
                _session.Window?.ShowNavigationResult(message, rowViews);
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                _session.Window?.ShowNavigationResult("Не удалось выполнить переход или выделение. " + error.Message);
            }
        }

        private static ICollection<ElementId> GetResultIdsOnView(Document doc, View view, ICollection<ElementId> ids)
        {
            if (view == null) return Array.Empty<ElementId>();
            using (var collector = CollectOnView(doc, view.Id))
                return collector.WherePasses(new ElementIdSetFilter(ids)).ToElementIds();
        }

        /// <summary>Сбор подробных данных для Excel — в контексте Revit.</summary>
        private void CollectExport(ElementExportRequest request)
        {
            if (request == null) return;

            try
            {
                // Выгрузка читает те же параметры через общий кэш. Между поиском и
                // выгрузкой модель могли править — начинаем с чистого кэша.
                ParameterCache.For(_session.Document)?.Clear();

                if (request.IsCsv)
                {
                    _session.Window?.CsvReady(BuildCsv(_session.Document, request.Ids), request.FileName);
                    return;
                }

                List<ExportElementOnSheetExcell> sheets =
                    ElementExcelExport.BuildSheets(_session.Document, request.Ids, request.Options);

                _session.Window?.ExportReady(sheets, request.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                _session.Window?.ExportFailed("Не удалось собрать данные:\r\n" + ex.Message, request.IsCsv ? "CSV" : "Excel");
            }
        }

        private static string BuildCsv(Document doc, IEnumerable<ElementId> ids)
        {
            var csv = new StringBuilder();
            csv.AppendLine("ElementId,UniqueId,Category,Family,Type,Mark,OwnerViewId");

            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                if (element == null) continue;

                GetFamilyAndType(element, doc, out string family, out string type);
                csv.Append(id.Value).Append(',')
                    .Append(CsvCell(element.UniqueId)).Append(',')
                    .Append(CsvCell(GetCategoryName(element))).Append(',')
                    .Append(CsvCell(family)).Append(',')
                    .Append(CsvCell(type)).Append(',')
                    .Append(CsvCell(GetMark(doc, element))).Append(',')
                    .Append(element.OwnerViewId.Value).AppendLine();
            }

            return csv.ToString();
        }

        private static string CsvCell(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

        public string GetName() => "Поиск элементов";

        // ---------------------------------------------------------------
        // ===================================================================
        //  Поиск шагами: подготовка → элементы → группировка
        //
        //  Раньше весь поиск шёл одним куском внутри Execute. Пока он работал,
        //  главный поток Revit был занят: окно не перерисовывалось, и кнопку
        //  «Отменить» нажать было невозможно — клик доходил только после
        //  окончания поиска. Теперь Execute делает одну порцию и просит
        //  следующую через Idling, поэтому между порциями поток свободен:
        //  Revit жив, кнопка работает, флаг отмены доходит.
        // ===================================================================

        /// <summary>Сколько элементов разбираем за одно срабатывание.</summary>
        private const int ElementBatchSize = 2000;

        /// <summary>Сколько найденных элементов группируем за одно срабатывание.</summary>
        private const int BucketBatchSize = 5000;

        private enum ESearchStage
        {
            Prepare,
            Elements,
            Buckets,
            Done,
        }

        /// <summary>Состояние поиска, которое переживает паузу между порциями.</summary>
        private sealed class SearchRun
        {
            public SearchRequest Request;

            public ESearchStage Stage = ESearchStage.Prepare;

            /// <summary>Кандидаты: уже отфильтрованные по типу и «пригодности» элемента.</summary>
            public List<ElementId> Candidates = new List<ElementId>();
            public int CandidateIndex;

            public readonly List<ElementId> Matched = new List<ElementId>();

            public SearchBuckets Buckets;
            public Dictionary<ElementId, (string Name, string Number)> ViewToSheet;
            public int BucketIndex;

            public string Header = "";

            /// <summary>Причина, по которой искать нечего. Заполняется в Prepare.</summary>
            public string FatalReport;

            // Фильтры, уже разобранные: галочки и пустые значения учтены.
            public string SectionFilter;
            public string ElementMarkFilter;
            public string TypeElementFilter;
            public string MarkFilter;
            public string ConstructionMarkFilter;
            public string LastAuthorFilter;
            public string AdskNoteFilter;
            public string CommentsFilter;
            public string ParamFilter;
            public string ParamValue;
            public string ParamFilter2;
            public string ParamValue2;
            public bool UseParamFilter;
            public bool UseParamFilter2;

        }

        private SearchRun _run;

        /// <summary>Идёт ли сейчас порционный поиск.</summary>
        public bool IsRunning => _run != null;

        // ---------------------------------------------------------------
        //  «Взять только выделенное» — один быстрый шаг, порции не нужны
        // ---------------------------------------------------------------
        private static SearchResult SearchFromSelection(Document doc, UIDocument uidoc)
        {
            var result = new SearchResult();

            if (doc == null)
            {
                result.Report = "Нет активного документа Revit.";
                return result;
            }
            if (!doc.Equals(uidoc?.Document))
            {
                result.Report = "Активируйте модель, для которой открыто это окно поиска.";
                return result;
            }

            ICollection<ElementId> selection = uidoc.Selection.GetElementIds();
            if (selection == null || selection.Count == 0)
            {
                result.Report = "В модели ничего не выделено.";
                return result;
            }

            var selected = selection
                .Where(id =>
                {
                    var e = doc.GetElement(id);
                    return e != null && !(e is ViewSchedule);
                })
                .ToList();

            if (selected.Count == 0)
            {
                result.Report = "В выделении нет пригодных элементов.";
                return result;
            }

            result.Ids = selected;
            result.Buckets = CollectBuckets(doc, selected);
            result.Report = ComposeReport(
                $"Источник: выделение в модели (экз.: {selected.Count})", selected.Count, result.Buckets);
            return result;
        }

        // ---------------------------------------------------------------
        //  Шаги
        // ---------------------------------------------------------------

        /// <summary>Один шаг поиска. true — работа не закончена, нужна ещё порция.</summary>
        private bool StepRun()
        {
            switch (_run.Stage)
            {
                case ESearchStage.Prepare:
                    if (!PrepareRun())
                    {
                        _run.Stage = ESearchStage.Done;
                        return false;
                    }
                    _run.Stage = ESearchStage.Elements;
                    return true;

                case ESearchStage.Elements:
                    ProcessCandidates(ElementBatchSize);
                    if (_run.CandidateIndex < _run.Candidates.Count) return true;

                    if (_run.Matched.Count == 0)
                    {
                        _run.FatalReport = "Ничего не найдено по заданным фильтрам.";
                        _run.Stage = ESearchStage.Done;
                        return false;
                    }

                    _run.Buckets = new SearchBuckets();
                    _run.ViewToSheet = BuildViewToSheetMap(_session.Document);
                    _run.BucketIndex = 0;
                    _run.Stage = ESearchStage.Buckets;
                    return true;

                case ESearchStage.Buckets:
                    ProcessBuckets(BucketBatchSize);
                    if (_run.BucketIndex < _run.Matched.Count) return true;
                    _run.Stage = ESearchStage.Done;
                    return false;
            }

            return false;
        }

        /// <summary>
        /// Разбор условий: что и где ищем и какие элементы вообще стоит перебирать.
        /// false — искать нечего, причина в <see cref="SearchRun.FatalReport"/>.
        /// </summary>
        private bool PrepareRun()
        {
            Document doc = _session.Document;
            UIDocument uidoc = _session.UiApp?.ActiveUIDocument;
            SearchRequest req = _run.Request;

            if (doc == null)
            {
                _run.FatalReport = "Нет активного документа Revit.";
                return false;
            }
            if (!doc.Equals(uidoc?.Document))
            {
                _run.FatalReport = "Активируйте модель, для которой открыто это окно поиска.";
                return false;
            }

            // Между поисками модель могла измениться (переименовали параметр, поменяли
            // привязку) — кэш разрешений начинаем с чистого листа. Внутри одного поиска
            // он работает на полную.
            ParameterCache.For(doc)?.Clear();

            // ----- 1) Фильтры -----
            string famQuery = SafeTrim(req.FamilyName);
            string typeQuery = SafeTrim(req.TypeName);

            // снятая галочка фильтра = условие не применяется, даже если в поле есть текст
            _run.SectionFilter = req.SectionEnabled ? SafeTrim(req.Section) : "";
            _run.ElementMarkFilter = req.ElementMarkEnabled ? SafeTrim(req.ElementMark) : "";
            _run.TypeElementFilter = req.TypeElementEnabled ? SafeTrim(req.TypeElement) : "";
            _run.MarkFilter = req.MarkEnabled ? SafeTrim(req.Mark) : "";
            _run.ConstructionMarkFilter = req.ConstructionMarkEnabled ? SafeTrim(req.ConstructionMark) : "";
            _run.LastAuthorFilter = req.LastAuthorEnabled ? SafeTrim(req.LastAuthor) : "";
            _run.AdskNoteFilter = req.AdskNoteEnabled ? SafeTrim(req.AdskNote) : "";
            _run.CommentsFilter = req.CommentsEnabled ? SafeTrim(req.Comments) : "";

            _run.ParamFilter = SafeTrim(req.ParameterName);
            _run.ParamValue = SafeTrim(req.ParameterValue);
            _run.ParamFilter2 = SafeTrim(req.ParameterName2);
            _run.ParamValue2 = SafeTrim(req.ParameterValue2);

            bool useTypeFilter = !string.IsNullOrEmpty(famQuery) || !string.IsNullOrEmpty(typeQuery);
            _run.UseParamFilter = !string.IsNullOrEmpty(_run.ParamFilter) && !string.IsNullOrEmpty(_run.ParamValue);
            _run.UseParamFilter2 = !string.IsNullOrEmpty(_run.ParamFilter2) && !string.IsNullOrEmpty(_run.ParamValue2);
            bool useNamedFilters = !string.IsNullOrEmpty(_run.SectionFilter)
                                   || !string.IsNullOrEmpty(_run.ElementMarkFilter)
                                   || !string.IsNullOrEmpty(_run.TypeElementFilter)
                                   || !string.IsNullOrEmpty(_run.MarkFilter)
                                   || !string.IsNullOrEmpty(_run.ConstructionMarkFilter)
                                   || !string.IsNullOrEmpty(_run.LastAuthorFilter)
                                   || !string.IsNullOrEmpty(_run.AdskNoteFilter)
                                   || !string.IsNullOrEmpty(_run.CommentsFilter)
                                   || req.IncludeInSpec.HasValue;

            // Искать можно и без семейства/типа — по разделу, маркам, учёту, примечанию или параметрам.
            if (!useTypeFilter && !_run.UseParamFilter && !_run.UseParamFilter2 && !useNamedFilters)
            {
                _run.FatalReport =
                    "Не заданы фильтры.\r\n" +
                    "Заполните раздел / марку элемента / тип элемента / марку / ЕС_Посл Автор / ADSK_Примечание / " +
                    "комментарии или выберите «Учет в спецификации» (можно несколько сразу), " +
                    "либо укажите семейство/тип или параметры.";
                return false;
            }

            // ----- 2) Область действия -----
            HashSet<ElementId> scopeViews = null;
            string scopeLabel = "вся модель";

            if (req.CurrentSheetOnly)
            {
                View active = doc.ActiveView;
                ViewSheet sheet = GetActiveSheet(doc, active);
                if (sheet == null)
                {
                    _run.FatalReport = active == null
                        ? "Нет активного вида."
                        : $"Активный вид «{active.Name}» не размещён на листе — область поиска не определена.";
                    return false;
                }
                scopeViews = new HashSet<ElementId>(sheet.GetAllPlacedViews()) { sheet.Id };
                scopeLabel = $"лист: {sheet.SheetNumber} {sheet.Name}";
            }
            else if (req.CurrentViewOnly)
            {
                if (doc.ActiveView == null)
                {
                    _run.FatalReport = "Нет активного вида.";
                    return false;
                }
                scopeViews = new HashSet<ElementId> { doc.ActiveView.Id };
                scopeLabel = "вид: " + doc.ActiveView.Name;
            }

            // ----- 3) Отбираем типоразмеры (только если задан семейство/тип) -----
            HashSet<ElementId> targetSymbolIds = null;
            string familyLabel = null;
            string typeLabel = null;

            if (useTypeFilter)
            {
                targetSymbolIds = new HashSet<ElementId>();
                int tCounter = 0;

                foreach (ElementType type in new FilteredElementCollector(doc)
                             .WhereElementIsElementType().OfType<ElementType>())
                {
                    if ((tCounter++ & 0x3F) == 0 && _cancelRequested)
                        throw new OperationCanceledException();

                    if (!string.IsNullOrEmpty(famQuery) &&
                        !NameMatches(SafeTrim(type.FamilyName), famQuery, req.NameStartsWith))
                        continue;

                    if (!string.IsNullOrEmpty(typeQuery) &&
                        !NameMatches(SafeTrim(type.Name), typeQuery, req.TypeNameStartsWith))
                        continue;

                    targetSymbolIds.Add(type.Id);
                    if (familyLabel == null) familyLabel = SafeTrim(type.FamilyName);
                    if (typeLabel == null) typeLabel = SafeTrim(type.Name);
                }

                if (targetSymbolIds.Count == 0)
                {
                    _run.FatalReport = string.Format(
                        "Типоразмеры по фильтру не найдены (семейство «{0}», тип «{1}»{2}).",
                        famQuery, typeQuery, req.NameStartsWith ? ", сравнение по префиксу" : "");
                    return false;
                }
            }

            // ----- 4) Кандидаты -----
            // Берём только то, что вообще может быть найдено: без видов, листов,
            // уровней, сеток и опорных плоскостей. Если категория известна
            // (параметры взяты из выделения) — сразу ограничиваем ею сборщик,
            // это отсекает почти всё лишнее на стороне Revit.
            var seen = scopeViews == null ? null : new HashSet<ElementId>();
            IEnumerable<ElementId> views = scopeViews ?? (IEnumerable<ElementId>)new ElementId[] { null };
            foreach (ElementId viewId in views)
            {
                using (var collector = viewId == null ? new FilteredElementCollector(doc) : CollectOnView(doc, viewId))
                {
                    if (req.Category != BuiltInCategory.INVALID) collector.OfCategory(req.Category);
                    collector.WhereElementIsNotElementType();

                    foreach (Element el in collector)
                    {
                        if (_cancelRequested) throw new OperationCanceledException();
                        if (targetSymbolIds != null && !targetSymbolIds.Contains(el.GetTypeId())) continue;
                        if (!IsSearchableElement(el)) continue;
                        if (seen == null || seen.Add(el.Id)) _run.Candidates.Add(el.Id);
                    }
                }
            }

            // ----- 5) Шапка отчёта -----
            string header = $"Область: {scopeLabel}";
            if (req.ManualInput)
                header += " | ввод вручную (по полям окна)";
            if (req.Category != BuiltInCategory.INVALID)
                header += $" | категория: {req.Category}";
            if (!string.IsNullOrEmpty(_run.SectionFilter))
                header += $" | раздел «{_run.SectionFilter}»";
            if (!string.IsNullOrEmpty(_run.ElementMarkFilter))
                header += $" | марка элемента «{_run.ElementMarkFilter}»";
            if (!string.IsNullOrEmpty(_run.TypeElementFilter))
                header += $" | тип элемента содержит «{_run.TypeElementFilter}»";
            if (!string.IsNullOrEmpty(_run.MarkFilter))
                header += $" | марка «{_run.MarkFilter}»";
            if (!string.IsNullOrEmpty(_run.ConstructionMarkFilter))
                header += $" | марка конструкции «{_run.ConstructionMarkFilter}»";
            if (!string.IsNullOrEmpty(_run.LastAuthorFilter))
                header += $" | ЕС_Посл Автор содержит «{_run.LastAuthorFilter}»";
            if (!string.IsNullOrEmpty(_run.AdskNoteFilter))
                header += $" | ADSK_Примечание содержит «{_run.AdskNoteFilter}»";
            if (!string.IsNullOrEmpty(_run.CommentsFilter))
                header += $" | Комментарии содержит «{_run.CommentsFilter}»";
            if (req.IncludeInSpec.HasValue)
                header += req.IncludeInSpec.Value
                    ? " | учет в спецификации: да"
                    : " | учет в спецификации: нет";
            if (_run.UseParamFilter)
                header += $" | параметр «{_run.ParamFilter}» содержит «{_run.ParamValue}»";
            if (_run.UseParamFilter2)
                header += $" | параметр «{_run.ParamFilter2}» содержит «{_run.ParamValue2}»";
            if (useTypeFilter)
                header += $" | семейство «{familyLabel}»"
                          + (req.NameStartsWith ? " (по префиксу)" : "");
            if (!string.IsNullOrEmpty(typeQuery))
                header += $" [{typeLabel}]" + (req.TypeNameStartsWith ? " (по префиксу)" : "");

            _run.Header = header;
            return true;
        }

        /// <summary>Разобрать очередную порцию кандидатов.</summary>
        private void ProcessCandidates(int count)
        {
            Document doc = _session.Document;
            SearchRun run = _run;

            int end = Math.Min(run.Candidates.Count, run.CandidateIndex + count);

            for (; run.CandidateIndex < end; run.CandidateIndex++)
            {
                if (_cancelRequested)
                    throw new OperationCanceledException();

                Element el = doc.GetElement(run.Candidates[run.CandidateIndex]);
                if (el == null) continue;

                if (!MatchesNamedFilters(doc, el, run.Request, run.SectionFilter, run.ElementMarkFilter,
                        run.TypeElementFilter, run.MarkFilter, run.ConstructionMarkFilter,
                        run.LastAuthorFilter, run.AdskNoteFilter, run.CommentsFilter))
                    continue;

                if (run.UseParamFilter)
                {
                    string actual = GetParameterValue(doc, el, run.ParamFilter);
                    if (actual == null) continue;
                    if (actual.IndexOf(run.ParamValue, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }

                if (run.UseParamFilter2)
                {
                    string actual = GetParameterValue(doc, el, run.ParamFilter2);
                    if (actual == null) continue;
                    if (actual.IndexOf(run.ParamValue2, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }

                run.Matched.Add(el.Id);
            }
        }

        /// <summary>Сгруппировать очередную порцию найденного по листам и видам.</summary>
        private void ProcessBuckets(int count)
        {
            SearchRun run = _run;

            int end = Math.Min(run.Matched.Count, run.BucketIndex + count);

            for (; run.BucketIndex < end; run.BucketIndex++)
            {
                if (_cancelRequested)
                    throw new OperationCanceledException();

                AddToBuckets(_session.Document, run.Matched[run.BucketIndex], run.Buckets, run.ViewToSheet);
            }
        }

        private static SearchResult BuildResult(SearchRun run)
        {
            var result = new SearchResult();

            if (!string.IsNullOrEmpty(run.FatalReport))
            {
                result.Report = run.FatalReport;
                return result;
            }

            result.Ids = run.Matched;
            result.Buckets = run.Buckets;
            result.Report = ComposeReport(run.Header, run.Matched.Count, run.Buckets);
            return result;
        }

        /// <summary>
        /// Отбрасываем то, что искать бессмысленно: сами виды, листы, уровни, сетки,
        /// опорные плоскости. Раньше по ним тоже прогонялись все фильтры.
        /// </summary>
        private static bool IsSearchableElement(Element el)
        {
            if (el == null) return false;
            if (el is View) return false;          // сюда же ViewSheet и ViewSchedule
            if (el is Level) return false;
            if (el is Autodesk.Revit.DB.Grid) return false;   // Grid есть и в System.Windows.Controls
            if (el is ReferencePlane) return false;

            try
            {
                if (el.Category == null) return false;
            }
            catch
            {
                return false;
            }

            return true;
        }

        // ---------------------------------------------------------------
        /// <summary>
        /// Именованные фильтры складываются по «И»: раздел + марка элемента + марка + учёт.
        /// Пустое поле — условие не применяется. Все текстовые условия — «содержит»
        /// без учёта регистра (в «ЕС_Посл Автор» может быть несколько авторов,
        /// достаточно, чтобы среди них был искомый).
        /// </summary>
        private static bool MatchesNamedFilters(Document doc, Element el, SearchRequest req,
            string sectionFilter, string elementMarkFilter, string typeElementFilter,
            string markFilter, string constructionMarkFilter, string lastAuthorFilter,
            string adskNoteFilter, string commentsFilter)
        {
            if (!string.IsNullOrEmpty(sectionFilter) &&
                !ContainsText(GetSection(doc, el), sectionFilter))
                return false;

            if (!string.IsNullOrEmpty(elementMarkFilter) &&
                !ContainsText(GetElementMark(doc, el), elementMarkFilter))
                return false;

            if (!string.IsNullOrEmpty(typeElementFilter) &&
                !MatchesTypeElement(doc, el, typeElementFilter))
                return false;

            if (!string.IsNullOrEmpty(markFilter) && !ContainsText(GetMark(doc, el), markFilter))
                return false;

            if (!string.IsNullOrEmpty(constructionMarkFilter) &&
                !ContainsText(GetConstructionMark(doc, el), constructionMarkFilter))
                return false;

            if (!string.IsNullOrEmpty(lastAuthorFilter) &&
                !ContainsText(GetParameterValue(doc, el, SearchUtils.LastAuthorParameter),
                    lastAuthorFilter))
                return false;

            if (!string.IsNullOrEmpty(adskNoteFilter) &&
                !ContainsText(GetParameterValue(doc, el, SearchUtils.AdskNoteParameter),
                    adskNoteFilter))
                return false;

            if (!string.IsNullOrEmpty(commentsFilter) &&
                !ContainsText(GetParameterValue(doc, el, SearchUtils.CommentsParameter),
                    commentsFilter))
                return false;

            if (req.IncludeInSpec.HasValue)
            {
                bool? included = GetYesNoParameter(doc, el, SearchUtils.IncludeInSpecParameterName);
                if (!included.HasValue || included.Value != req.IncludeInSpec.Value) return false;
            }

            return true;
        }

        /// <summary>
        /// «• Тип элемента»: сначала общий параметр с точкой, затем обычное имя
        /// «Тип элемента» (в разных шаблонах встречается и так, и так).
        /// </summary>
        private static bool MatchesTypeElement(Document doc, Element el, string filter)
        {
            string value = GetParameterValue(doc, el, SearchUtils.TypeElementParameter);
            if (string.IsNullOrEmpty(value))
                value = GetParameterValue(doc, el, "Тип элемента");

            return ContainsText(value, filter);
        }

        private static bool ContainsText(string actual, string filter)
            => actual != null && actual.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Сравнение имени семейства/типа: точно или по префиксу.</summary>
        private static bool NameMatches(string actual, string query, bool startsWith)
        {
            if (string.IsNullOrEmpty(actual) || string.IsNullOrEmpty(query)) return false;

            return startsWith
                ? actual.StartsWith(query, StringComparison.OrdinalIgnoreCase)
                : string.Equals(actual, query, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------
        private void ReadSelection(UIDocument uidoc)
        {
            Document doc = _session.Document;
            try
            {
                if (!doc.Equals(uidoc?.Document))
                {
                    _session.Window?.ShowSelectionParams(null, "Активируйте модель, для которой открыто это окно поиска.");
                    return;
                }

                var selected = uidoc.Selection.GetElementIds();
                ParameterCache.For(doc)?.Clear();
                foreach (ElementId id in selected)
                {
                    Element el = doc.GetElement(id);
                    if (el == null || el is View) continue;

                    var type = el as ElementType ?? doc.GetElement(el.GetTypeId()) as ElementType;
                    if (type == null) continue;

                    var values = new SelectionParams
                    {
                        Family = SafeTrim(type.FamilyName),
                        Type = SafeTrim(type.Name),
                        Section = SafeTrim(GetSection(doc, el)),
                        ElementMark = SafeTrim(GetElementMark(doc, el)),
                        Mark = SafeTrim(GetMark(doc, el)),
                        ConstructionMark = SafeTrim(GetConstructionMark(doc, el)),
                        Category = ReadCategory(el)
                    };
                    string source = $"Поля заполнены по элементу {id.Value}.";
                    if (selected.Count > 1) source += $" В выделении {selected.Count} эл., взят первый элемент с типоразмером.";
                    _session.Window?.ShowSelectionParams(values, source);
                    return;
                }

                _session.Window?.ShowSelectionParams(null, selected.Count == 0
                    ? "Выделите элемент в модели и нажмите «Обновить из выделения»."
                    : "В выделении нет элементов с типоразмером.");
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                _session.Window?.ShowSelectionParams(null, "Не удалось прочитать параметры выделения.");
            }
        }

        // ---------------------------------------------------------------
        /// <summary>
        /// Категория элемента в виде <see cref="BuiltInCategory"/>.
        /// Нужна, чтобы сузить поиск до категории выделенного элемента.
        /// </summary>
        private static BuiltInCategory ReadCategory(Element el)
        {
            try
            {
                Category category = el?.Category;
                if (category == null) return BuiltInCategory.INVALID;

                return category.BuiltInCategory;
            }
            catch
            {
                return BuiltInCategory.INVALID;
            }
        }

        private static FilteredElementCollector CollectOnView(Document doc, ElementId viewId)
        {
            return FilteredElementCollector.IsViewValidForElementIteration(doc, viewId)
                ? new FilteredElementCollector(doc, viewId)
                : new FilteredElementCollector(doc).WherePasses(new ElementOwnerViewFilter(viewId));
        }

        private static ViewSheet GetActiveSheet(Document doc, View activeView)
        {
            if (activeView is ViewSheet sheet) return sheet;
            if (activeView == null) return null;

            using (var collector = new FilteredElementCollector(doc))
            {
                Viewport viewport = collector.OfClass(typeof(Viewport)).Cast<Viewport>()
                    .FirstOrDefault(item => item.ViewId == activeView.Id);
                return viewport == null ? null : doc.GetElement(viewport.SheetId) as ViewSheet;
            }
        }

        // ---------------------------------------------------------------
    }

    // ===================================================================
    //  Немодальное окно настроек и результатов
    // ===================================================================
    internal sealed class SearchWindow : Window
    {
        private const string IncludeAllLabel = "все";
        private const string IncludeYesLabel = "да";
        private const string IncludeNoLabel = "нет";

        private readonly ElementSearchSession _session;

        private System.Windows.Controls.TextBox _txtFamily;
        private System.Windows.Controls.TextBox _txtType;
        private CheckBox _chkNamePrefix;
        private CheckBox _chkTypePrefix;
        private CheckBox _chkCurrentView;
        private CheckBox _chkCurrentSheet;
        private System.Windows.Controls.TextBox _txtSection;
        private System.Windows.Controls.TextBox _txtElementMark;
        private System.Windows.Controls.TextBox _txtMark;
        private System.Windows.Controls.TextBox _txtTypeElement;
        private System.Windows.Controls.TextBox _txtConstructionMark;
        private System.Windows.Controls.TextBox _txtLastAuthor;
        private System.Windows.Controls.TextBox _txtAdskNote;
        private System.Windows.Controls.TextBox _txtComments;
        private CheckBox _chkSectionEnabled;
        private CheckBox _chkElementMarkEnabled;
        private CheckBox _chkMarkEnabled;
        private CheckBox _chkTypeElementEnabled;
        private CheckBox _chkConstructionMarkEnabled;
        private CheckBox _chkLastAuthorEnabled;
        private CheckBox _chkAdskNoteEnabled;
        private CheckBox _chkCommentsEnabled;
        private System.Windows.Controls.ComboBox _cmbIncludeInSpec;
        private System.Windows.Controls.TextBox _txtParamName;
        private System.Windows.Controls.TextBox _txtParamValue;
        private System.Windows.Controls.TextBox _txtParamName2;
        private System.Windows.Controls.TextBox _txtParamValue2;
        private CheckBox _chkTakeOnlySelection;
        private CheckBox _chkTakeParamsFromSelection;

        /// <summary>Категория элемента, из которого взяты параметры поиска.</summary>
        private BuiltInCategory _selectionCategory = BuiltInCategory.INVALID;
        private CheckBox _chkManualInput;
        private GroupBox _selectionPanel;
        private Button _btnReadSelection;
        private System.Windows.Controls.TextBox _txtReport;
        private TextBlock _txtStatus;
        private Button _btnFind;
        private Button _btnCancel;
        private Button _btnShow;
        private Button _btnExcel;
        private Button _btnCsv;
        private ElementSearchViews _searchViews;
        private TabItem _viewsTab;
        private bool _viewRowsDirty = true;
        private bool _busy;

        public SearchWindow(ElementSearchSession session)
        {
            _session = session;
            BuildUi();
        }
        
        // ---------------------------------------------------------------
        private void BuildUi()
        {
            Title = "Поиск элементов";
            Width = 840;
            Height = 800;
            MinWidth = 700;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;

            var root = new System.Windows.Controls.Grid { Margin = new Thickness(12) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // family
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // scope
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // param
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // selection
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                     // buttons
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });// report

            // --- Блок 1: семейство/тип ---
            var familyPanel = new GroupBox { Header = "Семейство и типоразмер", Margin = new Thickness(0, 0, 0, 8) };
            var fgrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            fgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            fgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            fgrid.Children.Add(MakeLabel("Семейство:", 0, 0));
            _txtFamily = new System.Windows.Controls.TextBox { Margin = new Thickness(4, 2, 12, 2) };
            System.Windows.Controls.Grid.SetRow(_txtFamily, 0); System.Windows.Controls.Grid.SetColumn(_txtFamily, 1);
            fgrid.Children.Add(_txtFamily);

            fgrid.Children.Add(MakeLabel("Тип:", 0, 2));
            _txtType = new System.Windows.Controls.TextBox { Margin = new Thickness(4, 2, 4, 2) };
            System.Windows.Controls.Grid.SetRow(_txtType, 0); System.Windows.Controls.Grid.SetColumn(_txtType, 3);
            fgrid.Children.Add(_txtType);

            _chkNamePrefix = new CheckBox
            {
                Content = "Семейство по префиксу",
                Margin = new Thickness(4, 4, 12, 2),
                ToolTip = "«Кубик_Перекрытие» найдёт «Кубик_Перекрытие_А», «Кубик_Перекрытие_Б»… " +
                          "Снято — имя семейства должно совпасть точно."
            };
            System.Windows.Controls.Grid.SetRow(_chkNamePrefix, 1);
            System.Windows.Controls.Grid.SetColumn(_chkNamePrefix, 0);
            System.Windows.Controls.Grid.SetColumnSpan(_chkNamePrefix, 2);
            fgrid.Children.Add(_chkNamePrefix);

            _chkTypePrefix = new CheckBox
            {
                Content = "Тип по префиксу",
                Margin = new Thickness(4, 4, 4, 2),
                ToolTip = "Тип «А500C» найдёт «А500C_1», «А500C_2»… " +
                          "Снято — имя типа должно совпасть точно."
            };
            System.Windows.Controls.Grid.SetRow(_chkTypePrefix, 1);
            System.Windows.Controls.Grid.SetColumn(_chkTypePrefix, 2);
            System.Windows.Controls.Grid.SetColumnSpan(_chkTypePrefix, 2);
            fgrid.Children.Add(_chkTypePrefix);

            familyPanel.Content = fgrid;
            System.Windows.Controls.Grid.SetRow(familyPanel, 0);
            root.Children.Add(familyPanel);

            // --- Блок 2: область поиска ---
            var scopePanel = new GroupBox { Header = "Область поиска", Margin = new Thickness(0, 0, 0, 8) };
            var sgrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            sgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            sgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _chkCurrentView = new CheckBox
            {
                Content = "Только на текущем виде",
                Margin = new Thickness(0, 2, 0, 2)
            };
            _chkCurrentSheet = new CheckBox
            {
                Content = "Только на текущем листе",
                Margin = new Thickness(0, 2, 0, 2)
            };
            _chkCurrentView.Checked += (s, e) => { if (_chkCurrentSheet.IsChecked == true) _chkCurrentSheet.IsChecked = false; };
            _chkCurrentSheet.Checked += (s, e) => { if (_chkCurrentView.IsChecked == true) _chkCurrentView.IsChecked = false; };

            System.Windows.Controls.Grid.SetRow(_chkCurrentView, 0);
            System.Windows.Controls.Grid.SetRow(_chkCurrentSheet, 1);
            sgrid.Children.Add(_chkCurrentView);
            sgrid.Children.Add(_chkCurrentSheet);

            scopePanel.Content = sgrid;
            System.Windows.Controls.Grid.SetRow(scopePanel, 1);
            root.Children.Add(scopePanel);

            // --- Блок 3: фильтры (можно сразу несколько, условия складываются) ---
            var paramPanel = new GroupBox { Header = "Фильтры (условия складываются; галочка слева включает фильтр)", Margin = new Thickness(0, 0, 0, 8) };
            var pgrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            // Колонки: [галочка][подпись][поле] [галочка][подпись][поле]
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });               // 0: галочка
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });               // 1: подпись
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 2: поле
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });               // 3: галочка
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });               // 4: подпись
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 5: поле
            for (int i = 0; i < 7; i++)
                pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- строка 0: Раздел / Марка элемента ----
            _chkSectionEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «Раздел» работает (если поле заполнено).\r\n" +
                "Снята — поле игнорируется.");
            _txtSection = MakeFilterBox("Например: КЖ0. Пусто — без фильтра. Ищется и «Раздел», и «◦ Раздел».");
            LinkCheckToBox(_chkSectionEnabled, _txtSection);
            Place(pgrid, _chkSectionEnabled, 0, 0);
            pgrid.Children.Add(MakeLabel("Раздел:", 0, 1));
            Place(pgrid, _txtSection, 2, 0);

            _chkElementMarkEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «Марка элемента» работает. Снята — поле игнорируется.");
            _txtElementMark = MakeFilterBox("Например: КР1 или 10-Ск1. Ищется и «Марка элемента», и «• Марка элемента».");
            LinkCheckToBox(_chkElementMarkEnabled, _txtElementMark);
            Place(pgrid, _chkElementMarkEnabled, 3, 0);
            pgrid.Children.Add(MakeLabel("Марка элемента:", 0, 4));
            Place(pgrid, _txtElementMark, 5, 0);

            // ---- строка 1: Марка / Учет в спецификации ----
            _chkMarkEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «Марка» работает. Снята — поле игнорируется.");
            _txtMark = MakeFilterBox("Стандартная «Марка», затем марка типоразмера и «Марка элемента».");
            LinkCheckToBox(_chkMarkEnabled, _txtMark);
            Place(pgrid, _chkMarkEnabled, 0, 1);
            pgrid.Children.Add(MakeLabel("Марка:", 1, 1));
            Place(pgrid, _txtMark, 2, 1);

            pgrid.Children.Add(MakeLabel("Учет в спецификации:", 1, 4));
            _cmbIncludeInSpec = new System.Windows.Controls.ComboBox
            {
                Margin = new Thickness(4, 2, 10, 2),
                ToolTip = "Параметр «• Учет в спецификации»: да / нет. «все» — без фильтра."
            };
            _cmbIncludeInSpec.Items.Add(IncludeAllLabel);
            _cmbIncludeInSpec.Items.Add(IncludeYesLabel);
            _cmbIncludeInSpec.Items.Add(IncludeNoLabel);
            _cmbIncludeInSpec.SelectedIndex = 0;
            Place(pgrid, _cmbIncludeInSpec, 5, 1);

            // ---- строка 2: Марка конструкции / ЕС_Посл Автор ----
            _chkConstructionMarkEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «Марка конструкции» работает. Снята — поле игнорируется.");
            _txtConstructionMark = MakeFilterBox("«◦ Марка конструкции» или «ADSK_Марка конструкции». Например, Пм1.");
            LinkCheckToBox(_chkConstructionMarkEnabled, _txtConstructionMark);
            Place(pgrid, _chkConstructionMarkEnabled, 0, 2);
            pgrid.Children.Add(MakeLabel("Марка конструкции:", 2, 1));
            Place(pgrid, _txtConstructionMark, 2, 2);

            _chkLastAuthorEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «ЕС_Посл Автор» работает. Снята — поле игнорируется.\r\n" +
                "Сравнение «содержит» без учёта регистра: в параметре может быть несколько авторов " +
                "(Иванов_05.12.26.10_нов, Петров_…), достаточно, чтобы среди них был ваш.",
                isChecked: false);
            _txtLastAuthor = MakeFilterBox("Подстрока в параметре «ЕС_Посл Автор»: фамилия или часть логина. " +
                                           "Проверяется «содержит» (авторов в параметре может быть несколько).");
            LinkCheckToBox(_chkLastAuthorEnabled, _txtLastAuthor);
            Place(pgrid, _chkLastAuthorEnabled, 3, 2);
            pgrid.Children.Add(MakeLabel("ЕС_Посл Автор:", 2, 4));
            Place(pgrid, _txtLastAuthor, 5, 2);

            // ---- строка 3: Тип элемента / ADSK_Примечание ----
            _chkTypeElementEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «• Тип элемента» работает. Снята — поле игнорируется.");
            _txtTypeElement = MakeFilterBox("Подстрока в параметре «• Тип элемента» (или «Тип элемента»), " +
                                            "без учёта регистра. Проверяется «содержит».");
            LinkCheckToBox(_chkTypeElementEnabled, _txtTypeElement);
            Place(pgrid, _chkTypeElementEnabled, 0, 3);
            pgrid.Children.Add(MakeLabel("Тип элемента:", 3, 1));
            Place(pgrid, _txtTypeElement, 2, 3);

            // по умолчанию галочки сняты: параметры редкие, случайно сузить поиск не должны
            _chkAdskNoteEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «ADSK_Примечание» работает. Снята — поле игнорируется.",
                isChecked: false);
            _txtAdskNote = MakeFilterBox("Подстрока в параметре «ADSK_Примечание» (без учёта регистра). " +
                                         "Проверяется «содержит».");
            LinkCheckToBox(_chkAdskNoteEnabled, _txtAdskNote);
            Place(pgrid, _chkAdskNoteEnabled, 3, 3);
            pgrid.Children.Add(MakeLabel("ADSK_Примечание:", 3, 4));
            Place(pgrid, _txtAdskNote, 5, 3);

            // ---- строка 4: Комментарии ----
            _chkCommentsEnabled = MakeFilterCheckBox(
                "Галочка включена — фильтр по «Комментарии» работает. Снята — поле игнорируется.",
                isChecked: false);
            _txtComments = MakeFilterBox("Подстрока в параметре «Комментарии» (ALL_MODEL_INSTANCE_COMMENTS), " +
                                         "без учёта регистра. Проверяется «содержит».");
            LinkCheckToBox(_chkCommentsEnabled, _txtComments);
            Place(pgrid, _chkCommentsEnabled, 0, 4);
            pgrid.Children.Add(MakeLabel("Комментарии:", 4, 1));
            Place(pgrid, _txtComments, 2, 4);

            // ---- строка 5: Другой параметр ----
            pgrid.Children.Add(MakeLabel("Другой параметр:", 5, 1));
            _txtParamName = MakeFilterBox("Имя параметра: «Тип элемента», «ADSK_Наименование», «◦ Марка конструкции»…");
            Place(pgrid, _txtParamName, 2, 5);

            pgrid.Children.Add(MakeLabel("содержит:", 5, 4));
            _txtParamValue = MakeFilterBox("Значение, которое должно содержаться (без учёта регистра).");
            Place(pgrid, _txtParamValue, 5, 5);

            // ---- строка 6: Другой параметр 2 ----
            pgrid.Children.Add(MakeLabel("Другой параметр 2:", 6, 1));
            _txtParamName2 = MakeFilterBox("Второй параметр: «Тип элемента», «ЕС_Посл Автор», «Марка сборки»…");
            Place(pgrid, _txtParamName2, 2, 6);

            pgrid.Children.Add(MakeLabel("содержит:", 6, 4));
            _txtParamValue2 = MakeFilterBox("Значение второго параметра (без учёта регистра).");
            Place(pgrid, _txtParamValue2, 5, 6);

            paramPanel.Content = pgrid;
            System.Windows.Controls.Grid.SetRow(paramPanel, 2);
            root.Children.Add(paramPanel);

            // --- Блок 3.5: работа с выделением ---
            _selectionPanel = new GroupBox { Header = "Работа с выделением", Margin = new Thickness(0, 0, 0, 8) };
            var selGrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            selGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            selGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            selGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _chkTakeOnlySelection = new CheckBox
            {
                Content = "Взять только выделенное (для спецификаций)",
                Margin = new Thickness(0, 2, 0, 2)
            };
            _chkTakeParamsFromSelection = new CheckBox
            {
                Content = "Взять параметры для поиска из выделенного",
                Margin = new Thickness(0, 2, 0, 2),
                ToolTip = "Заполняет семейство, тип, раздел и марки. Перед поиском значения можно поправить."
            };
            _btnReadSelection = new Button
            {
                Content = "Обновить из выделения",
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(8, 1, 8, 1)
            };
            _btnReadSelection.Click += (s, e) => ReadSelection();
            _chkManualInput = new CheckBox
            {
                Content = "Ввод вручную (ничего не выделять — искать по заполненным полям)",
                Margin = new Thickness(0, 2, 0, 2),
                IsChecked = true,
                ToolTip = "Семейство, тип и фильтры вводятся руками. Выделение в модели не требуется."
            };

            // Режимы взаимоисключающие
            _chkTakeOnlySelection.Checked += (s, e) =>
            {
                _chkTakeParamsFromSelection.IsChecked = false;
                _chkManualInput.IsChecked = false;
                ApplySelectionMode();
            };
            _chkTakeParamsFromSelection.Checked += (s, e) =>
            {
                _chkTakeOnlySelection.IsChecked = false;
                _chkManualInput.IsChecked = false;
                ApplySelectionMode();
                ReadSelection();
            };
            _chkManualInput.Checked += (s, e) =>
            {
                _chkTakeOnlySelection.IsChecked = false;
                _chkTakeParamsFromSelection.IsChecked = false;
                ApplySelectionMode();
            };
            _chkTakeOnlySelection.Unchecked += (s, e) => ApplySelectionMode();
            _chkTakeParamsFromSelection.Unchecked += (s, e) => ApplySelectionMode();
            _chkManualInput.Unchecked += (s, e) => ApplySelectionMode();

            Place(selGrid, _chkTakeOnlySelection, 0, 0);
            Place(selGrid, _chkTakeParamsFromSelection, 0, 1);
            Place(selGrid, _btnReadSelection, 1, 1);
            Place(selGrid, _chkManualInput, 0, 2);

            _selectionPanel.Content = selGrid;
            System.Windows.Controls.Grid.SetRow(_selectionPanel, 3);
            root.Children.Add(_selectionPanel);

            // --- Блок 4: кнопки ---
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _btnFind = new Button { Content = "Найти", Width = 100, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            _btnCancel = new Button
            {
                Content = "Отмена",
                Width = 90,
                Margin = new Thickness(0, 0, 8, 0),
                IsEnabled = false,
                ToolTip = "Прервать текущий поиск. Найденные элементы и выделение не обновятся."
            };
            _btnCancel.Click += BtnCancel_Click;

            _btnShow = new Button
            {
                Content = "Показать",
                Width = 110,
                Margin = new Thickness(0, 0, 8, 0),
                IsEnabled = false,
                ToolTip = "Выделить найденные элементы по Id и перейти на их вид.\r\n" +
                          "Помогает, когда после перехода по видам выделение слетело."
            };
            _btnExcel = new Button { Content = "Выгрузить в Excel…", Width = 170, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
            _btnCsv = new Button { Content = "CSV…", Width = 90, IsEnabled = false };

            _btnFind.Click += BtnFind_Click;

            _btnShow.Click += BtnShow_Click;
            _btnExcel.Click += BtnExcel_Click;
            _btnCsv.Click += BtnCsv_Click;

            buttons.Children.Add(_btnFind);
            buttons.Children.Add(_btnCancel);      // === NEW
            buttons.Children.Add(_btnShow);
            buttons.Children.Add(_btnExcel);
            buttons.Children.Add(_btnCsv);
            System.Windows.Controls.Grid.SetRow(buttons, 4);
            root.Children.Add(buttons);

            // --- Блок 5: отчёт ---
            var reportBox = new GroupBox { Header = "Результат" };
            var rgrid = new System.Windows.Controls.Grid { Margin = new Thickness(6) };
            rgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rgrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _txtStatus = new TextBlock
            {
                Text = "Готов к поиску.",
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };
            System.Windows.Controls.Grid.SetRow(_txtStatus, 0);
            rgrid.Children.Add(_txtStatus);

            _txtReport = new System.Windows.Controls.TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12
            };
            System.Windows.Controls.Grid.SetRow(_txtReport, 1);
            rgrid.Children.Add(_txtReport);

            reportBox.Content = rgrid;
            System.Windows.Controls.Grid.SetRow(reportBox, 5);
            root.Children.Add(reportBox);

            _searchViews = new ElementSearchViews(StartNavigation);
            _viewsTab = new TabItem { Header = "Виды", Content = _searchViews };
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Поиск", Content = root });
            tabs.Items.Add(_viewsTab);
            tabs.SelectionChanged += (sender, args) =>
            {
                if (ReferenceEquals(args.Source, tabs)) RefreshViewRows();
            };
            Content = tabs;

            // стартовое состояние: «Ввод вручную» включён, поля доступны
            ApplySelectionMode();
        }

        private static TextBlock MakeLabel(string text, int row, int col)
        {
            var tb = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 6, 2)
            };
            System.Windows.Controls.Grid.SetRow(tb, row);
            System.Windows.Controls.Grid.SetColumn(tb, col);
            return tb;
        }

        /// <summary>Кладёт элемент в ячейку сетки (у Grid нет Add с координатами).</summary>
        private static void Place(System.Windows.Controls.Grid grid, UIElement element,
            int column, int row)
        {
            System.Windows.Controls.Grid.SetColumn(element, column);
            System.Windows.Controls.Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        /// <summary>
        /// Галочка слева от фильтра: включена — фильтр работает.
        /// isChecked = false для фильтров, которые по умолчанию выключены
        /// (ЕС_Посл Автор, ADSK_Примечание, Комментарии).
        /// </summary>
        private static CheckBox MakeFilterCheckBox(string toolTip, bool isChecked = true)
        {
            return new CheckBox
            {
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 6, 2),
                ToolTip = toolTip
            };
        }

        /// <summary>Снятая галочка гасит поле, чтобы было видно, что фильтр выключен.</summary>
        private static void LinkCheckToBox(CheckBox check, System.Windows.Controls.TextBox box)
        {
            if (check == null || box == null) return;

            check.Checked += (s, e) => { box.IsEnabled = true; };
            check.Unchecked += (s, e) => { box.IsEnabled = false; };
            box.IsEnabled = check.IsChecked == true;
        }

        /// <summary>
        /// После заполнения из выделения семейство и тип можно поправить перед поиском.
        /// </summary>
        private void ApplySelectionMode()
        {
            bool useFilters = _chkTakeOnlySelection.IsChecked != true;

            _txtFamily.IsEnabled = useFilters;
            _txtType.IsEnabled = useFilters;
            _chkNamePrefix.IsEnabled = useFilters;
            _chkTypePrefix.IsEnabled = useFilters;
            _btnReadSelection.IsEnabled = _chkTakeParamsFromSelection.IsChecked == true;
        }

        private static System.Windows.Controls.TextBox MakeFilterBox(string toolTip)
        {
            return new System.Windows.Controls.TextBox
            {
                Margin = new Thickness(4, 2, 10, 2),
                ToolTip = toolTip
            };
        }

        // ---------------------------------------------------------------
        /// <summary>
        /// Промежуточный статус, пока поиск идёт порциями. Обновляется между порциями,
        /// поэтому видно, что процесс жив, и сколько уже обработано.
        /// </summary>
        public void UpdateProgress(int processed, int total, bool grouping)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_busy || _btnCancel?.IsEnabled != true) return;

                _txtStatus.Text = grouping
                    ? $"Группирую найденное… {processed} из {total}"
                    : total > 0
                        ? $"Ищу элементы… {processed} из {total} (можно отменить)"
                        : "Ищу элементы… (можно отменить)";
            }));
        }

        public void UpdateReport(string report, int count, string hint = null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _viewRowsDirty = true;
                _txtReport.Text = report ?? "";
                _txtStatus.Text = count == 0 && !string.IsNullOrWhiteSpace(report)
                    ? report.Split('\n')[0].TrimEnd('\r')
                    : $"Найдено: {count}";
                if (!string.IsNullOrEmpty(hint)) _txtStatus.Text += $". {hint}";

                SetBusy(false);
            }));
        }

        public void ShowStatus(string status)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);
                _txtStatus.Text = status;
            }));
        }

        private void ReadSelection()
        {
            if (_busy) return;

            SetBusy(true);
            _txtStatus.Text = "Читаю параметры выделения…";
            if (_session.RunReadSelection()) return;

            SetBusy(false);
            _txtStatus.Text = "Revit занят. Повторите «Обновить из выделения».";
        }

        public void ShowSelectionParams(SelectionParams values, string status)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (values != null)
                {
                    _txtFamily.Text = values.Family;
                    _txtType.Text = values.Type;
                    _txtSection.Text = values.Section;
                    _txtElementMark.Text = values.ElementMark;
                    _txtMark.Text = values.Mark;
                    _txtConstructionMark.Text = values.ConstructionMark;

                    // категорию запоминаем: по ней можно сразу ограничить поиск
                    _selectionCategory = values.Category;
                }
                else
                {
                    _selectionCategory = BuiltInCategory.INVALID;
                }

                _txtStatus.Text = status;
                SetBusy(false);
            }));
        }

        /// <summary>Результат кнопки «Показать»: сколько выделили из найденного и на каком виде.</summary>
        public void ShowDone(int selected, int total, string viewName)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_searchViews.ResultCount != _session.LastFoundIds.Count)
                    _viewRowsDirty = true;
                SetBusy(false);
                if (selected <= 0)
                {
                    _txtStatus.Text = total <= 0
                        ? "Показать нечего: элементы не найдены или уже удалены из модели."
                        : "Элементы найдены, но ни один не попал на активный вид.";
                    return;
                }

                _txtStatus.Text = selected == total
                    ? $"Выделено и показано: {selected}"
                    : $"Выделено: {selected} из {total} (остальные — на других видах)";

                if (!string.IsNullOrEmpty(viewName))
                    _txtStatus.Text += $"   •   вид «{viewName}»";
            }));
        }

        /// <summary>
        /// Если перед вызовом команды в модели было выделение — включаем режим
        /// «Взять параметры для поиска из выделенного», иначе — «Ввод вручную».
        /// </summary>
        public void PresetFromSelection(bool hasSelection)
        {
            if (_chkTakeParamsFromSelection == null || _chkManualInput == null) return;

            if (hasSelection)
            {
                if (_chkTakeParamsFromSelection.IsChecked == true)
                    ReadSelection();
                else if (!_busy)
                    _chkTakeParamsFromSelection.IsChecked = true;
            }
            else if (_chkTakeOnlySelection?.IsChecked != true &&
                     _chkTakeParamsFromSelection.IsChecked != true)
            {
                // ничего не выделено и режим ещё не выбран — работаем вводом вручную
                _chkManualInput.IsChecked = true;
            }

            ApplySelectionMode();
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            bool hasResults = _session.LastFoundIds.Count > 0;

            _selectionPanel.IsEnabled = !busy;
            _btnFind.IsEnabled = !busy;
            _btnShow.IsEnabled = !busy && hasResults;
            _btnExcel.IsEnabled = !busy && hasResults;
            _btnCsv.IsEnabled = !busy && hasResults;
            if (_btnCancel != null) _btnCancel.IsEnabled = false;
            _searchViews.SetBusy(busy);
            RefreshViewRows();
        }

        private void RefreshViewRows()
        {
            if (_busy || !_viewRowsDirty || !_viewsTab.IsSelected) return;

            _searchViews.SetRows(_session.LastFoundIds, _session.LastBuckets);
            _viewRowsDirty = false;
        }

        private void StartNavigation(SearchViewsRequest request)
        {
            if (_busy) return;

            SetBusy(true);
            _searchViews.ShowNavigation(request.FindViews ? "Поиск видов…" : "Выделение элементов…");
            if (_session.RunNavigation(request)) return;

            SetBusy(false);
            _searchViews.ShowNavigation("Revit занят. Повторите действие.");
        }

        internal void ShowNavigationResult(string message, Dictionary<long, string> rowViews = null)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);
                _searchViews.ShowNavigation(message, rowViews);
            }));
        }

        // ---------------------------------------------------------------
        private void BtnFind_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            bool takeOnly = _chkTakeOnlySelection.IsChecked == true;
            bool manual = _chkManualInput.IsChecked == true;

            // Взять только выделенное
            if (takeOnly)
            {
                StartSearch(SearchRequest.FromSelection());
                return;
            }

            string familyName = SafeTrim(_txtFamily.Text);
            string typeName = SafeTrim(_txtType.Text);

            // снятая галочка фильтра = условие не применяется
            string section = _chkSectionEnabled.IsChecked == true ? SafeTrim(_txtSection.Text) : "";
            string elementMark = _chkElementMarkEnabled.IsChecked == true ? SafeTrim(_txtElementMark.Text) : "";
            string typeElement = _chkTypeElementEnabled.IsChecked == true ? SafeTrim(_txtTypeElement.Text) : "";
            string mark = _chkMarkEnabled.IsChecked == true ? SafeTrim(_txtMark.Text) : "";
            string constructionMark = _chkConstructionMarkEnabled.IsChecked == true
                ? SafeTrim(_txtConstructionMark.Text)
                : "";
            string lastAuthor = _chkLastAuthorEnabled.IsChecked == true ? SafeTrim(_txtLastAuthor.Text) : "";
            string adskNote = _chkAdskNoteEnabled.IsChecked == true ? SafeTrim(_txtAdskNote.Text) : "";
            string comments = _chkCommentsEnabled.IsChecked == true ? SafeTrim(_txtComments.Text) : "";
            bool? includeInSpec = SelectedIncludeInSpec();

            string paramName = SafeTrim(_txtParamName.Text);
            string paramValue = SafeTrim(_txtParamValue.Text);
            string paramName2 = SafeTrim(_txtParamName2.Text);
            string paramValue2 = SafeTrim(_txtParamValue2.Text);

            bool hasTypeFilter = !string.IsNullOrEmpty(familyName) || !string.IsNullOrEmpty(typeName);
            bool hasNamedFilters = !string.IsNullOrEmpty(section)
                                   || !string.IsNullOrEmpty(elementMark)
                                   || !string.IsNullOrEmpty(typeElement)
                                   || !string.IsNullOrEmpty(mark)
                                   || !string.IsNullOrEmpty(constructionMark)
                                   || !string.IsNullOrEmpty(lastAuthor)
                                   || !string.IsNullOrEmpty(adskNote)
                                   || !string.IsNullOrEmpty(comments)
                                   || includeInSpec.HasValue;
            bool hasParamFilter = !string.IsNullOrEmpty(paramName) && !string.IsNullOrEmpty(paramValue);
            bool hasParamFilter2 = !string.IsNullOrEmpty(paramName2) && !string.IsNullOrEmpty(paramValue2);

            if (!hasTypeFilter && !hasNamedFilters && !hasParamFilter && !hasParamFilter2)
            {
                MessageBox.Show(
                    "Не заданы фильтры.\r\n\r\n" +
                    "Введите семейство или тип, заполните раздел / марки / тип элемента / " +
                    "«ЕС_Посл Автор» / «ADSK_Примечание» / «Комментарии», выберите «Учет в спецификации» " +
                    "(можно несколько сразу) либо укажите параметры.",
                    "Поиск элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if ((!string.IsNullOrEmpty(paramName) && string.IsNullOrEmpty(paramValue)) ||
                (!string.IsNullOrEmpty(paramName2) && string.IsNullOrEmpty(paramValue2)))
            {
                MessageBox.Show(
                    "Задан параметр, но значение не заполнено.",
                    "Поиск элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if ((string.IsNullOrEmpty(paramName) && !string.IsNullOrEmpty(paramValue)) ||
                (string.IsNullOrEmpty(paramName2) && !string.IsNullOrEmpty(paramValue2)))
            {
                MessageBox.Show(
                    "Заполнено значение параметра, но не указано имя параметра.",
                    "Поиск элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var req = new SearchRequest
            {
                FamilyName = familyName,
                TypeName = typeName,
                Section = section,
                ElementMark = elementMark,
                TypeElement = typeElement,
                Mark = mark,
                ConstructionMark = constructionMark,
                LastAuthor = lastAuthor,
                AdskNote = adskNote,
                Comments = comments,
                IncludeInSpec = includeInSpec,
                ParameterName = paramName,
                ParameterValue = paramValue,
                ParameterName2 = paramName2,
                ParameterValue2 = paramValue2,
                CurrentViewOnly = _chkCurrentView.IsChecked == true,
                CurrentSheetOnly = _chkCurrentSheet.IsChecked == true,
                NameStartsWith = _chkNamePrefix.IsChecked == true,
                TypeNameStartsWith = _chkTypePrefix.IsChecked == true,
                ManualInput = manual,

                // галочки фильтров: что включено, то и применяется
                SectionEnabled = _chkSectionEnabled.IsChecked == true,
                ElementMarkEnabled = _chkElementMarkEnabled.IsChecked == true,
                MarkEnabled = _chkMarkEnabled.IsChecked == true,
                TypeElementEnabled = _chkTypeElementEnabled.IsChecked == true,
                ConstructionMarkEnabled = _chkConstructionMarkEnabled.IsChecked == true,
                LastAuthorEnabled = _chkLastAuthorEnabled.IsChecked == true,
                AdskNoteEnabled = _chkAdskNoteEnabled.IsChecked == true,
                CommentsEnabled = _chkCommentsEnabled.IsChecked == true,

                // Параметры взяты из выделенного элемента — незачем перебирать всю
                // модель: ограничиваем сборщик его категорией.
                Category = _chkTakeParamsFromSelection.IsChecked == true
                    ? _selectionCategory
                    : BuiltInCategory.INVALID
            };
            StartSearch(req);
        }
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (_btnCancel == null || !_btnCancel.IsEnabled) return;
            _btnCancel.IsEnabled = false;              // защита от двойного клика
            if (_session.CancelSearch())
                _txtStatus.Text = "Отмена поиска…";
            else
                _txtStatus.Text = "Поиск уже завершён.";
        }
        private void StartSearch(SearchRequest request)
        {
            SetBusy(true);
            _btnCancel.IsEnabled = true;
            _txtStatus.Text = "Ищу элементы… (можно отменить)";
            if (_session.RunSearch(request)) return;

            SetBusy(false);
            _txtStatus.Text = "Revit занят. Повторите поиск.";
        }

        /// <summary>
        /// Повторно выделить найденные элементы по Id и перейти на их вид:
        /// после перехода по видам выделение часто слетает.
        /// </summary>
        private void BtnShow_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            if (_session.LastFoundIds.Count == 0)
            {
                MessageBox.Show("Сначала выполните поиск — показывать пока нечего.",
                    "Поиск элементов", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_session.RunShow())
            {
                SetBusy(true);
                _txtStatus.Text = "Выделяю найденное…";
            }
            else
            {
                _txtStatus.Text = "Revit занят — повторите «Показать».";
            }
        }

        /// <summary>«все» → null, «да» → true, «нет» → false.</summary>
        private bool? SelectedIncludeInSpec()
        {
            string text = SafeTrim(_cmbIncludeInSpec.SelectedItem as string);
            if (string.Equals(text, IncludeYesLabel, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(text, IncludeNoLabel, StringComparison.OrdinalIgnoreCase)) return false;
            return null;
        }

        // ---------------------------------------------------------------
        private void BtnExcel_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var ids = _session.LastFoundIds.ToList();
            if (ids.Count == 0)
            {
                MessageBox.Show("Нет найденных элементов.", "Выгрузка в Excel",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var window = new ElementExportWindow(
                ids.Count,
                _session.LastBuckets?.Sheets.Count ?? 0,
                _session.LastBuckets?.OrphanViews.Count ?? 0);
            new WindowInteropHelper(window).Owner = new WindowInteropHelper(this).Handle;
            if (window.ShowDialog() != true) return;

            ElementExportOptions options = window.Options;
            if (options == null) return;

            string fileName = ElementExcelExport.SuggestedFileName(
                SafeTrim(_txtFamily.Text), SafeTrim(_txtType.Text));

            SetBusy(true);
            _txtStatus.Text = $"Собираю данные для Excel ({ids.Count} экз.)…";

            bool queued = _session.RunExport(new ElementExportRequest
            {
                Ids = ids,
                Options = options,
                FileName = fileName,
            });

            if (!queued)
            {
                SetBusy(false);
                _txtStatus.Text = "Revit занят — повторите выгрузку.";
                MessageBox.Show("Revit занят. Повторите выгрузку.",
                    "Выгрузка в Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        /// <summary>Данные собраны в контексте Revit: остаётся записать книгу.</summary>
        public void ExportReady(List<ExportElementOnSheetExcell> sheets, string fileName)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);

                if (sheets == null || sheets.Count == 0)
                {
                    _txtStatus.Text = "Нечего выгружать.";
                    MessageBox.Show("Нет данных для выгрузки.", "Выгрузка в Excel",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                try
                {
                    _txtStatus.Text = "Запись Excel…";
                    ExcelGroupExporter.Exporter(sheets, fileName);
                    _txtStatus.Text = $"Найдено: {_session.LastFoundIds.Count}   •   выгрузка завершена";
                }
                catch (Exception ex)
                {
                    AppErrors.LogError(ex);
                    MessageBox.Show("Не удалось выгрузить в Excel:\r\n" + ex.Message,
                        "Выгрузка в Excel", MessageBoxButton.OK, MessageBoxImage.Error);
                    _txtStatus.Text = "Ошибка выгрузки.";
                }
            }));
        }

        public void ExportFailed(string message, string format)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);
                _txtStatus.Text = "Ошибка сбора данных.";
                MessageBox.Show(message, "Выгрузка в " + format,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }));
        }

        // ---------------------------------------------------------------
        private void BtnCsv_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            var ids = _session.LastFoundIds.ToList();
            if (ids.Count == 0)
            {
                MessageBox.Show("Нет найденных элементов.", "Экспорт CSV",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv|Все файлы (*.*)|*.*",
                FileName = "elements_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv",
                Title = "Сохранить список элементов"
            };
            if (dlg.ShowDialog(this) != true) return;

            SetBusy(true);
            _txtStatus.Text = "Собираю данные для CSV…";
            if (_session.RunExport(new ElementExportRequest { Ids = ids, FileName = dlg.FileName, IsCsv = true })) return;

            SetBusy(false);
            _txtStatus.Text = "Revit занят. Повторите выгрузку CSV.";
        }

        public void CsvReady(string csv, string filePath)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);
                try
                {
                    File.WriteAllText(filePath, csv, new UTF8Encoding(true));
                    _txtStatus.Text = "Сохранено: " + filePath;
                }
                catch (Exception ex)
                {
                    _txtStatus.Text = "Ошибка записи CSV.";
                    MessageBox.Show("Ошибка записи: " + ex.Message, "Экспорт CSV",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }));
        }
    }

    // ===================================================================
    //  Бакеты отчёта
    // ===================================================================
    internal sealed class ViewBucket
    {
        public Dictionary<string, Dictionary<string, int>> FamilyTypes =
            new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Groups =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Id экземпляров по «семейство → тип» (для колонки Ids в «Сводке»).</summary>
        public Dictionary<string, Dictionary<string, List<long>>> FamilyTypeIds =
            new Dictionary<string, Dictionary<string, List<long>>>(StringComparer.OrdinalIgnoreCase);

        public void IncrementFamilyType(string family, string type, long elementId = 0)
        {
            if (!FamilyTypes.TryGetValue(family, out var types))
            {
                types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                FamilyTypes[family] = types;
            }
            types.TryGetValue(type, out int c);
            types[type] = c + 1;

            if (elementId == 0) return;

            if (!FamilyTypeIds.TryGetValue(family, out var idTypes))
            {
                idTypes = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
                FamilyTypeIds[family] = idTypes;
            }
            if (!idTypes.TryGetValue(type, out var list))
            {
                list = new List<long>();
                idTypes[type] = list;
            }
            list.Add(elementId);
        }

        /// <summary>Id экземпляров конкретного семейства/типа.</summary>
        public List<long> GetIds(string family, string type)
        {
            if (FamilyTypeIds.TryGetValue(family, out var types) &&
                types.TryGetValue(type, out var list))
                return list;
            return new List<long>();
        }

        public void IncrementGroup(string name)
        {
            Groups.TryGetValue(name, out int c);
            Groups[name] = c + 1;
        }
    }

    internal sealed class SheetBucket
    {
        public string Name;
        public string Number;
        public Dictionary<string, ViewBucket> Views =
            new Dictionary<string, ViewBucket>(StringComparer.OrdinalIgnoreCase);
        public int TotalInstances;
    }

    // ===================================================================
    //  Подробная выгрузка в Excel
    // ===================================================================

    /// <summary>Что и как выгружать (задаётся в отдельном окне ElementExportWindow).</summary>
    public sealed class ElementExportOptions
    {
        public bool ElementsSheet = true;

        /// <summary>
        /// «Все параметры» — один элемент = одна строка, все параметры экземпляра
        /// и типа разложены по колонкам.
        /// </summary>
        public bool AllParametersSheet = true;

        /// <summary>«Параметры» — длинный список: строка на каждый параметр (для поиска).</summary>
        public bool ParametersSheet;
        public bool SummarySheet = true;

        /// <summary>Колонки листа «Элементы» в нужном порядке.</summary>
        public List<string> ElementColumns = new List<string>(ElementExcelExport.AllElementColumns);

        /// <summary>Фильтр имён параметров для листа «Параметры» (пусто — все).</summary>
        public string ParameterNameFilter = "";

        /// <summary>Не писать параметры с пустым значением.</summary>
        public bool SkipEmptyParameters = true;

        public List<string> ColumnElementList()
        {
            if (ElementColumns == null || ElementColumns.Count == 0)
                return new List<string>(ElementExcelExport.AllElementColumns);
            return ElementColumns;
        }
    }

    /// <summary>Запрос выгрузки: что выгружать и как назвать файл.</summary>
    internal sealed class ElementExportRequest
    {
        public List<ElementId> Ids = new List<ElementId>();
        public ElementExportOptions Options;
        public string FileName;
        public bool IsCsv;
    }

    /// <summary>Строка выгрузки: набор ячеек «имя столбца → значение».</summary>
    internal sealed class SimpleExportRow : IExportStringDoubleData
    {
        private readonly List<ExportElement> _cells = new List<ExportElement>();

        public SimpleExportRow()
        {
            _exportElements = _cells;
        }

        public string NameThisClass
        {
            get { return nameof(SimpleExportRow); }
        }

        public List<ExportElement> _exportElements { get; set; }

        public SimpleExportRow Add(string name, string value)
        {
            _cells.Add(new ExportElement(name, value ?? string.Empty, _cells));
            return this;
        }

        public SimpleExportRow Add(string name, double value, bool sumItog)
        {
            _cells.Add(new ExportElement(name, value, _cells) { SumItog = sumItog });
            return this;
        }

        public List<ExportElement> GetCalcData(EExportConfig eExportConfig = EExportConfig.None)
        {
            return _cells;
        }
    }

    /// <summary>
    /// Сборка книги Excel по найденным элементам:
    /// «Элементы» (карточка каждого экземпляра), «Параметры» (все параметры),
    /// «Сводка» (листы → виды → семейства и типы с количеством).
    /// <para>
    /// Вызывать только в контексте Revit (ExternalEvent): метод читает параметры.
    /// </para>
    /// </summary>
    internal static class ElementExcelExport
    {
        public const string SheetElements = "Элементы";
        public const string SheetAllParameters = "Все параметры";
        public const string SheetParameters = "Параметры";
        public const string SheetSummary = "Сводка";

        public static readonly string[] AllElementColumns =
        {
            "№", "ElementId", "UniqueId", "Категория", "Семейство", "Тип", "Тип элемента",
            "Наименование", "Марка", "Марка элемента", "Марка сборки", "Марка конструкции",
            "Раздел", "Номер проекта", "Учет в спец.", "Посл. автор",
            "Класс стали", "Диаметр", "Длина", "Количество", "Масса", "Изготовитель", "Число",
            "Группа", "Уровень", "Вид", "Лист", "№ листа",
            "Описание", "Комментарии", "Параметров"
        };

        public static readonly string[] ParameterColumns =
        {
            "№", "ElementId", "Категория", "Семейство", "Тип",
            "Параметр", "Значение", "Тип значения", "Откуда", "Общий"
        };

        public static readonly string[] SummaryColumns =
        {
            "Лист", "№ листа", "Вид", "Семейство", "Тип", "Экземпляров", "Ids"
        };

        /// <summary>Имя файла по умолчанию: «Поиск_Семейство_Тип_20261207_1530».</summary>
        public static string SuggestedFileName(string family, string type)
        {
            var sb = new StringBuilder("Поиск");
            if (!string.IsNullOrEmpty(family)) sb.Append('_').Append(SanitizeFileName(family));
            if (!string.IsNullOrEmpty(type)) sb.Append('_').Append(SanitizeFileName(type));
            sb.Append('_').Append(DateTime.Now.ToString("yyyyMMdd_HHmm"));
            return sb.ToString();
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";

            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);

            string result = sb.ToString().Trim();
            return result.Length > 40 ? result.Substring(0, 40) : result;
        }

        public static List<ExportElementOnSheetExcell> BuildSheets(
            Document doc, IList<ElementId> ids, ElementExportOptions options)
        {
            var sheets = new List<ExportElementOnSheetExcell>();
            if (doc == null || ids == null || ids.Count == 0) return sheets;

            options = options ?? new ElementExportOptions();

            if (options.ElementsSheet) AddIfFilled(sheets, BuildElementsSheet(doc, ids, options));
            if (options.AllParametersSheet) AddIfFilled(sheets, BuildAllParametersSheet(doc, ids));
            if (options.ParametersSheet) AddIfFilled(sheets, BuildParametersSheet(doc, ids, options));
            if (options.SummarySheet) AddIfFilled(sheets, BuildSummarySheet(doc, ids));

            return sheets;
        }

        private static void AddIfFilled(List<ExportElementOnSheetExcell> sheets, ExportElementOnSheetExcell sheet)
        {
            if (sheet != null && sheet.exportStringDoubleDatas != null && sheet.exportStringDoubleDatas.Count > 0)
                sheets.Add(sheet);
        }

        // ---------- лист «Элементы» ----------

        private static ExportElementOnSheetExcell BuildElementsSheet(
            Document doc, IList<ElementId> ids, ElementExportOptions options)
        {
            List<string> columns = options.ColumnElementList();
            var rows = new List<IExportStringDoubleData>();
            var viewToSheet = SearchUtils.BuildViewToSheetMap(doc);

            int index = 0;
            foreach (ElementId id in ids)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                index++;

                SearchUtils.GetFamilyAndType(el, doc, out string fam, out string typ);
                SearchUtils.ResolveViewAndSheet(el, doc, viewToSheet,
                    out string viewName, out string sheetName, out string sheetNumber);

                var row = new SimpleExportRow();
                foreach (string column in columns)
                {
                    switch (column)
                    {
                        case "№":
                            row.Add(column, index, false);
                            break;
                        case "ElementId":
                            row.Add(column, el.Id.Value, false);
                            break;
                        case "UniqueId":
                            row.Add(column, el.UniqueId);
                            break;
                        case "Категория":
                            row.Add(column, SearchUtils.GetCategoryName(el));
                            break;
                        case "Семейство":
                            row.Add(column, fam);
                            break;
                        case "Тип":
                            row.Add(column, typ);
                            break;
                        case "Тип элемента":
                            row.Add(column, FirstValue(doc, el, "• Тип элемента", "Тип элемента"));
                            break;
                        case "Наименование":
                            row.Add(column, FirstValue(doc, el, "ADSK_Наименование", "Наименование"));
                            break;
                        case "Марка":
                            row.Add(column, SearchUtils.GetMark(doc, el));
                            break;
                        case "Марка элемента":
                            row.Add(column, GetElementMark(doc, el) ?? "");
                            break;
                        case "Марка сборки":
                            row.Add(column, FirstValue(doc, el, "◦ Марка сборки", "Марка сборки"));
                            break;
                        case "Марка конструкции":
                            row.Add(column, GetConstructionMark(doc, el) ?? "");
                            break;
                        case "Раздел":
                            row.Add(column, GetSection(doc, el) ?? "");
                            break;
                        case "Номер проекта":
                            row.Add(column, FirstValue(doc, el,
                                "Номер проекта", "Номер проекта стадии П"));
                            break;
                        case "Учет в спец.":
                            row.Add(column, YesNoText(SearchUtils.GetYesNoParameter(doc, el,
                                SearchUtils.IncludeInSpecParameterName)));
                            break;
                        case "Посл. автор":
                            row.Add(column, SearchUtils.GetParameterValue(doc, el,
                                SearchUtils.LastAuthorParameter));
                            break;
                        case "Класс стали":
                            row.Add(column, FirstValue(doc, el, "• Класс стали", "Класс стали"));
                            break;
                        case "Диаметр":
                            row.Add(column, FirstValue(doc, el, "• Диаметр", "Диаметр"));
                            break;
                        case "Длина":
                            row.Add(column, FirstValue(doc, el, "• Длина", "Длина"));
                            break;
                        case "Количество":
                            row.Add(column, FirstValue(doc, el, "• Количество", "Количество"));
                            break;
                        case "Масса":
                            row.Add(column, FirstValue(doc, el, "• Масса", "Масса"));
                            break;
                        case "Изготовитель":
                            row.Add(column, FirstValue(doc, el, "Изготовитель"));
                            break;
                        case "Число":
                            row.Add(column, FirstValue(doc, el, "Число"));
                            break;
                        case "Группа":
                            row.Add(column, SearchUtils.GetGroupName(doc, el));
                            break;
                        case "Уровень":
                            row.Add(column, SearchUtils.GetLevelName(doc, el));
                            break;
                        case "Вид":
                            row.Add(column, viewName);
                            break;
                        case "Лист":
                            row.Add(column, sheetName);
                            break;
                        case "№ листа":
                            row.Add(column, sheetNumber);
                            break;
                        case "Описание":
                            row.Add(column, SearchUtils.GetParameterValue(doc, el, "Описание"));
                            break;
                        case "Комментарии":
                            row.Add(column, SearchUtils.GetParameterValue(doc, el, "Комментарии"));
                            break;
                        case "Параметров":
                            row.Add(column, CountParameters(doc, el), false);
                            break;
                    }
                }
                rows.Add(row);
            }

            if (rows.Count == 0) return null;

            return new ExportElementOnSheetExcell
            {
                SheetName = SheetElements,
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>> { rows },
                ColumnOrder = columns,
            };
        }

        // ---------- лист «Все параметры»: один элемент = одна строка ----------

        private static ExportElementOnSheetExcell BuildAllParametersSheet(
            Document doc, IList<ElementId> ids)
        {
            var valuesByElement = new List<Dictionary<string, string>>(ids.Count);
            var identity = new List<(long Id, string UniqueId, string Category, string Family, string Type,
                string Sheet, string SheetNumber, string View)>();
            var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var viewToSheet = SearchUtils.BuildViewToSheetMap(doc);

            foreach (ElementId id in ids)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                SearchUtils.GetFamilyAndType(el, doc, out string fam, out string typ);

                // откуда элемент: лист и вид — иначе по строке непонятно, что это за элемент
                SearchUtils.ResolveViewAndSheet(el, doc, viewToSheet,
                    out string viewName, out string sheetName, out string sheetNumber);

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                CollectParameters(values, el.Parameters);

                Element typeEl = doc.GetElement(el.GetTypeId());
                if (typeEl != null) CollectParameters(values, typeEl.Parameters);

                foreach (string name in values.Keys) parameterNames.Add(name);

                identity.Add((el.Id.Value, el.UniqueId, SearchUtils.GetCategoryName(el), fam, typ,
                    sheetName ?? "", sheetNumber ?? "", viewName ?? ""));
                valuesByElement.Add(values);
            }

            if (identity.Count == 0) return null;

            var columns = new List<string>
            {
                "№", "ElementId", "UniqueId", "Категория", "Семейство", "Тип",
                "Лист", "№ листа", "Вид"
            };
            var used = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
            var parameterColumns = new List<KeyValuePair<string, string>>(); // колонка → имя параметра

            foreach (string name in parameterNames
                         .OrderBy(SearchUtils.NormalizeParameterName, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                string column = used.Contains(name) ? name + " (параметр)" : name;
                if (!used.Add(column)) continue;

                columns.Add(column);
                parameterColumns.Add(new KeyValuePair<string, string>(column, name));
            }

            var rows = new List<IExportStringDoubleData>(identity.Count);
            for (int i = 0; i < identity.Count; i++)
            {
                var element = identity[i];
                var values = valuesByElement[i];

                var row = new SimpleExportRow();
                row.Add("№", i + 1, false);
                row.Add("ElementId", element.Id, false);
                row.Add("UniqueId", element.UniqueId);
                row.Add("Категория", element.Category);
                row.Add("Семейство", element.Family);
                row.Add("Тип", element.Type);
                row.Add("Лист", element.Sheet);
                row.Add("№ листа", element.SheetNumber);
                row.Add("Вид", element.View);

                foreach (var column in parameterColumns)
                {
                    string value;
                    values.TryGetValue(column.Value, out value);
                    row.Add(column.Key, value);
                }

                rows.Add(row);
            }

            return new ExportElementOnSheetExcell
            {
                SheetName = SheetAllParameters,
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>> { rows },
                ColumnOrder = columns,
            };
        }

        /// <summary>Параметры экземпляра/типа в словарь «имя → значение» (пустые пропускаем).</summary>
        private static void CollectParameters(Dictionary<string, string> values, ParameterSet parameters)
        {
            if (values == null || parameters == null) return;

            foreach (Parameter p in parameters)
            {
                if (p == null || p.Definition == null) continue;

                string name;
                try { name = p.Definition.Name; }
                catch { continue; }
                if (string.IsNullOrEmpty(name) || values.ContainsKey(name)) continue;

                string value = SearchUtils.ReadParameterOrNull(p);
                if (string.IsNullOrEmpty(value)) continue;

                values[name] = value;
            }
        }

        // ---------- лист «Параметры» ----------

        private static ExportElementOnSheetExcell BuildParametersSheet(
            Document doc, IList<ElementId> ids, ElementExportOptions options)
        {
            var rows = new List<IExportStringDoubleData>();
            string nameFilter = (options.ParameterNameFilter ?? "").Trim();
            Element typeElCache = null;
            ElementId typeIdCache = ElementId.InvalidElementId;

            int index = 0;
            foreach (ElementId id in ids)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                index++;

                SearchUtils.GetFamilyAndType(el, doc, out string fam, out string typ);

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                AddParameterRows(rows, el, el.Parameters, "экземпляр",
                    index, fam, typ, nameFilter, options.SkipEmptyParameters, seen);

                if (typeIdCache == ElementId.InvalidElementId || !typeIdCache.Equals(el.GetTypeId()))
                {
                    typeElCache = doc.GetElement(el.GetTypeId());
                    typeIdCache = el.GetTypeId();
                }

                if (typeElCache != null)
                    AddParameterRows(rows, el, typeElCache.Parameters, "тип",
                        index, fam, typ, nameFilter, options.SkipEmptyParameters, seen);
            }

            if (rows.Count == 0) return null;

            return new ExportElementOnSheetExcell
            {
                SheetName = SheetParameters,
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>> { rows },
                ColumnOrder = ParameterColumns.ToList(),
            };
        }

        private static void AddParameterRows(List<IExportStringDoubleData> rows, Element el,
            ParameterSet parameters, string source, int index, string family, string type,
            string nameFilter, bool skipEmpty, HashSet<string> seen)
        {
            if (parameters == null) return;

            foreach (Parameter p in parameters)
            {
                if (p == null || p.Definition == null) continue;

                string name = p.Definition.Name;
                if (string.IsNullOrEmpty(name)) continue;
                if (!string.IsNullOrEmpty(nameFilter) &&
                    name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                string value = SearchUtils.ReadParameterOrNull(p);
                if (skipEmpty && string.IsNullOrEmpty(value)) continue;
                if (!seen.Add(name)) continue;

                var row = new SimpleExportRow();
                row.Add("№", index, false);
                row.Add("ElementId", el.Id.Value, false);
                row.Add("Категория", SearchUtils.GetCategoryName(el));
                row.Add("Семейство", family);
                row.Add("Тип", type);
                row.Add("Параметр", name);
                row.Add("Значение", value);
                row.Add("Тип значения", StorageTypeName(p.StorageType));
                row.Add("Откуда", source);
                row.Add("Общий", p.IsShared ? "да" : "");
                rows.Add(row);
            }
        }

        /// <summary>Первое непустое значение из списка имён параметров (основное имя и запасные).</summary>
        private static string FirstValue(Document doc, Element el, params string[] names)
        {
            foreach (string name in names)
            {
                string value = SearchUtils.GetParameterValue(doc, el, name);
                if (!string.IsNullOrEmpty(value)) return value;
            }
            return "";
        }

        private static string StorageTypeName(StorageType type)
        {
            switch (type)
            {
                case StorageType.String: return "Текст";
                case StorageType.Integer: return "Целое / Да-Нет";
                case StorageType.Double: return "Число";
                case StorageType.ElementId: return "Ссылка";
                default: return "";
            }
        }

        private static string YesNoText(bool? value)
            => value.HasValue ? (value.Value ? "да" : "нет") : "";

        private static int CountParameters(Document doc, Element el)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int count = 0;

            foreach (Parameter p in el.Parameters)
                if (p?.Definition != null && seen.Add(p.Definition.Name)) count++;

            Element typeEl = doc.GetElement(el.GetTypeId());
            if (typeEl != null)
            {
                foreach (Parameter p in typeEl.Parameters)
                    if (p?.Definition != null && seen.Add(p.Definition.Name)) count++;
            }

            return count;
        }

        // ---------- лист «Сводка» ----------

        private static ExportElementOnSheetExcell BuildSummarySheet(Document doc, IList<ElementId> ids)
        {
            SearchBuckets buckets = SearchUtils.CollectBuckets(doc, ids);
            var rows = new List<IExportStringDoubleData>();

            foreach (SheetBucket sheet in buckets.Sheets.Values
                         .OrderBy(s => s.Number, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var view in sheet.Views.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var fam in view.Value.FamilyTypes.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        foreach (var type in fam.Value.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
                            rows.Add(SummaryRow(sheet.Name, sheet.Number, view.Key, fam.Key, type.Key, type.Value,
                                view.Value.GetIds(fam.Key, type.Key)));
                    }
                }
            }

            foreach (var view in buckets.OrphanViews.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var fam in view.Value.FamilyTypes.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var type in fam.Value.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
                        rows.Add(SummaryRow("", "", view.Key, fam.Key, type.Key, type.Value,
                            view.Value.GetIds(fam.Key, type.Key)));
                }
            }

            if (rows.Count == 0) return null;

            return new ExportElementOnSheetExcell
            {
                SheetName = SheetSummary,
                exportStringDoubleDatas = new List<List<IExportStringDoubleData>> { rows },
                ColumnOrder = SummaryColumns.ToList(),
            };
        }

        private static IExportStringDoubleData SummaryRow(string sheetName, string sheetNumber,
            string viewName, string family, string type, int count, List<long> ids)
        {
            var row = new SimpleExportRow();
            row.Add("Лист", sheetName);
            row.Add("№ листа", sheetNumber);
            row.Add("Вид", viewName);
            row.Add("Семейство", family);
            row.Add("Тип", type);
            row.Add("Экземпляров", count, true);
            // Id экземпляров этой строки — чтобы найти элементы в модели по номеру
            row.Add("Ids", JoinIds(ids));
            return row;
        }

        /// <summary>
        /// Предел длины ячейки «Ids». Больше не даём: экспортёр делает AutoFitColumns
        /// по содержимому, и от гигантской ячейки колонка разъезжается на весь экран.
        /// Полный список Id в любом случае есть на листе «Элементы».
        /// </summary>
        private const int MaxIdsCellChars = 2000;

        /// <summary>«3021, 3055, 3090» — список Id через запятую, с защитой от переполнения ячейки.</summary>
        private static string JoinIds(List<long> ids)
        {
            if (ids == null || ids.Count == 0) return "";

            var sb = new StringBuilder();
            int shown = 0;
            foreach (long id in ids)
            {
                string piece = sb.Length == 0 ? id.ToString(CultureInfo.InvariantCulture)
                                              : ", " + id.ToString(CultureInfo.InvariantCulture);

                if (sb.Length + piece.Length > MaxIdsCellChars)
                {
                    sb.Append(" … (+").Append((ids.Count - shown).ToString(CultureInfo.InvariantCulture))
                      .Append(" id — см. лист «Элементы»)");
                    break;
                }
                sb.Append(piece);
                shown++;
            }
            return sb.ToString();
        }
    }

    // ===================================================================
    //  Утилиты: параметры, семейство/тип, вид/лист, группировка отчёта
    // ===================================================================
    internal static class SearchUtils
    {
        private static readonly char[] TrimChars = new[]
        {
            ' ', '\t', '\r', '\n', '\f', '\v',
            '\u00A0', '\uFEFF', '\u200B', '\u200C', '\u200D', '\u2060'
        };

        public static string SafeTrim(string s)
            => string.IsNullOrEmpty(s) ? (s ?? "") : s.Trim(TrimChars);

        /// <summary>Параметр типа «• Учет в спецификации» (да/нет).</summary>
        public const string IncludeInSpecParameterName = "• Учет в спецификации";

        /// <summary>Параметр «ЕС_Посл Автор» — кто последним работал с элементом.</summary>
        public const string LastAuthorParameter = "ЕС_Посл Автор";

        /// <summary>Параметр «ADSK_Примечание» (общий параметр ADSK).</summary>
        public const string AdskNoteParameter = "ADSK_Примечание";

        /// <summary>
        /// Параметр «• Тип элемента» из ФОП: GUID 4c8d6b4e-568d-4612-aea0-0c516cf5df95.
        /// Берём имя из <see cref="ArmSpecParameters.ElementType"/>, чтобы фильтр и
        /// ParameterCache (поиск по GUID) использовали один и тот же параметр.
        /// </summary>
        public const string TypeElementParameter = ArmSpecParameters.ElementType;

        /// <summary>Стандартный параметр «Комментарии» (ALL_MODEL_INSTANCE_COMMENTS).</summary>
        public const string CommentsParameter = "Комментарии";

        // ---------- значения параметров ----------

        /// <summary>Значение параметра как строка; null — параметра нет или он пуст.</summary>
        public static string ReadParameterOrNull(Parameter p)
            => ParameterCache.ReadValueOrNull(p);

        /// <summary>
        /// Параметр по GUID из ФОП или по имени на экземпляре и типе.
        /// Имена пробуются с префиксами ФОП («◦ », «• », «* ») и без: в проекте
        /// параметр может называться и «Раздел», и «◦ Раздел».
        /// </summary>
        public static Parameter FindParameter(Document doc, Element el, string name)
        {
            if (el == null || string.IsNullOrEmpty(name)) return null;

            // Всю работу (GUID общего параметра → имя с префиксами ФОП → BuiltInParameter →
            // нормализованное имя) делает кэш: для пары (тип элемента, имя) он запоминает,
            // как читать параметр, и не повторяет перебор на каждом элементе.
            ParameterCache cache = ParameterCache.For(doc);
            return cache?.Find(el, name);
        }

        /// <summary>Имя параметра без префикса ФОП, пробелов, в нижнем регистре.</summary>
        public static string NormalizeParameterName(string name)
            => ParameterCache.NormalizeNameCore(name);

        /// <summary>Значение параметра как строка; null — параметра нет или он пуст.</summary>
        public static string GetParameterValue(Document doc, Element el, string name)
            => ReadParameterOrNull(FindParameter(doc, el, name));

        /// <summary>Да/нет параметра: null — параметра нет или значение не распознано.</summary>
        public static bool? GetYesNoParameter(Document doc, Element el, string name)
        {
            Parameter p = FindParameter(doc, el, name);
            if (p == null) return null;

            try
            {
                if (p.StorageType == StorageType.Integer)
                    return p.AsInteger() != 0;
            }
            catch { }

            string text = ReadParameterOrNull(p);
            if (string.IsNullOrEmpty(text)) return null;

            switch (text.Trim().ToLowerInvariant())
            {
                case "да":
                case "yes":
                case "true":
                case "1":
                case "y":
                    return true;
                case "нет":
                case "no":
                case "false":
                case "0":
                case "n":
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>Имя без префикса ФОП: «• Марка элемента» → «Марка элемента».</summary>
        public static string WithoutPrefix(string name)
            => ParameterCache.WithoutPrefix(name);

        public static BuiltInParameter MapNameToBuiltIn(string name)
            => ParameterCache.MapNameToBuiltIn(name);

        // ---------- карточка элемента ----------

        public static string GetCategoryName(Element el)
            => el?.Category?.Name ?? "";

        public static void GetFamilyAndType(Element el, Document doc,
            out string familyName, out string typeName)
        {
            typeName = null;
            if (el == null) { familyName = null; return; }

            Element typeEl = el as ElementType ?? GetCachedTypeElement(el, doc);
            if (typeEl is ElementType elementType)
            {
                familyName = SafeTrim(elementType.FamilyName);
                typeName = SafeTrim(elementType.Name);
                return;
            }

            familyName = "<не семейство>";
            typeName = typeEl == null ? "<без типа>" : SafeTrim(typeEl.Name);
        }

        public static string GetSection(Document doc, Element el)
            => GetParameterValue(doc, el, ArmSpecParameters.Section)
                ?? GetParameterValue(doc, el, "ADSK_Штамп_Раздел проекта");

        public static string GetElementMark(Document doc, Element el)
            => GetParameterValue(doc, el, ArmSpecParameters.ElementMark)
                ?? GetParameterValue(doc, el, "ADSK_Марка");

        public static string GetConstructionMark(Document doc, Element el)
            => GetParameterValue(doc, el, ArmSpecParameters.ConstructionMark)
                ?? GetParameterValue(doc, el, "ADSK_Марка конструкции");

        /// <summary>«Марка» экземпляра, марка типоразмера, затем «Марка элемента».</summary>
        public static string GetMark(Document doc, Element el)
        {
            if (el == null) return "";

            string value = ReadParameterOrNull(el.get_Parameter(BuiltInParameter.ALL_MODEL_MARK));
            if (!string.IsNullOrEmpty(value)) return value;

            Element typeEl = el as ElementType ?? GetCachedTypeElement(el, doc);
            value = ReadParameterOrNull(typeEl?.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK));
            return value ?? GetElementMark(doc, el) ?? "";
        }

        /// <summary>
        /// Элемент типа через кэш: <c>doc.GetElement(el.GetTypeId())</c> повторялся
        /// на каждом элементе по нескольку раз (в фильтрах и в группировке).
        /// </summary>
        private static Element GetCachedTypeElement(Element el, Document doc)
        {
            ParameterCache cache = ParameterCache.For(doc);
            if (cache != null) return cache.GetTypeElement(el);

            return doc?.GetElement(el.GetTypeId());
        }

        public static string GetLevelName(Document doc, Element el)
        {
            try
            {
                ElementId levelId = el?.LevelId;
                if (levelId == null || levelId == ElementId.InvalidElementId) return "";
                return doc.GetElement(levelId) is Level level ? SafeTrim(level.Name) : "";
            }
            catch
            {
                return "";
            }
        }

        // ---------- вид / лист / группа ----------

        public static Dictionary<ElementId, (string Name, string Number)> BuildViewToSheetMap(Document doc)
        {
            var map = new Dictionary<ElementId, (string, string)>();
            foreach (Viewport vp in new FilteredElementCollector(doc)
                         .OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                ElementId sheetId = vp.SheetId;
                ElementId viewId = vp.ViewId;
                if (sheetId == ElementId.InvalidElementId || viewId == ElementId.InvalidElementId) continue;
                if (!(doc.GetElement(sheetId) is ViewSheet sheet)) continue;
                if (map.ContainsKey(viewId)) continue;
                map[viewId] = (sheet.Name, sheet.SheetNumber);
            }
            return map;
        }

        public static void ResolveViewAndSheet(
            Element element, Document doc,
            Dictionary<ElementId, (string Name, string Number)> map,
            out string viewName, out string sheetName, out string sheetNumber)
        {
            viewName = sheetName = sheetNumber = null;
            if (element == null) return;

            ElementId viewId = element.OwnerViewId;
            if (viewId == ElementId.InvalidElementId &&
                element.GroupId != ElementId.InvalidElementId &&
                doc.GetElement(element.GroupId) is Group grp)
                viewId = grp.OwnerViewId;

            if (viewId == ElementId.InvalidElementId) return;

            Element viewEl = doc.GetElement(viewId);
            if (viewEl is ViewSheet direct)
            {
                sheetName = direct.Name;
                sheetNumber = direct.SheetNumber;
                viewName = "<на листе>";
            }
            else if (viewEl is View v)
            {
                viewName = v.Name;
                if (map.TryGetValue(viewId, out var si))
                {
                    sheetName = si.Name;
                    sheetNumber = si.Number;
                }
            }
        }

        public static string GetGroupName(Document doc, Element el)
        {
            try
            {
                ElementId gid = el?.GroupId;
                if (gid == null || gid == ElementId.InvalidElementId) return null;

                if (doc.GetElement(gid) is Group g)
                {
                    if (!string.IsNullOrEmpty(g.Name)) return g.Name;
                    if (g.GroupType != null && !string.IsNullOrEmpty(g.GroupType.Name))
                        return g.GroupType.Name;
                }
                return $"<группа Id {gid.Value}>";
            }
            catch { return null; }
        }

        // ---------- группировка для отчёта и листа «Сводка» ----------

        public static SearchBuckets CollectBuckets(Document doc, IEnumerable<ElementId> ids)
        {
            var buckets = new SearchBuckets();
            if (doc == null || ids == null) return buckets;

            var viewToSheet = BuildViewToSheetMap(doc);

            foreach (ElementId id in ids)
            {
                AddToBuckets(doc, id, buckets, viewToSheet);
            }

            return buckets;
        }

        /// <summary>
        /// Добавить один элемент в группы «лист → вид → семейство/тип».
        /// Отдельным методом — чтобы поиск мог группировать найденное порциями
        /// (и прерывать это по кнопке «Отменить»), а не одним длинным проходом.
        /// </summary>
        public static void AddToBuckets(Document doc, ElementId id, SearchBuckets buckets,
            Dictionary<ElementId, (string Name, string Number)> viewToSheet)
        {
            if (doc == null || buckets == null || id == null) return;

            Element el = doc.GetElement(id);
            if (el == null) return;

            buckets.Total++;

            GetFamilyAndType(el, doc, out string fam, out string typ);
            ResolveViewAndSheet(el, doc, viewToSheet,
                out string viewName, out string sheetName, out string sheetNum);

            if (string.IsNullOrEmpty(viewName))
            {
                buckets.NoView++;
                viewName = "<вид не определён>";
            }

            string groupName = el.GroupId != ElementId.InvalidElementId
                ? GetGroupName(doc, el)
                : null;

            ViewBucket vb;
            if (!string.IsNullOrEmpty(sheetName))
            {
                string key = sheetNum + "|" + sheetName;
                if (!buckets.Sheets.TryGetValue(key, out SheetBucket b))
                    buckets.Sheets[key] = b = new SheetBucket { Name = sheetName, Number = sheetNum };
                if (!b.Views.TryGetValue(viewName, out vb))
                    b.Views[viewName] = vb = new ViewBucket();
                b.TotalInstances++;
            }
            else
            {
                if (!buckets.OrphanViews.TryGetValue(viewName, out vb))
                    buckets.OrphanViews[viewName] = vb = new ViewBucket();
            }

            vb.IncrementFamilyType(fam, typ, el.Id.Value);
            if (!string.IsNullOrEmpty(groupName)) vb.IncrementGroup(groupName);
        }

        public static string ComposeReport(string header, int total, SearchBuckets buckets)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(header)) sb.AppendLine(header);
            sb.AppendLine($"Найдено экземпляров: {total}");
            sb.AppendLine($"Листов: {buckets.Sheets.Count}");
            sb.AppendLine($"Видов без листа: {buckets.OrphanViews.Count}");
            sb.AppendLine();

            foreach (var b in buckets.Sheets.Values
                         .OrderBy(s => s.Number, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"=== Лист «{b.Name}» №{b.Number} (экз.: {b.TotalInstances}) ===");
                foreach (var vp in b.Views.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    AppendViewLine(sb, vp.Key, vp.Value);
                sb.AppendLine();
            }

            if (buckets.OrphanViews.Count > 0)
            {
                sb.AppendLine("=== Виды без листа ===");
                foreach (var p in buckets.OrphanViews.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    AppendViewLine(sb, p.Key, p.Value);
            }

            if (buckets.NoView > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Экземпляров без определённого вида: {buckets.NoView}");
            }
            return sb.ToString();
        }

        private static void AppendViewLine(StringBuilder sb, string viewName, ViewBucket b)
        {
            var parts = new List<string>();
            foreach (var fp in b.FamilyTypes.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var fam = fp.Key;
                var types = fp.Value;
                if (types.Count == 1)
                {
                    var only = types.First();
                    parts.Add($"{fam} [{only.Key}] ({only.Value})");
                }
                else
                {
                    string typesText = string.Join(", ",
                        types.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
                             .Select(t => $"{t.Key} ({t.Value})"));
                    parts.Add($"{fam} ({types.Values.Sum()}): {typesText}");
                }
            }
            sb.Append($"  Вид «{viewName}» — {string.Join("; ", parts)}");
            if (b.Groups.Count > 0)
            {
                var groups = b.Groups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.Value > 1 ? $"{g.Key} ({g.Value})" : g.Key);
                sb.Append($" | Группы: {string.Join(", ", groups)}");
            }
            sb.AppendLine();
        }
    }

    /// <summary>Итог группировки найденного: листы → виды → семейства/типы.</summary>
    internal sealed class SearchBuckets
    {
        public Dictionary<string, SheetBucket> Sheets =
            new Dictionary<string, SheetBucket>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ViewBucket> OrphanViews =
            new Dictionary<string, ViewBucket>(StringComparer.OrdinalIgnoreCase);
        public int Total;
        public int NoView;
    }
}
