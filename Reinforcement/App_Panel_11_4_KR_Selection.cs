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

                var find = selection.AddPushButton(KrMenuIcons.CreateButtonData(
                    "Найти элемент", "Найти\nэлемент", "Reinforcement.SelectParentElement", KrMenuGlyph.FindElement,
                    "Ищет элементы в текущем документе по семейству, типу и параметрам.",
                    "Введите условия в окне поиска или сначала выделите образец в Revit. " +
                    "Результаты можно просмотреть по видам и листам, выделить в модели или выгрузить в Excel."));
                selection.Image = find.Image;
                selection.LargeImage = find.LargeImage;

                KrMenuIcons.AddMenuButton(selection, "Найти семейство", "Reinforcement.SeachViewsFamily",
                    "Ищет виды и листы, на которых размещено семейство.", KrMenuGlyph.FindFamily, text: "Найти семейство на видах");

                selection.AddSeparator();

                KrMenuIcons.AddMenuButton(selection, "ОшибкиСтенДж", "Reinforcement.CheckWallsMarkaJ",
                    "Выделяет стены ДЖ с различающимися габаритами в группе.", KrMenuGlyph.CheckWalls, text: "Проверить стены ДЖ");

                KrMenuIcons.AddMenuButton(selection, "Дублирование геометрии", "Reinforcement.SeachDublicateOnView",
                    "Ищет совпадающие элементы на активном виде. Для проверки пилонов откройте 3D-вид.", KrMenuGlyph.Duplicates, text: "Найти дубли геометрии");

                KrMenuIcons.AddMenuButton(selection, "Виды дублей всех\nсемейств", "Reinforcement.ListDuplicateFamiliesByView",
                    "Показывает виды и листы, на которых размещены дубли семейств.", KrMenuGlyph.LocateDuplicates, text: "Где размещены дубли");

                KrMenuIcons.AddMenuButton(selection, "!Дубли семейств", "Reinforcement.DeleteDublicateFamily",
                    "Заменяет дубли семейств на активном виде. Если есть выделение, обрабатывает только выделенные элементы.", KrMenuGlyph.ReplaceInView, text: "Заменить дубли на виде");

                KrMenuIcons.AddMenuButton(selection, "!Дубли всех семейств", "Reinforcement.ReplaceDuplicatesAllViews",
                    "Заменяет дубли семейств во всём проекте. Если выделен дубль, обрабатывает дубли выбранных семейств.", KrMenuGlyph.ReplaceInProject, text: "Заменить дубли в проекте");
            }

            //App_Helper_Button.CreateButton("Выбор с фильтром", "Выбор\nс фильтром", "Reinforcement.CommandPickWithFilter", Properties.Resources.ES_SelectWithFilter,
            //    "Выделяет рамкой элементы с выбранным значением параметра «• Тип элемента».",
            //    "Выберите тип в диалоге, затем обведите нужную область активного вида рамкой.", panelSelection);
        }
    }
}
