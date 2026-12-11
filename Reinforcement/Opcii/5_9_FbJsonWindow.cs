using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;

namespace Reinforcement
{
    /// <summary>
    /// Окно подготовки файла настроек экспорта FutureBIM (fb.json).
    ///
    /// Слева-сверху вкладка на каждый объект (задачу FB), внутри — таблица его моделей:
    /// путь к модели (только чтение), имя NWC-файла и три поля, куда выгружать.
    /// Пути выгрузки из статистики не следуют, поэтому их заполняет человек — здесь,
    /// за один проход, чтобы не править файл в FB.
    ///
    /// UI собран в коде, как в окне поиска: без XAML-шаблонов и лишних привязок.
    /// </summary>
    public class FbJsonWindow : Window
    {
        private readonly FbJsonRoot _root;
        private readonly List<TabEntry> _tabs = new List<TabEntry>();

        private sealed class TabEntry
        {
            public FbExportData Job;
            public TextBox NameBox;
            public TextBlock Header;
            public DataGrid Grid;
            public TextBlock Counter;
        }

        /// <summary>Путь, куда сохранили файл. null — пользователь отменил.</summary>
        public string SavedPath { get; private set; }

        public FbJsonWindow(FbJsonRoot root)
        {
            _root = root ?? new FbJsonRoot();

            Title = "FB Json — экспорт моделей";
            Width = 1200;
            Height = 720;
            MinWidth = 900;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;

            BuildUi();
        }

