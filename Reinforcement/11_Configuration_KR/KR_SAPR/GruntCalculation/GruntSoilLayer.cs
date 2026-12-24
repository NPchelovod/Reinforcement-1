using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Reinforcement
{

    public class DataLayer
    {
        public double ZRelative { get; set; }
        public double ZAbs { get; set; }
        public string NumLayer { get; set; }
        public double KZB { get; set; }
        public double A { get; set; }
        public double Density { get; set; }
        public double Mpa { get; set; }
        public double YiHi { get; set; }
        public double SYiHi { get; set; }

        public double Pz { get; set; }
        public double P0 { get; set; }

        public double P0minesPz { get; set; }
        //public double PzP { get; set; }
        public double AddOsadka { get; set; }
        public double Osadka { get; set; }
       

        public double SzY0 { get; set; }
        public double SzY { get; set; }

        public double AddOsadka2 { get; set; }
        public double Osadka2 { get; set; }
        public bool Water { get; set; }

        public DataLayer(double zRelative, double zAbs, string numLayer, double kZB,
                         double a,bool water, double density, double mpa, double yiHi,
                         double sYiHi,
                         double sZP0,
                         double SzP,
                         double pminesPz,
                         double szY0,
                         double szY,
                         double addOsadka, double osadka, double addOsadka2, double osadka2)
        {
            ZRelative = Math.Round(zRelative, 2);
            ZAbs = Math.Round(zAbs, 2);
            NumLayer = numLayer;
            Water = water;


            KZB = Math.Round(kZB, 4);
            A = Math.Round(a, 4);

            Density = Math.Round(density, 3);

            Mpa = Math.Round(mpa, 3);
            YiHi = Math.Round(yiHi, 3);
            SYiHi = Math.Round(sYiHi, 3);
            
            P0 = Math.Round(sZP0, 3);
            Pz = Math.Round(SzP, 3);

            P0minesPz = Math.Round(pminesPz, 3);
            //PzP = Math.Round(pzP, 2);

            SzY0 = szY0;
            SzY = szY;
            //в милиметры!!!!
            AddOsadka = Math.Round(addOsadka*1000,3);
            Osadka = Math.Round(osadka*1000,3);

            //по другой формуле
            AddOsadka2 = Math.Round(addOsadka2*1000,3);
            Osadka2 = Math.Round(osadka2*1000,3);
        }
    }



    public class SoilLayer : INotifyPropertyChanged
    {
        private int _layerNumber;
        private double _density;
        private double _elasticity;
        private double _depth=0;
        private bool _water;
        public int LayerNumber
        {
            get => _layerNumber;
            set
            {
                if (_layerNumber != value)
                {
                    _layerNumber = value;
                    OnPropertyChanged(nameof(LayerNumber));
                }
            }
        }

        public double Density
        {
            get => _density;
            set
            {
                if (Math.Abs(_density - value) > 0.001)
                {
                    _density = value;
                    OnPropertyChanged(nameof(Density));
                }
            }
        }

        public double Elasticity
        {
            get => _elasticity;
            set
            {
                if (Math.Abs(_elasticity - value) > 0.001)
                {
                    _elasticity = value;
                    OnPropertyChanged(nameof(Elasticity));
                }
            }
        }
        public double OtmTop
        {
            get => _depth;
            set
            {
                if (Math.Abs(_depth - value) > 0.001)
                {
                    _depth = value;
                    OnPropertyChanged(nameof(OtmTop));
                }
            }
        }
        public bool Water
        {
            get => _water;
            set
            {
                if (_water!= value)
                {
                    _water = value;
                    OnPropertyChanged(nameof(Water));
                }
            }
        }

        public SoilLayer(int layerNumber, double density, double elasticity, double depth, bool water = false)
        {
            LayerNumber = layerNumber;
            Density = density;
            Elasticity = elasticity;
            OtmTop = depth;

        }

        //public SoilLayer()
        //{

        //}
        public event PropertyChangedEventHandler PropertyChanged;

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
