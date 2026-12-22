using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CopyOptions = Reinforcement.CopyTaskFromElectric.Options;
using DuplicateBoxes = Reinforcement.CopyTaskFromElectric.DuplicateBoxes;
using FamilyChoice = Reinforcement.CopyTaskFromElectric.FamilyChoice;
using LinkChoice = Reinforcement.CopyTaskFromElectric.LinkChoice;

namespace Reinforcement
{
    internal sealed class CopyTaskFromElectricWindow : Window
    {
        private readonly RevitModelessWindow session;
        private readonly Grid layout = new Grid { Margin = new Thickness(14) };
        private readonly ComboBox links = new ComboBox { DisplayMemberPath = nameof(LinkChoice.Label), MinWidth = 260 };
        private readonly DataGrid familiesGrid = new DataGrid
        {
            AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        private readonly Button apply = new Button { Content = "Копировать задание ЭЛ", Padding = new Thickness(14, 5, 14, 5) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly CheckBox copyBoxes = Option("Копировать коробки выбранных семейств", true);
        private readonly CheckBox visibleOnly = Option("Оставить новые коробки, видимые на активном 3D-виде", true);
        private readonly ComboBox duplicates = new ComboBox { MinWidth = 180 };
        private readonly TextBox tolerance = new TextBox { Text = "15", Width = 55 };
        private readonly CheckBox round = Option("Округлять размеры новых коробок вверх");
        private readonly TextBox step = new TextBox { Text = "5", Width = 55 };
        private readonly CheckBox[] dimensions = { Option("Ширина", true), Option("Высота", true), Option("Глубина"), Option("Длина"), Option("Диаметр") };
        private readonly CheckBox copyViews = Option("Копировать виды задания ЭЛ", true);
        private readonly TextBox viewFilter = new TextBox { Text = CopyTaskFromElectric.ViewNameFilter, MinWidth = 110 };
        private readonly CheckBox copyLines = Option("Копировать линии оформления видов", true);
        private readonly CheckBox appearance = Option("Переносить масштаб и стиль новых планов и чертёжных видов", true);
        private readonly CheckBox setDirectory = Option("Заполнить «Директория» значением «Задание ЭЛ»", true);
        private readonly CheckBox replaceViews = Option("Заменить одноимённые виды того же типа");
        private List<FamilyChoice> families = new List<FamilyChoice>();
        private bool updatingLinks;

        internal CopyTaskFromElectricWindow(RevitModelessWindow session, List<LinkChoice> availableLinks)
        {
            this.session = session;
            Title = "Копировать задание ЭЛ";
            Width = 960;
            Height = 700;
            MinWidth = 730;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Content = layout;
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var refresh = ButtonFor("Обновить связи", RefreshLinks);
            refresh.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(refresh, Dock.Right);
            top.Children.Add(refresh);
            var linkLabel = LabelFor("Связь Revit");
            DockPanel.SetDock(linkLabel, Dock.Left);
            top.Children.Add(linkLabel);
            top.Children.Add(links);
            layout.Children.Add(top);

            var work = new Grid();
            work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            work.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            Grid.SetRow(work, 1);
            layout.Children.Add(work);
            work.Children.Add(BuildFamiliesPanel());

            duplicates.ItemsSource = new[] { "Пропускать совпадения", "Заменять старые совпадающие", "Копировать все" };
            duplicates.SelectedIndex = (int)DuplicateBoxes.Skip;
            var settings = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            var boxSettings = new StackPanel { Margin = new Thickness(8) };
            boxSettings.Children.Add(copyBoxes);
            var boxOptions = new StackPanel();
            boxOptions.Children.Add(visibleOnly);
            boxOptions.Children.Add(Field("Совпадающие коробки", duplicates));
            boxOptions.Children.Add(Field("Допуск в 3D, мм", tolerance));
            boxOptions.Children.Add(round);
            var rounding = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
            rounding.Children.Add(Field("Шаг, мм", step));
            var dimensionOptions = new WrapPanel();
            foreach (CheckBox dimension in dimensions)
            {
                dimension.Margin = new Thickness(0, 3, 12, 3);
                dimensionOptions.Children.Add(dimension);
            }
            rounding.Children.Add(dimensionOptions);
            boxOptions.Children.Add(rounding);
            boxSettings.Children.Add(boxOptions);
            settings.Children.Add(new GroupBox { Header = "Коробки", Content = boxSettings });
            LinkEnabled(copyBoxes, boxOptions);
            LinkEnabled(round, rounding);
            duplicates.SelectionChanged += (sender, args) => tolerance.IsEnabled = duplicates.SelectedIndex != (int)DuplicateBoxes.CopyAll;

            var viewSettings = new StackPanel { Margin = new Thickness(8) };
            viewSettings.Children.Add(copyViews);
            var viewOptions = new StackPanel();
            viewOptions.Children.Add(Field("Текст в имени вида", viewFilter));
            viewOptions.Children.Add(copyLines);
            viewOptions.Children.Add(appearance);
            viewOptions.Children.Add(setDirectory);
            viewOptions.Children.Add(replaceViews);
            viewSettings.Children.Add(viewOptions);
            settings.Children.Add(new GroupBox { Header = "Виды", Content = viewSettings, Margin = new Thickness(0, 10, 0, 0) });
            LinkEnabled(copyViews, viewOptions);
            var settingsScroll = new ScrollViewer { Content = settings, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(settingsScroll, 1);
            work.Children.Add(settingsScroll);

            var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(apply, Dock.Right);
            apply.Margin = new Thickness(12, 0, 0, 0);
            apply.VerticalAlignment = VerticalAlignment.Top;
            apply.Click += (sender, args) => Apply();
            bottom.Children.Add(apply);
            bottom.Children.Add(new ScrollViewer { Content = status, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Grid.SetRow(bottom, 2);
            layout.Children.Add(bottom);

            ShowLinks(availableLinks);
            links.SelectionChanged += (sender, args) => { if (!updatingLinks) LoadFamilies(); };
            Loaded += (sender, args) => LoadFamilies();
        }

        private UIElement BuildFamiliesPanel()
        {
            var panel = new DockPanel { Margin = new Thickness(8) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            actions.Children.Add(ButtonFor("Отметить все", () => SetAllFamilies(true)));
            var clear = ButtonFor("Снять все", () => SetAllFamilies(false));
            clear.Margin = new Thickness(6, 0, 0, 0);
            actions.Children.Add(clear);
            DockPanel.SetDock(actions, Dock.Top);
            panel.Children.Add(actions);

            var check = new FrameworkElementFactory(typeof(CheckBox));
            check.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            check.SetBinding(CheckBox.IsCheckedProperty, new Binding(nameof(FamilyChoice.Selected))
            {
                Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            familiesGrid.Columns.Add(new DataGridTemplateColumn
            {
                Header = "Копировать", CellTemplate = new DataTemplate { VisualTree = check }, Width = 86
            });
            familiesGrid.Columns.Add(new DataGridTextColumn
            {
                Header = "Семейство в связи", Binding = new Binding(nameof(FamilyChoice.Name)),
                Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true
            });
            familiesGrid.Columns.Add(new DataGridTextColumn
            {
                Header = "Шт.", Binding = new Binding(nameof(FamilyChoice.Count)), Width = 55, IsReadOnly = true
            });
            panel.Children.Add(familiesGrid);
            return new GroupBox { Header = "Семейства соединительных деталей кабельных труб", Content = panel };
        }

        private void RefreshLinks()
        {
            session.Run(CopyTaskFromElectric.ReadLinks, choices =>
            {
                ShowLinks(choices);
                Dispatcher.BeginInvoke(new Action(LoadFamilies));
            }, SetBusy, ShowMessage);
        }

        private void ShowLinks(List<LinkChoice> choices)
        {
            var old = links.SelectedItem as LinkChoice;
            updatingLinks = true;
            try
            {
                links.ItemsSource = choices;
                links.SelectedItem = choices.FirstOrDefault(choice => choice.Id == old?.Id)
                    ?? choices.FirstOrDefault(choice => choice.IsPreferred)
                    ?? choices.FirstOrDefault(choice => choice.Label.IndexOf("ЭЛ", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? (choices.Count == 1 ? choices[0] : null);
                apply.IsEnabled = links.SelectedItem != null;
            }
            finally { updatingLinks = false; }
        }

        private void LoadFamilies()
        {
            families = new List<FamilyChoice>();
            familiesGrid.ItemsSource = families;
            var link = links.SelectedItem as LinkChoice;
            apply.IsEnabled = false;
            if (link == null)
            {
                ShowMessage(links.Items.Count > 0 ? "Выберите связь ЭЛ." : "В проекте нет загруженных связей Revit.");
                return;
            }
            session.Run(document => CopyTaskFromElectric.ReadFamilies(document.Document, link.Id), choices =>
            {
                families = choices;
                familiesGrid.ItemsSource = choices;
                apply.IsEnabled = true;
                ShowMessage($"Найдено семейств: {choices.Count}. Экземпляров в связи: {choices.Sum(choice => choice.Count)}.");
            }, SetBusy, ShowMessage);
        }

        private void Apply()
        {
            if (!(links.SelectedItem is LinkChoice link)) return;
            var options = new CopyOptions
            {
                LinkId = link.Id,
                CopyBoxes = copyBoxes.IsChecked == true,
                Families = new HashSet<string>(families.Where(row => row.Selected).Select(row => row.Name), StringComparer.OrdinalIgnoreCase),
                VisibleOnly = visibleOnly.IsChecked == true,
                Duplicates = (DuplicateBoxes)duplicates.SelectedIndex,
                ToleranceMm = 15,
                RoundDimensions = new HashSet<string>(dimensions.Where(check => check.IsChecked == true)
                    .Select(check => ((TextBlock)check.Content).Text), StringComparer.OrdinalIgnoreCase),
                CopyViews = copyViews.IsChecked == true,
                ViewFilter = viewFilter.Text.Trim(),
                CopyLines = copyLines.IsChecked == true,
                CopyViewAppearance = appearance.IsChecked == true,
                SetDirectory = setDirectory.IsChecked == true,
                ReplaceViews = replaceViews.IsChecked == true
            };
            if (!options.CopyBoxes && !options.CopyViews)
            {
                ShowMessage("Выберите копирование коробок или видов.");
                return;
            }
            if (options.CopyBoxes && options.Families.Count == 0)
            {
                ShowMessage("Отметьте семейства коробок или снимите галочку копирования коробок.");
                return;
            }
            if (options.CopyBoxes && options.Duplicates != DuplicateBoxes.CopyAll && !ReadPositive(tolerance.Text, out options.ToleranceMm))
            {
                ShowMessage("Допуск совпадения должен быть положительным числом.");
                return;
            }
            if (options.CopyBoxes && round.IsChecked == true &&
                (!ReadPositive(step.Text, out options.RoundStepMm) || options.RoundDimensions.Count == 0))
            {
                ShowMessage("Укажите положительный шаг округления и отметьте размеры.");
                return;
            }
            if (options.CopyViews && options.ViewFilter.Length == 0)
            {
                ShowMessage("Укажите текст для поиска видов в связи.");
                return;
            }
            session.Run(document => CopyTaskFromElectric.Copy(document, options),
                report => ShowMessage(report.ToString()), SetBusy, ShowMessage);
        }

        private void SetAllFamilies(bool value)
        {
            foreach (FamilyChoice family in families) family.Selected = value;
            familiesGrid.Items.Refresh();
        }

        private void SetBusy(bool busy)
        {
            layout.IsEnabled = !busy;
            if (busy) ShowMessage("Revit обрабатывает запрос…");
        }

        private void ShowMessage(string message) => status.Text = message;

        private static bool ReadPositive(string text, out double value) =>
            double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && value > 0 && !double.IsInfinity(value);

        private static CheckBox Option(string name, bool value = false) => new CheckBox
        {
            Content = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap },
            IsChecked = value, Margin = new Thickness(0, 3, 0, 3)
        };

        private static void LinkEnabled(CheckBox option, UIElement panel)
        {
            panel.IsEnabled = option.IsChecked == true;
            option.Checked += (sender, args) => panel.IsEnabled = true;
            option.Unchecked += (sender, args) => panel.IsEnabled = false;
        }

        private static TextBlock LabelFor(string text) => new TextBlock
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0)
        };

        private static DockPanel Field(string label, Control value)
        {
            var panel = new DockPanel { Margin = new Thickness(0, 3, 0, 3), LastChildFill = false };
            panel.Children.Add(LabelFor(label));
            panel.Children.Add(value);
            return panel;
        }

        private static Button ButtonFor(string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(8, 3, 8, 3) };
            button.Click += (sender, args) => action();
            return button;
        }
    }
}
