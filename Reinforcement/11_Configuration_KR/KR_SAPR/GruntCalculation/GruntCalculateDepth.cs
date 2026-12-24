using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Reinforcement
{



    public class InitialDataFundament
    {
        public double MassHouse;
        public double A = 0;
        public double B = 0;
        public double nAB;
        public double Area;
        public double DensityGrunt;//плотность грунта от низа кготлована до низа свай
        public double DensityGruntAllFund;//плотность от первого слоя грунта до низа свай
        public double DensityGruntOut=0;//плотность выкапаного грунта

        public double NumPile;
        public double DepthPile;

        private double densityPile = 2.6;

        public double MinDepthCompressive = 0;

        public double AnswerDepthConpress = 0;
        public double AnswerOsadka = 0;

        public double EMPa;

        public double OtmDownCotlovan = 0;// отметка дна котлована

        public double OtmDown = 0;//абсолютная отметка низа условного фундамента!!!

        public double DistDownFromTop = 0;//от верха до низа свай

        public List<SoilLayer> SoilLayers = new List<SoilLayer>();

        public List<DataLayer> DataLayers = new List<DataLayer>();

        public double KOstanove = 0.5;


        //public InitialDataFundament(double[] dataVariator) : this(dataVariator[0], dataVariator[1], dataVariator[2], dataVariator[3], dataVariator[4], dataVariator[5])
        //{
        //    //для вариантора
        //}
        //public InitialDataFundament() : this(CalculateDepth.massHouse, CalculateDepth.lenthA, CalculateDepth.lenthB, CalculateDepth.densityGrunt, CalculateDepth.numPile, CalculateDepth.depthPile, CalculateDepth.aPile, CalculateDepth.eMPa)
        //{
        //    //для wpf
        //}


        public bool existSoil = false;

        public InitialDataFundament(double kOstanove, double massHouse, double lenthA, double lenthB, double densityGrunt, double numPile, double depthPile, double aPile = 0.3, double eMPa = 34, double otmEarth=0, double otmDownCotlovan=0, List<SoilLayer> soilLayers=null)
        {

            KOstanove = kOstanove;
            MassHouse =massHouse;
            A =Math.Max(lenthA, lenthB);
            B=Math.Min(lenthB, lenthA);
            nAB = A / B;
            Area = A * B;
            
            NumPile = numPile;
            DepthPile = depthPile;
            EMPa = eMPa;
            DensityGrunt = densityGrunt;
            OtmDownCotlovan = otmDownCotlovan;
            
            if (soilLayers != null && soilLayers.Count>0)
            {
                existSoil= true;
                soilLayers = soilLayers.OrderByDescending(x=>x.OtmTop).ToList();
                SoilLayers = soilLayers;

                double absOtmOneLayer = soilLayers[0].OtmTop;
                double distUnderOneLayer = OtmDownCotlovan - absOtmOneLayer;
                DistDownFromTop = depthPile + (distUnderOneLayer<0 ? -distUnderOneLayer : 0);
                OtmDown = OtmDownCotlovan - depthPile;

                //плотность грунта от котолована для свай ее берем среднюю на всякий случай
                var averageGrunt = GetAverGrunt(OtmDownCotlovan, OtmDown, soilLayers);
                DensityGrunt = averageGrunt.density;
                EMPa = averageGrunt.mpa;

                DensityGruntAllFund = GetAverGrunt(absOtmOneLayer, OtmDown, soilLayers).density;
                DensityGruntOut = GetAverGrunt(absOtmOneLayer, OtmDownCotlovan, soilLayers).density;
                //надо пересчитать плотность грунта
                densityGrunt = GetAverGrunt(OtmDownCotlovan, OtmDown, soilLayers).density;

                if (absOtmOneLayer - OtmDownCotlovan > 0)
                {
                    SzY0 = DensityGruntOut * (absOtmOneLayer - OtmDownCotlovan);
                }
            }
            else
            {
                DistDownFromTop = depthPile + (OtmDownCotlovan < 0 ? -OtmDownCotlovan : 0);
                OtmDown = OtmDownCotlovan - depthPile;//-DistDownFromTop;

                DensityGrunt = densityGrunt;
                DensityGruntAllFund = densityGrunt;
                DensityGruntOut = densityGrunt;
                if (OtmDownCotlovan < 0)
                {
                    SzY0 = -DensityGruntOut * OtmDownCotlovan;
                }
            }

            //плотность грунта между фунджаментом и концом свай
            SzQ0 = DensityGruntAllFund * DistDownFromTop;
            



            double volumePile = numPile * depthPile * aPile * aPile;
            double massPile = volumePile * densityPile;

            if (Area <= 0) { return; }


            //и надо отнять массу вынутого грунта котлована!!!
            SzP0 = (massPile + massHouse) / Area;

            SzP0 -= SzY0;

            //получается в расчете аналог следующего
            // SzP0=там прибавляют к массе свай и дома массу грунта в сваях
            //но затем отнимают от SzP0 давление грунта на конце свай= грунт в сваях+вырытый котлован
            //по сути SzP0 = масса дома и свай - масса грунта вынутого/площадь понятно же
            //

            if (B < 10)
            {
                MinDepthCompressive = B / 2;
            }
            else if (B < 60)
            {
                MinDepthCompressive = 4 + 0.1 * B;
            }
            else
            {
                MinDepthCompressive = 10;
            }

            //double volumeGrunt = depthPile * Area;//но это грунт не тот.. а надо верхний с нижним
            //double massPile = volumePile * densityPile;
            //double massGrunt = volumeGrunt * densityGrunt;

            

            //NOtpor = massPile + massGrunt + massHouse;


            ////среднее давление под сваями
            //PAverUnderPile = NOtpor / Area;
            //PNatural = densityGrunt * depthPile;

            ////добавочное давление
            //PAdd = PAverUnderPile - PNatural;
        }
        //public double NOtpor;
        //public double PAverUnderPile;
        public double SzQ0 = 0;
        public double SzP0 = 0;
        public double SzY0 = 0;//от собственного веса выбранного при отрывке  грунта
        //public double PNatural;
        //public double PAdd;
        //сред

        //в абсолютных отметкаъ

        public (double density, double mpa, string layer, bool water) GetAverGrunt(double z1, double z2, List<SoilLayer> soilLayers=null)
        {
            bool water = false;
            if(soilLayers==null)
            {
                soilLayers = SoilLayers;
            }
            //от z1 до z2 свойства грунта среднего по слоям
            if(soilLayers == null|| soilLayers.Count==0)
            {
                return (DensityGrunt, EMPa,"HД", water);
            }

            double top = Math.Max(z1, z2);
            double down = Math.Min(z2, z1);

            if(top> soilLayers[0].OtmTop)
            {
                top = soilLayers[0].OtmTop;
                down = Math.Min(top,down);
                
            }
            double distance = top - down;
            if (distance<0.0001)
            {
                return (DensityGrunt, EMPa, "HД", water);
            }


            
            double sumL = 0;
            double sumMPa = 0;
            double sumDensity = 0;

            bool exist = false;
            string firstLayer = "н";
            string secondLayer = "-н";
            for (int i = 0; i < soilLayers.Count; i++)
            {
                var layer1 = soilLayers[i];
               

                if (down >= layer1.OtmTop)
                {
                    break;
                }
                double borderTop = Math.Min(layer1.OtmTop, top);
                double borderDown = 0;
                if (i== soilLayers.Count-1)
                {
                    borderDown = down;
                }
                else
                {
                    borderDown = Math.Max(soilLayers[i + 1].OtmTop, down);
                }

                double addDist = borderTop- borderDown;
                if(addDist<0.0001)
                {
                    continue;

                }
                if (layer1.Water)
                {
                    water = true;
                }

                sumMPa += addDist * layer1.Elasticity;
                sumDensity += addDist * layer1.Density;

                distance -= addDist;
                sumL+= addDist;

                
                if (!exist)
                {
                    exist = true;
                    firstLayer = layer1.LayerNumber.ToString();
                }
                secondLayer = layer1.LayerNumber.ToString();
                
                
                if (distance <= 0)
                {
                    break;
                }
            }
            string answerLayer = "НД";

            if(exist)
            {
                answerLayer = firstLayer == secondLayer ? firstLayer : firstLayer + "-" + secondLayer;
            }
            else
            {
                return (DensityGrunt, EMPa, "HД", water);
            }

            //делим пропорционально свойствам
            double averDens = sumDensity / sumL;
            double averMpa = sumMPa / sumL;

            return (averDens, averMpa, answerLayer, water);
        }

    }

    public static class CalculateDepth
    {

        //начальные значения!!!
        public static double massHouse = 0;
        public static double lenthA = 0;
        public static double lenthB = 0;
        public static double densityGrunt = 1.92;
        public static double numPile = 0;
        public static double depthPile = 6.4;
        public static double aPile = 0.3;
        public static double eMPa = 35;






        public static double step = 0.1;
        public static void Depth(InitialDataFundament initialDataFundament)
        {
            double Z = 0;
            double SzP0 = initialDataFundament.SzP0;// Доп. давление на подошве
            double SzQ0 = initialDataFundament.SzQ0;// Напряжение от собств. веса грунта
            double SzQ = SzQ0;

            double SzY0 = initialDataFundament.SzY0;// Напряжение от вынутого грунта
            double osadka = 0;
            double osadka2 = 0;


            double z1 = initialDataFundament.OtmDown;// Отметка подошвы свай
            double z2 = z1 - step;// Следующий слой глубже
            if (initialDataFundament.B <= 0) { return; }

            int maxIter = (int)(400 * 0.2 / step);
            int iter = 0;
            bool conditionMet = false;

            double KOstanove = initialDataFundament.KOstanove;
            double pressureWater = 0;
            while (iter < maxIter)
            {
                iter++;


                Z += step;//увеличивается вниз

                (double density, double mpa, string numLayer, bool water) = initialDataFundament.GetAverGrunt(z1, z2);
                if (water)
                {
                    double newDensity = Math.Max(density - 1.0, 0.5); // Не менее 0.5 т/м³
                    if (density - newDensity > 0)
                    {
                        pressureWater += (density - newDensity) * step;
                    }
                    density = newDensity;
                }

                // Коэффициент ζ = 2Z/B
                double kZB = 2 * Z / initialDataFundament.B;


                // Вес слоя грунта
                double YiHi = density * step;

                if(!water && pressureWater>0) 
                {
                    YiHi += pressureWater;
                    pressureWater = 0;
                }

                SzQ += YiHi;// Σγi*hi - суммарное напряжение от собственного веса
                //double SYiHi = SzQ;// Вертикальное напряжение от собственного веса грунта

                // Дополнительное давление (от сооружения) на глубине Z
                double a = DepthZ.GetExtrapol(kZB, initialDataFundament.nAB);
                double SzP = SzP0 * a; //σzp = PzP
                                       // Напряжение от вынутого грунта на глубине Z (σzy)
                double SzY = SzY0 * a;

                double PminesPz = SzP0 - SzP;
                if (PminesPz < 0)
                {
                    PminesPz = 0;
                }


                //double mpa = initialDataFundament.EMPa;
                double addOsadka = 0;
                double addOsadka2 = 0;
                if (mpa > 0)
                {
                    addOsadka= 0.8 * 0.01 * SzP * step / mpa;// Формула метода послойного суммирования
                    osadka += addOsadka;

                    double onesum = (SzP - SzY) * step / mpa;
                    double twosum = (SzY) * step / (5 * mpa);
                    addOsadka2 = 0.8 * 0.01 * (onesum + twosum);
                    osadka2 += addOsadka2;

                }

                initialDataFundament.DataLayers.Add(new DataLayer(Z, z1, numLayer, kZB, a,water, density, mpa, YiHi, SzQ,
                    SzP0, SzP, PminesPz, SzY0, SzY, addOsadka, osadka, addOsadka2, osadka2));

                if (Z > initialDataFundament.MinDepthCompressive && SzP <= KOstanove * SzQ)
                {
                    initialDataFundament.AnswerDepthConpress = Z;
                    initialDataFundament.AnswerOsadka = osadka;
                    conditionMet = true;
                    break;
                }
                // Абсолютные отметки уменьшаются (уходим вниз)
                z1 -= step;//abs отметки уменьшаются вниз
                z2 -= step;
            }
            if (!conditionMet)
            {
                initialDataFundament.AnswerDepthConpress = initialDataFundament.MinDepthCompressive;
            }
        }







        //public static void Depth(InitialDataFundament initialDataFundament)
        //{
        //    double Z = 0;
        //    double SYiHi = initialDataFundament.PNatural;// Вертикальное напряжение от собственного веса грунта
        //    double osadka = 0;



        //    double z1 = initialDataFundament.OtmDown - initialDataFundament.DepthPile;// Отметка подошвы свай
        //    double z2 = z1 - step;// Следующий слой глубже
        //    if (initialDataFundament.B <= 0) { return; }

        //    int maxIter = (int)(400 * 0.2 / step);
        //    int iter = 0;
        //    bool conditionMet = false;
        //    while (iter < maxIter)
        //    {
        //        iter++;


        //        Z += step;//увеличивается вниз

        //        (double density, double mpa, string numLayer) = initialDataFundament.GetAverGrunt(z1, z2);


        //        // Коэффициент ζ = 2Z/B
        //        double kZB = 2 * Z / initialDataFundament.B;


        //        // Вес слоя грунта
        //        double YiHi = density * step;
        //        SYiHi += YiHi;

        //        // Дополнительное давление (от сооружения) на глубине Z
        //        double a = DepthZ.GetExtrapol(kZB, initialDataFundament.nAB);
        //        double PzP = PminesPz * a; //σzp = PzP


        //        double Pz = SYiHi;//σzg = SYiHi // минус - давление до строительства пороговое но его типо нет
        //        double P0 = initialDataFundament.PAverUnderPile; // давление под сваями
        //        double PminesPz = P0 - Pz;
        //        if (PminesPz < 0)
        //        {
        //            PminesPz = 0;
        //        }


        //        //double mpa = initialDataFundament.EMPa;
        //        double addOsadka = 0;
        //        if (mpa > 0)
        //        {
        //            addOsadka = 0.8 * 0.01 * PzP * step / mpa;
        //            osadka += addOsadka;
        //        }

        //        initialDataFundament.DataLayers.Add(new DataLayer(Z, z1, numLayer, kZB, a, density, mpa, YiHi, SYiHi, Pz, P0, PminesPz, PzP, addOsadka, osadka));

        //        if (Z > initialDataFundament.MinDepthCompressive && PzP <= 0.5 * SYiHi)
        //        {
        //            initialDataFundament.AnswerDepthConpress = Z;
        //            initialDataFundament.AnswerOsadka = osadka;
        //            conditionMet = true;
        //            break;
        //        }
        //        // Абсолютные отметки уменьшаются (уходим вниз)
        //        z1 -= step;//abs отметки уменьшаются вниз
        //        z2 -= step;
        //    }
        //    if (!conditionMet)
        //    {
        //        initialDataFundament.AnswerDepthConpress = initialDataFundament.MinDepthCompressive;
        //    }
        //}
        //public (double density, double mpa, string layer) GetAverGrunt(double z1, double z2, List<SoilLayer> soilLayers = null)
        //{
        //    if (soilLayers == null)
        //    {
        //        soilLayers = SoilLayers;
        //    }
        //    //от z1 до z2 свойства грунта среднего по слоям
        //    if (soilLayers == null || soilLayers.Count == 0)
        //    {
        //        return (DensityGrunt, EMPa, "HД");
        //    }
        //    SoilLayer soilLayer1 = null;//=SoilLayers[0];
        //    int index1 = 0;
        //    SoilLayer soilLayer2 = null;// = SoilLayers[0];
        //    int index2 = 0;
        //    for (int i = 0; i < soilLayers.Count; i++)
        //    {
        //        if (soilLayers[i].OtmTop >= z1)
        //        {
        //            soilLayer1 = soilLayers[i];
        //            index1 = i;
        //        }
        //        else
        //        {
        //            break;
        //        }
        //    }
        //    for (int i = index1; i < soilLayers.Count; i++)
        //    {
        //        if (soilLayers[i].OtmTop >= z2)
        //        {
        //            soilLayer2 = soilLayers[i];
        //            index2 = i;
        //        }
        //        else
        //        {
        //            break;
        //        }
        //    }

        //    if (soilLayer1 == null && soilLayer2 == null)
        //    {
        //        return (DensityGrunt, EMPa, "HД");
        //    }
        //    if (soilLayer1 == null)
        //    {
        //        return (soilLayer2.Density, soilLayer2.Elasticity, soilLayer2.LayerNumber.ToString());
        //    }
        //    if (soilLayer2 == null || soilLayer2 == soilLayer1)
        //    {
        //        return (soilLayer1.Density, soilLayer1.Elasticity, soilLayer1.LayerNumber.ToString());
        //    }

        //    //считаем сколько какого размера
        //    double l1 = Math.Abs(soilLayers[index1 + 1].OtmTop - z1);//от следующего слоя отнимаем
        //    double l2 = Math.Abs(soilLayer2.OtmTop - z2);

        //    double addTopDens = 0;
        //    double addDown = 0;
        //    double addTopMpa = 0;

        //    if (Math.Abs(index2 - index1) > 1)// более одного грунта пересекаем
        //    {
        //        for (int i = index1 + 1; i < index2; i++)
        //        {
        //            var soilLayer = soilLayers[i];
        //            double h = Math.Abs(soilLayer.OtmTop - soilLayers[i + 1].OtmTop);

        //            addTopDens += soilLayer.Density * h;
        //            addDown += h;
        //            addTopMpa += soilLayer.Elasticity * h;
        //        }
        //    }

        //    //делим пропорционально свойствам
        //    double averDens = (l1 * soilLayer1.Density + addTopDens + l2 * soilLayer2.Density) / (l1 + addDown + l2);
        //    double averMpa = (l1 * soilLayer1.Elasticity + addTopMpa + l2 * soilLayer2.Elasticity) / (l1 + addDown + l2);

        //    return (averDens, averMpa, soilLayer1.LayerNumber.ToString() + ", " + soilLayer2.LayerNumber.ToString());
        //}
    }
}
