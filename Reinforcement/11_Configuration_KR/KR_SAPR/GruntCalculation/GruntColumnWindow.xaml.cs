using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Reinforcement
{

    /// <summary>
    /// Логика взаимодействия для GruntColumnWindow.xaml
    /// </summary>
    public partial class GruntColumnWindow : Window
    {

        //связка
        public GruntCalculationWindow MainWindow = null;

        public GruntColumnWindow(GruntCalculationWindow mainWindow)
        {
            MainWindow = mainWindow;
            InitializeComponent();
            LoadCurrentSettings();
        }
        private void LoadCurrentSettings()
        {
            if (!pastWindow)
            {
                pastWindow = true; return;
            }
            txtSizeA.Text = a.ToString();
            txtSizeB.Text = b.ToString();
            txtFloorHeight.Text = H.ToString();

            txtLoadWidth.Text = bg.ToString();
            txtLoadLength.Text = ag.ToString();
            txtCapThickness.Text = tk.ToString();
            txtCapWidth.Text = bk.ToString(); ;
            txtCapLength.Text = ak.ToString(); ;
            txtTp1.Text = tp1.ToString(); ;
            txtTp2.Text = tp2.ToString(); ;
            txtTr.Text = tr.ToString(); ;

            txtAr.Text = ar.ToString(); ;
            txtBr.Text = br.ToString(); ;
            txtLoad.Text = loadm2.ToString(); ;
            txtLoad1.Text = load.ToString(); ;

            txtDensConcrete.Text = densBeton.ToString(); ;


        }
        private static double a;
        private static double b;
        private static double H;

        private static double bg;
        private static double ag;
        private static double tk;
        private static double bk;
        private static double ak;
        private static double tp1;
        private static double tp2;
        private static double tr;

        private static double ar;
        private static double br;
        private static double loadm2;
        private static double load;

        private static double densBeton;



        private static bool pastWindow=false;
        
        private void BtnCalculate_Click(object sender, RoutedEventArgs e)
        {
            
            double.TryParse(txtSizeA.Text.Replace(".", ","), out  a);
            double.TryParse(txtSizeB.Text.Replace(".", ","), out  b);
            double.TryParse(txtFloorHeight.Text.Replace(".", ","), out  H);



            double.TryParse(txtLoadWidth.Text.Replace(".", ","), out  bg);
            double.TryParse(txtLoadLength.Text.Replace(".", ","), out  ag);
            double.TryParse(txtCapThickness.Text.Replace(".", ","), out  tk);
            double.TryParse(txtCapWidth.Text.Replace(".", ","), out  bk);
            double.TryParse(txtCapLength.Text.Replace(".", ","), out  ak);
            double.TryParse(txtTp1.Text.Replace(".", ","), out  tp1);
            double.TryParse(txtTp2.Text.Replace(".", ","), out  tp2);
            double.TryParse(txtTr.Text.Replace(".", ","), out  tr);

            double.TryParse(txtAr.Text.Replace(".", ","), out  ar);
            double.TryParse(txtBr.Text.Replace(".", ","), out  br);
            double.TryParse(txtLoad.Text.Replace(".", ","), out  loadm2);
            double.TryParse(txtLoad1.Text.Replace(".", ","), out  load);

            double.TryParse(txtDensConcrete.Text.Replace(".", ","), out densBeton);
            
            double volume = ar * br * tr + bg * ag * (tp1 + tp2) + ak * bk * tk + (H - tp2 - tk) * a * b;
            double massbet = densBeton * volume;
            double loadRezalt = massbet + load + loadm2 * bg * ag;


            MainWindow.UpdateColumn(loadRezalt, ar, br);

            txtResult.Text=Math.Round(loadRezalt,3).ToString();
        }
    }
}
