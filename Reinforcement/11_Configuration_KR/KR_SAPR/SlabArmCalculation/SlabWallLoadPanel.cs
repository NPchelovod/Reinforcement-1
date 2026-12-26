using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Document = Autodesk.Revit.DB.Document;

namespace Reinforcement
{
    internal sealed class SlabWallLoadPanel : StackPanel
    {
        private readonly CheckBox _use = new CheckBox { Content = "Линейные нагрузки от перегородок и наружных стен",
            VerticalAlignment = VerticalAlignment.Center };
        private readonly ComboBox _source = new ComboBox { Width = 325, Height = 26, Margin = new Thickness(8,0,6,0) };
        private readonly TextBox _factor = new TextBox { Width = 54, Text = "1,2", Height = 25 };
        private readonly Button _refresh = new Button { Content = "Обновить связи", Height = 26, Padding = new Thickness(7,0,7,0),
            ToolTip = "Обновить список связей и заново прочитать типы и плотности. Ручные правки будут сброшены." };
        private readonly StackPanel _settings = new StackPanel();
        private readonly Expander _types = new Expander();
        private readonly StackPanel _list = new StackPanel();
        private readonly List<(SlabWallTypeInfo type, CheckBox enabled, TextBox density)> _rows =
            new List<(SlabWallTypeInfo, CheckBox, TextBox)>();
        private readonly Action _invalidate;
        private readonly RevitModelessWindow _session;
        private readonly Action<bool> _busy;
        private readonly Action<string> _error;
        private bool _updating;

        internal SlabWallLoadPanel(Document host, RevitModelessWindow session, Action invalidate,
            Action<bool> busy, Action<string> error)
        {
            _session = session;
            _invalidate = invalidate;
            _busy = busy;
            _error = error;
            Margin = new Thickness(0,6,0,4);
            Children.Add(_use);
            Children.Add(_settings);
            _settings.Visibility = Visibility.Collapsed;
            var bar = new WrapPanel { Margin = new Thickness(0,6,0,4) };
            bar.Children.Add(new TextBlock { Text = "Источник стен", VerticalAlignment = VerticalAlignment.Center });
            bar.Children.Add(_source);
            bar.Children.Add(_refresh);
            bar.Children.Add(new TextBlock { Text = "γf стен", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18,0,6,0) });
            bar.Children.Add(_factor);
            _settings.Children.Add(bar);
            _settings.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkSlateGray,
                Text = "Не включайте те же стены в q. Низ стены должен быть в пределах 150 мм от верха плиты. " +
                    "Вес по чистому объёму распределяется вдоль оси. Проверьте типы и плотность каждого материала." });
            _types.Content = new ScrollViewer { Content = _list, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _settings.Children.Add(_types);
            _source.ItemsSource = SlabWallSource.List(host);
            _source.SelectedIndex = 0;
            _use.Click += (s,e) =>
            {
                _invalidate();
                _settings.Visibility = _use.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (_use.IsChecked == true && _rows.Count == 0) ReadTypes(false);
            };
            _source.SelectionChanged += (s,e) => { if (!_updating) ReadTypes(false); };
            _refresh.Click += (s,e) => ReadTypes(true);
            _factor.TextChanged += (s,e) => _invalidate();
        }

        private void ReadTypes(bool refresh)
        {
            _invalidate();
            _rows.Clear();
            _list.Children.Clear();
            _types.Header = "Типы стен АР · нет данных";
            var current = _source.SelectedItem as SlabWallSource;
            _session.Run(ui =>
            {
                var sources = refresh ? SlabWallSource.List(ui.Document) : null;
                var selected = refresh ? sources.FirstOrDefault(x => x.LinkUid == current?.LinkUid) : current;
                var types = selected == null ? null : SlabWallLoads.Types(ui.Document, selected);
                return (sources, selected, types);
            }, data =>
            {
                if (refresh)
                {
                    _updating = true;
                    try
                    {
                        _source.ItemsSource = data.sources;
                        _source.SelectedItem = data.selected;
                    }
                    finally { _updating = false; }
                }
                if (data.types == null) { _error("Связь недоступна. Выберите источник стен АР."); return; }
                _source.ToolTip = data.selected.Name;
                foreach (var info in data.types) AddType(info);
                Header();
                _types.IsExpanded = !_rows.Any(r => r.enabled.IsChecked == true) ||
                    _rows.Any(r => r.enabled.IsChecked == true && r.type.Origin != "по слоям Revit");
            }, _busy, _error);
        }

        private void Header()
        {
            _types.Header = "Типы стен АР · выбрано " + _rows.Count(r => r.enabled.IsChecked == true) +
                " из " + _rows.Count + " · средняя плотность, кг/м³";
        }

        private void AddType(SlabWallTypeInfo info)
        {
            var row = new DockPanel { Margin = new Thickness(6,2,6,2) };
            var enabled = new CheckBox { Content = new TextBlock { Text = info.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = info.Name, IsChecked = info.Selected, VerticalAlignment = VerticalAlignment.Center };
            var source = new TextBlock { Text = info.Origin, Width = 156, Margin = new Thickness(8,0,0,0),
                Foreground = info.Origin == "по слоям Revit" ? Brushes.DimGray : Brushes.DarkGoldenrod,
                VerticalAlignment = VerticalAlignment.Center };
            var box = new TextBox { Text = info.Density > 0 ? info.Density.ToString("0.###", CultureInfo.CurrentCulture) : "",
                Width = 80, Height = 24, IsEnabled = info.Selected, VerticalContentAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(source, Dock.Right);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(source);
            row.Children.Add(box);
            row.Children.Add(enabled);
            _list.Children.Add(row);
            _rows.Add((info, enabled, box));
            enabled.Click += (s,e) => { box.IsEnabled = enabled.IsChecked == true; Header(); _invalidate(); };
            box.TextChanged += (s,e) =>
            {
                source.Text = string.IsNullOrWhiteSpace(box.Text) ? "введите плотность" : "вручную";
                _invalidate();
            };
        }

        private static bool Positive(TextBox box, out double value) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out value) && PlateSection.Finite(value) && value > 0;

        internal bool TryRead(out SlabWallLoads loads, out string error)
        {
            loads = null;
            error = null;
            if (_use.IsChecked != true) return true;
            var source = _source.SelectedItem as SlabWallSource;
            if (source == null || !_rows.Any(r => r.enabled.IsChecked == true))
            {
                error = "Выберите источник и хотя бы один тип стены АР. При необходимости обновите связи.";
                return false;
            }
            if (!Positive(_factor, out double factor))
            {
                error = "Коэффициент γf стен должен быть положительным.";
                return false;
            }
            loads = new SlabWallLoads { Source = source, Factor = factor };
            foreach (var row in _rows.Where(r => r.enabled.IsChecked == true))
            {
                double density = 0;
                // Пустые поля проверяются только для стен, пересекающих выбранную плиту.
                if (!string.IsNullOrWhiteSpace(row.density.Text) && !Positive(row.density, out density))
                {
                    error = "Проверьте плотность стены «" + row.type.Name + "».";
                    return false;
                }
                loads.Densities.Add(row.type.Uid, density);
            }
            return true;
        }
    }
}
