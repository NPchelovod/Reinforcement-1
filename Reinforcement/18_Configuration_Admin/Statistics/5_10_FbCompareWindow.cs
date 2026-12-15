using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Reinforcement
{
    /// <summary>
    /// Окно отчёта «сравнить со старым json»: что добавилось, что ушло,
    /// где изменился состав моделей. Текст только для чтения, но его можно
    /// скопировать целиком.
    /// </summary>
    public class FbCompareWindow : Window
    {
        private readonly TextBox _text;

        public FbCompareWindow(string report)
        {
            Title = "Сравнение с прошлым файлом FB";
            Width = 820;
            Height = 560;
            MinWidth = 560;
            MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12;

            var grid = new Grid { Margin = new Thickness(12) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _text = new TextBox
            {
                Text = report ?? "",
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Padding = new Thickness(6)
            };
            Grid.SetRow(_text, 0);
            grid.Children.Add(_text);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            Grid.SetRow(buttons, 1);

            var btnCopy = new Button
            {
                Content = "Копировать",
                Width = 120,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0)
            };
            btnCopy.Click += (s, e) => CopyReport();
            buttons.Children.Add(btnCopy);

            var btnClose = new Button
            {
                Content = "Закрыть",
                Width = 100,
                Height = 28,
                IsDefault = true,
                IsCancel = true
            };
            btnClose.Click += (s, e) => Close();
            buttons.Children.Add(btnClose);

            grid.Children.Add(buttons);
            Content = grid;
        }

        private void CopyReport()
        {
            try
            {
                if (string.IsNullOrEmpty(_text.Text))
                {
                    MessageBox.Show(this, "Отчёт пустой.", "Сравнение",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                Clipboard.SetText(_text.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Не удалось скопировать: " + ex.Message, "Сравнение",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
