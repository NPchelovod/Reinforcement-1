using Autodesk.Revit.UI;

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

            KrMenuIcons.AddMenuButton(item, "Свай номера", "Reinforcement.NumPiles",
                "Нумерация, УГО, округление координат и размещение свай с шагом от 3D. Выберите одну или несколько операций.", KrMenuGlyph.NumberPiles, text: "Нумерация\nсвай");

            KrMenuIcons.AddMenuButton(item, "Сваи по DWG", "Reinforcement.SetPilesByDWG",
                "Расставляет сваи по точкам расчётной DWG-подложки на активном виде.", KrMenuGlyph.PilesFromDwg);

            KrMenuIcons.AddMenuButton(item, "Заливка УГО свай", "Reinforcement.PileSymbolOverlayCommand",
                "Перерисовывает условные обозначения свай областями заливки на открытом плане по УГО или по номерам.",
                KrMenuGlyph.PileFill);

            KrMenuIcons.AddMenuButton(item, "Грунт Колонка", "Reinforcement.Aspirant.CreateGroundColumn",
                "Создаёт колонку грунта из адаптивного семейства «ЕС_Балка».", KrMenuGlyph.SoilColumn, text: "Создать колонку грунта");
            KrMenuIcons.AddMenuButton(item, "Грунт Слои", "Reinforcement.Aspirant.ConnectGroundColumns2",
                "Соединяет колонки грунта адаптивными элементами семейства «ЕС_Балка».", KrMenuGlyph.LinkSoil, text: "Соединить колонки грунта");

            KrMenuIcons.AddMenuButton(item, "Грунт Краска", "Reinforcement.Aspirant.ColorizeGroundBeams",
                "Настраивает цвет элементов грунта на 3D-виде.", KrMenuGlyph.ColorSoil, text: "Окрасить слои грунта");
            KrMenuIcons.AddMenuButton(item, "Балка дотяг", "Reinforcement.Aspirant.SnapBeamEndToBeam",
                "Подтягивает конец балки к другой балке. Перед запуском выделите одну балку.", KrMenuGlyph.JoinBeams, text: "Соединить балки");

            KrMenuIcons.AddMenuButton(item, "Лестница\nМеталл", "Reinforcement.GeneratorLestnicaMK",
                "Создаёт модель металлической лестницы.", KrMenuGlyph.Stairs, text: "Металлическая лестница");

            KrMenuIcons.SetIcon(item, KrMenuGlyph.Piles);
        }

        /// <summary>
        /// Копирование спецификаций
        /// </summary>
        /// <param name="ribbonPanel"></param>
        /// <param name="data"></param>
        private static void FillPullDown2(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            
            KrMenuIcons.AddMenuButton(item, "Копирование\nспецификаций", "Reinforcement.CopySelectedSchedules.CommandCopySelectedSchedules",
                "Копирует выбранные спецификации и меняет назначение вида и фильтры марки конструкции. Можно выбрать ведомости в диспетчере, на листе или открыть нужную ведомость.", KrMenuGlyph.CopySchedules, text: "Копировать\nспецификации");

            KrMenuIcons.AddMenuButton(item, "Групповая правка\nспецификаций", "Reinforcement.GroupSpecification",
                "Задаёт общее назначение выбранным спецификациям. При вводе марки обновляет их существующие фильтры марки конструкции.", KrMenuGlyph.EditSchedules, text: "Правка\nспецификаций");

            // Устанавливаем иконку для самой PulldownButton
            KrMenuIcons.SetIcon(item, KrMenuGlyph.Schedules);
        }

    }

}
