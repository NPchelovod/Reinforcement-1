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

            session.OpenWindow(uiApp.MainWindowHandle);
            return Result.Succeeded;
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

        public ElementSearchSession(Document doc, UIApplication uiApp)
        {
            Document = doc;
            UiApp = uiApp;
        }

        public void OpenWindow(IntPtr owner)
        {
            if (Window != null)
            {
                if (Window.WindowState == WindowState.Minimized)
                    Window.WindowState = WindowState.Normal;
                Window.Activate();
                return;
            }

            Handler = new SearchHandler(this);
            ExternalEvent = ExternalEvent.Create(Handler);

            Window = new SearchWindow(this);
            Window.Title += " — " + Document.Title;
            new WindowInteropHelper(Window).Owner = owner;
            Window.Closed += (s, e) => ReleaseWindow();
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
    }

    // ===================================================================
    //  Запрос и результат поиска
    // ===================================================================
    internal sealed class SearchRequest
    {
        public string FamilyName;
        public string TypeName;
        public string ParameterName;
        public string ParameterValue;
        public bool CurrentViewOnly;
        public bool CurrentSheetOnly;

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
    }

    // ===================================================================
    //  ExternalEvent-обработчик
    // ===================================================================
    internal sealed class SearchHandler : IExternalEventHandler
    {
        private readonly ElementSearchSession _session;
        public SearchRequest PendingRequest;

        public SearchHandler(ElementSearchSession session) { _session = session; }

        public void Execute(UIApplication app)
        {
            var request = PendingRequest;
            PendingRequest = null;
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

            if (result.Ids.Count > 0)
            {
                try { _session.UiApp.ActiveUIDocument.Selection.SetElementIds(result.Ids); }
                catch { }
            }

            _session.Window?.UpdateReport(
                result.Report ?? "",
                result.Ids.Count,
                result.UsedFamilyName,
                result.UsedTypeName);
        }

        public string GetName() => "Поиск элементов";

        // ---------------------------------------------------------------
        private static SearchResult PerformSearch(Document doc, UIApplication uiApp, SearchRequest req)
        {
            var result = new SearchResult();

            // ----- 0) Вернуть выделение как результат -----
            if (req.FromSelectionOnly)
            {
                var selected = uiApp.ActiveUIDocument.Selection.GetElementIds()
                    .Where(id =>
                    {
                        var e = doc.GetElement(id);
                        return e != null && !(e is ViewSchedule);
                    })
                    .ToList();

                if (selected.Count == 0)
                {
                    result.Report = "В модели ничего не выделено.";
                    return result;
                }

                result.Ids = selected;
                result.Report = BuildReport(doc, selected,
                    $"Источник: выделение в модели (экз.: {selected.Count})");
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

            // ----- 0.6) Валидация: нельзя без семейства/типа -----
            if (string.IsNullOrWhiteSpace(req.FamilyName) &&
                string.IsNullOrWhiteSpace(req.TypeName))
            {
                result.Report =
                    "Не задано ни семейство, ни типоразмер.\r\n" +
                    "Заполните поля или используйте галочки работы с выделением.";
                return result;
            }

            // ----- 1) Область действия -----
            HashSet<ElementId> scopeViews = null;
            string scopeLabel = "вся модель";

            if (req.CurrentSheetOnly)
            {
                scopeViews = GetViewsOnActiveSheet(doc, doc.ActiveView);
                scopeLabel = scopeViews.Count > 0
                    ? "лист: " + doc.ActiveView?.Name
                    : "лист не определён";
            }
            else if (req.CurrentViewOnly)
            {
                scopeViews = new HashSet<ElementId>();
                if (doc.ActiveView != null)
                    scopeViews.Add(doc.ActiveView.Id);
                scopeLabel = "вид: " + (doc.ActiveView?.Name ?? "?");
            }

            // ----- 2) Отбираем типоразмеры -----
            HashSet<ElementId> targetSymbolIds = new HashSet<ElementId>();
            string famQuery = SafeTrim(req.FamilyName);
            string typeQuery = SafeTrim(req.TypeName);
            bool checkType = !string.IsNullOrEmpty(typeQuery);

            foreach (FamilySymbol sym in new FilteredElementCollector(doc)
                         .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                if (!string.IsNullOrEmpty(famQuery) &&
                    !string.Equals(SafeTrim(sym.FamilyName), famQuery,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                if (checkType &&
                    !string.Equals(SafeTrim(sym.Name), typeQuery,
                        StringComparison.OrdinalIgnoreCase))
                    continue;

                targetSymbolIds.Add(sym.Id);
            }

            if (targetSymbolIds.Count == 0)
            {
                result.Report = "Типоразмеры по фильтру семейства/типа не найдены.";
                return result;
            }

            // ----- 3) Собираем экземпляры -----
            var all = new FilteredElementCollector(doc).WhereElementIsNotElementType();
            var matched = new List<ElementId>();
            string paramFilter = SafeTrim(req.ParameterName);
            string paramValue = SafeTrim(req.ParameterValue);
            bool useParamFilter = !string.IsNullOrEmpty(paramFilter) &&
                                  !string.IsNullOrEmpty(paramValue);

            foreach (Element el in all)
            {
                if (targetSymbolIds.Count > 0 &&
                    !targetSymbolIds.Contains(el.GetTypeId()))
                    continue;

                if (scopeViews != null && !IsInScope(doc, el, scopeViews))
                    continue;

                if (useParamFilter)
                {
                    string actual = GetParameterValueByName(doc, el, paramFilter);
                    if (actual == null ||
                        actual.IndexOf(paramValue, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                matched.Add(el.Id);
            }

            if (matched.Count == 0)
            {
                result.Report = "Ничего не найдено по заданным фильтрам.";
                return result;
            }

            // ----- 4) Отчёт -----
            string header = $"Область: {scopeLabel}";
            if (useParamFilter)
                header += $" | параметр «{paramFilter}» содержит «{paramValue}»";
            if (!string.IsNullOrEmpty(req.FamilyName))
                header += $" | семейство «{req.FamilyName}»";
            if (!string.IsNullOrEmpty(req.TypeName))
                header += $" [{req.TypeName}]";

            result.Ids = matched;
            result.Report = BuildReport(doc, matched, header);
            return result;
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
        private static string GetParameterValueByName(Document doc, Element el, string paramName)
        {
            Parameter p = el.LookupParameter(paramName);
            if (p != null) return ReadParameter(p);

            Element typeEl = doc.GetElement(el.GetTypeId());
            if (typeEl != null)
            {
                p = typeEl.LookupParameter(paramName);
                if (p != null) return ReadParameter(p);
            }

            BuiltInParameter bip = MapNameToBuiltIn(paramName);
            if (bip != BuiltInParameter.INVALID)
            {
                p = el.get_Parameter(bip) ?? typeEl?.get_Parameter(bip);
                if (p != null) return ReadParameter(p);
            }
            return null;
        }

        private static BuiltInParameter MapNameToBuiltIn(string name)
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

        private static string ReadParameter(Parameter p)
        {
            if (p == null) return null;
            string s = p.AsValueString();
            if (!string.IsNullOrEmpty(s)) return s.Trim();
            s = p.AsString();
            if (!string.IsNullOrEmpty(s)) return s.Trim();
            switch (p.StorageType)
            {
                case StorageType.Integer: return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.Double: return p.AsDouble().ToString(CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                    var id = p.AsElementId();
                    return (id == null || id == ElementId.InvalidElementId) ? null
                        : id.IntegerValue.ToString(CultureInfo.InvariantCulture);
            }
            return null;
        }

        // ---------------------------------------------------------------
        private static string BuildReport(Document doc, List<ElementId> elementIds, string header)
        {
            var viewToSheet = BuildViewToSheetMap(doc);
            var sheets = new Dictionary<string, SheetBucket>(StringComparer.OrdinalIgnoreCase);
            var orphan = new Dictionary<string, ViewBucket>(StringComparer.OrdinalIgnoreCase);
            int noView = 0;

            foreach (var id in elementIds)
            {
                var el = doc.GetElement(id);
                if (el == null) continue;

                GetFamilyAndType(el, doc, out string fam, out string typ);
                ResolveViewAndSheet(el, doc, viewToSheet,
                    out string viewName, out string sheetName, out string sheetNum);

                if (string.IsNullOrEmpty(viewName)) { noView++; viewName = "<вид не определён>"; }

                string groupName = null;
                if (el.GroupId != ElementId.InvalidElementId)
                    groupName = GetGroupName(doc, el);

                if (!string.IsNullOrEmpty(sheetName))
                {
                    string key = sheetNum + "|" + sheetName;
                    if (!sheets.TryGetValue(key, out var b))
                        sheets[key] = b = new SheetBucket { Name = sheetName, Number = sheetNum };
                    if (!b.Views.TryGetValue(viewName, out var vb))
                        b.Views[viewName] = vb = new ViewBucket();
                    vb.IncrementFamilyType(fam, typ);
                    if (!string.IsNullOrEmpty(groupName)) vb.IncrementGroup(groupName);
                    b.TotalInstances++;
                }
                else
                {
                    if (!orphan.TryGetValue(viewName, out var vb))
                        orphan[viewName] = vb = new ViewBucket();
                    vb.IncrementFamilyType(fam, typ);
                    if (!string.IsNullOrEmpty(groupName)) vb.IncrementGroup(groupName);
                }
            }

            return ComposeReport(header, elementIds.Count, sheets, orphan, noView);
        }

        private static Dictionary<ElementId, (string Name, string Number)> BuildViewToSheetMap(Document doc)
        {
            var map = new Dictionary<ElementId, (string, string)>();
            foreach (Viewport vp in new FilteredElementCollector(doc)
                         .OfClass(typeof(Viewport)).Cast<Viewport>())
            {
                var sheetId = vp.SheetId;
                var viewId = vp.ViewId;
                if (sheetId == ElementId.InvalidElementId || viewId == ElementId.InvalidElementId) continue;
                if (!(doc.GetElement(sheetId) is ViewSheet sheet)) continue;
                if (map.ContainsKey(viewId)) continue;
                map[viewId] = (sheet.Name, sheet.SheetNumber);
            }
            return map;
        }

        private static void ResolveViewAndSheet(
            Element element, Document doc,
            Dictionary<ElementId, (string Name, string Number)> map,
            out string viewName, out string sheetName, out string sheetNumber)
        {
            viewName = sheetName = sheetNumber = null;

            var viewId = element.OwnerViewId;
            if (viewId == ElementId.InvalidElementId &&
                element.GroupId != ElementId.InvalidElementId &&
                doc.GetElement(element.GroupId) is Group grp)
                viewId = grp.OwnerViewId;

            if (viewId == ElementId.InvalidElementId) return;

            var viewEl = doc.GetElement(viewId);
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

        private static void GetFamilyAndType(Element el, Document doc,
            out string familyName, out string typeName)
        {
            if (doc.GetElement(el.GetTypeId()) is FamilySymbol sym)
            {
                familyName = SafeTrim(sym.FamilyName);
                typeName = SafeTrim(sym.Name);
                return;
            }
            familyName = "<не семейство>";
            var te = doc.GetElement(el.GetTypeId());
            typeName = te == null ? "<без типа>" : SafeTrim(te.Name);
        }

        private static string ComposeReport(
            string header, int total,
            Dictionary<string, SheetBucket> sheets,
            Dictionary<string, ViewBucket> orphan,
            int noView)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(header)) sb.AppendLine(header);
            sb.AppendLine($"Найдено экземпляров: {total}");
            sb.AppendLine($"Листов: {sheets.Count}");
            sb.AppendLine($"Видов без листа: {orphan.Count}");
            sb.AppendLine();

            foreach (var b in sheets.Values
                         .OrderBy(s => s.Number, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"=== Лист «{b.Name}» №{b.Number} (экз.: {b.TotalInstances}) ===");
                foreach (var vp in b.Views.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    AppendViewLine(sb, vp.Key, vp.Value);
                sb.AppendLine();
            }

            if (orphan.Count > 0)
            {
                sb.AppendLine("=== Виды без листа ===");
                foreach (var p in orphan.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    AppendViewLine(sb, p.Key, p.Value);
            }

            if (noView > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Экземпляров без определённого вида: {noView}");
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

        private static string GetGroupName(Document doc, Element el)
        {
            try
            {
                var gid = el.GroupId;
                if (gid == null || gid == ElementId.InvalidElementId) return null;
                if (doc.GetElement(gid) is Group g)
                {
                    if (!string.IsNullOrEmpty(g.Name)) return g.Name;
                    if (g.GroupType != null && !string.IsNullOrEmpty(g.GroupType.Name))
                        return g.GroupType.Name;
                }
                return $"<группа Id {gid.IntegerValue}>";
            }
            catch { return null; }
        }
    }

    // ===================================================================
    //  Немодальное окно настроек и результатов
    // ===================================================================
    internal sealed class SearchWindow : Window
    {
        private readonly ElementSearchSession _session;

        private System.Windows.Controls.TextBox _txtFamily;
        private System.Windows.Controls.TextBox _txtType;
        private CheckBox _chkCurrentView;
        private CheckBox _chkCurrentSheet;
        private RadioButton _rbNoParam;
        private RadioButton _rbSection;
        private RadioButton _rbElementMark;
        private RadioButton _rbMark;
        private System.Windows.Controls.TextBox _txtParamValue;
        private CheckBox _chkTakeOnlySelection;
        private CheckBox _chkTakeParamsFromSelection;
        private System.Windows.Controls.TextBox _txtReport;
        private TextBlock _txtStatus;
        private Button _btnCsv;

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
            Height = 700;
            MinWidth = 600;
            MinHeight = 520;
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

            fgrid.Children.Add(MakeLabel("Семейство:", 0, 0));
            _txtFamily = new System.Windows.Controls.TextBox { Margin = new Thickness(4, 2, 12, 2) };
            System.Windows.Controls.Grid.SetRow(_txtFamily, 0); System.Windows.Controls.Grid.SetColumn(_txtFamily, 1);
            fgrid.Children.Add(_txtFamily);

            fgrid.Children.Add(MakeLabel("Тип:", 0, 2));
            _txtType = new System.Windows.Controls.TextBox { Margin = new Thickness(4, 2, 4, 2) };
            System.Windows.Controls.Grid.SetRow(_txtType, 0); System.Windows.Controls.Grid.SetColumn(_txtType, 3);
            fgrid.Children.Add(_txtType);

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

            // --- Блок 3: фильтр по параметру ---
            var paramPanel = new GroupBox { Header = "Фильтр по параметру", Margin = new Thickness(0, 0, 0, 8) };
            var pgrid = new System.Windows.Controls.Grid { Margin = new Thickness(8) };
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            pgrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            pgrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _rbNoParam = new RadioButton { Content = "Без фильтра", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
            _rbSection = new RadioButton { Content = "Раздел", Margin = new Thickness(0, 2, 0, 2) };
            _rbElementMark = new RadioButton { Content = "Марка элемента", Margin = new Thickness(0, 2, 0, 2) };
            _rbMark = new RadioButton { Content = "Марка", Margin = new Thickness(0, 2, 0, 2) };

            System.Windows.Controls.Grid.SetRow(_rbNoParam, 0); System.Windows.Controls.Grid.SetColumn(_rbNoParam, 0);
            System.Windows.Controls.Grid.SetRow(_rbSection, 1); System.Windows.Controls.Grid.SetColumn(_rbSection, 0);
            System.Windows.Controls.Grid.SetRow(_rbElementMark, 2); System.Windows.Controls.Grid.SetColumn(_rbElementMark, 0);
            System.Windows.Controls.Grid.SetRow(_rbMark, 3); System.Windows.Controls.Grid.SetColumn(_rbMark, 0);
            pgrid.Children.Add(_rbNoParam);
            pgrid.Children.Add(_rbSection);
            pgrid.Children.Add(_rbElementMark);
            pgrid.Children.Add(_rbMark);

            var valueLabel = MakeLabel("Значение содержит:", 0, 1);
            System.Windows.Controls.Grid.SetRow(valueLabel, 0);
            pgrid.Children.Add(valueLabel);

            _txtParamValue = new System.Windows.Controls.TextBox { Margin = new Thickness(4, 2, 4, 2), IsEnabled = false };
            System.Windows.Controls.Grid.SetRow(_txtParamValue, 1); System.Windows.Controls.Grid.SetColumn(_txtParamValue, 1);
            pgrid.Children.Add(_txtParamValue);

            _rbNoParam.Checked += (s, e) => _txtParamValue.IsEnabled = false;
            _rbSection.Checked += (s, e) => _txtParamValue.IsEnabled = true;
            _rbElementMark.Checked += (s, e) => _txtParamValue.IsEnabled = true;
            _rbMark.Checked += (s, e) => _txtParamValue.IsEnabled = true;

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
                Content = "Взять параметры для поиска из выделенного (только для спецификаций)",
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
            var btnFind = new Button { Content = "Найти", Width = 110, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            _btnCsv = new Button { Content = "Выгрузить в CSV…", Width = 160, IsEnabled = false };

            btnFind.Click += BtnFind_Click;
            _btnCsv.Click += BtnCsv_Click;

            buttons.Children.Add(btnFind);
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

                _btnCsv.IsEnabled = count > 0;
            }));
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

            // Если семейство/тип не заданы и не выбран режим "из выделения" → отказ
            if (!takeParams &&
                string.IsNullOrEmpty(familyName) &&
                string.IsNullOrEmpty(typeName))
            {
                MessageBox.Show(
                    "Не задано ни семейство, ни типоразмер.\r\n\r\n" +
                    "Заполните хотя бы одно из полей либо включите одну из галочек " +
                    "в блоке «Работа с выделением».",
                    "Поиск элементов",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string paramName = null;
            if (_rbSection.IsChecked == true) paramName = "Раздел";
            else if (_rbElementMark.IsChecked == true) paramName = "Марка элемента";
            else if (_rbMark.IsChecked == true) paramName = "Марка";

            var req = new SearchRequest
            {
                FamilyName = familyName,
                TypeName = typeName,
                ParameterName = paramName,
                ParameterValue = _txtParamValue.Text,
                CurrentViewOnly = _chkCurrentView.IsChecked == true,
                CurrentSheetOnly = _chkCurrentSheet.IsChecked == true,
                TakeParamsFromSelection = takeParams
            };
            _session.RunSearch(req);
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

                var doc = _session.Document;
                foreach (var id in ids)
                {
                    var el = doc.GetElement(id);
                    if (el == null) continue;

                    string fam = "", typ = "", mark = "";
                    var te = doc.GetElement(el.GetTypeId());
                    if (te is FamilySymbol sym) { fam = sym.FamilyName; typ = sym.Name; }
                    else if (te != null) typ = te.Name;

                    var markParam = el.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
                    if (markParam != null) mark = markParam.AsString() ?? "";

                    sb.Append(id.IntegerValue).Append(',')
                      .Append(Csv(el.UniqueId)).Append(',')
                      .Append(Csv(el.Category?.Name)).Append(',')
                      .Append(Csv(fam)).Append(',')
                      .Append(Csv(typ)).Append(',')
                      .Append(Csv(mark)).Append(',')
                      .Append(el.OwnerViewId.IntegerValue)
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
    //  Утилиты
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
    }
}