using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.Revit.DB;
using LiraSapr.Core;
using Reinforcement;
using Panel = System.Windows.Controls.Panel;
using Control = System.Windows.Controls.Control;
using Brushes = System.Windows.Media.Brushes;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Binding = System.Windows.Data.Binding;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;

namespace LiraSapr.UI
{
    internal sealed class SaprExportWindow : Window
    {
        private sealed class Row
        {
            public SaprLevelData Data;
            public SaprStorey AutoGroup;
            public double ExportZ;
            public bool Selected { get; set; }
            public string Name { get; set; }
            public string Height { get; set; }
            public string Elevation { get; set; }
            public string Source => Data.LevelName;
            public int Walls => Data.CountOfKind(SaprKind.Wall);
            public int Slabs => Data.CountOfKind(SaprKind.Slab);
            public int Openings => Data.Elements.Count(e => e.Kind == SaprKind.Door ||
                e.Kind == SaprKind.Window || e.Kind == SaprKind.Opening);
            public int Piles => Data.CountOfKind(SaprKind.Pile);
            public int Total => Data.Elements.Count;
        }

        private const string Skip = "Не выгружать";
        private readonly Button _layers = ActionButton("Слои по типам…");
        private readonly Dictionary<SaprLevelData, List<SaprElement>> _original = new Dictionary<SaprLevelData, List<SaprElement>>();
        private readonly Dictionary<SaprElement, string> _sourceLayers = new Dictionary<SaprElement, string>();
        private readonly Document _doc;
        private readonly SaprSettings _settings = new SaprSettings { ExtendWallEnds = false };
        private readonly ComboBox _ar = new ComboBox(), _piles = new ComboBox(), _target = new ComboBox();
        private readonly TextBox _template = new TextBox(), _console = new TextBox();
        private readonly DataGrid _grid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 27, ColumnHeaderHeight = 29,
            AlternatingRowBackground = Brushes.AliceBlue, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush = Brushes.Gainsboro
        };
        private readonly TextBox _log = new TextBox
        {
            IsReadOnly = true, Height = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(6),
            FontFamily = new FontFamily("Consolas"), FontSize = 13
        };
        private readonly Button _export = ActionButton("Создать DWG…");
        private readonly CheckBox _combine = new CheckBox { Content = "Объединить одинаковые планы (1 мм)", IsChecked = true };
        private readonly List<Level> _levels;
        private readonly List<Row> _rows = new List<Row>();
        private readonly List<string> _report = new List<string>();
        private SaprModel _model;
        private bool _busy;
        public bool Exported { get; private set; }

        public SaprExportWindow(Document doc)
        {
            _doc = doc;
            _settings.Normalize();
            Title = "Подложки САПФИР   ·   Экспериментальный экспорт DWG";
            Width = Math.Min(1080, SystemParameters.WorkArea.Width * 0.95);
            Height = Math.Min(840, SystemParameters.WorkArea.Height * 0.95);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            Background = Brushes.White;
            var root = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };
            Content = root;
            var top = new StackPanel();
            var bottom = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(bottom);
            root.Children.Add(_grid);

