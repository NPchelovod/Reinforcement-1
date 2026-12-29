using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_13_0_AR_utilit
    {
        // 7. panelOV временная ничто так не временно как вечность
        public static void AR_utilit(RibbonPanel panel, string tabName)
        {
            App_Helper_Button.CreateButton("EC_BIM_OpeningMarks", "Марки\nпроёмов", "Reinforcement.CreateOpeningMarksCommand", Properties.Resources.ArOpeningMarks,
                "Создаёт марки выбранных проёмов и показывает причины пропусков",
                "На копии модели выберите окна, двери или семейства проёмов. Требуются Марка, Ширина, Высота и загруженное семейство марки.", panel);
            App_Helper_Button.CreateButton("Расчет кладки Витя", "Армирование\nкладки (базовое)", "Reinforcement.CalculateReinforcementArchitectureWallsCommand", Properties.Resources.ArMasonryBasic,
                 "Открывает базовый расчёт армирования кладки.\nСтарая версия От Вити",
                 "Заполните исходные данные в форме расчёта.",
                panel);

            //App_Helper_Button.CreateButton("Расчет кладки2", "Армирование\n кладки ", "Reinforcement.ArmWalls", Properties.Resources.rashet_walls2,
            //     "Позволяет создать отчет армирования кладки",
            //     "Для работы плагина нужно заполнить форму",
            //    panel);
            App_Helper_Button.CreateButton("Расчет кладки Никита", "Армирование\nкладки в Excel", "Reinforcement.AR_Arm_Wall_LoadWPF", Properties.Resources.ArMasonryExcel,
                "Открывает расчёт армирования кладки с выгрузкой в Excel и интерактивную 3D-ведомость HTML.",
                "Заполните исходные данные в окне расчёта.",
               panel);

            var heatIcon = HeatCommand.Icon();
            panel.AddItem(App_Helper_Button.CreateButtonDataWithIcons("EC_BIM_Heat", "Тепло",
                typeof(HeatCommand).FullName, heatIcon, heatIcon,
                "Теплопередача, точка росы, звукоизоляция, отопление, конвекция и зимовка пчёл.",
                "Задайте слои вручную или выберите стены и перекрытия в Revit. Модель не изменяется."));

            App_Helper_Button.CreateButton("Расчет ЭнергоЭф", "Расчёт\nЭЭФ", "Reinforcement.CalcInsulationCommand", Properties.Resources.ArEnergyEfficiency,
                "Формирует отчёт по энергоэффективности ограждающих конструкций.",
                "Откройте вид с нужными стенами. Энергоэффективность. Отчёт по охлаждаемой длине стен и теплоизоляции можно выгрузить в Excel и 3D-ведомость HTML.",
               panel);

        }
    }
}
