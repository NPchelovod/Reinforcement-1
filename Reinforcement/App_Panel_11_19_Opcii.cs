using Autodesk.Revit.UI;
using System.Drawing;
using System.Windows.Media;

namespace Reinforcement
{
    public class App_Panel_11_19_Opcii
    {

        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            var data = new SplitButtonData(name, name);
            FillPullDown(ribbonPanel, data);
        }

        //private static RibbonPanel targetPanel;
        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            Image icon = Properties.Resources.Properties;
            //предполагается тест и так далее

            App_Helper_Button.AddMenuButton(item, "Настройки", "Reinforcement.SettingsAllEx", $"Настройки плагина\n {SettingsWindow.GetDatePluginText}", icon);

            App_Helper_Button.AddMenuButton(item, "Сброс", "Reinforcement.PropertiesSbros",
                "Очищает запомненные имена и результаты поиска семейств для команд плагина.", Properties.Resources.OptionsRibbonResetFamily, text: "Сбросить подбор семейств");

            App_Helper_Button.AddMenuButton(item, "Переоп", "Reinforcement.PropertiesPereop",
                "После этой кнопки запустите команду СПДС и укажите своё семейство или типоразмер.", Properties.Resources.OptionsRibbonRedefineFamily, text: "Переопределить семейство");

            App_Helper_Button.AddMenuButton(item, "ФОП_Users", "Reinforcement.FopAddUsers",
                "Открывает выбор пользовательских общих параметров для добавления в проект.", Properties.Resources.OptionsRibbonSharedParameters, text: "Добавить параметры проекта");

            App_Helper_Button.AddMenuButton(item, "ErrorOut", "Reinforcement.FlushOut",
                "Выгружает диагностический журнал плагина.", Properties.Resources.OptionsRibbonExportLog, text: "Выгрузить журнал");
            
            App_Helper_Button.AddMenuButton(item, "!Sync", "Reinforcement.SyncError",
                "Запускает синхронизацию модели для диагностики ошибок.", Properties.Resources.OptionsRibbonSyncDiagnostics, text: "Диагностика синхронизации");

            App_Helper_Button.AddMenuButton(item, "Раб.Наборы", "Reinforcement.Worksets.CmdWorksetManager",
                "Открывает инструменты распределения элементов по рабочим наборам.", Properties.Resources.OptionsRibbonWorksets, text: "Рабочие наборы");
            // Устанавливаем иконку для самой PulldownButton
            ImageSource imageSource = App_Helper_Button.Convert(icon);

            item.LargeImage = imageSource;
        }

    }
}
