using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace Reinforcement
{
    // Полоса 1 м, тяжёлый бетон В15–В40, растянутая арматура А240–А500.
    // СП 63.13330.2018, 8.1.6 и 8.1.9. Без вклада сжатой арматуры.
    internal static class PlateSection
    {
        public static readonly string[] Keys = { "AsXBottom", "AsYBottom", "AsXTop", "AsYTop" };

        public static string LayerName(int layer, bool wall)
        {
            return (layer % 2 == 0 ? "X " : "Y ") +
                (wall ? (layer < 2 ? "лицо 1" : "лицо 2") : (layer < 2 ? "низ" : "верх"));
        }

        public static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        // Mx, My, Mxy в Н·мм/мм. Возвращаем Н·мм для полосы 1000 мм.
        public static double DesignMoment(double mx, double my, double mxy, int layer)
        {
            double normal = (layer % 2 == 0 ? mx : my) * (layer < 2 ? 1 : -1);
            return 1000 * Math.Max(0, normal + Math.Abs(mxy));
        }

        public static double Limit(double h0, double rb, double rs)
        {
            const double es = 200000;
            const double eb2 = 0.0035;
            double xi = 0.8 / (1 + rs / (es * eb2));
            return rb * 1000 * h0 * h0 * xi * (1 - xi / 2);
        }

        public static double Required(double moment, double h0, double rb, double rs, double minimum)
        {
            if (!Finite(moment) || moment < 0 || moment > Limit(h0, rb, rs))
                throw new ArgumentOutOfRangeException(nameof(moment));
            double alpha = moment / (rb * 1000 * h0 * h0);
            // z = h0 - x/2. Форма без вычитания близких чисел при малых моментах.
            double z = h0 * (1 + Math.Sqrt(1 - 2 * alpha)) / 2;
            return Math.Max(minimum, moment / (rs * z));
        }

        public static SlabPoint Center(SlabFeMesh mesh, int element)
        {
            int[] nodes = mesh.Elements[element].Nodes;
            var a = mesh.Nodes[nodes[0]];
            var b = mesh.Nodes[nodes[1]];
            var c = mesh.Nodes[nodes[2]];
            var d = mesh.Nodes[nodes[3]];
            return new SlabPoint((a.X+b.X+c.X+d.X)/4,(a.Y+b.Y+c.Y+d.Y)/4);
        }

        public static int Peak(double[] values)
        {
            int best = 0;
            for (int i = 1; i < values.Length; i++)
                if (values[i] > values[best]) best = i;
            return best;
        }

        public static void Export(SlabArmResult r, bool wall, string path)
        {
            using (var file = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                file.Write("КЭ;X мм;Y мм;w мм;Mx кН·м/м;My кН·м/м;Mxy кН·м/м;Макс Mрасч/Mlim %;h мм;h0 X мм;h0 Y мм;Бетон;Сталь;Диаметр мм;Шаг фона мм;Фон см²/м");
                for (int j = 0; j < 4; j++)
                {
                    string layer = LayerName(j, wall);
                    file.Write((r.IsSpatial && r.Wind!=null ? ";Mрасч без ветра " : ";Mрасч ") + layer + " кН·м/м;As " + layer + " см²/м;ΔAs " + layer + " см²/м");
                }
                if (r.Wind != null)
                {
                    foreach (var c in r.Wind.Cases)
                        file.Write(r.IsSpatial ? $";Mx {c.Name} кН·м/м;My {c.Name} кН·м/м;Mxy {c.Name} кН·м/м;F {c.Name} кН" : $";Nx {c.Name} кН/м;Ny {c.Name} кН/м;Nxy {c.Name} кН/м;F {c.Name} кН");
                    for (int j=0;j<4;j++)
                    {
                        string name=LayerName(j,false);
                        file.Write($";As изгиб {name} см²/м;Прирост от ветра {name} см²/м;Ветер {name}");
                    }
                }
                file.WriteLine();
                var culture = CultureInfo.GetCultureInfo("ru-RU");
                for (int i = 0; i < r.ElementCount; i++)
                {
                    SlabPoint p = Center(r.Mesh, i);
                    file.Write(string.Format(culture,
                        "{0};{1:F2};{2:F2};{3:F6};{4:F5};{5:F5};{6:F5};{7:F3};{8};{9};{10};{11};{12};{13};{14};{15:F5}",
                        i + 1, p.X, p.Y, r.ElementW[i], r.Mx[i] / 1000, r.My[i] / 1000, r.Mxy[i] / 1000,
                        r.LimitRatio[i], r.ThicknessMm, r.H0X, r.H0Y, r.ConcreteClass, r.RebarClass,
                        r.Diameter, r.BackgroundSpacing, r.BackgroundArea / 100));
                    for (int j = 0; j < 4; j++)
                    {
                        double area = r.Areas(j)[i];
                        file.Write(string.Format(culture, ";{0:F5};{1:F5};{2:F5}",
                            DesignMoment(r.Mx[i], r.My[i], r.Mxy[i], j) / 1e6,
                            area / 100, Math.Max(0, area - r.BackgroundArea) / 100));
                    }
                    if (r.Wind != null)
                    {
                        foreach (var c in r.Wind.Cases)
                            file.Write(string.Format(culture,";{0:F6};{1:F6};{2:F6};{3:F6}",r.IsSpatial?c.Moments[0][i]/1000:c.Nx[i],r.IsSpatial?c.Moments[1][i]/1000:c.Ny[i],r.IsSpatial?c.Moments[2][i]/1000:c.Nxy[i],c.Force));
                        for(int j=0;j<4;j++)
                            file.Write(string.Format(culture,";{0:F6};{1:F6};{2}",r.Wind.Before[j][i]/100,
                                r.Wind.Increment(r,i,j)/100,"ветер " + r.Wind.Label(i,j)));
                    }
                    file.WriteLine();
                }
            }
        }
    }
}
