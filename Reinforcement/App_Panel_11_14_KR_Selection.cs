using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_11_14_KR_Selection
    {
        public static void KR_Selection(RibbonPanel panelSelection, string tabName)
        {
            App_Helper_Button.CreateButton("Найти элемент", "Найти\nэлемент", "Reinforcement.SelectParentElement", Properties.Resources.ЕС_Выбор,
                "Ищет элементы в текущем документе по семейству, типу и параметрам.",
                "Введите условия в окне поиска или сначала выделите образец в Revit. " +
                "Результаты можно просмотреть по видам и листам, выделить в модели или выгрузить в Excel.", panelSelection);

            //App_Helper_Button.CreateButton("Выбор с фильтром", "Выбор\nс фильтром", "Reinforcement.CommandPickWithFilter", Properties.Resources.ES_SelectWithFilter,
            //    "Выделяет рамкой элементы с выбранным значением параметра «• Тип элемента».",
            //    "Выберите тип в диалоге, затем обведите нужную область активного вида рамкой.", panelSelection);
        }
    }
}
