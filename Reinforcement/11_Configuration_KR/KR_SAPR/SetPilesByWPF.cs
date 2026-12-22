using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Binding = System.Windows.Data.Binding;
using Autodesk.Revit.DB;
using RevitCancelled = Autodesk.Revit.Exceptions.OperationCanceledException;

namespace Reinforcement
{
    public sealed class PileDWGSettingsWindow : Window
    {
        private readonly RevitModelessWindow session;
        private readonly ComboBox underlay = Choices();
        private readonly ComboBox layer = new ComboBox { MinWidth = 130 };
        private readonly ComboBox pileType = Choices();
        private readonly ComboBox level = Choices();
        private readonly ComboBox elevation = new ComboBox { MinWidth = 220 };
        private readonly TextBox offset = NumberBox("0");
        private readonly TextBox roundStep = NumberBox("25");
        private readonly TextBox distance = NumberBox("900");
        private readonly TextBox tolerance = NumberBox("1");
        private readonly CheckBox roundXY = new CheckBox { Content = "Округлить X и Y" };
        private readonly CheckBox adjustSpacing = new CheckBox { Content = "Сместить точки с малым расстоянием по XY" };
        private readonly CheckBox skipExisting = new CheckBox
            { Content = "Пропустить существующие сваи выбранного типа", IsChecked = true };
        private readonly TextBlock viewText = new TextBlock();
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, MinHeight = 40 };
        private readonly DataGrid preview = new DataGrid
            { AutoGenerateColumns = false, IsReadOnly = true, EnableRowVirtualization = true, MinHeight = 110 };
        private readonly Button analyze;
        private readonly Button create;
        private readonly DockPanel layout = new DockPanel { Margin = new Thickness(14) };
        private DwgPileChoices choices;
        private bool updating;
        private bool busy;

        internal PileDWGSettingsWindow(RevitModelessWindow session, DwgPileChoices choices)
        {
            this.session = session;
            Title = "Сваи по DWG";
            Width = 725;
            Height = 660;
            MinWidth = 585;
            MinHeight = 540;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Content = layout;

            var form = new StackPanel();
            DockPanel.SetDock(form, Dock.Top);
            layout.Children.Add(form);

            var sourceRow = new DockPanel { LastChildFill = true };
            var sourceButtons = new StackPanel { Orientation = Orientation.Horizontal };
            sourceButtons.Children.Add(ActionButton("Обновить", Refresh));
            sourceButtons.Children.Add(ActionButton("Указать на виде", PickUnderlay));
            DockPanel.SetDock(sourceButtons, Dock.Right);
            sourceRow.Children.Add(sourceButtons);
            sourceRow.Children.Add(underlay);
            AddRow(form, "DWG-подложка", sourceRow);
            AddRow(form, "Вид подложки", viewText);
            AddRow(form, "Слой точек POINT", layer);
            AddRow(form, "Тип сваи", pileType);
            AddRow(form, "Уровень", level);

            elevation.ItemsSource = new[] { "Z каждой точки из DWG", "Уровень + смещение" };
            elevation.SelectedIndex = 0;
            AddRow(form, "Отметка сваи", elevation);
            AddRow(form, "Смещение от уровня, мм", offset);
            AddRow(form, "Шаг округления, мм", roundStep, roundXY);
            AddRow(form, "Минимум по XY, мм", distance, adjustSpacing);
            AddRow(form, "Допуск совпадения, мм", tolerance, skipExisting);

            var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            footer.Children.Add(status);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            analyze = ActionButton("Проверить точки", () => RunPlan(false));
            create = ActionButton("Создать сваи", () => RunPlan(true));
            actions.Children.Add(analyze);
            actions.Children.Add(create);
            actions.Children.Add(ActionButton("Закрыть", Close));
            footer.Children.Add(actions);

            preview.Columns.Add(Column("№", nameof(PreviewRow.Index), 50));
            preview.Columns.Add(Column("X, мм", nameof(PreviewRow.X), 126));
            preview.Columns.Add(Column("Y, мм", nameof(PreviewRow.Y), 126));
            preview.Columns.Add(Column("Z, мм", nameof(PreviewRow.Z), 112));
            preview.Columns.Add(Column("Сдвиг XY, мм", nameof(PreviewRow.Shift), 114));
            layout.Children.Add(preview);

            underlay.SelectionChanged += (sender, args) =>
            {
                if (updating) return;
                ResetPreview();
                LoadLayers();
            };
            foreach (ComboBox box in new[] { layer, pileType, level, elevation })
                box.SelectionChanged += (sender, args) => { if (!updating) ResetPreview(); };
            foreach (TextBox box in new[] { offset, roundStep, distance, tolerance })
                box.TextChanged += (sender, args) => ResetPreview();
            foreach (CheckBox box in new[] { roundXY, adjustSpacing, skipExisting })
            {
                box.Checked += (sender, args) => ResetPreview();
                box.Unchecked += (sender, args) => ResetPreview();
            }

            SetChoices(choices, null);
            Loaded += (sender, args) =>
            {
                if (underlay.SelectedItem != null) LoadLayers();
            };
        }

