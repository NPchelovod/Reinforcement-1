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

            App_Helper_Button.CreateButton("Подложки для плит", "Подложки\nдля плит", "Reinforcement.CommandCreateViewPlan", Properties.Resources.ES_ViewsForSlab,
             "Позволяет создать подложки для плиты и вынести их на новый лист", "Создается 3 вида, создается лист. В видах формируется имя вида и заголовок на листе\n" +
             "В Марка и отметки вписывается, например, (Пм3 на отм. +3,560) - это нужно только для формирования названий\n " +
             "В префикс вписывается 21, 22 и т.д, для организации видов\n По выбранному в списке уровню создаются подложки", panelSAPR);
            App_Helper_Button.CreateButton("Длина линий (электроразводки)", "Длина труб\nэлектроразводки", "Reinforcement.GetLengthElectricalWiring", Properties.Resources.ElectricalWiring,
             "Позволяет рассчитать длину труб или просто линий, видимых на виде, сгруппированную по диаметрам", "Алгоритм работы с планами электроразводки:\n Открыть вид с аннотационными линиями, для электрики линии должны быть вида <ЭЛ_d25x2, d40>\n распознает диаметры 25 и 40 и кол-во труб d25 - 2 шт., d40 - 1шт.",
            panelSAPR);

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

            App_Helper_Button.AddMenuButton(item, "Оси перевести в 2D", "Reinforcement.Grid3To2D",
                "Переводит границы осей на активном виде в режим 2D.", Properties.Resources.SaprGrids2D, text: "Оси в 2D");

            App_Helper_Button.AddMenuButton(item, "Осей размеры", "Reinforcement.GridSizes",
                "Проставляет размеры между осями на активном виде.", Properties.Resources.SaprGridDimensions, text: "Размеры между осями");
            App_Helper_Button.AddMenuButton(item, "ОкруглитьЭлементы", "Reinforcement.RoundElementPositions",
                "Округляет координаты выделенных элементов.", Properties.Resources.SaprRoundPositions, text: "Округлить координаты");
            App_Helper_Button.AddMenuButton(item, "ОшибкиСтенДж", "Reinforcement.CheckWallsMarkaJ",
                "Выделяет стены ДЖ с различающимися габаритами в группе.", Properties.Resources.SaprCheckWalls, text: "Проверить стены ДЖ");

            App_Helper_Button.AddMenuButton(item, "Дублирование геометрии", "Reinforcement.SeachDublicateOnView",
                "Ищет совпадающие элементы на активном виде. Для проверки пилонов откройте 3D-вид.", Properties.Resources.SaprDuplicateGeometry, text: "Найти дубли геометрии");

            App_Helper_Button.AddMenuButton(item, "Арм погон", "Reinforcement.ArmLengthEquels",
                "Записывает длину погонной арматуры в параметр длины стержня старых семейств.", Properties.Resources.SaprRebarLength, text: "Длина погонной арматуры");

            App_Helper_Button.AddMenuButton(item, "!Дубли семейств", "Reinforcement.DeleteDublicateFamily",
                "Заменяет дубли семейств на активном виде. Если есть выделение, обрабатывает только выделенные элементы.", Properties.Resources.SaprReplaceOnView, text: "Заменить дубли на виде");

            App_Helper_Button.AddMenuButton(item, "!Дубли всех семейств", "Reinforcement.ReplaceDuplicatesAllViews",
                "Заменяет дубли семейств во всём проекте. Если выделен дубль, обрабатывает дубли выбранных семейств.", Properties.Resources.SaprReplaceInProject, text: "Заменить дубли в проекте");
            App_Helper_Button.AddMenuButton(item, "Виды дублей всех\nсемейств", "Reinforcement.ListDuplicateFamiliesByView",
                "Показывает виды и листы, на которых размещены дубли семейств.", Properties.Resources.SaprDuplicatesOnSheets, text: "Где размещены дубли");
            App_Helper_Button.AddMenuButton(item, "Префикс размера 200xn", "Reinforcement.App_Dimensions_MultipleOf200",
               "Размерам кратным 200 добавляет префикс 200xn\nдля армирования полезно", Properties.Resources.SaprDimension200);
            App_Helper_Button.AddMenuButton(item, "Префикс размера 100xn", "Reinforcement.App_Dimensions_MultipleOf100",
               "Размерам кратным 100 добавляет префикс 100xn\nдля армирования полезно", Properties.Resources.SaprDimension100);
            App_Helper_Button.AddMenuButton(item, "Префикс по заданному шагу", "Reinforcement.App_Dimensions_MultipleOfX",
               "Добавляет префикс X×N к линейным размерам. Введите шаг в мм. Последнее значение сохраняется до закрытия Revit.", Properties.Resources.SaprDimensionCustom);

            App_Helper_Button.AddMenuButton(item, "Найти семейство", "Reinforcement.SeachViewsFamily",
                "Ищет виды и листы, на которых размещено семейство.", Properties.Resources.SaprFindFamily, text: "Найти семейство на видах");

            App_Helper_Button.AddMenuButton(item, "Объём материала", "Reinforcement.CalculateMaterialVolumeCommand",
                "Суммирует объём или другой числовой параметр выделенных элементов либо элементов активного вида. Группирует результаты по материалам и параметрам.", Properties.Resources.ES_Specification);

            App_Helper_Button.AddMenuButton(item, "Переименовать виды", "Reinforcement.RenameProjectViewsCommand",
                "Редактирует имена видов вручную или заменяет текст в выбранных видах. Показывает номера листов.", Properties.Resources.ES_ViewsForSlab);

            App_Helper_Button.AddMenuButton(item, "Грунт Колонка", "Reinforcement.Aspirant.CreateGroundColumn",
                "Создаёт колонку грунта из адаптивного семейства «ЕС_Балка».", Properties.Resources.SaprSoilColumn, text: "Создать колонку грунта");
            App_Helper_Button.AddMenuButton(item, "Грунт Слои", "Reinforcement.Aspirant.ConnectGroundColumns2",
                "Соединяет колонки грунта адаптивными элементами семейства «ЕС_Балка».", Properties.Resources.SaprConnectSoil, text: "Соединить колонки грунта");

            App_Helper_Button.AddMenuButton(item, "Грунт Краска", "Reinforcement.Aspirant.ColorizeGroundBeams",
                "Настраивает цвет элементов грунта на 3D-виде.", Properties.Resources.SaprColorSoil, text: "Окрасить слои грунта");
            App_Helper_Button.AddMenuButton(item, "Балка дотяг", "Reinforcement.Aspirant.SnapBeamEndToBeam",
                "Подтягивает конец балки к другой балке. Перед запуском выделите одну балку.", Properties.Resources.SaprConnectBeams, text: "Соединить балки");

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
