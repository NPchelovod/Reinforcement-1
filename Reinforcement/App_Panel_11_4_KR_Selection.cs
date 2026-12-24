using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_11_4_KR_Selection
    {
        public static void KR_Selection(RibbonPanel panelSelection, string tabName)
        {
            var selection = App_Helper_Button.CreateSplitButton(
                panelSelection, "ES_Selection", "Найти элемент", null);

            if (selection != null)
            {
                selection.IsSynchronizedWithCurrentItem = false;

                var find = selection.AddPushButton(App_Helper_Button.CreateButtonDataOnWhiteTile(
                    "Найти элемент", "Найти\nэлемент", "Reinforcement.SelectParentElement", Properties.Resources.ЕС_Выбор,
                    "Ищет элементы в текущем документе по семейству, типу и параметрам.",
                    "Введите условия в окне поиска или сначала выделите образец в Revit. " +
                    "Результаты можно просмотреть по видам и листам, выделить в модели или выгрузить в Excel."));
                selection.Image = find.Image;
                selection.LargeImage = find.LargeImage;

                App_Helper_Button.AddMenuButton(selection, "Найти семейство", "Reinforcement.SeachViewsFamily",
                    "Ищет виды и листы, на которых размещено семейство.", Properties.Resources.SaprFindFamily, text: "Найти семейство на видах");

                selection.AddSeparator();

                App_Helper_Button.AddMenuButton(selection, "ОшибкиСтенДж", "Reinforcement.CheckWallsMarkaJ",
                    "Выделяет стены ДЖ с различающимися габаритами в группе.", Properties.Resources.SaprCheckWalls, text: "Проверить стены ДЖ");

                App_Helper_Button.AddMenuButton(selection, "Дублирование геометрии", "Reinforcement.SeachDublicateOnView",
                    "Ищет совпадающие элементы на активном виде. Для проверки пилонов откройте 3D-вид.", Properties.Resources.SaprDuplicateGeometry, text: "Найти дубли геометрии");

                App_Helper_Button.AddMenuButton(selection, "Виды дублей всех\nсемейств", "Reinforcement.ListDuplicateFamiliesByView",
                    "Показывает виды и листы, на которых размещены дубли семейств.", Properties.Resources.SaprDuplicatesOnSheets, text: "Где размещены дубли");

                App_Helper_Button.AddMenuButton(selection, "!Дубли семейств", "Reinforcement.DeleteDublicateFamily",
                    "Заменяет дубли семейств на активном виде. Если есть выделение, обрабатывает только выделенные элементы.", Properties.Resources.SaprReplaceOnView, text: "Заменить дубли на виде");

                App_Helper_Button.AddMenuButton(selection, "!Дубли всех семейств", "Reinforcement.ReplaceDuplicatesAllViews",
                    "Заменяет дубли семейств во всём проекте. Если выделен дубль, обрабатывает дубли выбранных семейств.", Properties.Resources.SaprReplaceInProject, text: "Заменить дубли в проекте");

                selection.AddSeparator();

                App_Helper_Button.AddMenuButton(selection, "Объём материала", "Reinforcement.CalculateMaterialVolumeCommand",
                    "Суммирует объём или другой числовой параметр выделенных элементов либо элементов активного вида. Группирует результаты по материалам и параметрам.", Properties.Resources.ES_Specification);

                App_Helper_Button.AddMenuButton(selection, "Длина линий (электроразводки)", "Reinforcement.GetLengthElectricalWiring",
                    "Позволяет рассчитать длину труб или просто линий, видимых на виде, сгруппированную по диаметрам", Properties.Resources.ElectricalWiring,
                    text: "Длина труб электроразводки",
                    longDescription: "Алгоритм работы с планами электроразводки:\n Открыть вид с аннотационными линиями, для электрики линии должны быть вида <ЭЛ_d25x2, d40>\n распознает диаметры 25 и 40 и кол-во труб d25 - 2 шт., d40 - 1шт.");

                App_Helper_Button.AddMenuButton(selection, "Арм/ВРС", "Reinforcement.CalculateSteelConsumptionCommand",
                    "Рассчитывает расход стали по спецификациям арматуры для проверки ВРС.",
                    Properties.Resources.SaprSteelConsumptionCheck, text: "Проверить расход стали");

                App_Helper_Button.AddMenuButton(selection, "Арм/Спец/ВРС", "Reinforcement.GenerateArmSpecificationCommand",
                    "Собирает арматурные элементы из проектов и формирует спецификацию и ведомость расхода стали.",
                    Properties.Resources.SaprGenerateRebarSchedule, text: "Спецификация арматуры и ВРС");

                App_Helper_Button.AddMenuButton(selection, "Анкеровка арматуры", "Reinforcement.RebarAnchorageCommand",
                    "Расчёт длины анкеровки и нахлёстки арматуры по СП 63.13330.2018.",
                    Properties.Resources.rashet_walls2, text: "Анкеровка\nарматуры",
                    longDescription: "Длина анкеровки/нахлёстки по формуле l = α·(Rs·ds)/(η1·η2·Rbt·4)·k_исп с учётом конструктивных минимумов. " +
                    "Доступны справочные таблицы Rbt, Rs, η1 и α, которые можно править.");

                App_Helper_Button.AddMenuButton(selection, "Обработка грунта", "Reinforcement.GruntCalculationCommand",
                    "Расчёт осадки свайного фундамента методом послойного суммирования; масса дома и габариты ростверка.",
                    Properties.Resources.SaprSoilColumn, text: "Обработка\nгрунта",
                    longDescription: "Ориентировочная масса дома M = A·B·H·ρср; габариты A, B и полная высота H берутся из проекта по кнопке «Взять A, B, H с проекта» (от низа ростверка до верха дома, без свай). " +
                    "Осадка считается послойным суммированием по СП 22.13330 / СП 24.13330; можно задать слои грунта.");
            }

            //App_Helper_Button.CreateButton("Выбор с фильтром", "Выбор\nс фильтром", "Reinforcement.CommandPickWithFilter", Properties.Resources.ES_SelectWithFilter,
            //    "Выделяет рамкой элементы с выбранным значением параметра «• Тип элемента».",
            //    "Выберите тип в диалоге, затем обведите нужную область активного вида рамкой.", panelSelection);
        }
    }
}
