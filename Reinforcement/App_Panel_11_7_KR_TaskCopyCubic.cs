using Autodesk.Revit.UI;
using System.Windows.Media;

namespace Reinforcement
{

    /// <summary>
    /// По заданиям смежников
    /// </summary>
    public class App_Panel_11_7_KR_TaskCopyCubic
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

            if (item == null) return;

            var cubes = item.AddPushButton(App_Helper_Button.CreateButtonDataOnWhiteTile(
                "КубикАР", "Кубики\nпо вентшахтам", "Reinforcement.CreateCubesAtIntersections", Properties.Resources.ES_OV_for_KR,
                "Создаёт кубики заданий АР в местах пересечения вентшахт ВШ с перекрытиями.\nобладает большим функционалом"));

            item.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(
                "40_ЭЛ\n копия на вид", "Копировать задание ЭЛ", "Reinforcement.CopyTaskFromElectric",
                CreateElectricCopyIcon(16), CreateElectricCopyIcon(32),
                "Открывает настройки копирования задания ЭЛ. Выберите связь, семейства и операции. Для коробок нужен активный 3D-вид.", null));

            item.AddPushButton(App_Helper_Button.CreateButtonDataWithIcons(
                "Отверстия\n в плите", "Подготовить отверстия в плите", "Reinforcement.RoundDistanceForOpeningsInSlabs",
                CreateSlabOpeningIcon(16), CreateSlabOpeningIcon(32),
                "Готовит отверстия к ведомости. В окне команды выберите область обработки, шаг округления и нужные операции.", null));

            item.Image = cubes.Image;
            item.LargeImage = cubes.LargeImage;
        }

        private static ImageSource CreateElectricCopyIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing => drawing.DrawGeometry(
                new SolidColorBrush(Color.FromRgb(0x24, 0x68, 0xD4)), null,
                Geometry.Parse("M14.5,5 H24 L18.1,13 H23.5 L9.2,27 L12.4,17.6 H7.8 Z")));

        private static ImageSource CreateSlabOpeningIcon(int size) =>
            RibbonImageHelper.RenderTile(size, drawing =>
            {
                var ink = new SolidColorBrush(Color.FromRgb(0x18, 0x43, 0x75));
                var blue = new SolidColorBrush(Color.FromRgb(0x24, 0x68, 0xD4));
                var paleBlue = new SolidColorBrush(Color.FromRgb(0xAE, 0xD0, 0xFF));
                var outline = new Pen(ink, 1.5) { LineJoin = PenLineJoin.Round };

                // Боковые грани плиты и внутренние стенки отверстия.
                drawing.DrawGeometry(blue, outline, Geometry.Parse("M4.5,13 L16,20.5 L27.5,13 V18.5 L16,26 L4.5,18.5 Z"));
                drawing.DrawGeometry(ink, null, Geometry.Parse("M16,20.5 L27.5,13 V18.5 L16,26 Z"));
                drawing.DrawGeometry(blue, null, Geometry.Parse("M9.5,13 L16,8.8 L22.5,13 L19.7,14.8 L16,12.4 L12.3,14.8 Z"));

                drawing.DrawGeometry(paleBlue, outline,
                    Geometry.Parse("F0 M4.5,13 L16,5.5 L27.5,13 L16,20.5 Z M9.5,13 L16,8.8 L22.5,13 L16,17.2 Z"));
            });
    }
}
