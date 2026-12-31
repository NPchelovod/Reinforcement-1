using Autodesk.Revit.DB;
using System;
using System.Collections.Generic;
using System.Windows;

namespace Reinforcement
{
    public partial class DrawingWindow : Window
    {
        private readonly RevitModelessWindow _session;
        private DrawingReport _last;

        internal DrawingWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            WallType.ItemsSource = PlanTags.Choices(session.Document, true);
            CubeType.ItemsSource = PlanTags.Choices(session.Document, false);
            WallType.SelectedIndex = CubeType.SelectedIndex = 0;
            Height = Math.Min(Height, SystemParameters.WorkArea.Height - 20);
            Tabs.SelectedIndex = session.Document.ActiveView.ViewType == ViewType.Section ? 1 : 0;
            Prefix.TextChanged += (s,e) => UpdateHint();
            Activated += (s,e) => UpdateHint();
            UpdateHint();
        }

        private void UpdateHint()
        {
            string mark = Prefix.Text.Trim();
            Walls.Content = mark.Length == 0 ? "Образмерить стены по началу марки" : $"Образмерить стены «{mark}…»";
            TagWalls.Content = mark.Length == 0 ? "Маркировать стены" : $"Маркировать {mark}";
            WallHint.Text = mark.Length == 0 ? "Введите начало марки стены вверху окна."
                : $"Стены с основанием на уровне плана. Например, {mark}1 и {mark}2. Регистр не важен.";
            var actions = new List<string>();
            if (RoundOpeningsSettings.RotateCubes) actions.Add("выравнивание и исправление отражений");
            if (RoundOpeningsSettings.RoundCoordinates) actions.Add($"координаты с шагом {RoundOpeningsSettings.CoordinateStepMm} мм");
            if (RoundOpeningsSettings.RoundCubeSizes) actions.Add("округление размеров");
            PrepareHint.Text = "Меняет кубики в модели по настройкам «Подготовить отверстия в плите». " +
                (actions.Count == 0 ? "Действия отключены." : "Включено " + string.Join(", ", actions) + ".");
        }

        private void TabChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (Apply != null) Apply.Content = Tabs.SelectedIndex == 1 ? "Оформить разрез" : "Выполнить";
        }

        private void ApplyClick(object sender, RoutedEventArgs e)
        {
            var options = new DrawingOptions
            {
                Section = Tabs.SelectedIndex == 1, Prefix = Prefix.Text.Trim(), Family = FamilyName.Text.Trim(),
                Grids = Grids.IsChecked == true, Walls = Walls.IsChecked == true, Prepare = Prepare.IsChecked == true,
                TagWalls = TagWalls.IsChecked == true, TagCubes = TagCubes.IsChecked == true,
                WallType = (WallType.SelectedItem as PlanTags.Choice)?.Id ?? 0,
                CubeType = (CubeType.SelectedItem as PlanTags.Choice)?.Id ?? 0,
                Cubes = Cubes.IsChecked == true, FixSmallRotations = FixSmallRotations.IsChecked == true,
                ShortAtGrid = ShortAtGrid.IsChecked == true, Symbols = Symbols.IsChecked == true, Openings = Openings.IsChecked == true
            };
            _last = null;
            SelectIssues.IsEnabled = false;
            if ((options.Section || options.Walls || options.TagWalls) && options.Prefix.Length == 0)
            {
                Report.Text = "Введите начало марки стены.";
                Prefix.Focus();
                return;
            }
            if (!options.Section && options.Symbols && options.Family.Length == 0)
            {
                Report.Text = "Укажите имя семейства проёма.";
                FamilyName.Focus();
                return;
            }
            if (!options.Section && !options.HasDimensions && !options.Prepare && !options.TagWalls && !options.TagCubes)
            {
                Report.Text = "Отметьте хотя бы одно действие на плане.";
                return;
            }
            Report.Text = "Оформление активного вида…";
            _session.Run(ui => DecorViewPlan.Run(ui, options), result =>
            {
                _last = result;
                Report.Text = result.Summary + Environment.NewLine + result.Details;
                Report.ScrollToHome();
                SelectIssues.IsEnabled = result.Failures.Count != 0;
            }, Busy, Error);
        }

        private void SelectClick(object sender, RoutedEventArgs e)
        {
            if (_last != null) _session.Run(ui => _last.Select(ui), () => { }, Busy, Error);
        }

        private void Busy(bool busy) => IsEnabled = !busy;
        private void Error(string message) => Report.Text = message;
    }
}
