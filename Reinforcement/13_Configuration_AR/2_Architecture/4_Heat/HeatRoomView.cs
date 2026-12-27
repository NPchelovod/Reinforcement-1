using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement.Heat
{
    public partial class HeatWindow
    {
        internal Action PickRoom { get; set; }
        private TextBlock _averageHeight;
        private readonly Dictionary<RoomPiece, TextBlock> _lossLabels = new Dictionary<RoomPiece, TextBlock>();

        internal void LoadRoom(RoomEnvelope room)
        {
            if (room == null) return;
            room.Validate();
            _p.ImportedRoom = room;
            _p.UseImportedRoom = true;
            Build();
            Scroll.ScrollToTop();
        }

        private void RoomMode()
        {
            var title = new DockPanel();
            Inputs.Children.Add(title);
            if (PickRoom != null)
            {
                var pick = new Button { Content = "Выбрать помещение в Revit", Foreground = Brushes.White,
                    Background = Teal, ToolTip = "Выбор заменит предыдущий снимок. Ручные данные сохранятся." };
                pick.Click += (s, e) => { if (Valid()) PickRoom(); };
                DockPanel.SetDock(pick, Dock.Right);
                title.Children.Add(pick);
            }
            if (_p.ImportedRoom != null)
            {
                var mode = new Button { Content = _p.UseImportedRoom ? "Ручной расчёт" : "Вернуться к помещению" };
                mode.Click += (s, e) =>
                {
                    if (!Valid()) return;
                    _p.UseImportedRoom = !_p.UseImportedRoom;
                    Build();
                    Scroll.ScrollToTop();
                };
                DockPanel.SetDock(mode, Dock.Right);
                title.Children.Add(mode);
            }
            SectionTitle(title, _p.UseImportedRoom ? _p.ImportedRoom.Name : "Геометрия и наружные ограждения");
        }

        private void RoomSnapshot()
        {
            var room = _p.ImportedRoom;
            var row = Group(Inputs);
            Num(row, "Площадь, м²", room.Area, v => room.Area = v, .001, 1e6, 120);
            Num(row, "Объём, м³", room.Volume, v => room.Volume = v, .001, 1e8, 120);
            row.Children.Add(Text($"Габариты ≈ {room.Length:0.##} × {room.Width:0.##} м   •   периметр {room.Perimeter:0.##} м",
                14, Ink, true));
            _averageHeight = Text("", 14, Ink, true);
            row.Children.Add(_averageHeight);
            Inputs.Children.Add(Text("Снимок модели. Проверьте границы и соседей. Улица берёт температуру сверху, тёплое помещение — внутреннюю. Для холодных зон выберите «Своя t».", 13, Muted));
            if (!string.IsNullOrWhiteSpace(room.Notes)) Inputs.Children.Add(Text(room.Notes, 12, Warn));
            var header = FaceGrid();
            int i = 0;
            foreach (string label in new[] { "Ограждение / проём", "Площадь, м²", "U, Вт/(м²·К)", "За границей", "Своя t, °C", "Потери, Вт", "Источник / сосед" })
                Cell(header, Text(label, 12, Muted, true), i++);
            foreach (var face in room.Faces)
            {
                PieceRow(face, face);
                foreach (var opening in face.Openings) PieceRow(opening, face);
            }
            Inputs.Children.Add(Text("Стены указаны вместе с проёмами. Каждый проём вычитается один раз. При U = 0 берётся значение соответствующей вкладки, для двери — 2 Вт/(м²·К). Наведите на источник для подробностей.", 12, Muted));
        }

        private Grid FaceGrid()
        {
            var grid = new Grid();
            foreach (int width in new[] { -6, 94, 92, 122, 80, 83, -5 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width > 0 ? new GridLength(width) :
                    new GridLength(-width, GridUnitType.Star) });
            Inputs.Children.Add(grid);
            return grid;
        }

        private void PieceRow(RoomPiece piece, RoomFace host)
        {
            var grid = FaceGrid();
            bool opening = piece != host;
            if (!opening) grid.Background = new SolidColorBrush(Color.FromRgb(240, 246, 248));
            var name = Text((opening ? "   ↳ " : "") + piece.Label, 12, Ink, !opening);
            name.ToolTip = name.Text;
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            Cell(grid, name, 0);
            var area = Number("Площадь", piece.Area, v => piece.Area = v, 0, 1e6);
            var u = Number("U", piece.U, v => piece.U = v, 0, 100);
            Cell(grid, area, 1);
            Cell(grid, u, 2);
            if (!opening)
            {
                var side = new ComboBox { ItemsSource = new[] { "Тёплое", "Улица", "Своя t" }, SelectedIndex = (int)host.Exposure };
                var t = Number("Температура за ограждением", host.Temperature, v => host.Temperature = v, -80, 65);
                t.IsEnabled = host.Exposure == AdjacentSpace.Custom;
                side.SelectionChanged += (s, e) =>
                {
                    if (_errors.ContainsKey(t)) { if (side.SelectedIndex != (int)host.Exposure) side.SelectedIndex = (int)host.Exposure; return; }
                    host.Exposure = (AdjacentSpace)side.SelectedIndex;
                    t.IsEnabled = host.Exposure == AdjacentSpace.Custom;
                    Refresh();
                };
                Cell(grid, side, 3);
                Cell(grid, t, 4);
            }
            var watts = Text("", 13, Teal, true);
            _lossLabels[piece] = watts;
            Cell(grid, watts, 5);
            var info = Text(piece.Source, 11, Muted);
            info.ToolTip = piece.Source;
            info.TextWrapping = TextWrapping.NoWrap;
            info.TextTrimming = TextTrimming.CharacterEllipsis;
            Cell(grid, info, 6);
            TextChangedEventHandler mark = (s, e) =>
            {
                if (!(piece.Source ?? "").StartsWith("Изм. ")) piece.Source = "Изм. " + piece.Source;
                info.Text = piece.Source;
                info.ToolTip = piece.Source;
            };
            area.TextChanged += mark;
            u.TextChanged += mark;
        }

        private void ShowParts(Balance b)
        {
            if (_p.UseImportedRoom) _averageHeight.Text = $"   •   h ср. {b.Volume / b.Area:0.##} м";
            foreach (var part in b.Parts)
            {
                var label = _lossLabels[part.Piece];
                label.Text = $"{part.Watts:0.#}";
                label.ToolTip = $"{part.NetArea:0.###} м² × {part.U:0.###} Вт/(м²·К) × ({_p.Inside} − {part.Temperature}) К";
            }
        }

        private void AppendRoom(StringBuilder report, Balance b)
        {
            if (_p.UseImportedRoom)
            {
                var room = _p.ImportedRoom;
                report.AppendLine($"{room.Name} · габариты ≈ {room.Length:0.##} × {room.Width:0.##} м, периметр {room.Perimeter:0.##} м.");
                report.AppendLine(room.Notes);
                report.AppendLine("Элемент\tНетто, м²\tU, Вт/(м²·К)\tЗа границей, °C\tПотери, Вт\tИсточник");
                foreach (var part in b.Parts)
                    report.AppendLine($"{part.Piece.Label}\t{part.NetArea:0.###}\t{part.U:0.###}\t{part.Temperature:0.##}\t{part.Watts:0.#}\t{part.Piece.Source}");
            }
            else report.AppendLine($"Комната {_p.Length} × {_p.Width} × {_p.Height} м.");
            report.AppendLine($"{b.Area:0.##} м², {b.Volume:0.##} м³, средняя высота {b.Volume/b.Area:0.##} м. Воздухообмен {_p.AirChanges} 1/ч, рекуперация {_p.Recovery} %, запас {_p.Reserve} %.");
            report.AppendLine($"Потери в Вт · стены {b.Wall:0}, окна {b.Windows:0}, двери {b.Doors:0}, перекрытия {b.Slab:0}, воздух {b.Air:0}, мостики {b.Bridges:0}.");
        }
    }
}
