using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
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

            Sessions.RemoveAll(s => s.Document == null || !s.Document.IsValidObject);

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

            Handler = new SearchHandler(this);
            ExternalEvent = ExternalEvent.Create(Handler);

            Window = new SearchWindow(this);
            Window.Title += " — " + Document.Title;
            new WindowInteropHelper(Window).Owner = owner;
            Window.Closed += (s, e) => ReleaseWindow();
            Window.PresetFromSelection(takeParamsFromSelection);
            Window.Show();
        }

        private void ReleaseWindow()
        {
            Window = null;
            ExternalEvent = null;
            Handler = null;
        }

        public void RunSearch(SearchRequest request)
        {
            if (Handler == null || ExternalEvent == null) return;
            Handler.PendingRequest = request;
            ExternalEvent.Raise();
        }

        /// <summary>
        /// Собрать данные для Excel. Чтение параметров выполняется в ExternalEvent
        /// (в контексте Revit), а запись файла — уже в окне, без обращения к API.
        /// </summary>
        public bool RunExport(ElementExportRequest request)
        {
            if (Handler == null || ExternalEvent == null) return false;

            // Пока не выполнен поставленный поиск, выгрузку не ставим:
            // иначе Revit выполнит только одно из двух действий.
            if (Handler.PendingRequest != null) return false;

            Handler.PendingExport = request;
            try
            {
                ExternalEventRequest status = ExternalEvent.Raise();
                if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending)
                    return true;
            }
            catch
            {
                // ниже — общий сброс
            }

            Handler.PendingExport = null;
            return false;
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

        /// <summary>«◦ Марка конструкции» — подстрока в значении параметра.</summary>
        public string ConstructionMark;

        /// <summary>«ЕС_Посл Автор» — подстрока в значении параметра (последний автор).</summary>
        public string LastAuthor;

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

        /// <summary>Прочитать семейство/тип из выделения и искать похожие в области.</summary>
        public bool TakeParamsFromSelection;

        public static SearchRequest FromSelection()
            => new SearchRequest { FromSelectionOnly = true };
    }

    internal sealed class SearchResult
    {
        public List<ElementId> Ids = new List<ElementId>();
        public string Report;
        public string UsedFamilyName;
        public string UsedTypeName;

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

        public SearchHandler(ElementSearchSession session) { _session = session; }

        public void Execute(UIApplication app)
        {
            var request = PendingRequest;
            var export = PendingExport;
            PendingRequest = null;
            PendingExport = null;

            if (export != null)
            {
                CollectExport(export);
                return;
            }
            if (request == null) return;

            SearchResult result;
            try
            {
                result = PerformSearch(_session.Document, _session.UiApp, request);
            }
            catch (Exception ex)
            {
                result = new SearchResult { Report = "Ошибка поиска: " + ex.Message };
            }

            _session.LastFoundIds.Clear();
            _session.LastFoundIds.AddRange(result.Ids);
            _session.LastBuckets = result.Buckets;

            if (result.Ids.Count > 0)
            {
                try { _session.UiApp.ActiveUIDocument?.Selection.SetElementIds(result.Ids); }
                catch { }
            }

            _session.Window?.UpdateReport(
                result.Report ?? "",
                result.Ids.Count,
                result.UsedFamilyName,
                result.UsedTypeName);
        }

        /// <summary>Сбор подробных данных для Excel — в контексте Revit.</summary>
        private void CollectExport(ElementExportRequest request)
        {
            if (request == null) return;

            try
            {
                List<ExportElementOnSheetExcell> sheets =
                    ElementExcelExport.BuildSheets(_session.Document, request.Ids, request.Options);

                _session.Window?.ExportReady(sheets, request.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                _session.Window?.ExportFailed("Не удалось собрать данные для Excel:\r\n" + ex.Message);
            }
        }

        public string GetName() => "Поиск элементов";

        // ---------------------------------------------------------------
        private static SearchResult PerformSearch(Document doc, UIApplication uiApp, SearchRequest req)
        {
            var result = new SearchResult();
            if (doc == null)
            {
                result.Report = "Нет активного документа Revit.";
                return result;
            }

            // ----- 0) Вернуть выделение как результат -----
            if (req.FromSelectionOnly)
            {
                ICollection<ElementId> selection = uiApp?.ActiveUIDocument?.Selection.GetElementIds();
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

            // ----- 0.5) Прочитать семейство/тип из выделения -----
            if (req.TakeParamsFromSelection)
            {
                if (!TryReadFamilyFromSelection(doc, uiApp,
                        out string fam, out string typ, out int selCount))
                {
                    result.Report =
                        "Не удалось прочитать семейство/тип из выделения.\r\n" +
                        "Выделите экземпляр семейства (например, строку спецификации).";
                    return result;
                }

                req.FamilyName = fam;
                req.TypeName = typ;
                result.UsedFamilyName = fam;
                result.UsedTypeName = typ;
            }

            // ----- 1) Фильтры -----
            string famQuery = SafeTrim(req.FamilyName);
            string typeQuery = SafeTrim(req.TypeName);

            string sectionFilter = SafeTrim(req.Section);
            string elementMarkFilter = SafeTrim(req.ElementMark);
            string markFilter = SafeTrim(req.Mark);
            string constructionMarkFilter = SafeTrim(req.ConstructionMark);
            string lastAuthorFilter = SafeTrim(req.LastAuthor);

            string paramFilter = SafeTrim(req.ParameterName);
            string paramValue = SafeTrim(req.ParameterValue);
            string paramFilter2 = SafeTrim(req.ParameterName2);
            string paramValue2 = SafeTrim(req.ParameterValue2);

            bool useTypeFilter = !string.IsNullOrEmpty(famQuery) || !string.IsNullOrEmpty(typeQuery);
            bool useParamFilter = !string.IsNullOrEmpty(paramFilter) && !string.IsNullOrEmpty(paramValue);
            bool useParamFilter2 = !string.IsNullOrEmpty(paramFilter2) && !string.IsNullOrEmpty(paramValue2);
            bool useNamedFilters = !string.IsNullOrEmpty(sectionFilter)
                                   || !string.IsNullOrEmpty(elementMarkFilter)
                                   || !string.IsNullOrEmpty(markFilter)
                                   || !string.IsNullOrEmpty(constructionMarkFilter)
                                   || !string.IsNullOrEmpty(lastAuthorFilter)
                                   || req.IncludeInSpec.HasValue;

            // Искать можно и без семейства/типа — по разделу, маркам, учёту или параметрам.
            if (!useTypeFilter && !useParamFilter && !useParamFilter2 && !useNamedFilters)
            {
                result.Report =
                    "Не заданы фильтры.\r\n" +
                    "Заполните раздел / марку элемента / марку или выберите «Учет в спецификации» " +
                    "(можно несколько сразу), либо укажите семейство/тип или параметры.";
                return result;
            }

            // ----- 2) Область действия -----
            HashSet<ElementId> scopeViews = null;
            string scopeLabel = "вся модель";

            if (req.CurrentSheetOnly)
            {
                View active = doc.ActiveView;
                scopeViews = GetViewsOnActiveSheet(doc, active);
                if (scopeViews.Count == 0)
                {
                    result.Report = active == null
                        ? "Нет активного вида."
                        : $"Активный вид «{active.Name}» не размещён на листе — область поиска не определена.";
                    return result;
                }
                scopeLabel = "лист: " + active.Name;
            }
            else if (req.CurrentViewOnly)
            {
                scopeViews = new HashSet<ElementId>();
                if (doc.ActiveView != null)
                    scopeViews.Add(doc.ActiveView.Id);
                else
                {
                    result.Report = "Нет активного вида.";
                    return result;
                }
                scopeLabel = "вид: " + doc.ActiveView.Name;
            }

            // ----- 3) Отбираем типоразмеры (только если задан семейство/тип) -----
            HashSet<ElementId> targetSymbolIds = null;
            string familyLabel = null;
            string typeLabel = null;

            if (useTypeFilter)
            {
                targetSymbolIds = new HashSet<ElementId>();
                foreach (FamilySymbol sym in new FilteredElementCollector(doc)
                             .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                {
                    if (!string.IsNullOrEmpty(famQuery) &&
                        !NameMatches(SafeTrim(sym.FamilyName), famQuery, req.NameStartsWith))
                        continue;

                    if (!string.IsNullOrEmpty(typeQuery) &&
                        !NameMatches(SafeTrim(sym.Name), typeQuery, req.TypeNameStartsWith))
                        continue;

                    targetSymbolIds.Add(sym.Id);
                    if (familyLabel == null) familyLabel = SafeTrim(sym.FamilyName);
                    if (typeLabel == null) typeLabel = SafeTrim(sym.Name);
                }

                if (targetSymbolIds.Count == 0)
                {
                    result.Report = string.Format(
                        "Типоразмеры по фильтру не найдены (семейство «{0}», тип «{1}»{2}).",
                        famQuery, typeQuery, req.NameStartsWith ? ", сравнение по префиксу" : "");
                    return result;
                }
            }

            // ----- 4) Собираем экземпляры -----
            var all = new FilteredElementCollector(doc).WhereElementIsNotElementType();
            var matched = new List<ElementId>();

            foreach (Element el in all)
            {
                if (targetSymbolIds != null && !targetSymbolIds.Contains(el.GetTypeId()))
                    continue;

                if (scopeViews != null && !IsInScope(doc, el, scopeViews))
                    continue;

                if (!MatchesNamedFilters(doc, el, req, sectionFilter, elementMarkFilter, markFilter,
                        constructionMarkFilter, lastAuthorFilter))
                    continue;

                if (useParamFilter)
                {
                    string actual = GetParameterValue(doc, el, paramFilter);
                    if (actual == null) continue;
                    if (actual.IndexOf(paramValue, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }

                if (useParamFilter2)
                {
                    string actual = GetParameterValue(doc, el, paramFilter2);
                    if (actual == null) continue;
                    if (actual.IndexOf(paramValue2, StringComparison.OrdinalIgnoreCase) < 0) continue;
                }

                matched.Add(el.Id);
            }

            if (matched.Count == 0)
            {
                result.Report = "Ничего не найдено по заданным фильтрам.";
                return result;
            }

            // ----- 5) Отчёт -----
            string header = $"Область: {scopeLabel}";
            if (!string.IsNullOrEmpty(sectionFilter))
                header += $" | раздел «{sectionFilter}»";
            if (!string.IsNullOrEmpty(elementMarkFilter))
                header += $" | марка элемента «{elementMarkFilter}»";
            if (!string.IsNullOrEmpty(markFilter))
                header += $" | марка «{markFilter}»";
            if (!string.IsNullOrEmpty(constructionMarkFilter))
                header += $" | марка конструкции «{constructionMarkFilter}»";
            if (!string.IsNullOrEmpty(lastAuthorFilter))
                header += $" | ЕС_Посл Автор содержит «{lastAuthorFilter}»";
            if (req.IncludeInSpec.HasValue)
                header += req.IncludeInSpec.Value
                    ? " | учет в спецификации: да"
                    : " | учет в спецификации: нет";
            if (useParamFilter)
                header += $" | параметр «{paramFilter}» содержит «{paramValue}»";
            if (useParamFilter2)
                header += $" | параметр «{paramFilter2}» содержит «{paramValue2}»";
            if (useTypeFilter)
                header += $" | семейство «{familyLabel}»"
                          + (req.NameStartsWith ? " (по префиксу)" : "");
            if (!string.IsNullOrEmpty(typeQuery))
                header += $" [{typeLabel}]" + (req.TypeNameStartsWith ? " (по префиксу)" : "");

            result.Ids = matched;
            result.Buckets = CollectBuckets(doc, matched);
            result.Report = ComposeReport(header, matched.Count, result.Buckets);
            return result;
        }

        // ---------------------------------------------------------------
        /// <summary>
        /// Именованные фильтры складываются по «И»: раздел + марка элемента + марка + учёт.
        /// Пустое поле — условие не применяется.
        /// </summary>
        private static bool MatchesNamedFilters(Document doc, Element el, SearchRequest req,
            string sectionFilter, string elementMarkFilter, string markFilter,
            string constructionMarkFilter, string lastAuthorFilter)
        {
            if (!string.IsNullOrEmpty(sectionFilter) &&
                !ContainsText(GetParameterValue(doc, el, "Раздел"), sectionFilter))
                return false;

            if (!string.IsNullOrEmpty(elementMarkFilter) &&
                !ContainsText(GetParameterValue(doc, el, "Марка элемента"), elementMarkFilter))
                return false;

            if (!string.IsNullOrEmpty(markFilter))
            {
                // «Марка» — стандартный параметр Revit; если он пуст, пробуем «Марка элемента»
                string markValue = GetMark(doc, el);
                if (string.IsNullOrEmpty(markValue))
                    markValue = GetParameterValue(doc, el, "Марка элемента");

                if (!ContainsText(markValue, markFilter)) return false;
            }

            if (!string.IsNullOrEmpty(constructionMarkFilter) &&
                !ContainsText(GetParameterValue(doc, el, SearchUtils.ConstructionMarkParameter),
                    constructionMarkFilter))
                return false;

            if (!string.IsNullOrEmpty(lastAuthorFilter) &&
                !ContainsText(GetParameterValue(doc, el, SearchUtils.LastAuthorParameter),
                    lastAuthorFilter))
                return false;

            if (req.IncludeInSpec.HasValue)
            {
                bool? included = GetYesNoParameter(doc, el, SearchUtils.IncludeInSpecParameterName);
                if (!included.HasValue || included.Value != req.IncludeInSpec.Value) return false;
            }

            return true;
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
        private static bool TryReadFamilyFromSelection(
            Document doc, UIApplication uiApp,
            out string familyName, out string typeName, out int selectedCount)
        {
            familyName = typeName = null;
            selectedCount = 0;

            var selected = uiApp.ActiveUIDocument.Selection.GetElementIds();
            if (selected == null || selected.Count == 0) return false;
            selectedCount = selected.Count;

            foreach (var id in selected)
            {
                var el = doc.GetElement(id);
                if (el == null) continue;

                FamilySymbol sym = el as FamilySymbol;
                if (sym == null)
                {
                    var tid = el.GetTypeId();
                    if (tid != ElementId.InvalidElementId)
                        sym = doc.GetElement(tid) as FamilySymbol;
                }
                if (sym == null) continue;

                string fam = SafeTrim(sym.FamilyName);
                if (string.IsNullOrEmpty(fam)) continue;

                familyName = fam;
                typeName = SafeTrim(sym.Name);
                return true;
            }
            return false;
        }

        // ---------------------------------------------------------------
        private static bool IsInScope(Document doc, Element el, HashSet<ElementId> scopeViews)
        {
            if (scopeViews.Contains(el.OwnerViewId)) return true;

            if (el.OwnerViewId == ElementId.InvalidElementId)
            {
                foreach (var vid in scopeViews)
                {
                    if (!(doc.GetElement(vid) is View v)) continue;
                    if (v.IsTemplate) continue;
                    try
                    {
                        if (!el.IsHidden(v)) return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        private static HashSet<ElementId> GetViewsOnActiveSheet(Document doc, View activeView)
        {
            var result = new HashSet<ElementId>();
            ViewSheet sheet = activeView as ViewSheet;

            if (sheet == null && activeView != null)
            {
                foreach (Viewport vp in new FilteredElementCollector(doc)
                             .OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    if (vp.ViewId == activeView.Id)
                    {
                        sheet = doc.GetElement(vp.SheetId) as ViewSheet;
                        break;
                    }
                }
            }

            if (sheet == null) return result;

            result.Add(sheet.Id);
            foreach (Viewport vp in new FilteredElementCollector(doc)
                         .OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                if (vp.SheetId == sheet.Id)
                    result.Add(vp.ViewId);
            }
            return result;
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
        private System.Windows.Controls.TextBox _txtConstructionMark;
        private System.Windows.Controls.TextBox _txtLastAuthor;
        private System.Windows.Controls.ComboBox _cmbIncludeInSpec;
        private System.Windows.Controls.TextBox _txtParamName;
        private System.Windows.Controls.TextBox _txtParamValue;
        private System.Windows.Controls.TextBox _txtParamName2;
        private System.Windows.Controls.TextBox _txtParamValue2;
        private CheckBox _chkTakeOnlySelection;
        private CheckBox _chkTakeParamsFromSelection;
        private System.Windows.Controls.TextBox _txtReport;
        private TextBlock _txtStatus;
        private Button _btnFind;
        private Button _btnExcel;
        private Button _btnCsv;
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
            Width = 720;
            Height = 760;
            MinWidth = 600;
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
            var paramPanel = new GroupBox { Header = "Фильтры (условия складываются)", Margin = new Thickness(0, 0, 0, 8) };
            var pgrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 5; i++)
                pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Раздел / Марка элемента
            pgrid.Children.Add(MakeLabel("Раздел:", 0, 0));
            _txtSection = MakeFilterBox("Например: КЖ0. Пусто — без фильтра. Ищется и «Раздел», и «◦ Раздел».");
            System.Windows.Controls.Grid.SetRow(_txtSection, 0);
            System.Windows.Controls.Grid.SetColumn(_txtSection, 1);
            pgrid.Children.Add(_txtSection);

            pgrid.Children.Add(MakeLabel("Марка элемента:", 0, 2));
            _txtElementMark = MakeFilterBox("Например: КР1 или 10-Ск1. Ищется и «Марка элемента», и «• Марка элемента».");
            System.Windows.Controls.Grid.SetRow(_txtElementMark, 0);
            System.Windows.Controls.Grid.SetColumn(_txtElementMark, 3);
            pgrid.Children.Add(_txtElementMark);

            // Марка / Учет в спецификации
            pgrid.Children.Add(MakeLabel("Марка:", 1, 0));
            _txtMark = MakeFilterBox("Параметр «Марка» (стандартный ALL_MODEL_MARK). Пусто — без фильтра.");
            System.Windows.Controls.Grid.SetRow(_txtMark, 1);
            System.Windows.Controls.Grid.SetColumn(_txtMark, 1);
            pgrid.Children.Add(_txtMark);

            pgrid.Children.Add(MakeLabel("Учет в спецификации:", 1, 2));
            _cmbIncludeInSpec = new System.Windows.Controls.ComboBox
            {
                Margin = new Thickness(4, 2, 10, 2),
                ToolTip = "Параметр «• Учет в спецификации»: да / нет. «все» — без фильтра."
            };
            _cmbIncludeInSpec.Items.Add(IncludeAllLabel);
            _cmbIncludeInSpec.Items.Add(IncludeYesLabel);
            _cmbIncludeInSpec.Items.Add(IncludeNoLabel);
            _cmbIncludeInSpec.SelectedIndex = 0;
            System.Windows.Controls.Grid.SetRow(_cmbIncludeInSpec, 1);
            System.Windows.Controls.Grid.SetColumn(_cmbIncludeInSpec, 3);
            pgrid.Children.Add(_cmbIncludeInSpec);

            // Марка конструкции / ЕС_Посл Автор
            pgrid.Children.Add(MakeLabel("Марка конструкции:", 2, 0));
            _txtConstructionMark = MakeFilterBox("Параметр «◦ Марка конструкции». Например: Пм1. «содержит», без учёта регистра.");
            System.Windows.Controls.Grid.SetRow(_txtConstructionMark, 2);
            System.Windows.Controls.Grid.SetColumn(_txtConstructionMark, 1);
            pgrid.Children.Add(_txtConstructionMark);

            pgrid.Children.Add(MakeLabel("ЕС_Посл Автор:", 2, 2));
            _txtLastAuthor = MakeFilterBox("Подстрока в параметре «ЕС_Посл Автор»: например, фамилия или часть логина.");
            System.Windows.Controls.Grid.SetRow(_txtLastAuthor, 2);
            System.Windows.Controls.Grid.SetColumn(_txtLastAuthor, 3);
            pgrid.Children.Add(_txtLastAuthor);

            // Дополнительный любой параметр
            pgrid.Children.Add(MakeLabel("Другой параметр:", 3, 0));
            _txtParamName = MakeFilterBox("Имя параметра: «Тип элемента», «ADSK_Наименование», «◦ Марка конструкции»…");
            System.Windows.Controls.Grid.SetRow(_txtParamName, 3);
            System.Windows.Controls.Grid.SetColumn(_txtParamName, 1);
            pgrid.Children.Add(_txtParamName);

            pgrid.Children.Add(MakeLabel("содержит:", 3, 2));
            _txtParamValue = MakeFilterBox("Значение, которое должно содержаться (без учёта регистра).");
            System.Windows.Controls.Grid.SetRow(_txtParamValue, 3);
            System.Windows.Controls.Grid.SetColumn(_txtParamValue, 3);
            pgrid.Children.Add(_txtParamValue);

            // Второй произвольный параметр — условия складываются по «И»
            pgrid.Children.Add(MakeLabel("Другой параметр 2:", 4, 0));
            _txtParamName2 = MakeFilterBox("Второй параметр: «Тип элемента», «ЕС_Посл Автор», «Марка сборки»…");
            System.Windows.Controls.Grid.SetRow(_txtParamName2, 4);
            System.Windows.Controls.Grid.SetColumn(_txtParamName2, 1);
            pgrid.Children.Add(_txtParamName2);

            pgrid.Children.Add(MakeLabel("содержит:", 4, 2));
            _txtParamValue2 = MakeFilterBox("Значение второго параметра (без учёта регистра).");
            System.Windows.Controls.Grid.SetRow(_txtParamValue2, 4);
            System.Windows.Controls.Grid.SetColumn(_txtParamValue2, 3);
            pgrid.Children.Add(_txtParamValue2);

            paramPanel.Content = pgrid;
            System.Windows.Controls.Grid.SetRow(paramPanel, 2);
            root.Children.Add(paramPanel);

            // --- Блок 3.5: работа с выделением ---
            var selectionPanel = new GroupBox { Header = "Работа с выделением", Margin = new Thickness(0, 0, 0, 8) };
            var selGrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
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
                Margin = new Thickness(0, 2, 0, 2)
            };

            _chkTakeOnlySelection.Checked += (s, e) =>
            {
                _chkTakeParamsFromSelection.IsChecked = false;
                _txtFamily.IsEnabled = false;
                _txtType.IsEnabled = false;
            };
            _chkTakeOnlySelection.Unchecked += (s, e) =>
            {
                if (_chkTakeParamsFromSelection.IsChecked != true)
                {
                    _txtFamily.IsEnabled = true;
                    _txtType.IsEnabled = true;
                }
            };

            _chkTakeParamsFromSelection.Checked += (s, e) =>
            {
                _chkTakeOnlySelection.IsChecked = false;
                _txtFamily.IsEnabled = false;
                _txtType.IsEnabled = false;
            };
            _chkTakeParamsFromSelection.Unchecked += (s, e) =>
            {
                if (_chkTakeOnlySelection.IsChecked != true)
                {
                    _txtFamily.IsEnabled = true;
                    _txtType.IsEnabled = true;
                }
            };

            System.Windows.Controls.Grid.SetRow(_chkTakeOnlySelection, 0);
            System.Windows.Controls.Grid.SetRow(_chkTakeParamsFromSelection, 1);
            selGrid.Children.Add(_chkTakeOnlySelection);
            selGrid.Children.Add(_chkTakeParamsFromSelection);

            selectionPanel.Content = selGrid;
            System.Windows.Controls.Grid.SetRow(selectionPanel, 3);
            root.Children.Add(selectionPanel);

            // --- Блок 4: кнопки ---
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 8)
            };
            _btnFind = new Button { Content = "Найти", Width = 110, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            _btnExcel = new Button { Content = "Выгрузить в Excel…", Width = 170, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
            _btnCsv = new Button { Content = "CSV…", Width = 90, IsEnabled = false };

            _btnFind.Click += BtnFind_Click;
            _btnExcel.Click += BtnExcel_Click;
            _btnCsv.Click += BtnCsv_Click;

            buttons.Children.Add(_btnFind);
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

            Content = root;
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

        private static System.Windows.Controls.TextBox MakeFilterBox(string toolTip)
        {
            return new System.Windows.Controls.TextBox
            {
                Margin = new Thickness(4, 2, 10, 2),
                ToolTip = toolTip
            };
        }

        // ---------------------------------------------------------------
        public void UpdateReport(string report, int count, string usedFamily, string usedType)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _txtReport.Text = report ?? "";
                _txtStatus.Text = $"Найдено: {count}";

                if (!string.IsNullOrEmpty(usedFamily) || !string.IsNullOrEmpty(usedType))
                {
                    _txtFamily.Text = usedFamily ?? "";
                    _txtType.Text = usedType ?? "";
                    _txtStatus.Text += $"   •   из выделения: «{usedFamily}» [{usedType}]";
                }

                SetBusy(false);
            }));
        }

        /// <summary>
        /// Если перед вызовом команды в модели было выделение — сразу ставим галочку
        /// «Взять параметры для поиска из выделенного».
        /// </summary>
        public void PresetFromSelection(bool hasSelection)
        {
            if (!hasSelection || _chkTakeParamsFromSelection == null) return;

            if (_chkTakeParamsFromSelection.IsChecked != true)
                _chkTakeParamsFromSelection.IsChecked = true;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            bool hasResults = _session.LastFoundIds.Count > 0;

            _btnFind.IsEnabled = !busy;
            _btnExcel.IsEnabled = !busy && hasResults;
            _btnCsv.IsEnabled = !busy && hasResults;
        }

        // ---------------------------------------------------------------
        private void BtnFind_Click(object sender, RoutedEventArgs e)
        {
            bool takeOnly = _chkTakeOnlySelection.IsChecked == true;
            bool takeParams = _chkTakeParamsFromSelection.IsChecked == true;

            // Взять только выделенное
            if (takeOnly)
            {
                _session.RunSearch(SearchRequest.FromSelection());
                return;
            }

            string familyName = SafeTrim(_txtFamily.Text);
            string typeName = SafeTrim(_txtType.Text);

            string section = SafeTrim(_txtSection.Text);
            string elementMark = SafeTrim(_txtElementMark.Text);
            string mark = SafeTrim(_txtMark.Text);
            string constructionMark = SafeTrim(_txtConstructionMark.Text);
            string lastAuthor = SafeTrim(_txtLastAuthor.Text);
            bool? includeInSpec = SelectedIncludeInSpec();

            string paramName = SafeTrim(_txtParamName.Text);
            string paramValue = SafeTrim(_txtParamValue.Text);
            string paramName2 = SafeTrim(_txtParamName2.Text);
            string paramValue2 = SafeTrim(_txtParamValue2.Text);

            bool hasTypeFilter = !string.IsNullOrEmpty(familyName) || !string.IsNullOrEmpty(typeName);
            bool hasNamedFilters = !string.IsNullOrEmpty(section)
                                   || !string.IsNullOrEmpty(elementMark)
                                   || !string.IsNullOrEmpty(mark)
                                   || !string.IsNullOrEmpty(constructionMark)
                                   || !string.IsNullOrEmpty(lastAuthor)
                                   || includeInSpec.HasValue;
            bool hasParamFilter = !string.IsNullOrEmpty(paramName) && !string.IsNullOrEmpty(paramValue);
            bool hasParamFilter2 = !string.IsNullOrEmpty(paramName2) && !string.IsNullOrEmpty(paramValue2);

            if (!takeParams && !hasTypeFilter && !hasNamedFilters && !hasParamFilter && !hasParamFilter2)
            {
                MessageBox.Show(
                    "Не заданы фильтры.\r\n\r\n" +
                    "Заполните раздел / марки / «ЕС_Посл Автор», выберите «Учет в спецификации» " +
                    "(можно несколько сразу) либо укажите семейство/тип или параметры.",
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
                Mark = mark,
                ConstructionMark = constructionMark,
                LastAuthor = lastAuthor,
                IncludeInSpec = includeInSpec,
                ParameterName = paramName,
                ParameterValue = paramValue,
                ParameterName2 = paramName2,
                ParameterValue2 = paramValue2,
                CurrentViewOnly = _chkCurrentView.IsChecked == true,
                CurrentSheetOnly = _chkCurrentSheet.IsChecked == true,
                NameStartsWith = _chkNamePrefix.IsChecked == true,
                TypeNameStartsWith = _chkTypePrefix.IsChecked == true,
                TakeParamsFromSelection = takeParams
            };
            _session.RunSearch(req);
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

        public void ExportFailed(string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetBusy(false);
                _txtStatus.Text = "Ошибка сбора данных.";
                MessageBox.Show(message, "Выгрузка в Excel",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }));
        }

        // ---------------------------------------------------------------
        private void BtnCsv_Click(object sender, RoutedEventArgs e)
        {
            var ids = _session.LastFoundIds;
            if (ids == null || ids.Count == 0)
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
            if (dlg.ShowDialog() != true) return;

            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("ElementId,UniqueId,Category,Family,Type,Mark,OwnerViewId");

                Document doc = _session.Document;
                foreach (ElementId id in ids)
                {
                    Element el = doc.GetElement(id);
                    if (el == null) continue;

                    GetFamilyAndType(el, doc, out string fam, out string typ);

                    sb.Append(id.Value).Append(',')
                      .Append(Csv(el.UniqueId)).Append(',')
                      .Append(Csv(GetCategoryName(el))).Append(',')
                      .Append(Csv(fam)).Append(',')
                      .Append(Csv(typ)).Append(',')
                      .Append(Csv(GetMark(doc, el))).Append(',')
                      .Append(el.OwnerViewId.Value)
                      .AppendLine();
                }

                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
                MessageBox.Show("Сохранено: " + dlg.FileName, "Экспорт CSV",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка записи: " + ex.Message, "Экспорт CSV",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string Csv(string s)
            => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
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

        public void IncrementFamilyType(string family, string type)
        {
            if (!FamilyTypes.TryGetValue(family, out var types))
            {
                types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                FamilyTypes[family] = types;
            }
            types.TryGetValue(type, out int c);
            types[type] = c + 1;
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
            "Лист", "№ листа", "Вид", "Семейство", "Тип", "Экземпляров"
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
                            row.Add(column, FirstValue(doc, el,
                                "• Марка элемента", "Марка элемента", "ADSK_Марка"));
                            break;
                        case "Марка сборки":
                            row.Add(column, FirstValue(doc, el, "◦ Марка сборки", "Марка сборки"));
                            break;
                        case "Марка конструкции":
                            row.Add(column, FirstValue(doc, el,
                                "◦ Марка конструкции", "ADSK_Марка конструкции", "Марка конструкции"));
                            break;
                        case "Раздел":
                            row.Add(column, FirstValue(doc, el,
                                "◦ Раздел", "ADSK_Штамп_Раздел проекта", "Раздел"));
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
            var identity = new List<(long Id, string UniqueId, string Category, string Family, string Type)>();
            var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ElementId id in ids)
            {
                Element el = doc.GetElement(id);
                if (el == null) continue;

                SearchUtils.GetFamilyAndType(el, doc, out string fam, out string typ);

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                CollectParameters(values, el.Parameters);

                Element typeEl = doc.GetElement(el.GetTypeId());
                if (typeEl != null) CollectParameters(values, typeEl.Parameters);

                foreach (string name in values.Keys) parameterNames.Add(name);

                identity.Add((el.Id.Value, el.UniqueId, SearchUtils.GetCategoryName(el), fam, typ));
                valuesByElement.Add(values);
            }

            if (identity.Count == 0) return null;

            var columns = new List<string> { "№", "ElementId", "UniqueId", "Категория", "Семейство", "Тип" };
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
                            rows.Add(SummaryRow(sheet.Name, sheet.Number, view.Key, fam.Key, type.Key, type.Value));
                    }
                }
            }

            foreach (var view in buckets.OrphanViews.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var fam in view.Value.FamilyTypes.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var type in fam.Value.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase))
                        rows.Add(SummaryRow("", "", view.Key, fam.Key, type.Key, type.Value));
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
            string viewName, string family, string type, int count)
        {
            var row = new SimpleExportRow();
            row.Add("Лист", sheetName);
            row.Add("№ листа", sheetNumber);
            row.Add("Вид", viewName);
            row.Add("Семейство", family);
            row.Add("Тип", type);
            row.Add("Экземпляров", count, true);
            return row;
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

        /// <summary>Параметр экземпляра «◦ Марка конструкции».</summary>
        public const string ConstructionMarkParameter = "◦ Марка конструкции";

        /// <summary>Параметр «ЕС_Посл Автор» — кто последним работал с элементом.</summary>
        public const string LastAuthorParameter = "ЕС_Посл Автор";

        // ---------- значения параметров ----------

        /// <summary>Значение параметра как строка; null — параметра нет или он пуст.</summary>
        public static string ReadParameterOrNull(Parameter p)
        {
            if (p == null || !p.HasValue) return null;

            try
            {
                // AsValueString отдаёт то же, что видит пользователь (с единицами, «Да/Нет»)
                string s = p.AsValueString();
                if (!string.IsNullOrEmpty(s)) return s.Trim();

                s = p.AsString();
                if (!string.IsNullOrEmpty(s)) return s.Trim();

                switch (p.StorageType)
                {
                    case StorageType.Integer:
                        return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double:
                        return p.AsDouble().ToString(CultureInfo.InvariantCulture);
                    case StorageType.ElementId:
                        ElementId id = p.AsElementId();
                        return id == null || id == ElementId.InvalidElementId
                            ? null
                            : id.Value.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Параметр по имени: экземпляр → тип → стандартный параметр Revit.
        /// Имена пробуются с префиксами ФОП («◦ », «• », «* ») и без: в проекте
        /// параметр может называться и «Раздел», и «◦ Раздел».
        /// </summary>
        public static Parameter FindParameter(Document doc, Element el, string name)
        {
            if (el == null || string.IsNullOrEmpty(name)) return null;

            Element typeEl = doc?.GetElement(el.GetTypeId());

            foreach (string variant in NameVariants(name))
            {
                Parameter p = el.LookupParameter(variant);
                if (p != null && p.HasValue) return p;

                p = typeEl?.LookupParameter(variant);
                if (p != null && p.HasValue) return p;
            }

            BuiltInParameter bip = MapNameToBuiltIn(name);
            if (bip != BuiltInParameter.INVALID)
            {
                Parameter p = el.get_Parameter(bip) ?? typeEl?.get_Parameter(bip);
                if (p != null && p.HasValue) return p;
            }

            // Последний шанс: имя с другим префиксом/пробелами («*Марка конструкции»).
            string target = NormalizeParameterName(name);
            if (target.Length > 0)
            {
                Parameter found = FindByNormalizedName(el.Parameters, target);
                if (found != null) return found;

                if (typeEl != null)
                {
                    found = FindByNormalizedName(typeEl.Parameters, target);
                    if (found != null) return found;
                }
            }

            return null;
        }

        /// <summary>Имя параметра без префикса ФОП, пробелов, в нижнем регистре.</summary>
        public static string NormalizeParameterName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;

            string text = name.Trim(TrimChars);
            if (text.Length > 1 && "◦•*".IndexOf(text[0]) >= 0)
                text = text.Substring(1);

            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        private static Parameter FindByNormalizedName(ParameterSet parameters, string target)
        {
            if (parameters == null) return null;

            foreach (Parameter p in parameters)
            {
                if (p == null || p.Definition == null || !p.HasValue) continue;
                if (NormalizeParameterName(p.Definition.Name) == target) return p;
            }
            return null;
        }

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
        {
            if (string.IsNullOrEmpty(name)) return name;

            string text = name.Trim();
            if (text.Length > 1 && "◦•*".IndexOf(text[0]) >= 0)
                return text.Substring(1).TrimStart();
            return text;
        }

        private static IEnumerable<string> NameVariants(string name)
        {
            string key = name.Trim();
            string bare = WithoutPrefix(key);

            yield return key;
            if (bare != key) yield return bare;

            yield return "◦ " + bare;
            yield return "• " + bare;
            yield return "* " + bare;
            yield return "*" + bare;
        }

        public static BuiltInParameter MapNameToBuiltIn(string name)
        {
            switch (name?.Trim().ToLowerInvariant())
            {
                case "марка":
                case "марка элемента":
                    return BuiltInParameter.ALL_MODEL_MARK;
                case "марка типоразмера":
                    return BuiltInParameter.ALL_MODEL_TYPE_MARK;
                case "описание":
                    return BuiltInParameter.ALL_MODEL_DESCRIPTION;
                case "комментарии":
                    return BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS;
                default:
                    return BuiltInParameter.INVALID;
            }
        }

        // ---------- карточка элемента ----------

        public static string GetCategoryName(Element el)
            => el?.Category?.Name ?? "";

        public static void GetFamilyAndType(Element el, Document doc,
            out string familyName, out string typeName)
        {
            typeName = null;
            if (el == null) { familyName = null; return; }

            Element typeEl = doc.GetElement(el.GetTypeId());
            if (typeEl is FamilySymbol sym)
            {
                familyName = SafeTrim(sym.FamilyName);
                typeName = SafeTrim(sym.Name);
                return;
            }

            familyName = "<не семейство>";
            typeName = typeEl == null ? "<без типа>" : SafeTrim(typeEl.Name);
        }

        /// <summary>«Марка»: с экземпляра, затем с типа.</summary>
        public static string GetMark(Document doc, Element el)
        {
            if (el == null) return "";

            string value = ReadParameterOrNull(el.get_Parameter(BuiltInParameter.ALL_MODEL_MARK));
            if (!string.IsNullOrEmpty(value)) return value;

            Element typeEl = doc?.GetElement(el.GetTypeId());
            value = ReadParameterOrNull(typeEl?.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK));
            return value ?? "";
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
                if (id == null) continue;
                Element el = doc.GetElement(id);
                if (el == null) continue;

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

                vb.IncrementFamilyType(fam, typ);
                if (!string.IsNullOrEmpty(groupName)) vb.IncrementGroup(groupName);
            }

            return buckets;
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