using System.Drawing;
using Autodesk.Revit.UI;
using Reinforcement.Aspirant;

namespace Reinforcement
{
    public class App_Panel_20_0_Asp_Utilit
    {
        public static void Asp_utilit(RibbonPanel panel, string tabName)
        {
            AddButton<AspFractalSettingsCommand>(panel, "EC_ФракталНастройки", "Управление\nсхемой", Properties.Resources.AspRibbonSettings,
                "Построить или открыть пространственную схему.",
                "Выберите плиту в Revit или откройте JSON. В окне доступны расчёт, подбор сечений, " +
                "проверка отказов, просмотр стержней и экспорт в ЛИРА-САПР.");
        }

        private static void AddButton<TCommand>(RibbonPanel panel, string id, string label, Image icon,
            string tooltip, string description) where TCommand : IExternalCommand
        {
            App_Helper_Button.CreateButton(id, label, typeof(TCommand).FullName, icon, tooltip, description, panel);
        }
    }
}