        // ================================================================
        //  Построение окна
        // ================================================================
        private void BuildUi()
        {
            var grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // заголовок
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // вкладки
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // подсказка
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // кнопки

            // --- заголовок ---
            var header = new TextBlock
            {
                Text = "Объекты и модели из статистики. Заполните, куда выгружать NWC / IFC / RVT — " +
                       "этого в статистике нет. Пустое поле останется пустым в файле.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // --- вкладки ---
            var tabs = new TabControl { Margin = new Thickness(0, 0, 0, 0) };
            Grid.SetRow(tabs, 1);
            grid.Children.Add(tabs);

            foreach (var job in _root.ExportDatas)
                tabs.Items.Add(CreateTab(job));

            if (tabs.Items.Count > 0) tabs.SelectedIndex = 0;

            // --- подсказка ---
            var hint = new TextBlock
            {
                Text = "«Папка … всем» заполняет выбранную папку у всех моделей объекта — так обычно и бывает: " +
                       "один объект выгружается в одну папку Navisworks. Если вы уже сохраняли такой файл раньше, " +
                       "нажмите «Прочитать из старого JSON…» — пути выгрузки подтянутся сами.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.DimGray,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(hint, 2);
            grid.Children.Add(hint);

            // --- кнопки ---
            var buttons = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(buttons, 3);

            var leftButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(leftButtons, 0);
            buttons.Children.Add(leftButtons);

            var btnLoad = new Button
            {
                Content = "Прочитать из старого JSON…",
                Width = 220,
                Height = 28,
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Подставить пути выгрузки NWC / IFC / RVT из ранее сохранённого fb.json"
            };
            btnLoad.Click += (s, e) => LoadFromOldJson();
            leftButtons.Children.Add(btnLoad);

            var btnCompare = new Button
            {
                Content = "Сравнить со старым JSON",
                Width = 200,
                Height = 28,
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Показать, какие объекты и модели добавились или ушли по сравнению с прошлым файлом"
            };
            btnCompare.Click += (s, e) => CompareWithOldJson();
            leftButtons.Children.Add(btnCompare);

            var rightButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(rightButtons, 1);
            buttons.Children.Add(rightButtons);

            var btnSave = new Button
            {
                Content = "Сохранить JSON",
                Width = 150,
                Height = 28,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            btnSave.Click += (s, e) => SaveJson();
            rightButtons.Children.Add(btnSave);

            var btnCancel = new Button
            {
                Content = "Отмена",
                Width = 100,
                Height = 28,
                IsCancel = true
            };
            btnCancel.Click += (s, e) => { DialogResult = false; Close(); };
            rightButtons.Children.Add(btnCancel);

            grid.Children.Add(buttons);

            Content = grid;
        }

        private TabItem CreateTab(FbExportData job)
        {
            var entry = new TabEntry { Job = job };

            var root = new Grid { Margin = new Thickness(8) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // --- имя объекта + счётчик ---
            var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

            top.Children.Add(new TextBlock
            {
                Text = "Имя объекта:",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });

            entry.NameBox = new TextBox
            {
                Text = job.Name,
                Width = 360,
                Height = 24,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            entry.NameBox.TextChanged += (s, e) =>
            {
                job.Name = entry.NameBox.Text;
                UpdateHeader(entry);
            };
            top.Children.Add(entry.NameBox);

            entry.Counter = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Brushes.Gray,
                Margin = new Thickness(14, 0, 0, 0)
            };
            top.Children.Add(entry.Counter);

            Grid.SetRow(top, 0);
            root.Children.Add(top);

            // --- таблица моделей ---
            entry.Grid = CreateModelsGrid(job);
            // счётчик «с папкой NWC» должен обновляться и при ручном вводе в таблицу
            entry.Grid.CellEditEnding += (s, e) =>
                entry.Grid.Dispatcher.BeginInvoke(new Action(() => UpdateCounter(entry)));
            Grid.SetRow(entry.Grid, 1);
            root.Children.Add(entry.Grid);

            // --- кнопки объекта ---
            var tools = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };

            tools.Children.Add(MakeToolButton("Папка NWC всем…",
                () => ApplyFolderToAll(entry, nwc: true)));

            tools.Children.Add(MakeToolButton("Папка IFC всем…",
                () => ApplyFolderToAll(entry, nwc: false)));

            tools.Children.Add(MakeToolButton("Файл RVT выбранным…",
                () => ApplyRvtToSelected(entry)));

            tools.Children.Add(MakeToolButton("Очистить пути",
                () => ClearPaths(entry)));

            Grid.SetRow(tools, 2);
            root.Children.Add(tools);

            // --- сама вкладка ---
            entry.Header = new TextBlock { Text = GetHeaderText(job) };

            var tab = new TabItem { Header = entry.Header, Content = root, ToolTip = job.Name };

            _tabs.Add(entry);
            UpdateCounter(entry);

            return tab;
        }

        private static Button MakeToolButton(string text, Action onClick)
        {
            var button = new Button
            {
                Content = text,
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 0, 8, 6)
            };
            button.Click += (s, e) => onClick();
            return button;
        }

        private static DataGrid CreateModelsGrid(FbExportData job)
        {
            var grid = new DataGrid
            {
                ItemsSource = job.Models,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserReorderColumns = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(0xF7, 0xF7, 0xF7)),
                EnableRowVirtualization = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            DataGridTextColumn pathColumn = TextColumn("Путь к модели", "Path", readOnly: true, starWidth: 3);
            grid.Columns.Add(pathColumn);

            grid.Columns.Add(TextColumn("Имя NWC-файла", "DisplayNwcFileName", readOnly: true, fixedWidth: 190));
            grid.Columns.Add(TextColumn("Папка NWC", "SaveNwcFolder", readOnly: false, starWidth: 2));
            grid.Columns.Add(TextColumn("Папка IFC", "SaveIfcFolder", readOnly: false, starWidth: 2));
            grid.Columns.Add(TextColumn("Файл RVT", "SaveRvtFile", readOnly: false, starWidth: 2));

            // полный путь во всплывающей подсказке: в колонке он обрезан
            var pathStyle = new Style(typeof(TextBlock));
            pathStyle.Setters.Add(new Setter(ToolTipProperty, new Binding("Path")));
            pathStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            pathColumn.ElementStyle = pathStyle;

            return grid;
        }

        private static DataGridTextColumn TextColumn(string header, string path, bool readOnly, int starWidth = 0, int fixedWidth = 0)
        {
            var column = new DataGridTextColumn
            {
                Header = header,
                IsReadOnly = readOnly,
                Binding = new Binding(path)
                {
                    Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
                }
            };

            if (fixedWidth > 0) column.Width = new DataGridLength(fixedWidth);
            else if (starWidth > 0) column.Width = new DataGridLength(starWidth, DataGridLengthUnitType.Star);
            else column.Width = DataGridLength.Auto;

            return column;
        }

        // ================================================================
        //  Действия над объектом
        // ================================================================

        /// <summary>Заполнить папку NWC (или IFC) у всех моделей объекта.</summary>
        private void ApplyFolderToAll(TabEntry entry, bool nwc)
        {
            string start = entry.Job.Models
                .Select(m => nwc ? m.SaveNwcFolder : m.SaveIfcFolder)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            string folder = PickFolder(start, nwc ? "Папка выгрузки NWC" : "Папка выгрузки IFC");
            if (string.IsNullOrEmpty(folder)) return;

            foreach (var model in entry.Job.Models)
            {
                if (nwc) model.SaveNwcFolder = folder;
                else model.SaveIfcFolder = folder;
            }

            entry.Grid.Items.Refresh();
            UpdateCounter(entry);
        }

        /// <summary>Файл RVT — только выбранным строкам: один файл на одну модель.</summary>
        private void ApplyRvtToSelected(TabEntry entry)
        {
            var selected = entry.Grid.SelectedItems
                .OfType<FbModel>()
                .ToList();

            if (selected.Count == 0)
            {
                MessageBox.Show(this,
                    "Выделите строки в таблице — файл RVT задаётся каждой модели отдельно.",
                    "FB Json", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string start = selected
                .Select(m => m.SaveRvtFile)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

            var dlg = new SaveFileDialog
            {
                Filter = "Модель Revit (*.rvt)|*.rvt|Все файлы (*.*)|*.*",
                Title = "Куда сохранять отсоединённую копию RVT",
                OverwritePrompt = false,
                FileName = string.IsNullOrEmpty(start) ? "" : Path.GetFileName(start)
            };

            if (!string.IsNullOrEmpty(start))
            {
                try { dlg.InitialDirectory = Path.GetDirectoryName(start); } catch { }
            }

            if (dlg.ShowDialog(this) != true) return;

            foreach (var model in selected)
                model.SaveRvtFile = dlg.FileName;

            entry.Grid.Items.Refresh();
        }

        private void ClearPaths(TabEntry entry)
        {
            foreach (var model in entry.Job.Models)
            {
                model.SaveNwcFolder = "";
                model.SaveIfcFolder = "";
                model.SaveRvtFile = "";
            }

            entry.Grid.Items.Refresh();
            UpdateCounter(entry);
        }

        // ================================================================
        //  Чтение путей из ранее сохранённого файла
        // ================================================================

        /// <summary>
        /// Подтянуть пути выгрузки из ранее сохранённого fb.json — нашего или самого FB,
        /// формат один и тот же. Сопоставление по пути модели; если модель переехала —
        /// по паре «имя объекта + имя NWC-файла». Пустые значения не затирают заполненные.
        /// </summary>
        private void LoadFromOldJson()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "FutureBIM Json (*.json)|*.json|Все файлы (*.*)|*.*",
                Title = "Выбрать ранее сохранённый fb.json",
                CheckFileExists = true
            };

            if (dlg.ShowDialog(this) != true) return;

            FbJsonRoot old;
            try
            {
                old = FbJsonBuilder.Load(dlg.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, "Не удалось прочитать файл:\r\n" + ex.Message,
                    "FB Json", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (old == null || old.ExportDatas == null || old.ExportDatas.Count == 0)
            {
                MessageBox.Show(this,
                    "В файле нет ни одного объекта (ExportDatas) — это не файл настроек FB.",
                    "FB Json", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int applied = FbJsonBuilder.ApplyExportPaths(_root, old);

            foreach (var entry in _tabs)
            {
                if (entry.Grid != null) entry.Grid.Items.Refresh();
                UpdateCounter(entry);
            }

            int total = _root.ExportDatas.Sum(j => j.Models.Count);

            MessageBox.Show(this,
                applied == 0
                    ? "Совпадений не нашлось: в старом файле другие пути к моделям. Ничего не изменено."
                    : $"Подтянуто из старого файла: {applied} моделей из {total}.\r\n\r\n" +
                      "Не забудьте нажать «Сохранить JSON», чтобы закрепить результат.",
                "FB Json", MessageBoxButton.OK,
                applied == 0 ? MessageBoxImage.Information : MessageBoxImage.Information);
        }

        // ================================================================
        //  Сравнение с прошлым файлом
        // ================================================================

        /// <summary>
        /// Сравнить текущий набор объектов с ранее сохранённым файлом:
        /// что добавилось, что ушло, где изменился состав моделей.
        /// </summary>
        private void CompareWithOldJson()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "FutureBIM Json (*.json)|*.json|Все файлы (*.*)|*.*",
                Title = "Выбрать файл для сравнения",
                CheckFileExists = true
            };

            if (dlg.ShowDialog(this) != true) return;

            FbJsonRoot old;
            try
            {
                old = FbJsonBuilder.Load(dlg.FileName);
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, "Не удалось прочитать файл:\r\n" + ex.Message,
                    "Сравнение", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (old == null || old.ExportDatas == null || old.ExportDatas.Count == 0)
            {
                MessageBox.Show(this,
                    "В файле нет ни одного объекта (ExportDatas) — это не файл настроек FB.",
                    "Сравнение", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            FbCompareResult result = FbJsonBuilder.Compare(_root, old);
            string report = FbJsonBuilder.DescribeCompare(result);

            var window = new FbCompareWindow(report) { Owner = this };
            window.ShowDialog();
        }

        // ================================================================
        //  Сохранение
        // ================================================================
        private void SaveJson()
        {
            int emptyNwc = _root.ExportDatas
                .SelectMany(j => j.Models)
                .Count(m => string.IsNullOrWhiteSpace(m.SaveNwcFolder));

            int total = _root.ExportDatas.Sum(j => j.Models.Count);

            if (emptyNwc > 0)
            {
                var answer = MessageBox.Show(this,
                    $"У {emptyNwc} из {total} моделей не заполнена папка NWC.\r\n\r\n" +
                    "Такой файл можно импортировать в FB, но выгружать модели будет некуда. Сохранить?",
                    "FB Json",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer != MessageBoxResult.Yes) return;
            }

            var dlg = new SaveFileDialog
            {
                Filter = "FutureBIM Json (*.json)|*.json",
                FileName = $"fb_export_{DateTime.Now:yyyyMMdd_HHmm}.json",
                Title = "Сохранить настройки экспорта FutureBIM"
            };

            if (dlg.ShowDialog(this) != true) return;

            try
            {
                FbJsonBuilder.Save(_root, dlg.FileName);
                SavedPath = dlg.FileName;
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                MessageBox.Show(this, ex.Message, "Ошибка сохранения FB Json",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ================================================================
        //  Мелкое
        // ================================================================
        private static string PickFolder(string initial, string title)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = title,
                ShowNewFolderButton = true
            };

            if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                dlg.SelectedPath = initial;

            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? dlg.SelectedPath
                : null;
        }

        private static string GetHeaderText(FbExportData job)
        {
            string name = string.IsNullOrWhiteSpace(job.Name) ? "(без имени)" : job.Name.Trim();
            return $"{name} — {job.Models.Count}";
        }

        private static void UpdateHeader(TabEntry entry)
        {
            if (entry.Header != null)
                entry.Header.Text = GetHeaderText(entry.Job);
        }

        private static void UpdateCounter(TabEntry entry)
        {
            if (entry.Counter == null) return;

            int filledNwc = entry.Job.Models.Count(m => !string.IsNullOrWhiteSpace(m.SaveNwcFolder));
            entry.Counter.Text = $"моделей: {entry.Job.Models.Count}, с папкой NWC: {filledNwc}";
        }
    }
}
