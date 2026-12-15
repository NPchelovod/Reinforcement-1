using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_18_10_AdminPanel
    {
        public static void Admin_utilit(RibbonPanel panel, string tabName)
        {
            App_Helper_Button.CreateButton("Статистика", "Статистика\nпользователей", "Reinforcement.Statist",
                Properties.Resources.AdminRibbonStatistics,
                "Открывает отчёты по статистике пользователей и моделей.",
                "После ввода пароля можно загрузить данные, выбрать период и сформировать табличный или текстовый отчёт.",
                panel);

            App_Helper_Button.CreateButton("Error", "Тест\nжурнала ошибок", "Reinforcement.Adm_GenError",
                Properties.Resources.AdminRibbonErrorTest,
                "Создаёт тестовое исключение для проверки журнала ошибок.",
                "Команда намеренно завершается с ошибкой, чтобы проверить, что в журнал попали тип исключения и место сбоя.",
                panel);

            App_Helper_Button.CreateButton("FlushOut", "Выгрузить\nстатистику", "Reinforcement.FlushOut",
                Properties.Resources.AdminRibbonFlushStatistics,
                "Сразу сохраняет накопленную статистику, ошибки Revit и сведения об удалённых элементах.",
                "После выгрузки команда может показать уведомление о доступном обновлении плагина.",
                panel);
        }
    }
}
