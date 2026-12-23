using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement
{
    public class App_Panel_11_5_KR_SAPR
    {
        public static void KR_SAPR(RibbonPanel panelSAPR, string tabName)
        {
            //App_Helper_Button.CreateButton("Копирование спецификаций", "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules", Properties.Resources.ES_Specification,
            //        "Позволяет скопировать спецификации с заменой марки конструкции",
            //        "Для работы плагина нужно сначала выделить спецификации для копирования, а потом нажать на кнопку",
            //       panelSAPR);

            var data = new SplitButtonData("СпецКор", "СпецКор");

            //FillPullDown2(panelSAPR, data);

            data = new SplitButtonData("СвайКор", "СвайКор");
            FillPullDown(panelSAPR, data);

            //App_Helper_Button.CreateButton("Расставить сваи по DWG", "Расставить\nсваи по DWG", "Reinforcement.SetPilesByDWG", Properties.Resources.ES_PilesFromDwg,
            //"Позволяет расставить экземпляры свай по подгруженной DWG подложке", "Команда позволяет расставить экземпляры семейства в плане. Нужно не забывать кусты свай подвинуть под центр тяжести конструкций (при необходимости)",
            //panelSAPR);

        }

        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;

            App_Helper_Button.AddMenuButton(item, "Свай номера", "Reinforcement.NumPiles",
                "Нумерует сваи и расставляет условные обозначения. Откройте вид, на котором видны сваи.", Properties.Resources.SaprPileNumber, text: "Нумерация\nсвай");

            App_Helper_Button.AddMenuButton(item, "Сваи по DWG", "Reinforcement.SetPilesByDWG",
                "Расставляет сваи по точкам расчётной DWG-подложки на активном виде.", Properties.Resources.SaprPilesFromDwg);

            App_Helper_Button.AddMenuButton(item, "Заливка УГО свай", "Reinforcement.PileSymbolOverlayCommand",
                "Перерисовывает условные обозначения свай областями заливки на открытом плане по УГО или по номерам.",
                Properties.Resources.SaprPileNumber);

            App_Helper_Button.AddMenuButton(item, "РасчётАрмирования", "Reinforcement.SlabArmCalculationCommand",
                "Расчёт плиты перекрытия методом конечных элементов: выбор плиты и нагрузки, изополя моментов/напряжений и требуемой арматуры по X/Y низ/верх.",
                Properties.Resources.rashet_walls2, text: "Расчёт армирования",
                longDescription: "Плита разбивается на конечные элементы Q4. Стена, продолжающаяся выше плиты, считается жёсткой связью; стена только снизу — шарнирной опорой. Результат выводится цветной заливкой по плите.");

            App_Helper_Button.AddMenuButton(item, "РасчётАрмированияСтены", "Reinforcement.WallArmCalculationCommand",
                "Расчёт армирования стены как вертикальной плиты Q4: опоры от перекрытий и примыкающих стен, вертикальная и трапецеидальная боковая нагрузка.",
                Properties.Resources.rashet_walls2, text: "Расчёт армирования стены",
                longDescription: "Низ стены, перекрытия и несоосные примыкающие стены в пределах 15 мм считаются жёсткими опорами. Соосные стены объединяются в одну пластину. Вертикальная нагрузка задаётся в плоскости стены, боковая — трапецеидальной по высоте (q верх и q низ).");

            App_Helper_Button.AddMenuButton(item, "Грунт Колонка", "Reinforcement.Aspirant.CreateGroundColumn",
                "Создаёт колонку грунта из адаптивного семейства «ЕС_Балка».", Properties.Resources.SaprSoilColumn, text: "Создать колонку грунта");
            App_Helper_Button.AddMenuButton(item, "Грунт Слои", "Reinforcement.Aspirant.ConnectGroundColumns2",
                "Соединяет колонки грунта адаптивными элементами семейства «ЕС_Балка».", Properties.Resources.SaprConnectSoil, text: "Соединить колонки грунта");

            App_Helper_Button.AddMenuButton(item, "Грунт Краска", "Reinforcement.Aspirant.ColorizeGroundBeams",
                "Настраивает цвет элементов грунта на 3D-виде.", Properties.Resources.SaprColorSoil, text: "Окрасить слои грунта");
            App_Helper_Button.AddMenuButton(item, "Балка дотяг", "Reinforcement.Aspirant.SnapBeamEndToBeam",
                "Подтягивает конец балки к другой балке. Перед запуском выделите одну балку.", Properties.Resources.SaprConnectBeams, text: "Соединить балки");

            App_Helper_Button.AddMenuButton(item, "Лестница\nМеталл", "Reinforcement.GeneratorLestnicaMK",
                "Создаёт модель металлической лестницы.", Properties.Resources.LestnicaMK, text: "Металлическая лестница");

            item.LargeImage = App_Helper_Button.Convert(Properties.Resources.ES_PilesFromDwg);
        }

        /// <summary>
        /// Копирование спецификаций
        /// </summary>
        /// <param name="ribbonPanel"></param>
        /// <param name="data"></param>
        private static void FillPullDown2(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            
            App_Helper_Button.AddMenuButton(item, "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules",
                "Копирует выбранные спецификации и меняет назначение вида и фильтры марки конструкции. Можно выбрать ведомости в диспетчере, на листе или открыть нужную ведомость.", Properties.Resources.SaprCopySchedules, text: "Копировать\nспецификации");

            App_Helper_Button.AddMenuButton(item, "Групповая правка\nспецификаций", "Reinforcement.GroupSpecification",
                "Задаёт общее назначение выбранным спецификациям. При вводе марки обновляет их существующие фильтры марки конструкции.", Properties.Resources.SaprGroupSchedules, text: "Правка\nспецификаций");

            // Устанавливаем иконку для самой PulldownButton
            System.Windows.Media.ImageSource imageSource = App_Helper_Button.Convert(Properties.Resources.ES_Specification);
            item.LargeImage = imageSource;
        }

    }

}
