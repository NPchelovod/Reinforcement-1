using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement
{

    /// <summary>
    /// По заданиям смежников
    /// </summary>
    public class App_Panel_1_8_KR_TaskCopyCubic
    {
        // 7. panelOV временная ничто так не временно как вечность
        /*
        public static void KR_Task(RibbonPanel panelOV, string tabName)
        {
            App_Helper_Button.CreateButton("Задание ЭЛ", "40_ЭЛ\n копия на вид", "Reinforcement.CopyTaskFromElectric", Properties.Resources.CopyTaskFromElectric,
                 "Позволяет создать копию задания электриков",
                 "Для работы плагина нужно открыть 3д вид, ЭЛ должна быть подгружена как связь, выбрать её, тогда произойдёт копирование ",
                panelOV);

            App_Helper_Button.CreateButton("Отверстия в плите", "Отверстия\n в плите", "Reinforcement.RoundDistanceForOpeningsInSlabs", Properties.Resources.Hole,
                 "Дорабатывает отверстия в плите для корректного отображения в ведомости отверстий",
                 "Округляет привязки выбранных отверстий до 5 мм. Поворачивает отверстия, чтобы Ширина - был размер по Х. Поворачивает отверстия для корректного отображения знака проема",
                panelOV);

        }
        */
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
            Image OV2 = Properties.Resources.CopyTaskFromElectric;
            Image OV3 = Properties.Resources.Hole;
            //предполагается тест и так далее
            App_Helper_Button.AddMenuButton(item, "КубикАР", "Reinforcement.CreateCubesAtIntersections",
                "Создаёт кубики заданий в местах пересечения вентшахт с перекрытиями.", OV1, text: "Кубики\nпо вентшахтам");

            App_Helper_Button.AddMenuButton(item, "40_ЭЛ\n копия на вид", "Reinforcement.CopyTaskFromElectric",
                "Копирует задание электриков из связанной модели. Откройте 3D-вид и выберите связь ЭЛ.", OV2, text: "Копировать задание ЭЛ");
            App_Helper_Button.AddMenuButton(item, "Отверстия\n в плите", "Reinforcement.RoundDistanceForOpeningsInSlabs",
                "Готовит отверстия к ведомости. В окне команды выберите область обработки, шаг округления и нужные операции.", OV3, text: "Подготовить отверстия в плите");
           
            
            Image SP1 = Properties.Resources.ES_Specification;
            Image SP2 = Properties.Resources.ES_Specification;

            App_Helper_Button.AddMenuButton(item, "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules",
                "Копирует спецификации с заменой марки конструкции. Сначала выделите нужные спецификации.", SP1, text: "Copy\n спецификации");

            App_Helper_Button.AddMenuButton(item, "Групповая\nспецификация", "Reinforcement.GroupSpecification",
                "Открывает редактор групповой спецификации ДЖ и ПМ.", SP2, text: "Групповая\nспецификация");
            // Устанавливаем иконку для самой PulldownButton
            
            ImageSource imageSource = App_Helper_Button.Convert(OV1);
            item.LargeImage = imageSource;
        }

    }
}
