using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Autodesk.Revit.Attributes;
using ElementId = Autodesk.Revit.DB.ElementId;
using ElementSet = Autodesk.Revit.DB.ElementSet;
using ViewPlan = Autodesk.Revit.DB.ViewPlan;
using ExternalCommandData = Autodesk.Revit.UI.ExternalCommandData;
using IExternalCommand = Autodesk.Revit.UI.IExternalCommand;
using Result = Autodesk.Revit.UI.Result;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using UIDocument = Autodesk.Revit.UI.UIDocument;

namespace Reinforcement
{
    [Transaction(TransactionMode.Manual)]
    public sealed class PileSymbolOverlayCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            UIDocument uiDocument = data.Application.ActiveUIDocument;
            if (uiDocument == null || uiDocument.Document.IsFamilyDocument || !(uiDocument.ActiveView is ViewPlan))
            {
                TaskDialog.Show("Заливка УГО свай", "Откройте план свай в проекте Revit.");
                return Result.Cancelled;
            }

            try
            {
                RevitModelessWindow.Show(data.Application, session => new PileSymbolOverlayWindow(session,
                    PileSymbolOverlayService.ReadPlan(uiDocument, NumPiles.nameYGO)));
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                message = error.Message;
                return Result.Failed;
            }
        }
    }

    internal sealed class PileSymbolOverlayWindow : Window
    {
        private static readonly PileSymbolPattern[] Choices = new[] { PileSymbolPattern.Skip }
            .Concat(PileSymbolPattern.All).ToArray();

        private readonly RevitModelessWindow session;
        private readonly TextBox groupParameter = new TextBox { Text = NumPiles.nameYGO, Width = 255 };
        private readonly TextBox positionParameter = new TextBox { Text = "Комментарии", Width = 160 };
        private readonly TextBox size = new TextBox { Text = "300", Width = 60 };
        private readonly TextBox deletionLimit = new TextBox { Text = "500", Width = 60 };
        private readonly CheckBox selectedOnly = new CheckBox { Content = "Только выделенные сваи", VerticalAlignment = VerticalAlignment.Center };
        private readonly DataGrid groups = MakeGrid();
        private readonly DataGrid positions = MakeGrid();
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock planLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        private readonly Grid content = new Grid();
        private readonly List<PositionRow> positionRows = PileSymbolPattern.All.Select(pattern => new PositionRow { Pattern = pattern }).ToList();
        private List<GroupRow> groupRows = new List<GroupRow>();
        private ElementId viewId;
        private string loadedParameter;

        internal PileSymbolOverlayWindow(RevitModelessWindow session, PileSymbolOverlayService.PlanData plan)
        {
            this.session = session;
            Title = "Заливка УГО свай";
            Width = 850;
            Height = 690;
            MinWidth = 690;
            MinHeight = 460;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            content.Margin = new Thickness(14);

            var root = new DockPanel();
            content.Children.Add(root);
            Content = content;

            var settings = new StackPanel();
            DockPanel.SetDock(settings, Dock.Top);
            root.Children.Add(settings);
            settings.Children.Add(planLabel);
            var parameterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            AddField(parameterRow, "Параметр УГО", groupParameter);
            AddField(parameterRow, "Параметр номера", positionParameter);
            settings.Children.Add(parameterRow);

            var geometryRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
            AddField(geometryRow, "Сторона квадрата, мм", size);
            AddField(geometryRow, "Удалять заливки меньше, мм", deletionLimit);
            geometryRow.Children.Add(selectedOnly);
            settings.Children.Add(geometryRow);

            var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(MakeButton("Прочитать план", Reload));
            buttons.Children.Add(MakeButton("Нарисовать УГО", Apply));
            bottom.Children.Add(buttons);
            bottom.Children.Add(status);

            groups.Columns.Add(new DataGridTextColumn
            {
                Header = "УГО в модели", Binding = new Binding(nameof(GroupRow.Name)),
                IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            });
            groups.Columns.Add(new DataGridTextColumn
            {
                Header = "Свай", Binding = new Binding(nameof(GroupRow.Count)), IsReadOnly = true, Width = 75
            });
            groups.Columns.Add(new DataGridTemplateColumn
            {
                Header = "Рисовать", CellTemplate = PatternSelectorTemplate(), Width = new DataGridLength(1.35, DataGridLengthUnitType.Star)
            });

            positions.Columns.Add(new DataGridTemplateColumn
            {
                Header = "Знак", CellTemplate = PatternTemplate(nameof(PositionRow.Pattern)), Width = 300, IsReadOnly = true
            });
            positions.Columns.Add(new DataGridTextColumn
            {
                Header = "Номера свай", Binding = new Binding(nameof(PositionRow.Numbers)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                Width = new DataGridLength(1, DataGridLengthUnitType.Star), SortMemberPath = nameof(PositionRow.Numbers)
            });
            positions.ItemsSource = positionRows;

            var tabs = new TabControl();
            tabs.Items.Add(MakeTab("По УГО", groups, "Выберите рисунок для нужных значений параметра УГО."));
            tabs.Items.Add(MakeTab("По номерам", positions,
                "Введите номера через запятую или диапазоны, например 908, 909, 975–977. Эти назначения имеют приоритет над группами УГО."));
            root.Children.Add(tabs);

            LoadPlan(plan, groupParameter.Text);
        }

        private void Reload()
        {
            string parameter = groupParameter.Text.Trim();
            if (parameter.Length == 0)
            {
                status.Text = "Укажите имя параметра УГО.";
                return;
            }
            session.Run(uiDocument => PileSymbolOverlayService.ReadPlan(uiDocument, parameter),
                plan => LoadPlan(plan, parameter), SetBusy, ShowError);
        }

        private void LoadPlan(PileSymbolOverlayService.PlanData plan, string parameter)
        {
            var previous = string.Equals(loadedParameter, parameter, StringComparison.OrdinalIgnoreCase)
                ? groupRows.ToDictionary(row => row.Name, row => row.Pattern, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, PileSymbolPattern>(StringComparer.OrdinalIgnoreCase);
            viewId = plan.ViewId;
            loadedParameter = parameter;
            groupRows = plan.Groups.Select(group => new GroupRow
            {
                Name = group.Name,
                Count = group.Count,
                Pattern = previous.TryGetValue(group.Name, out var pattern) ? pattern : PileSymbolPattern.Skip
            }).ToList();
            groups.ItemsSource = groupRows;
            planLabel.Text = $"План «{plan.Name}». Свай на виде: {plan.PileCount}.";
            status.Text = "Укажите нужные рисунки и нажмите «Нарисовать УГО».";
        }

        private void Apply()
        {
            if (!positions.CommitEdit(DataGridEditingUnit.Cell, true) || !positions.CommitEdit(DataGridEditingUnit.Row, true))
                return;
            string groupName = groupParameter.Text.Trim();
            string positionName = positionParameter.Text.Trim();
            var groupRules = groupRows.Where(row => row.Pattern != null && row.Pattern != PileSymbolPattern.Skip)
                .ToDictionary(row => row.Name, row => row.Pattern, StringComparer.OrdinalIgnoreCase);
            if (groupRules.Count != 0 && !string.Equals(groupName, loadedParameter, StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "Параметр УГО изменён. Нажмите «Прочитать план».";
                return;
            }
            if (!TryMillimeters(size.Text, out double side) || !TryMillimeters(deletionLimit.Text, out double limit) || side >= limit)
            {
                status.Text = "Введите положительный размер квадрата и порог удаления больше этого размера.";
                return;
            }

            List<PileSymbolOverlayService.NumberRule> rules;
            try
            {
                rules = PileSymbolOverlayService.ReadRules(positionRows.Select(row => (row.Pattern, row.Numbers)));
                if (rules.Count > 0 && positionName.Length == 0)
                    throw new InvalidOperationException("Укажите имя параметра номера сваи.");
                if (rules.Count == 0 && groupRules.Count == 0)
                    throw new InvalidOperationException("Выберите рисунок для группы УГО или укажите номера свай.");
            }
            catch (InvalidOperationException error)
            {
                ShowError(error.Message);
                return;
            }

            ElementId activePlan = viewId;
            bool onlySelected = selectedOnly.IsChecked == true;
            session.Run(uiDocument => PileSymbolOverlayService.Apply(uiDocument, activePlan, groupName,
                positionName, groupRules, rules, side, limit, onlySelected),
                summary => status.Text = summary, SetBusy, ShowError);
        }

        private void SetBusy(bool busy)
        {
            content.IsEnabled = !busy;
            if (busy) status.Text = "Revit обрабатывает план…";
        }

        private void ShowError(string text) => status.Text = text;

        private static bool TryMillimeters(string text, out double number) =>
            double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite
                | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out number)
            && number > 0 && !double.IsInfinity(number);

        private static DataGrid MakeGrid() => new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeight = 34,
            SelectionUnit = DataGridSelectionUnit.CellOrRowHeader
        };

        private static TabItem MakeTab(string name, DataGrid grid, string help)
        {
            var panel = new DockPanel { Margin = new Thickness(8) };
            var hint = new TextBlock { Text = help, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(hint, Dock.Top);
            panel.Children.Add(hint);
            panel.Children.Add(grid);
            return new TabItem { Header = name, Content = panel };
        }

        private static void AddField(Panel row, string title, Control field)
        {
            row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            field.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(field);
        }

        private static Button MakeButton(string title, Action action)
        {
            var button = new Button { Content = title, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (sender, args) => action();
            return button;
        }

        private static DataTemplate PatternSelectorTemplate()
        {
            var combo = new FrameworkElementFactory(typeof(ComboBox));
            combo.SetValue(ItemsControl.ItemsSourceProperty, Choices);
            combo.SetValue(ItemsControl.ItemTemplateProperty, PatternTemplate(""));
            combo.SetValue(FrameworkElement.MarginProperty, new Thickness(2));
            combo.SetBinding(ComboBox.SelectedItemProperty, new Binding(nameof(GroupRow.Pattern))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
            });
            return new DataTemplate { VisualTree = combo };
        }

        private static DataTemplate PatternTemplate(string property)
        {
            string prefix = property.Length == 0 ? "" : property + ".";
            var row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var image = new FrameworkElementFactory(typeof(Image));
            image.SetBinding(Image.SourceProperty, new Binding(prefix + nameof(PileSymbolPattern.Preview)));
            image.SetValue(FrameworkElement.WidthProperty, 25.0);
            image.SetValue(FrameworkElement.HeightProperty, 25.0);
            image.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 8, 0));
            row.AppendChild(image);
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(prefix + nameof(PileSymbolPattern.Name)));
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(text);
            return new DataTemplate { VisualTree = row };
        }

        private sealed class GroupRow
        {
            public string Name { get; set; }
            public int Count { get; set; }
            public PileSymbolPattern Pattern { get; set; }
        }

        private sealed class PositionRow
        {
            public string Numbers { get; set; }
            public PileSymbolPattern Pattern { get; set; }
        }
    }
}

