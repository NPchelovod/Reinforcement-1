using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Microsoft.Win32;

namespace Reinforcement
{
    public partial class NumPiles
    {
        private void ShowPileReport(UIDocument uiDocument, IntPtr owner)
        {
            try
            {
                var report = new PileAuditReport(AllPiles, Settings.MinDistanceBetweenPiles, Settings.SectorStep, Settings.CutoffParameter);
                string heading = $"Проверено элементов · {AllPiles.Count}     Замечаний · {report.Issues.Count}";
                if (Settings.ApplyChanges && Settings.HasChanges)
                {
                    heading = "Изменения сохранены. " + heading;
                    if (Settings.ReloadUGO)
                        heading += Environment.NewLine + $"УГО обновлено у {RefreshedSymbolCount} из {AllPiles.Count} элементов.";
                }
                var window = new PileReportWindow(uiDocument, heading, report);
                new WindowInteropHelper(window).Owner = owner;
                window.ShowDialog();
            }
            catch (Exception error)
            {
                AppErrors.LogError(error);
                TaskDialog.Show("Отчёт по сваям", $"Не удалось открыть отчёт. {error.Message}");
            }
        }
    }

    internal sealed class PileAuditReport
    {
        private readonly List<AuditMark> marks;
        internal List<PileIssue> Issues { get; } = new List<PileIssue>();
        internal List<PileSummaryRow> Groups { get; }

        internal PileAuditReport(IEnumerable<PileData> piles, double minDistance, double neighborDistance, string cutoffParameter)
        {
            marks = piles.Select(pile => new AuditMark(pile)).ToList();
            if (!string.IsNullOrWhiteSpace(cutoffParameter))
            {
                var missing = marks.Where(mark => string.IsNullOrWhiteSpace(mark.Pile.Cutoff)).ToList();
                if (missing.Count > 0) Issues.Add(new PileIssue("Срубка",
                    $"Параметр «{cutoffParameter}» не заполнен у {missing.Count} элементов.", missing));
            }
            CheckNumbering();
            CheckGeometry(minDistance, neighborDistance);
            Groups = MakeGroups();
        }

        private void CheckNumbering()
        {
            foreach (var group in marks.Where(mark => mark.Empty)
                .GroupBy(mark => (mark.Pile.TypePile, mark.Pile.UgoName)))
            {
                Issues.Add(new PileIssue("Без марки",
                    $"{group.Key.TypePile} · {UgoDisplay(group.Key.UgoName)} · {group.Count()} элементов", group));
            }

            var numbered = marks.Where(mark => !mark.Empty && mark.Number.HasValue);
            foreach (var series in numbered.GroupBy(mark => (mark.Prefix.ToUpperInvariant(), mark.Suffix.ToUpperInvariant())))
            {
                var numbers = series.GroupBy(mark => mark.Number.Value).OrderBy(group => group.Key).ToList();
                foreach (var duplicates in numbers.Where(group => group.Count() > 1))
                    Issues.Add(new PileIssue("Дубли номеров", "Один номер у нескольких элементов.", duplicates));

                for (int i = 1; i < numbers.Count; i++)
                {
                    int previous = numbers[i - 1].Key;
                    int current = numbers[i].Key;
                    if (current - previous <= 1) continue;
                    string range = FormatRange(previous + 1, current - 1, numbers[i].First());
                    Issues.Add(new PileIssue("Пропуски в наборе", $"В проверенном наборе отсутствуют {range}.",
                        numbers[i - 1].Concat(numbers[i])));
                }
            }

            var textMarks = marks.Where(mark => !mark.Empty && !mark.Number.HasValue)
                .GroupBy(mark => mark.Text, StringComparer.OrdinalIgnoreCase);
            foreach (var duplicates in textMarks.Where(group => group.Count() > 1))
                Issues.Add(new PileIssue("Дубли марок", "Одна текстовая марка у нескольких элементов.", duplicates));
        }

