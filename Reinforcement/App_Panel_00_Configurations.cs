using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Reinforcement
{
    internal static class App_Configuration_Panels
    {
        internal static Result Switch(ExternalCommandData commandData, EPanelSelf configuration, ref string message)
        {
            RevitAPI.Initialize(commandData);

            if ((configuration == EPanelSelf.Admin || configuration == EPanelSelf.Asper) && !RevitAPI.RequestPassword())
            {
                message = "Неверный пароль или отмена.";
                return Result.Cancelled;
            }

            App_Helper_Panels.CreatePanelConfiguration(configuration);
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_11_Configuration_KR : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.KR, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_12_Configuration_KR2 : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.KR2, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_13_Configuration_AR : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.AR, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_14_Configuration_OV : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.OV, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_15_Configuration_VK : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.VK, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_16_Configuration_EL : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.EL, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_17_Configuration_General : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.General, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_18_Configuration_Admin : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.Admin, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_19_Configuration_Test : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.Test, ref message);
    }

    [Transaction(TransactionMode.Manual)]
    public class App_Panel_20_Configuration_Asper : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            App_Configuration_Panels.Switch(commandData, EPanelSelf.Asper, ref message);
    }
}
