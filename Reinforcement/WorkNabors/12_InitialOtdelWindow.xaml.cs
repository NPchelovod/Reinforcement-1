using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace Reinforcement
{
    /// <summary>
    /// Окно «Начальная конфигурация»: спрашивает у человека его рабочий набор (отдел),
    /// когда отдел не удалось определить — в файле <see cref="EUserOtdel.None"/>,
    /// или стоит <see cref="EUserOtdel.Engineer"/> («инженер, но неизвестно какой»).
    ///
    /// Показывается только там, где Revit разрешает UI: из обработчика Idling,
    /// а не из апдейтера. Список отделов — тот же <see cref="UserOtdelInfo.All"/>,
    /// что и в окне настроек, поэтому формулировки не расходятся.
    ///
    /// Сам выбор в файл не пишет: это делает вызывающая сторона (<see cref="WorkNabor_Control"/>),
    /// чтобы порядок «выбрали → пересчитали → может быть предупредили» был в одном месте.
    /// </summary>
    public partial class InitialOtdelWindow : Window
    {
        /// <summary>Отдел, который выбрал человек. Осмысленно только если ShowDialog() == true.</summary>
        public EUserOtdel SelectedOtdel { get; private set; } = EUserOtdel.None;

        public InitialOtdelWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        /// <summary>
        /// Показывает окно модально и возвращает выбор.
        /// false — человек отказался (или закрыл крестиком); отдел тогда неизвестен.
        /// </summary>
        public static bool TryAsk(out EUserOtdel otdel)
        {
            otdel = EUserOtdel.None;

            try
            {
                var window = new InitialOtdelWindow();

                // владелец — главное окно Revit: окно не теряется за Revit
                try
                {
                    if (RevitAPI.IsInitialized)
                    {
                        var helper = new WindowInteropHelper(window);
                        helper.Owner = RevitAPI.UiApplication.MainWindowHandle;
                    }
                }
                catch { /* не смогли взять владельца — покажем просто по центру */ }

                if (window.ShowDialog() != true) return false;

                if (!UserOtdelInfo.IsSelectable(window.SelectedOtdel)) return false;

                otdel = window.SelectedOtdel;
                return true;
            }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                return false;
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            cmbOtdel.ItemsSource = UserOtdelInfo.All;

            // если отдел уже был известен частично (Engineer) — подскажем, что нужно уточнить
            SelectCurrent();

            UpdateHint();
            cmbOtdel.Focus();
        }

        private void SelectCurrent()
        {
            var current = App.EUserOtdel;
            if (!UserOtdelInfo.IsSelectable(current))
                current = PluginSettings.UserOtdel;
            if (!UserOtdelInfo.IsSelectable(current))
                return;

            foreach (var option in UserOtdelInfo.All)
            {
                if (option.Value != current) continue;

                cmbOtdel.SelectedItem = option;
                return;
            }
        }

        private void Otdel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateHint();
        }

        private void UpdateHint()
        {
            if (txtHint == null) return;

            var option = cmbOtdel == null
                ? null
                : cmbOtdel.SelectedItem as UserOtdelInfo.Option;

            if (option != null)
            {
                txtHint.Text = option.Hint;
                return;
            }

            // ничего не выбрано: объясняем, почему окно вообще появилось
            var current = App.EUserOtdel;
            txtHint.Text = current == EUserOtdel.Engineer
                ? "По логину видно, что вы инженер, но не ясно, какой именно. Выберите отдел из списка."
                : "Выберите отдел из списка — без него плагин не может проверить рабочий набор.";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var option = cmbOtdel == null
                ? null
                : cmbOtdel.SelectedItem as UserOtdelInfo.Option;

            if (option == null)
            {
                MessageBox.Show(this,
                    "Выберите свой отдел из списка.",
                    "Начальная конфигурация",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                cmbOtdel.Focus();
                return;
            }

            SelectedOtdel = option.Value;
            DialogResult = true;   // закроет окно, ShowDialog() вернёт true
        }
    }
}
