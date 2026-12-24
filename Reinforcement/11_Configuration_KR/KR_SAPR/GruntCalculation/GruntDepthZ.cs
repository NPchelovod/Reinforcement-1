using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Reinforcement
{
    public static class DepthZ
    {
        static double[,] K_table = new double[,]
        {
            {1.00, 1.000, 1.000, 1.000, 1.000, 1.000, 1.000},
            {0.96, 0.972, 0.975, 0.976, 0.977, 0.977, 0.977},
            {0.80, 0.848, 0.866, 0.876, 0.879, 0.881, 0.881},
            {0.606, 0.682, 0.717, 0.739, 0.749, 0.754, 0.755},
            {0.449, 0.532, 0.578, 0.612, 0.629, 0.639, 0.642},
            {0.336, 0.414, 0.463, 0.505, 0.53, 0.545, 0.55},
            {0.257, 0.325, 0.374, 0.419, 0.449, 0.47, 0.477},
            {0.201, 0.26, 0.304, 0.349, 0.383, 0.41, 0.42},
            {0.16, 0.21, 0.251, 0.294, 0.329, 0.36, 0.374},
            {0.131, 0.173, 0.209, 0.25, 0.285, 0.319, 0.337},
            {0.108, 0.145, 0.176, 0.214, 0.248, 0.285, 0.306},
            {0.091, 0.123, 0.15, 0.185, 0.218, 0.255, 0.28},
            {0.077, 0.105, 0.13, 0.161, 0.192, 0.23, 0.258},
            {0.067, 0.091, 0.113, 0.141, 0.17, 0.208, 0.239},
            {0.058, 0.079, 0.099, 0.124, 0.152, 0.189, 0.223},
            {0.051, 0.07, 0.087, 0.11, 0.136, 0.173, 0.208},
            {0.045, 0.062, 0.077, 0.099, 0.122, 0.158, 0.196},
            {0.04, 0.055, 0.069, 0.088, 0.11, 0.145, 0.185},
            {0.036, 0.049, 0.062, 0.08, 0.1, 0.133, 0.175},
            {0.032, 0.044, 0.056, 0.072, 0.091, 0.123, 0.166},
            {0.029, 0.04, 0.051, 0.066, 0.084, 0.113, 0.158},
            {0.026, 0.037, 0.046, 0.06, 0.077, 0.105, 0.15},
            {0.024, 0.033, 0.042, 0.055, 0.071, 0.098, 0.143},
            {0.022, 0.031, 0.039, 0.051, 0.065, 0.091, 0.137},
            {0.02, 0.028, 0.036, 0.047, 0.06, 0.085, 0.132},
            {0.019, 0.026, 0.033, 0.043, 0.056, 0.079, 0.126},
            {0.017, 0.024, 0.031, 0.04, 0.052, 0.074, 0.122},
            {0.016, 0.022, 0.029, 0.037, 0.049, 0.069, 0.117},
            {0.015, 0.021, 0.027, 0.035, 0.045, 0.065, 0.113},
            {0.014, 0.02, 0.025, 0.033, 0.042, 0.061, 0.109},
            {0.013, 0.018, 0.023, 0.031, 0.04, 0.058, 0.106}
        };

        // Массивы координат
        static double[] zi_coords = { 0, 0.4, 0.8, 1.2, 1.6, 2.0, 2.4, 2.8, 3.2, 3.6, 4.0, 4.4, 4.8, 5.2, 5.6, 6.0, 6.4, 6.8, 7.2, 7.6, 8.0, 8.4, 8.8, 9.2, 9.6, 10.0, 10.4, 10.8, 11.2, 11.6, 12.0 };
        static double[] eta_coords = { 1.0, 1.4, 1.8, 2.4, 3.2, 5.0, 10.0 };

        //public static void com()
        //{
        //    //var a1 = GetExtrapol(1.6, 1.4);
        //    //var a2 = GetExtrapol(7.2, 3.2);
        //    var a3 = GetExtrapol(4, 1.519802);
        //    int c = 0;
        //}
        public static double GetExtrapol(double zk, double nb)
        {
            // Находим индексы
            int i = Array.BinarySearch(zi_coords, zk);
            int j = Array.BinarySearch(eta_coords, nb);

            // Если точное совпадение
            if (i >= 0 && j >= 0)
            {
                return K_table[i, j];
            }

            // Определяем окружающие индексы
            i = i < 0 ? ~i - 1 : i;
            j = j < 0 ? ~j - 1 : j;

            // Проверяем границы
            i = Math.Max(0, Math.Min(i, zi_coords.Length - 2));
            j = Math.Max(0, Math.Min(j, eta_coords.Length - 2));

            // Билинейная интерполяция
            double z1 = zi_coords[i];
            double z2 = zi_coords[i + 1];
            double n1 = eta_coords[j];
            double n2 = eta_coords[j + 1];

            double f11 = K_table[i, j];
            double f12 = K_table[i, j + 1];
            double f21 = K_table[i + 1, j];
            double f22 = K_table[i + 1, j + 1];

            // Интерполяция
            double r1 = ((n2 - nb) * f11 + (nb - n1) * f12) / (n2 - n1);
            double r2 = ((n2 - nb) * f21 + (nb - n1) * f22) / (n2 - n1);

            return ((z2 - zk) * r1 + (zk - z1) * r2) / (z2 - z1);
        }
        //public static double GetExtrapol(double zk,double nb)
        //{
        //    //надо найти 4 значения какие экстраполируем
        //    double z1 = 0;
        //    double z2 = 0;

        //    int indexZ1 = 0;
        //    int indexZ2 = 0;
        //    for (int i = 0; i < zi_coords.Length-1; i++)
        //    {
        //        indexZ1 = i;
        //        indexZ2= i+1;
        //        z1 = zi_coords[i];
        //        z2 = zi_coords[i+1];


        //        if (z1<= zk && z2> zk)
        //        {
        //            break;
        //        }
        //    }
        //    //также ищем ню самое ближнее
        //    double n1 = 0;
        //    double n2 = 0;

        //    int indexN1 = 0;
        //    int indexN2 = 0;
        //    for (int i = 0; i < eta_coords.Length - 1; i++)
        //    {
        //        indexN1 = i;
        //        indexN2 = i + 1;
        //        n1 = eta_coords[i];
        //        n2 = eta_coords[i + 1];


        //        if (n1 <= nb && n2 > nb)
        //        {
        //            break;
        //        }
        //    }
        //    double z1n1 = K_table[indexZ1, indexN1];
        //    double z1n2 = K_table[indexZ1, indexN2];

        //    double z2n1 = K_table[indexZ2, indexN1];
        //    double z2n2 = K_table[indexZ2, indexN2];

        //    //экстраполируем данные!!!
        //    double d1 = Interpol(n1, n2, z1n1, z1n2, nb);
        //    double d2 = Interpol(n1, n2, z2n1, z2n2, nb);
        //    double d3 = Interpol(z1, z2, d1,d2, zk);

        //    return d3;
        //}

        public static double Interpol(double x1, double x2, double y1, double y2, double x)
        {
            if (Math.Abs(x2 - x1) < 1e-10)  // защита от деления на 0
                return (y1 + y2) / 2.0;

            return y1 + (y2 - y1) * (x - x1) / (x2 - x1);
        }



        public static double GetK(double xi, double eta)
        {
            int i = FindIndex(zi_coords, xi);  // ближайший индекс ξ
            int j = FindIndex(eta_coords, eta); // ближайший индекс η
            return K_table[i, j];
        }

        static int FindIndex(double[] coords, double value)
        {
            int idx = 0;
            double minDiff = Math.Abs(coords[0] - value);
            for (int k = 1; k < coords.Length; k++)
            {
                double diff = Math.Abs(coords[k] - value);
                if (diff < minDiff) { minDiff = diff; idx = k; }
            }
            return idx;
        }

    }
}