        private void CheckGeometry(double minDistance, double neighborDistance)
        {
            if (minDistance <= 0) return;
            double minimum = Math.Max(0, minDistance - 2);
            double search = Math.Max(neighborDistance + 1, minDistance + 49);
            var points = marks.Select(mark => mark.Pile).ToList();
            var nearby = new List<int>[points.Count];
            var axisX = new bool[points.Count];
            var axisY = new bool[points.Count];

            foreach (var pair in PileNeighbors.Find(points, search))
            {
                var left = points[pair.Left];
                var right = points[pair.Right];
                double dx = Math.Abs(left.X - right.X);
                double dy = Math.Abs(left.Y - right.Y);
                double distance = Math.Sqrt(pair.SquaredDistance);
                var linked = new[] { marks[pair.Left], marks[pair.Right] };
                if (distance < minimum)
                    Issues.Add(new PileIssue("Малая дистанция", $"{distance:0.##} мм при заданном минимуме {minDistance:0.##} мм.", linked));

                if (distance < 1) continue;
                if (dx < 1) axisX[pair.Left] = axisX[pair.Right] = true;
                if (dy < 1) axisY[pair.Left] = axisY[pair.Right] = true;
                if ((dx < 1 || dy < 1) && distance > minDistance + 1 && distance < minDistance + 49)
                    Issues.Add(new PileIssue("Шаг по оси", $"Между соосными сваями {distance:0.##} мм.", linked));
                if (distance >= Math.Max(minDistance + 1, neighborDistance + 1)) continue;
                (nearby[pair.Left] ?? (nearby[pair.Left] = new List<int>())).Add(pair.Right);
                (nearby[pair.Right] ?? (nearby[pair.Right] = new List<int>())).Add(pair.Left);
            }

            for (int i = 0; i < points.Count; i++)
            {
                if (nearby[i] == null) continue;
                int neighbor = nearby[i].FindIndex(j =>
                    (!axisX[i] && axisX[j] && Offset(points[j].X - points[i].X)) ||
                    (!axisY[i] && axisY[j] && Offset(points[j].Y - points[i].Y)));
                if (neighbor >= 0)
                    Issues.Add(new PileIssue("Возможная несоосность", "Сверьте положение относительно соседней сваи.",
                        new[] { marks[i], marks[nearby[i][neighbor]] }));
            }
        }

        private static bool Offset(double distance) => Math.Abs(distance) >= 1 && Math.Abs(distance) < 250;

        private List<PileSummaryRow> MakeGroups() => marks
            .GroupBy(mark => (mark.Pile.TypeId, mark.Pile.TypePile, mark.Pile.UgoName, mark.Pile.Zs, mark.Pile.Cutoff))
            .OrderBy(group => group.Min(mark => mark.Number ?? int.MaxValue))
            .ThenBy(group => group.Key.TypePile).ThenBy(group => group.Key.UgoName).ThenBy(group => group.Key.Zs).ThenBy(group => group.Key.Cutoff)
            .Select(group => new PileSummaryRow(group.Key.TypePile, UgoDisplay(group.Key.UgoName), group.Key.Zs, group.Key.Cutoff,
                group.Count(), FormatPositions(group), group.Select(mark => mark.Pile.IdValue).ToArray()))
            .ToList();

        internal static string FormatPositions(IEnumerable<AuditMark> source)
        {
            var positions = new List<string>();
            var marks = source.ToList();
            foreach (var series in marks.Where(mark => !mark.Empty && mark.Number.HasValue)
                .GroupBy(mark => (mark.Prefix.ToUpperInvariant(), mark.Suffix.ToUpperInvariant())))
            {
                var sorted = series.Select(mark => mark.Number.Value).Distinct().OrderBy(number => number).ToList();
                int start = sorted[0], last = start;
                foreach (int number in sorted.Skip(1))
                {
                    if (number - last > 1)
                    {
                        positions.Add(FormatRange(start, last, series.First()));
                        start = number;
                    }
                    last = number;
                }
                positions.Add(FormatRange(start, last, series.First()));
            }
            positions.AddRange(marks.Where(mark => !mark.Empty && !mark.Number.HasValue).Select(mark => mark.Text).Distinct());
            if (marks.Any(mark => mark.Empty)) positions.Add("без марки");
            return string.Join(", ", positions);
        }

        private static string FormatRange(int start, int end, AuditMark pattern)
        {
            string format = pattern.DigitWidth > 0 ? "D" + pattern.DigitWidth : "D";
            string first = pattern.Prefix + start.ToString(format, CultureInfo.InvariantCulture) + pattern.Suffix;
            return start == end ? first : first + "–" + pattern.Prefix + end.ToString(format, CultureInfo.InvariantCulture) + pattern.Suffix;
        }

        private static string UgoDisplay(string value) =>
            string.IsNullOrWhiteSpace(value) ? "пусто" : value.Substring(value.LastIndexOf(':') + 1).Trim();

        internal sealed class AuditMark
        {
            private static readonly Regex NumberPattern = new Regex(@"^(\D*)([0-9]+)(\D*)$", RegexOptions.CultureInvariant);
            internal PileData Pile { get; }
            internal string Text { get; }
            internal string Prefix { get; }
            internal string Suffix { get; }
            internal int? Number { get; }
            internal int DigitWidth { get; }
            internal bool Empty => string.IsNullOrWhiteSpace(Text) || Number == 0;

