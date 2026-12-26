using System;
using System.Collections.Generic;
using System.Linq;


namespace Reinforcement
{
    
    public static class App_Helper_Panels
    {
        
        public static HashSet<EPanels> KRpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.СПДС,
            EPanels.СхематичноеАрмирование,
            EPanels.ДетальноеАрмирование,
            EPanels.Оформление,
            EPanels.Выбор,
            EPanels.САПР,
            EPanels.Расчёт,
            EPanels.CopyКубики,
            EPanels.ИмпортЭкспорт,
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static HashSet<EPanels> KR2Panel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
             EPanels.КР2_панель,
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static HashSet<EPanels> ARpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.СПДС,
            EPanels.Выбор,
            EPanels.Расчёт,
            EPanels.Оформление,
            EPanels.АРпанель,
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static  HashSet<EPanels> OVpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.СПДС,
            EPanels.Выбор,
            EPanels.Расчёт,
            EPanels.ОВпанель, // Обратите внимание, что в словаре DPanels это значение записано как "ОВ панель"
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static HashSet<EPanels> VKpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.СПДС,
            EPanels.Выбор,
            EPanels.Расчёт,
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static  HashSet<EPanels> ELpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.СПДС,
            EPanels.Выбор,
            EPanels.Расчёт,
            EPanels.ЭЛпанель,
            EPanels.ИмпортЭкспорт,
            EPanels.Опции,
            EPanels.Сюрприз,
        };
        public static HashSet<EPanels> GenPanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.ОбщаяПанель,
            EPanels.Опции,
        };
        public static HashSet<EPanels> TestPanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
             EPanels.ОВплит,
            EPanels.Опции,
        };

        public static HashSet<EPanels> AdminPanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
             EPanels.Разработчик,
            EPanels.Опции,
        };
        public static HashSet<EPanels> AspPanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
             EPanels.Асп,
            EPanels.Опции,
        };
       


        private static HashSet<EPanels> Defaultpanel { get; set; } = new HashSet<EPanels>()
        {
            EPanels.Конфигурация,
            EPanels.Опции,
        };


        //все панели в порядке пребывания
        public static List<EPanelSelf> LEPanelSelf { get; set; } = Enum.GetValues(typeof(EPanelSelf))
            .Cast<EPanelSelf>()
            .ToList();


        public static HashSet<EPanels> GetListEPanel(EPanelSelf ePanelSelf)
        {

            switch (ePanelSelf)
            {
                case (EPanelSelf.KR):
                    return KRpanel;
                case (EPanelSelf.KR2):
                    return KR2Panel;
                case (EPanelSelf.AR):
                    return ARpanel;
                case (EPanelSelf.OV):
                    return OVpanel;
                case (EPanelSelf.VK):
                    return VKpanel;
                case (EPanelSelf.EL):
                    return ELpanel;
                case (EPanelSelf.General):
                    return GenPanel;
                case (EPanelSelf.Test):
                    return TestPanel;
                case (EPanelSelf.Admin):
                    return AdminPanel;
                case (EPanelSelf.Asper):
                    return AspPanel;
                default:
                    return KRpanel;//Defaultpanel;

            }
            
        }

        //память переключений, вдруг пригодится
        public static Dictionary<EPanelSelf, int> CountChangePanels = new Dictionary<EPanelSelf, int>();

        /// <summary>
        /// Переключение панелей по конфигурациям
        /// </summary>
        /// <param name="ePanelSelf"></param>
        public static void CreatePanelConfiguration(EPanelSelf ePanelSelf)
        {
            HashSet<EPanels>ePanels = GetListEPanel(ePanelSelf);
            foreach (var panel in PanelVisibility.Panels)
            {
                if (panel.Value == null) { continue; }

                if (ePanels.Contains(panel.Key))
                {
                     panel.Value.Visible = true;
                }
                else
                {
                     panel.Value.Visible = false;
                }
            }
            //текущая панель чтобы может знать какой чаще пользуются???
            App.CurrentEPanel = ePanelSelf;

            CountChangePanels.TryGetValue(ePanelSelf, out int past);
            CountChangePanels[ePanelSelf] = past + 1;
        }

        


    }

}
