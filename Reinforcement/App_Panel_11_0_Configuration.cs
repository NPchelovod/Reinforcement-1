using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    public class App_Panel_11_0_Configuration
    {
        public static void AddSplitButton(RibbonPanel ribbonPanel, string name)
        {
            FillPullDown(ribbonPanel, new SplitButtonData(name, name));
        }

        public static void AddPullDownButton(RibbonPanel ribbonPanel, string name)
        {
            FillPullDown(ribbonPanel, new PulldownButtonData(name, name));
        }

        private static void FillPullDown(RibbonPanel ribbonPanel, PulldownButtonData data)
        {
            var item = ribbonPanel.AddItem(data) as PulldownButton;
            if (item == null) return;

            PushButton initialButton = null;
            foreach (EPanelSelf configuration in App.EPanelSelfList)
            {
                if (!App.DConfigNames.TryGetValue(configuration, out var config)) continue;

                var buttonData = App_Helper_Button.CreateButtonDataWithIcons(
                    config.Name, config.Name, config.Comand,
                    ConfigurationRibbonIcons.Create(configuration, 16),
                    ConfigurationRibbonIcons.Create(configuration, 32),
                    config.SurName, null);
                PushButton button = item.AddPushButton(buttonData);
                if (initialButton == null || configuration == App.MainEPanel)
                    initialButton = button;
            }

            item.Image = initialButton?.Image ?? ConfigurationRibbonIcons.Create(EPanelSelf.KR, 16);
            item.LargeImage = initialButton?.LargeImage ?? ConfigurationRibbonIcons.Create(EPanelSelf.KR, 32);
            if (initialButton != null && item is SplitButton split && split.IsSynchronizedWithCurrentItem)
                split.CurrentButton = initialButton;
        }
    }

    internal static class ConfigurationRibbonIcons
    {
        internal static BitmapSource Create(EPanelSelf configuration, int size)
        {
            switch (configuration)
            {
                case EPanelSelf.AR:
                    return CreateBuilding(size, Color.FromRgb(0x81, 0x92, 0x9D));
                case EPanelSelf.VK:
                    return CreateBuilding(size, Color.FromRgb(0x24, 0x68, 0xD4));
                case EPanelSelf.OV:
                    return CreateBuilding(size, Color.FromRgb(0x22, 0x7A, 0x45));
                case EPanelSelf.EL:
                    return CreateBuilding(size, Color.FromRgb(0xCE, 0x2C, 0x36));
                case EPanelSelf.Test:
                case EPanelSelf.Asper:
                    return RibbonImageHelper.Convert(Properties.Resources.Test_config);
                case EPanelSelf.Admin:
                    return CreateDeveloperBuilding(size);
                case EPanelSelf.General:
                    return CreateBuilding(size, Color.FromRgb(0xA7, 0x71, 0x00));
                default:
                    return CreateBuilding(size, Color.FromRgb(0x48, 0x55, 0x64));
            }
        }

        private static BitmapSource CreateDeveloperBuilding(int size)
        {
            var transform = Matrix.Identity;
            transform.RotateAt(45, 16, 16);
            // После поворота центр силуэта смещается из-за широкого основания.
            transform.ScaleAt(0.86, 0.86, 16, 16);
            transform.Translate(2.8, -3.4);
            return CreateBuilding(size, Color.FromRgb(0x54, 0x8B, 0x5D), new MatrixTransform(transform));
        }

        private static BitmapSource CreateBuilding(int size, Color color, Transform transform = null) =>
            RibbonImageHelper.CreateTintedWhiteTile(Properties.Resources.KR_config, size, color, transform);
    }
}
