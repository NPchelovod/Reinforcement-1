using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement
{
    public class App_Panel_19_0_KR_to_OV
    {
       
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        public static void AddPullDownButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new PulldownButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image OV1 = Properties.Resources.ES_OV_for_KR;
            Image OV2 = Properties.Resources.ES_OV_for_KR;
            Image OV3 = Properties.Resources.ES_OV_for_KR;
            Image OV4 = Properties.Resources.ES_OV_for_KR;

            

            KrMenuIcons.AddMenuButton(item, "OV_CubeDimensions", typeof(CubeDimensionCommand).FullName,
                "Привязать центры кубиков перекрытия к ближайшим осям на плане.",
                KrMenuGlyph.GridDimensions, "Размеры\nкубиков",
                "Берутся только кубики уровня плана. Выделите нужные или снимите выделение для обработки всех видимых кубиков этого уровня. На листе выберите видовой экран. " +
                "Соседние кубики одной системы объединяются в цепочки. Кубики с пустым типом объединяются между собой. Уже поставленные привязки учитываются отдельно по каждому направлению.");

            App_Helper_Button.AddMenuButton(item, "OV_ShaftFragments", typeof(OvShaftCommand).FullName,
                "Проверить вентшахты и создать планы с размерными привязками к ближайшим осям.",
                OV1, "Шахты ОВ\nЭксперимент",
                "Немодальное окно. Отметьте шахты, выберите оформление и основную надпись для новых листов.");

            App_Helper_Button.AddMenuButton(item, "11_ОВ шахт размеры", "Reinforcement.GetAllSizeOV", "Все типоразмеры шахты", OV1);

            App_Helper_Button.AddMenuButton(item, "12_ОВ типовые этажи", "Reinforcement.SovpadFloor", "Все уникальные этажи", OV1);

            App_Helper_Button.AddMenuButton(item, "14_ОВ настройка", "Reinforcement.OVParameters", "настройка параметров", OV1);

            App_Helper_Button.AddMenuButton(item, "1_ОВ шахт размеры", "Reinforcement.OV_Construct_Command_1before_List_Size_OV", "Все типоразмеры шахты", OV1);

            App_Helper_Button.AddMenuButton(item, "2_ОВ этажи уник", "Reinforcement.OV_Construct_Command_2before_Povtor_flour", "Поиск несовпадающих ОВ уровней", OV1);

            App_Helper_Button.AddMenuButton(item, "3_ОВ планы", "Reinforcement.OV_Construct_Command_3before_Create_plans", "Создание ОВ планов", OV1);

            App_Helper_Button.AddMenuButton(item, "4_ОВ листы", "Reinforcement.OV_Construct_Command", "Создание ОВ листов", OV1);
            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }
        /*
        public static void KR_to_OV(RibbonPanel panelOV, string tabName)
        {
            App_Helper_Button.CreateButton("Создание ОВ листов", "Создание\nОВ листов", "Reinforcement.OV_Construct_Command", Properties.Resources.ES_OV_for_KR,
                 "Позволяет создать",
                 "Для работы плагина нужно ",
                panelOV);

            App_Helper_Button.CreateButton("Создание ОВ планов", "Создание\nОВ планов", "Reinforcement.OV_Construct_Command_3before_Create_plans", Properties.Resources.ES_OV_for_KR,
                 "Позволяет создать",
                 "Для работы плагина нужно ",
                panelOV);

            App_Helper_Button.CreateButton("Список типоразмеров шахт ОВ", " типоразмеры шахт", "Reinforcement.OV_Construct_Command_1before_List_Size_OV", Properties.Resources.ES_OV_for_KR,
                "Позволяет создать",
                "Для работы плагина нужно ",
               panelOV);

            App_Helper_Button.CreateButton("Список совпадающих этажей одинаковых ОВ", " уровни совпадения", "Reinforcement.OV_Construct_Command_2before_Povtor_flour", Properties.Resources.ES_OV_for_KR,
               "Позволяет создать",
               "Для работы плагина нужно ",
            panelOV);

            var item = ribbonPanel.AddItem(data) as PulldownButton;
            App_Helper_Button.AddMenuButton(item, "КР", "Reinforcement.App_Panel_11_Configuration_KR", "Конструктив", KR_config);

        }
        */
    }
}