        private void Refresh()
        {
            var selected = (underlay.SelectedItem as DwgPileChoice)?.Id;
            session.Run(DwgPileService.ReadChoices, result =>
            {
                SetChoices(result, selected);
                Dispatcher.BeginInvoke(new Action(LoadLayers));
            }, SetBusy, ShowError);
        }

        private void PickUnderlay()
        {
            session.Run(uiDocument =>
            {
                Hide();
                try
                {
                    var selected = DwgPileService.PickUnderlay(uiDocument);
                    var result = DwgPileService.ReadChoices(uiDocument);
                    if (!result.Imports.Any(item => item.Id == selected.Id)) result.Imports.Add(selected);
                    return (Choices: result, Selected: selected);
                }
                catch (RevitCancelled)
                {
                    return (Choices: (DwgPileChoices)null, Selected: (DwgPileChoice)null);
                }
                finally
                {
                    Show();
                    Activate();
                }
            }, result =>
            {
                if (result.Choices == null)
                {
                    status.Text = "Выбор подложки отменён.";
                    return;
                }
                SetChoices(result.Choices, result.Selected.Id);
                Dispatcher.BeginInvoke(new Action(LoadLayers));
            }, SetBusy, ShowError);
        }

        private void SetChoices(DwgPileChoices result, ElementId importId)
        {
            var typeId = (pileType.SelectedItem as DwgPileChoice)?.Id ?? result.SuggestedType;
            var levelId = (level.SelectedItem as DwgPileChoice)?.Id ?? result.CurrentLevel;
            choices = result;
            updating = true;
            underlay.ItemsSource = result.Imports;
            pileType.ItemsSource = result.Types;
            level.ItemsSource = result.Levels;
            underlay.SelectedItem = Find(result.Imports, importId) ?? Find(result.Imports, result.CurrentImport)
                ?? (result.Imports.Count == 1 ? result.Imports[0] : null);
            pileType.SelectedItem = Find(result.Types, typeId);
            level.SelectedItem = Find(result.Levels, levelId);
            viewText.Text = result.ViewName;
            updating = false;
            ResetPreview();
            status.Text = result.Imports.Count == 0
                ? "Откройте вид с DWG-подложкой и обновите список."
                : result.Types.Count == 0 ? "В проекте нет загруженных типов фундамента с размещением по уровню." : "";
        }

        private void LoadLayers()
        {
            updating = true;
            layer.ItemsSource = null;
            updating = false;
            var selected = underlay.SelectedItem as DwgPileChoice;
            ElementId viewId = choices.ViewId;
            if (selected == null || viewId == null)
            {
                UpdateControls();
                return;
            }

            session.Run(ui => DwgPileService.ReadLayers(ui.Document, selected.Id, viewId), names =>
            {
                updating = true;
                layer.ItemsSource = new[] { "Все слои" }.Concat(names).ToArray();
                layer.SelectedIndex = 0;
                updating = false;
                status.Text = $"Слоёв с объектами POINT · {names.Length}";
            }, SetBusy, ShowError);
        }

        private void RunPlan(bool apply)
        {
            if (!TryReadRequest(out var request, out string issue))
            {
                ShowError(issue);
                return;
            }
            session.Run(uiDocument =>
            {
                Document document = uiDocument.Document;
                var plan = DwgPileService.Analyze(document, request);
                if (apply && plan.BlockReason == null) DwgPileService.Create(document, request, plan);
                return plan;
            }, plan =>
            {
                preview.ItemsSource = plan.Positions.Take(100).Select((point, index) => new PreviewRow(point, index + 1)).ToList();
                string counts = $"Точек в DWG · {plan.ReadCount}    Дубли в DWG · {plan.SourceDuplicates}    Существующие · {plan.ExistingCount}";
                string displacements = $"Сдвинуто по XY · {plan.MovedCount}, максимум {plan.MaximumShift:0.##} мм    Пар ближе минимума · {plan.ClosePairs}";
                string result = plan.BlockReason ?? (apply ? $"Создано свай · {plan.Count}" : $"К созданию · {plan.Count}");
                string heights = plan.Count == 0 ? "" :
                    $"    Z новых свай от {plan.Positions.Min(point => point.Z):0.##} до {plan.Positions.Max(point => point.Z):0.##} мм";
                status.Text = result + heights + "\n" + counts + "\n" + displacements
                    + (plan.Count > 100 ? "\nВ таблице показаны первые 100 позиций." : "");
            }, SetBusy, ShowError);
        }