            top.Children.Add(new TextBlock
            {
                Text = "КР   /   " + doc.Title, FontWeight = FontWeights.SemiBold, FontSize = 18,
                Foreground = Brushes.MidnightBlue, TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 6)
            });
            var sources = SlabWallSource.List(doc);
            foreach (var picker in new[] { _ar, _piles })
            {
                foreach (var source in sources) picker.Items.Add(source);
                picker.Items.Add("Не выгружать");
                picker.SelectedIndex = 0;
            }
            _levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(l => l.ProjectElevation).ToList();
            _target.Items.Add("Авто · по оголовку к ближайшему ростверку, при его отсутствии — к уровню КР");
            foreach (var level in _levels)
                _target.Items.Add(level.Name + "   /   " + SaprStorey.FormatElevation(level.ProjectElevation * 0.3048) + " м");
            _target.SelectedIndex = 0;
            AddField(top, "Стены и проёмы АР", _ar);
            AddField(top, "Сваи", _piles);
            AddField(top, "Этаж свай", _target);
            _template.Text = _settings.TemplateDwgPath;
            _console.Text = _settings.AccoreConsolePath;
            AddField(top, "Шаблон DWG", _template, "Шаблон САПФИР|*.dwg");
            AddField(top, "Ядро AutoCAD", _console, "AutoCAD Core Console|accoreconsole.exe");

            var tools = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
            _combine.VerticalAlignment = VerticalAlignment.Center;
            tools.Children.Add(_combine);
            var read = ActionButton("Собрать этажи");
            read.Click += (s, e) => Guard(Read);
            tools.Children.Add(read);
            _layers.Click += (s, e) => EditLayers();
            tools.Children.Add(_layers);
            var preview = ActionButton("Проверить слои");
            preview.Click += (s, e) => Guard(() => Prepare(false));
            tools.Children.Add(preview);
            top.Children.Add(tools);
            top.Children.Add(new TextBlock
            {
                Text = "Одинаковые имена рамок объединяют этажи по плану нижней отметки. Можно менять имя, отметку и H кровли. Пустые уровни отключены.",
                Margin = new Thickness(0, 3, 0, 8), TextWrapping = TextWrapping.Wrap
            });
            _grid.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = "DWG", Width = 48, Binding = new Binding("Selected") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
            });
            Column("Уровень Revit", "Source", 180, false);
            Column("Отметка, м", "Elevation", 94, true);
            Column("Имя рамки STOREY", "Name", 195, true);
            Column("H, мм", "Height", 68, true);
            Column("Стен", "Walls", 58, false);
            Column("Плит", "Slabs", 56, false);
            Column("Проёмов", "Openings", 76, false);
            Column("Свай", "Piles", 56, false);
            Column("Всего", "Total", 60, false);

            _log.Margin = new Thickness(0, 10, 0, 4);
            bottom.Children.Add(_log);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _export.Background = new SolidColorBrush(Color.FromRgb(25, 83, 147));
            _export.Foreground = Brushes.White;
            _export.Click += async (s, e) => await Export();
            actions.Children.Add(_export);
            var cancel = ActionButton("Закрыть");
            cancel.Click += (s, e) => Close();
            actions.Children.Add(cancel);
            bottom.Children.Add(actions);
            Closing += (s, e) => e.Cancel = _busy;
            foreach (var picker in new[] { _ar, _piles, _target })
                picker.SelectionChanged += (s, e) => ResetPreview();
            _combine.Click += (s, e) => ResetPreview();
            ResetPreview();
        }

        private static Button ActionButton(string caption) => new Button
        {
            Content = caption, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 2, 0, 2),
            MinHeight = 30
        };

        private static void AddField(Panel parent, string label, Control control, string filter = null)
        {
            var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            line.Children.Add(new TextBlock { Text = label, Width = 150, VerticalAlignment = VerticalAlignment.Center });
            if (filter != null)
            {
                var choose = new Button { Content = "Обзор…", Width = 80, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(choose, Dock.Right);
                choose.Click += (s, e) =>
                {
                    var dialog = new OpenFileDialog { Filter = filter };
                    if (dialog.ShowDialog(Window.GetWindow(parent)) == true) ((TextBox)control).Text = dialog.FileName;
                };
                line.Children.Add(choose);
            }
            control.VerticalContentAlignment = VerticalAlignment.Center;
            control.MinHeight = 26;
            line.Children.Add(control);
            parent.Children.Add(line);
        }

        private void Column(string caption, string key, int width, bool edit)
        {
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = caption, Width = width, IsReadOnly = !edit,
                Binding = new Binding(key) { Mode = edit ? BindingMode.TwoWay : BindingMode.OneWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }
            });
        }

        private void ResetPreview()
        {
            _target.IsEnabled = _piles.SelectedItem is SlabWallSource;
            _grid.ItemsSource = null;
            _export.IsEnabled = false;
            _layers.IsEnabled = false;
            _original.Clear();
            _sourceLayers.Clear();
            _rows.Clear();
            _log.Text = "Выберите источники и нажмите «Собрать этажи». Читается весь проект КР. Связи выбираются по экземпляру.";
        }

        private void Guard(Action action)
        {
            try { Mouse.OverrideCursor = Cursors.Wait; action(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { Mouse.OverrideCursor = null; }
        }

        private void Read()
        {
            ResetPreview();
            _report.Clear();
            _settings.CombineTypical = _combine.IsChecked == true;
            _model = RevitModelReader.Read(_doc, _settings, _report.Add, _ar.SelectedItem as SlabWallSource,
                _piles.SelectedItem as SlabWallSource, _target.SelectedIndex > 0 ? _levels[_target.SelectedIndex - 1] : null);
            foreach (var data in _model.Levels)
            {
                _original.Add(data, data.Elements);
                foreach (var element in data.Elements) _sourceLayers.Add(element, element.Layer);
            }
            _layers.IsEnabled = _original.Count > 0;
            RefreshGroups();
        }

        private void EditLayers()
        {
            var panel = new DockPanel { Margin = new Thickness(14) };
            var window = new Window
            {
                Owner = this, Title = "Слои САПФИР по типам Revit", WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(900, Width), Height = Math.Min(650, Height), Content = panel, Background = Brushes.White
            };
            var hint = new TextBlock
            {
                Text = "Настройте слои до правки этажей. Применение заново группирует планы и сбрасывает ручные изменения таблицы.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
            };
            DockPanel.SetDock(hint, Dock.Top);
            panel.Children.Add(hint);
            var apply = ActionButton("Применить и собрать этажи");
            apply.HorizontalAlignment = HorizontalAlignment.Right;
            apply.Click += (s, e) => window.DialogResult = true;
            DockPanel.SetDock(apply, Dock.Bottom);
            panel.Children.Add(apply);
            var rows = new StackPanel();
            panel.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var changes = new List<Action>();
            foreach (var group in _sourceLayers.Keys.GroupBy(e => new { Layer = _sourceLayers[e], e.SourceName })
                .OrderBy(g => g.Key.Layer).ThenBy(g => g.Key.SourceName))
            {
                var line = new DockPanel { Margin = new Thickness(0, 2, 4, 2) };
                var picker = new ComboBox
                {
                    Width = 202, ItemsSource = SaprLayers.CompatibleLayers(group.Key.Layer).Concat(new[] { Skip }).ToList(),
                    SelectedItem = group.First().Layer
                };
                DockPanel.SetDock(picker, Dock.Right);
                line.Children.Add(picker);
                line.Children.Add(new TextBlock
                {
                    Text = $"{group.Key.SourceName}   ·   {group.Count()} шт.   /   {group.Key.Layer}",
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
                });
                rows.Children.Add(line);
                changes.Add(() =>
                {
                    foreach (var element in group) element.Layer = (string)picker.SelectedItem ?? group.Key.Layer;
                });
            }
            if (window.ShowDialog() != true) return;
            Guard(() =>
            {
                foreach (var change in changes) change();
                foreach (var pair in _original)
                    pair.Key.Elements = pair.Value.Where(e => e.Layer != Skip).ToList();
                RefreshGroups();
            });
        }

        private void RefreshGroups()
        {
            _grid.ItemsSource = null;
            _rows.Clear();
            var groups = SaprStoreyBuilder.Build(_model, _settings, null);
            foreach (var level in _levels.Where(l => !_model.Levels.Any(x => x.LevelId == l.Id.Value)))
                _model.Levels.Add(new SaprLevelData { LevelId = level.Id.Value, LevelName = level.Name,
                    ElevationM = level.ProjectElevation * 0.3048 });
            foreach (var level in _model.Levels.OrderBy(l => l.ElevationM))
            {
                var group = groups.FirstOrDefault(g => g.Levels.Contains(level));
                _rows.Add(new Row
                {
                    Selected = group != null, Data = level, AutoGroup = group,
                    Name = group?.Name ?? SaprLayers.SanitizeStoreyName(level.LevelName),
                    Elevation = SaprStorey.FormatElevation(level.ElevationM),
                    Height = group != null && group.RoofParapetMm > 1 ? group.RoofParapetMm.ToString("0") : ""
                });
            }
            _grid.ItemsSource = _rows;
            _export.IsEnabled = groups.Count > 0;
            if (groups.Count > 0) Prepare(false);
            else _log.Text = string.Join(Environment.NewLine, _report);
        }

        private static double Number(string text)
        {
            if (!double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out double value) || double.IsNaN(value) || Math.Abs(value) > 100000)
                throw new InvalidOperationException("Проверьте числовое значение «" + text + "».");
            return value;
        }

        private List<SaprStorey> Prepare(bool exporting)
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (!_layers.IsEnabled) throw new InvalidOperationException("Сначала соберите этажи.");
            var selected = _rows.Where(x => x.Selected).ToList();
            if (!selected.Any(r => r.Total > 0)) throw new InvalidOperationException("Выберите этажи с геометрией.");
            foreach (var row in selected)
            {
                if (string.IsNullOrWhiteSpace(row.Name)) throw new InvalidOperationException("Укажите имя рамки для " + row.Source);
                row.ExportZ = Math.Round(Number(row.Elevation), 3, MidpointRounding.AwayFromZero);
            }
            var duplicate = selected.GroupBy(r => r.ExportZ).FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null) throw new InvalidOperationException($"Несколько этажей на отметке {duplicate.Key:0.000} м. Уточните отметки или выбор.");
            var result = new List<SaprStorey>();
            var warnings = new List<string>();
            foreach (var group in selected.OrderBy(r => r.ExportZ)
                .GroupBy(r => SaprLayers.SanitizeStoreyName(r.Name), StringComparer.OrdinalIgnoreCase))
            {
                var heights = group.Select(r => string.IsNullOrWhiteSpace(r.Height) ? 0 : Number(r.Height)).Distinct().ToList();
                if (heights.Count != 1 || heights[0] < 0 || (heights[0] > 0 && heights[0] <= 1))
                    throw new InvalidOperationException("Проверьте H для группы «" + group.Key + "». Укажите одну высоту в мм.");
                if (group.Select(r => r.AutoGroup).Distinct().Count() > 1)
                    warnings.Add($"«{group.Key}» объединяет разные планы. Будет использован план «{group.First().Source}».");
                var levels = group.Select(r => new SaprLevelData
                {
                    LevelId = r.Data.LevelId, LevelName = r.Data.LevelName, ElevationM = r.ExportZ, Elements = r.Data.Elements
                }).ToList();
                foreach (var batch in SaprStoreyBuilder.SplitByNameLength(levels, group.Key))
                    result.Add(new SaprStorey { Name = group.Key, Levels = batch, RoofParapetMm = heights[0] });
            }
            result.Sort((a, b) => a.FirstElevationM.CompareTo(b.FirstElevationM));
            _log.Text = string.Join(Environment.NewLine, new[] { $"Уровней: {selected.Count}    Рамок: {result.Count}" }
                .Concat(warnings).Concat(result.Select(s => s.LayerName))
                .Concat(result.SelectMany(s => s.Elements).GroupBy(e => e.Layer).OrderBy(g => g.Key)
                    .Select(g => $"{g.Key}   ·   {g.Count()} шт."))
                .Concat(_report));
            _log.ScrollToHome();
            if (exporting && warnings.Count > 0 && MessageBox.Show(this, string.Join(Environment.NewLine, warnings) +
                "\nПродолжить объединение?", Title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return null;
            return result;
        }

        private async Task Export()
        {
            try
            {
                var groups = Prepare(true);
                if (groups == null) return;
                _settings.TemplateDwgPath = _template.Text.Trim();
                _settings.AccoreConsolePath = _console.Text.Trim();
                if (!File.Exists(_settings.TemplateDwgPath) || !string.Equals(Path.GetExtension(_settings.TemplateDwgPath), ".dwg", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выберите шаблон подложек DWG.");
                if (!File.Exists(_settings.AccoreConsolePath) || !string.Equals(Path.GetFileName(_settings.AccoreConsolePath),
                    "accoreconsole.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Выберите установленное ядро AutoCAD accoreconsole.exe.");
                var dialog = new SaveFileDialog { Filter = "AutoCAD|*.dwg", DefaultExt = ".dwg",
                    FileName = SaprSettings.SuggestOutputFileName(_model.DocumentTitle), OverwritePrompt = true };
                if (dialog.ShowDialog(this) != true) return;
                if (!string.Equals(Path.GetExtension(dialog.FileName), ".dwg", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Укажите расширение .dwg.");
                _settings.OutputDwgPath = dialog.FileName;
                _busy = true;
                IsEnabled = false;
                _log.Text = "Создаётся копия шаблона. Идёт построение в AutoCAD…";
                var lines = new List<string>();
                // Все обращения к Revit уже завершены. В фоне работают только DTO и AutoCAD.
                var result = await Task.Run(() => SaprExporter.Export(_model, groups, _settings, lines.Add));
                Exported |= result.Success;
                _log.Text = string.Join(Environment.NewLine, lines);
                _log.ScrollToEnd();
                MessageBox.Show(this, result.Message + (result.Success ? "\n" + result.OutputDwgPath : ""),
                    Title, MessageBoxButton.OK, result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
            finally { IsEnabled = true; _busy = false; }
        }
    }
}
