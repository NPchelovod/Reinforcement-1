using System.Windows;
using System.Windows.Input;

namespace Reinforcement
{
    public partial class MaterialVolumeWindow : Window
    {
        private readonly RevitModelessWindow _session;

        internal MaterialVolumeWindow(RevitModelessWindow session)
        {
            _session = session;
            InitializeComponent();
            AmountName.Text = MaterialVolumeCalculator.DefaultAmount;
            GroupingName.Text = MaterialVolumeCalculator.DefaultGrouping;
        }

        internal void Calculate()
        {
            string amount = ParameterCache.SafeTrim(AmountName.Text);
            if (amount.Length == 0)
            {
                StatusText.Text = "Введите имя суммируемого параметра.";
                AmountName.Focus();
                return;
            }

            string grouping = ParameterCache.SafeTrim(GroupingName.Text);
            _session.Run(uiDoc => MaterialVolumeCalculator.Calculate(uiDoc, amount, grouping),
                result => ShowResult(result, amount),
                busy =>
                {
                    CalculateButton.IsEnabled = !busy;
                    AmountName.IsEnabled = !busy;
                    GroupingName.IsEnabled = !busy;
                    if (busy) StatusText.Text = "Читаю параметры элементов…";
                },
                error =>
                {
                    Totals.Content = ByMaterial.Content = ByAdsk.Content = ByCustom.Content = null;
                    StatusText.Text = error;
                });
        }

        private void ShowResult(MaterialVolumeResult result, string amount)
        {
            Totals.Content = result.Totals;
            ByMaterial.Content = result.ByMaterial;
            ByAdsk.Content = result.ByAdsk;
            ByCustom.Content = result.ByCustom;
            StatusText.Text = result.Included > 0
                ? $"{result.Scope}. «{amount}» — учтено {result.Included:N0}, без подходящего значения {result.Skipped:N0}."
                : $"{result.Scope}. Нет числовых значений «{amount}». Проверено {result.Skipped:N0} элементов.";
        }

        private void Calculate_Click(object sender, RoutedEventArgs e) => Calculate();

        private void Parameter_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Calculate();
        }
    }
}