        private bool TryReadRequest(out DwgPileRequest request, out string issue)
        {
            request = null;
            issue = "";
            if (!(underlay.SelectedItem is DwgPileChoice dwg) || choices.ViewId == null || layer.SelectedIndex < 0)
            {
                issue = "Выберите DWG-подложку с точками.";
                return false;
            }
            if (!(pileType.SelectedItem is DwgPileChoice type) || !(level.SelectedItem is DwgPileChoice place))
            {
                issue = "Выберите тип сваи и уровень.";
                return false;
            }

            bool fromDwg = elevation.SelectedIndex == 0;
            bool round = roundXY.IsChecked == true;
            double step = 25, elevationOffset = 0;
            if ((round && !ReadNumber(roundStep, 0.01, out step)) || !ReadNumber(distance, 0.01, out double minimum)
                || !ReadNumber(tolerance, 0.01, out double duplicateTolerance)
                || (!fromDwg && !ReadNumber(offset, double.MinValue, out elevationOffset)))
            {
                issue = "Введите числовые параметры. Для шага, минимального расстояния и допуска требуется не меньше 0,01 мм.";
                return false;
            }
            request = new DwgPileRequest
            {
                ImportId = dwg.Id, ViewId = choices.ViewId, TypeId = type.Id, LevelId = place.Id,
                Layer = layer.SelectedIndex > 0 ? layer.SelectedItem as string : null,
                UseDwgZ = fromDwg, LevelOffset = elevationOffset,
                RoundXY = round, RoundStep = step, MinimumSpacing = minimum,
                AdjustSpacing = adjustSpacing.IsChecked == true, SkipExisting = skipExisting.IsChecked == true,
                DuplicateTolerance = duplicateTolerance
            };
            return true;
        }

        private static bool ReadNumber(TextBox box, double minimum, out double value) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && value >= minimum && !double.IsInfinity(value);

        private void ResetPreview()
        {
            preview.ItemsSource = null;
            status.Text = "";
            UpdateControls();
        }

        private void SetBusy(bool value)
        {
            busy = value;
            layout.IsEnabled = !value;
            if (value) status.Text = "Запрос к Revit…";
            UpdateControls();
        }

        private void UpdateControls()
        {
            offset.IsEnabled = elevation.SelectedIndex == 1;
            roundStep.IsEnabled = roundXY.IsChecked == true;
            bool ready = !busy && underlay.SelectedItem != null && layer.SelectedIndex >= 0
                && level.SelectedItem != null && pileType.SelectedItem != null;
            analyze.IsEnabled = ready;
            create.IsEnabled = ready;
        }

        private void ShowError(string message) => status.Text = message;
        private static DwgPileChoice Find(IEnumerable<DwgPileChoice> items, ElementId id) =>
            id == null ? null : items.FirstOrDefault(item => item.Id == id);

        private static ComboBox Choices() => new ComboBox { DisplayMemberPath = nameof(DwgPileChoice.Label), MinWidth = 130 };
        private static TextBox NumberBox(string value) => new TextBox { Text = value, Width = 100, HorizontalAlignment = HorizontalAlignment.Left };

        private static Button ActionButton(string title, Action run)
        {
            var button = new Button { Content = title, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
            button.Click += (sender, args) => run();
            return button;
        }

        private static void AddRow(System.Windows.Controls.Panel form, string title, FrameworkElement input, FrameworkElement option = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var label = new TextBlock { Text = title, Width = 175, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            if (option != null)
            {
                option.Margin = new Thickness(6, 0, 0, 0);
                option.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(input, Dock.Left);
            }
            row.Children.Add(input);
            if (option != null) row.Children.Add(option);
            form.Children.Add(row);
        }

        private static DataGridTextColumn Column(string title, string property, double width) =>
            new DataGridTextColumn { Header = title, Width = new DataGridLength(width),
                Binding = new Binding(property) { StringFormat = "0.###" } };

        private sealed class PreviewRow
        {
            public int Index { get; }
            public double X { get; }
            public double Y { get; }
            public double Z { get; }
            public double Shift { get; }

            internal PreviewRow(CoordElement point, int index)
            {
                Index = index;
                X = point.X;
                Y = point.Y;
                Z = point.Z;
                double dx = point.X - point.pX, dy = point.Y - point.pY;
                Shift = Math.Sqrt(dx * dx + dy * dy);
            }
        }
    }
}
