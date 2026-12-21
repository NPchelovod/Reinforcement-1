using System;
using System.Collections.Generic;
using System.Diagnostics;

using System.Drawing;

using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using System.Windows.Media;
using AW = Autodesk.Windows;

namespace Reinforcement
{
    public class App_Helper_Button
    {
        private static readonly string AssemblyPath = typeof(App_Helper_Button).Assembly.Location;

        internal static PushButton AddMenuButton(PulldownButton menu, string name, string className,
            string toolTip, Image image, string text = null, string longDescription = null)
        {
            return menu.AddPushButton(CreateButtonData(name, text ?? name, className, image, toolTip, longDescription));
        }

        public static IList<RibbonItem> CreateStackedItems(RibbonPanel panel, RibbonItemData firstItem,
            RibbonItemData secondItem, string firstButtonName, string secondButtonName, string tabName)
        {
            IList<RibbonItem> stackedItems = panel.AddStackedItems(firstItem, secondItem);
            var firstRibbonItem = App_Helper_Button.GetButton(tabName, panel.Name, firstButtonName);
            var secondRibbonItem = App_Helper_Button.GetButton(tabName, panel.Name, secondButtonName);
            if (firstRibbonItem != null)
            {
                firstRibbonItem.Size = AW.RibbonItemSize.Large;
                firstRibbonItem.ShowText = false;
            }
            if (secondRibbonItem != null)
            {
                secondRibbonItem.Size = AW.RibbonItemSize.Large;
                secondRibbonItem.ShowText = false;
            }

            return stackedItems;
        }

        public static void CreateButton(string name, string text, string className, Image img, string toolTip, string longDescription, RibbonPanel panel)
        {
            if (panel == null) throw new ArgumentNullException(nameof(panel));
            panel.AddItem(CreateButtonData(name, text, className, img, toolTip, longDescription));
        }

        public static PushButtonData CreateButtonForSplit(string name, string text, string className, Image img, string toolTip, string longDescription)
        { return CreateButtonData(name, text, className, img, toolTip, longDescription); }

        public static PushButtonData CreateButtonData(string name, string text, string className, Image img, string toolTip,
            string longDescription)
        {
            ImageSource imageSource = Convert(img);
            return CreateButtonDataWithIcons(name, text, className, imageSource, imageSource, toolTip, longDescription);
        }

        internal static PushButtonData CreateButtonDataOnWhiteTile(string name, string text, string className,
            Image image, string toolTip, string longDescription = null)
        {
            return CreateButtonDataWithIcons(name, text, className,
                RibbonImageHelper.CreateWhiteTile(image, 16), RibbonImageHelper.CreateWhiteTile(image, 32),
                toolTip, longDescription);
        }

        internal static PushButtonData CreateButtonDataWithIcons(string name, string text, string className,
            ImageSource image, ImageSource largeImage, string toolTip, string longDescription)
        {
            var buttonData = new PushButtonData(name, text, AssemblyPath, className);
            buttonData.LargeImage = largeImage;
            buttonData.Image = image;
            buttonData.ToolTip = toolTip;
            if (!string.IsNullOrEmpty(longDescription)) buttonData.LongDescription = longDescription;
            return buttonData;
        }

        public static AW.RibbonItem GetButton(string tabName, string panelName, string itemName)
        {
            AW.RibbonControl ribbon = AW.ComponentManager.Ribbon;
            foreach (AW.RibbonTab tab in ribbon.Tabs)
            {
                if (tab.Name == tabName)
                {
                    foreach (AW.RibbonPanel panel in tab.Panels)
                    {
                        if (panel.Source.Title == panelName)
                        {
                            return panel.FindItem("CustomCtrl_%CustomCtrl_%" + tabName + "%" + panelName + "%" + itemName, true) as
                                AW.RibbonItem;
                        }
                    }
                }
            }
            return null;
        }
        public static PulldownButton CreatePulldownButton(
            RibbonPanel panel, string uniqueName, string text, Image image)
        {
            if (panel == null) throw new ArgumentNullException(nameof(panel));

            var data = new PulldownButtonData(uniqueName, text);
            var button = panel.AddItem(data) as PulldownButton;
            if (button == null) return null;

            if (image != null)
            {
                ImageSource src = Convert(image);
                button.Image = src;
                button.LargeImage = src;
            }
            return button;
        }

        public static BitmapImage Convert(Image img)
        {
            if (img == null) throw new ArgumentNullException(nameof(img));
            try { return RibbonImageHelper.Convert(img); }
            catch (Exception ex)
            {
                AppErrors.LogError(ex);
                Debug.WriteLine(ex.Message);
                return null;
            }
        }

        public static SplitButton CreateSplitButton(
            RibbonPanel panel, string uniqueName, string text, Image image)
        {
            if (panel == null) throw new ArgumentNullException(nameof(panel));

            var data = new SplitButtonData(uniqueName, text);
            var button = panel.AddItem(data) as SplitButton;
            if (button == null) return null;

            if (image != null)
            {
                ImageSource src = Convert(image);
                button.Image = src;
                button.LargeImage = src;
            }
            return button;
        }

    }
}
