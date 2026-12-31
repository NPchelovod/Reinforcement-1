using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class OvShaftCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                message = "Откройте проект Revit.";
                return Result.Failed;
            }
            RevitModelessWindow.Show(data.Application, session => new OvShaftWindow(session));
            return Result.Succeeded;
        }
    }

    public partial class OvShaftWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private List<OvRow> _rows = new List<OvRow>();
        private sealed class Block
        {
            public string Name { get; set; }
            internal long Id;
        }

        internal OvShaftWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            Family.Text = CubeSettings.CubeFamilyName;
            Filter.Text = GetDataAllOV.parameter;
            Value.Text = GetDataAllOV.valueParameter;
            WidthName.Text = GetAllSizeOV.swidth;
            LengthName.Text = GetAllSizeOV.sheight;
            Blocks.ItemsSource = new FilteredElementCollector(session.Document).OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .Select(t => new Block { Name = t.FamilyName + " · " + t.Name, Id = t.Id.Value })
                .OrderBy(t => t.Name).ToList();
            Blocks.SelectedIndex = 0;
            if (Blocks.SelectedItem == null) Sheets.IsChecked = false;
            foreach (var field in new[] { Family, Filter, Value, WidthName, LengthName })
                field.TextChanged += InvalidateSearch;
            Scope.SelectionChanged += InvalidateSearch;
            Unique.Click += InvalidateSearch;
            Sizes.Click += (s, e) => UpdateSummary();
            Views.Click += (s, e) => UpdateCount();
            UpdateCount();
        }

        private void InvalidateSearch(object sender, RoutedEventArgs e)
        {
            _rows.Clear();
            Rows.ItemsSource = null;
            UpdateSummary();
            Status.Text = "Условия изменились. Нажмите «Найти».";
        }

        private OvOptions Read(bool create)
        {
            var opt = new OvOptions
            {
                Scope = Scope.SelectedIndex, Family = Family.Text.Trim(), Parameter = Filter.Text.Trim(),
                Value = Value.Text.Trim(), Width = WidthName.Text.Trim(), Length = LengthName.Text.Trim(),
                Unique = Unique.IsChecked == true, Dimensions = Dimensions.IsChecked == true,
                Labels = Labels.IsChecked == true, Sheets = Sheets.IsChecked == true
            };
            if ((opt.Parameter.Length == 0) != (opt.Value.Length == 0))
                throw new InvalidOperationException("Заполните параметр и значение вместе или очистите оба поля.");
            if (opt.Family.Length == 0 && opt.Parameter.Length == 0 && opt.Scope != 1)
                throw new InvalidOperationException("Задайте семейство, параметр или ограничьте поиск выделением.");
            if (opt.Width.Length == 0 || opt.Length.Length == 0)
                throw new InvalidOperationException("Введите имена параметров ширины и длины.");
            if (!create) return opt;
            if (!int.TryParse(Scale.Text, out opt.Scale) || opt.Scale < 1 || opt.Scale > 24000)
                throw new InvalidOperationException("Введите целый знаменатель масштаба от 1 до 24000.");
            if (!double.TryParse(PaddingMm.Text, out opt.Padding) || !(opt.Padding >= 12 && opt.Padding <= 500))
                throw new InvalidOperationException("Запас обрезки на бумаге должен быть от 12 до 500 мм.");
            if (opt.Sheets)
            {
                if (!(Blocks.SelectedItem is Block block)) throw new InvalidOperationException("Выберите основную надпись.");
                opt.TitleBlock = block.Id;
                if (!double.TryParse(Bottom.Text, out opt.Bottom) || !(opt.Bottom >= 0 && opt.Bottom < 2000))
                    throw new InvalidOperationException("Проверьте размер нижнего поля в мм.");
            }
            return opt;
        }

        private void Find_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var opt = Read(false);
                _session.Run(ui => OvShaft.Find(ui, opt).Select(s => s.Row).ToList(), rows =>
                {
                    _rows = rows;
                    Rows.ItemsSource = rows;
                    UpdateSummary();
                    Status.Text = rows.Count == 0
                        ? "Ничего не найдено. Проверьте семейство и фильтр. Для поиска только по семейству очистите параметр и значение."
                        : "Проверьте оси и отметки строк. До создания оставьте исходный вид или выделение активными.";
                }, Busy, Error);
            }
            catch (InvalidOperationException ex) { Error(ex.Message); }
        }

        private void Build_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var opt = Read(true);
                var selected = _rows.Where(r => r.Ready && r.Include).ToList();
                if (selected.Count == 0 || Views.IsChecked != true) return;
                _session.Run(ui => OvShaftBatch.Execute(ui, opt, selected), result =>
                {
                    var changes = result.ToDictionary(r => r.Id);
                    _rows = _rows.Select(r => changes.TryGetValue(r.Id, out var updated) ? updated : r).ToList();
                    Rows.ItemsSource = _rows;
                    UpdateCount();
                    int n = result.Count(r => r.ViewId != 0);
                    int sheets = result.Where(r => r.SheetId != 0).Select(r => r.SheetId).Distinct().Count();
                    Status.Text = $"Создано видов — {n}, листов — {sheets}. Пропущено — {result.Count - n}. " +
                        (n == 0 ? "Причина указана в строке." : "Выберите строку, чтобы открыть результат. Отмена комплекта — Ctrl+Z в Revit.");
                }, Busy, Error);
            }
            catch (InvalidOperationException ex) { Error(ex.Message); }
        }

        private void Select_Click(object sender, RoutedEventArgs e)
        {
            var ids = Rows.SelectedItems.Cast<OvRow>().Select(r => r.Id).ToArray();
            if (ids.Length == 0) { Error("Выберите строки в таблице."); return; }
            _session.Run(ui => ui.Selection.SetElementIds(ids.Select(i => new ElementId(i)).ToList()),
                () => Status.Text = "Выделено в Revit — " + ids.Length, Busy, Error);
        }

        private void View_Click(object sender, RoutedEventArgs e) => Open(false);
        private void Sheet_Click(object sender, RoutedEventArgs e) => Open(true);
        private void Open(bool sheet)
        {
            var row = Rows.SelectedItem as OvRow;
            long id = (sheet ? row?.SheetId : row?.ViewId) ?? 0;
            if (id == 0) { Error("Выберите строку с созданным " + (sheet ? "листом." : "видом.")); return; }
            _session.Run(ui =>
            {
                if (!(ui.Document.GetElement(new ElementId(id)) is View view))
                    throw new InvalidOperationException("Вид удалён или создание отменено.");
                ui.RequestViewChange(view);
                return view.Name;
            }, name => Status.Text = name, Busy, Error);
        }

        private void All_Click(object sender, RoutedEventArgs e) => Mark(true);
        private void None_Click(object sender, RoutedEventArgs e) => Mark(false);
        private void Include_Click(object sender, RoutedEventArgs e) => UpdateCount();
        private void Mark(bool on)
        {
            foreach (var row in _rows) row.Include = on && row.Ready;
            Rows.Items.Refresh();
            UpdateCount();
        }

        private void UpdateSummary()
        {
            var groups = _rows.Where(r => r.Size != null).GroupBy(r => r.Size).OrderBy(g => g.Key);
            Summary.Text = string.Join("     ·     ", groups.Select(g => g.Key + " мм — " + g.Count() + " шт."));
            Summary.Visibility = Sizes.IsChecked == true && Summary.Text.Length > 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            UpdateCount();
        }

        private void UpdateCount()
        {
            int count = _rows.Count(r => r.Include && r.Ready);
            Count.Text = $"Отмечено {count} из {_rows.Count}";
            Build.IsEnabled = count > 0 && Views.IsChecked == true;
        }

        private void Busy(bool on)
        {
            IsEnabled = !on;
            if (on) Status.Text = "Revit обрабатывает запрос…";
        }

        private void Error(string reason) => Status.Text = reason;
    }
}
