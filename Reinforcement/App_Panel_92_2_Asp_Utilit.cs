using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AW = Autodesk.Windows;

using System.Linq;
using static Reinforcement.App;
namespace Reinforcement
{
    public class App_Panel_92_2_Asp_Utilit
    {
        // 7. panelOV временная ничто так не временно как вечность
        public static void Asp_utilit(RibbonPanel panel, string tabName)
        {
            Image OV1 = Properties.Resources.Properties;


            App_Helper_Button.CreateButton("EC_Балка", "СтатБалка", "Reinforcement.ShowAdaptiveBeamPoints", OV1,
                "нннн",
                "аааа",
               panel);

            App_Helper_Button.CreateButton("EC_СоздБалка", "Создать", "Reinforcement.Aspirant.GetInitialData", OV1,
               "нннн",
               "аааа",
              panel);

            // ---- фрактальная пространственная схема ----

            App_Helper_Button.CreateButton("EC_Фрактал", "Фрактал",
                "Reinforcement.Aspirant.AspFractalBuildCommand", OV1,
                "Перекрытие → пространственная фрактальная решётка",
                "Строит вложенную схему по контуру плиты и опорам: триангуляция, " +
                "дробление 1→4 по уровням с уменьшением жёсткости E/2^level, " +
                "подъём поверхности куполом и создание адаптивных балок.",
                panel);

            App_Helper_Button.CreateButton("EC_ФракталРасчёт", "Расчёт",
                "Reinforcement.Aspirant.AspFractalSolveCommand", OV1,
                "Расчёт фрактальной схемы матрицей жёсткости",
                "Решает схему с жёсткими узлами (12 степеней свободы) методом " +
                "сопряжённых градиентов и показывает деформирование по шагам нагружения.",
                panel);

            App_Helper_Button.CreateButton("EC_ФракталСтоп", "Стоп",
                "Reinforcement.Aspirant.AspFractalStopCommand", OV1,
                "Остановить расчёт",
                "Прерывает показ деформирования; балки остаются в текущем положении.",
                panel);

            App_Helper_Button.CreateButton("EC_ФракталСброс", "Сброс",
                "Reinforcement.Aspirant.AspFractalResetCommand", OV1,
                "Вернуть балки в исходное положение",
                "Возвращает адаптивные балки в геометрию, в которой они были созданы.",
                panel);

            App_Helper_Button.CreateButton("EC_ФракталНастройки", "Параметры",
                "Reinforcement.Aspirant.AspFractalSettingsCommand", OV1,
                "Параметры фрактальной схемы",
                "Глубина дробления, стрела подъёма, сечение, нагрузка, интервал обновления.",
                panel);
        }


    }
}
