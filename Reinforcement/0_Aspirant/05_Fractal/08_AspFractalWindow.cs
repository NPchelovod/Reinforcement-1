using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Reinforcement.Aspirant
{
    /// <summary>Немодальное окно хода фрактального расчёта.</summary>
    public sealed class AspFractalWindow : Window
    {
        private readonly TextBlock _status;
        private readonly TextBlock _detail;
        private readonly ProgressBar _bar;
        private readonly Action _onStop;
        private bool _allowClose;
        private bool _finished;

        public bool StopRequested { get; private set; }

        public AspFractalWindow(Action onStop)
        {
            _onStop = onStop;
            Title = "Фрактальная схема — расчёт";
            Width = 580;
            Height = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.CanResize;
            Background = Brushes.White;

            var panel = new DockPanel { Margin = new Thickness(16) };
            var title = new TextBlock
            {
                Text = "Фрактальная пространственная схема",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold
            };
            _status = new TextBlock
            {
                Margin = new Thickness(0, 12, 0, 4),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Text = "Подготовка…"
            };
            _detail = new TextBlock
            {
                FontSize = 11,
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap
            };
            _bar = new ProgressBar
            {
                Height = 14,
                Margin = new Thickness(0, 12, 0, 12),
                Minimum = 0,
                Maximum = 1,
                Value = 0
            };
            var stop = new Button
            {
                Content = "Остановить",
                Width = 120,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            stop.Click += delegate { RequestStop(); };

            DockPanel.SetDock(title, Dock.Top);
            DockPanel.SetDock(_status, Dock.Top);
            DockPanel.SetDock(_bar, Dock.Bottom);
            DockPanel.SetDock(stop, Dock.Bottom);
            panel.Children.Add(title);
            panel.Children.Add(_status);


            panel.Children.Add(stop);
            panel.Children.Add(_bar);
            panel.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _detail
            });
            Content = panel;

            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (_allowClose || _finished) return;
                if (StopRequested)
                {
                    _allowClose = true;
                    return;
                }
                e.Cancel = true;
                RequestStop();
            };
        }

        private void RequestStop()
        {
            if (StopRequested) return;
            StopRequested = true;
            if (_onStop != null)
            {
                try { _onStop(); }
                catch (Exception ex) { AppErrors.LogError(ex); }
            }
        }

        public void SetStatus(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(SetStatus), DispatcherPriority.Background, text);
                return;
            }
            _status.Text = text;
        }

        public void SetDetail(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(SetDetail), DispatcherPriority.Background, text);
                return;
            }
            _detail.Text = text;
        }

        public void SetProgress(double value)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<double>(SetProgress), DispatcherPriority.Background, value);
                return;
            }
            if (value < 0) value = 0;
            if (value > 1) value = 1;
            _bar.Value = value;
        }

        public void SetFinished()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(SetFinished));
                return;
            }
            _finished = true;
        }

        public void CloseSafe()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(CloseSafe));
                return;
            }
            _allowClose = true;
            Close();
        }
    }
}