            internal AuditMark(PileData pile)
            {
                Pile = pile;
                Text = pile.MarkPastString;
                var match = NumberPattern.Match(Text);
                if (!match.Success || !int.TryParse(match.Groups[2].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number)) return;
                Number = number;
                if (match.Groups[2].Value[0] == '0') DigitWidth = match.Groups[2].Value.Length;
                Prefix = match.Groups[1].Value;
                Suffix = match.Groups[3].Value;
            }
        }
    }

    internal sealed class PileIssue
    {
        public string Check { get; }
        public string Description { get; }
        public string Positions { get; }
        public string Ids => string.Join(", ", ElementIds);
        internal long[] ElementIds { get; }

        internal PileIssue(string check, string description, IEnumerable<PileAuditReport.AuditMark> source)
        {
            var marks = source.ToList();
            Check = check;
            Description = description;
            Positions = PileAuditReport.FormatPositions(marks);
            ElementIds = marks.Select(mark => mark.Pile.IdValue).Distinct().ToArray();
        }
    }

    internal sealed class PileSummaryRow
    {
        public string Type { get; }
        public string Ugo { get; }
        public double Z { get; }
        public string Cutoff { get; }
        public int Count { get; }
        public string Positions { get; }
        internal long[] ElementIds { get; }

        internal PileSummaryRow(string type, string ugo, double z, string cutoff, int count, string positions, long[] elementIds)
        {
            Type = type;
            Ugo = ugo;
            Z = z;
            Cutoff = cutoff;
            Count = count;
            Positions = positions;
            ElementIds = elementIds;
        }
    }

    internal sealed class PileReportWindow : Window
    {
        internal PileReportWindow(UIDocument document, string heading, PileAuditReport report)
        {
            Title = "Проверка свай";
            Width = 1050;
            Height = 610;
            MinWidth = 650;
            MinHeight = 350;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var layout = new DockPanel { Margin = new Thickness(12) };
            Content = layout;
            var header = new TextBlock { Text = heading, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            layout.Children.Add(buttons);

            var issues = GridFor(report.Issues, ("Проверка", "Check", 150), ("Описание", "Description", 300),
                ("Позиции", "Positions", 225), ("Id", "Ids", 220));
            var groups = GridFor(report.Groups, ("Тип", "Type", 215), ("УГО", "Ugo", 120),
                ("Z, мм", "Z", 95), ("Срубка", "Cutoff", 95), ("Количество", "Count", 85), ("Позиции", "Positions", 365));
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Замечания", Content = issues });
            tabs.Items.Add(new TabItem { Header = "Позиции по группам", Content = groups });
            layout.Children.Add(tabs);
            AddButton(buttons, "Выделить в Revit", () =>
            {
                var ids = tabs.SelectedIndex == 0
                    ? (issues.SelectedItem as PileIssue)?.ElementIds
                    : (groups.SelectedItem as PileSummaryRow)?.ElementIds;
                if (ids == null) return;
                try
                {
                    document.Selection.SetElementIds(ids.Select(id => new ElementId(id)).ToList());
                    Close();
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, error.Message, "Выделение свай");
                }
            });
            AddButton(buttons, "Сохранить TXT", () =>
            {
                var dialog = new SaveFileDialog { Filter = "Текстовый файл (*.txt)|*.txt", FileName = "Проверка свай.txt" };
                if (dialog.ShowDialog(this) != true) return;
                try
                {
                    var text = new List<string> { heading, "", "Замечания" };
                    text.AddRange(report.Issues.Select(row => $"{row.Check} · {row.Description} · {row.Positions} · Id {row.Ids}"));
                    text.Add("");
                    text.Add("Позиции по группам");
                    text.AddRange(report.Groups.Select(row => $"{row.Type} · {row.Ugo} · Z {row.Z:0.##} мм · {row.Cutoff} · {row.Count} шт. · {row.Positions}"));
                    File.WriteAllLines(dialog.FileName, text, Encoding.UTF8);
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, error.Message, "Сохранение отчёта");
                }
            });
            AddButton(buttons, "Закрыть", Close);
        }

        private static void AddButton(System.Windows.Controls.Panel panel, string text, Action action)
        {
            var button = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (sender, args) => action();
            panel.Children.Add(button);
        }

        private static DataGrid GridFor(System.Collections.IEnumerable items,
            params (string Title, string Property, double Width)[] columns)
        {
            var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, ItemsSource = items,
                SelectionMode = DataGridSelectionMode.Single, EnableRowVirtualization = true };
            foreach (var column in columns)
                grid.Columns.Add(new DataGridTextColumn { Header = column.Title,
                    Binding = new System.Windows.Data.Binding(column.Property), Width = new DataGridLength(column.Width) });
            return grid;
        }
    }
}
