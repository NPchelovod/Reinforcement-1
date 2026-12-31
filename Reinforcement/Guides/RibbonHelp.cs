using System;
using System.Collections.Generic;
using System.Diagnostics;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace Reinforcement
{
    // Только лента ЕС BIM. Revit сам показывает подсказку и обрабатывает F1.
    internal sealed class RibbonHelp
    {
        private const string Catalog = "catalog";
        private static readonly Dictionary<string, string> Topics = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Конфигурация
            [typeof(App_Panel_11_Configuration_KR).FullName] = "profile-kr1",
            [typeof(App_Panel_12_Configuration_KR2).FullName] = "profile-kr2",
            [typeof(App_Panel_13_Configuration_AR).FullName] = "profile-ar",
            [typeof(App_Panel_14_Configuration_OV).FullName] = "profile-ov",
            [typeof(App_Panel_15_Configuration_VK).FullName] = "profile-vk",
            [typeof(App_Panel_16_Configuration_EL).FullName] = "profile-el",
            [typeof(App_Panel_17_Configuration_General).FullName] = "profile-general",
            [typeof(App_Panel_18_Configuration_Admin).FullName] = "profile-admin",
            [typeof(App_Panel_19_Configuration_Test).FullName] = "profile-test",
            [typeof(App_Panel_20_Configuration_Asper).FullName] = "profile-asp",
            // СПДС и армирование
            [typeof(NoteLineCommand25mm).FullName] = "cmd-01",
            [typeof(NoteLineCommand35mm).FullName] = "cmd-02",
            [typeof(ElevationCommand).FullName] = "cmd-03",
            [typeof(WaterProofCommand).FullName] = "cmd-04",
            [typeof(SoilBorderCommand).FullName] = "cmd-05",
            [typeof(SerifCommand).FullName] = "cmd-06",
            [typeof(DrBreakLineCommand).FullName] = "cmd-07",
            [typeof(ArrowViewCommand).FullName] = "cmd-08",
            [typeof(AxisDirectionCommand).FullName] = "cmd-09",
            [typeof(SectionCommand).FullName] = "cmd-10",
            [typeof(ConcreteJointCommand).FullName] = "cmd-11",
            [typeof(Perforation_floor_Command).FullName] = "cmd-52",
            [typeof(Perforation_walls_Command).FullName] = "cmd-53",
            [typeof(RcAddCommand).FullName] = "cmd-12",
            [typeof(PRebarDistribCommand).FullName] = "cmd-13",
            [typeof(HomutDistribCommand).FullName] = "cmd-14",
            [typeof(RcFonCommand).FullName] = "cmd-15",
            [typeof(RcGRebarCommand).FullName] = "cmd-16",
            [typeof(PRebarNotEqualCommand).FullName] = "cmd-17",
            [typeof(PRebarEqualCommand).FullName] = "cmd-18",
            [typeof(RcLineCommand).FullName] = "cmd-19",
            [typeof(RcEndCommand).FullName] = "cmd-20",
            [typeof(RcHomutCommand).FullName] = "cmd-21",
            [typeof(RcShpilkaCommand).FullName] = "cmd-22",
            // Оформление и выбор
            [typeof(DecorViewPlan).FullName] = "cmd-23",
            [typeof(DecorWallReinfViewSection).FullName] = "cmd-24",
            [typeof(ReinforcementColors).FullName] = "cmd-25",
            [typeof(OpeningsColors).FullName] = "cmd-26",
            [typeof(ArmMarksRename).FullName] = "cmd-27",
            [typeof(CopySelectedSchedules.CommandCopySelectedSchedules).FullName] = "cmd-35",
            [typeof(GroupSpecification).FullName] = "cmd-31",
            [typeof(ReinforcementDrawingCommand).FullName] = "cmd-108",
            [typeof(DisallowSelectedWallEndJoinsCommand).FullName] = "cmd-109",
            [typeof(Grid3To2D).FullName] = "cmd-41",
            [typeof(GridSizes).FullName] = "cmd-46",
            [typeof(RoundElementPositions).FullName] = "cmd-40",
            [typeof(App_Dimensions_MultipleOf100).FullName] = "cmd-43",
            [typeof(App_Dimensions_MultipleOf200).FullName] = "cmd-44",
            [typeof(App_Dimensions_MultipleOfX).FullName] = "cmd-99",
            [typeof(CommandCreateViewPlan).FullName] = "cmd-42",
            [typeof(RenameProjectViewsCommand).FullName] = "cmd-100",
            [typeof(ArmLengthEquels).FullName] = "cmd-32",
            [typeof(HideZeroScheduleColumnsCommand).FullName] = "cmd-101",
            [typeof(SelectParentElement).FullName] = "cmd-29",
            [typeof(SeachViewsFamily).FullName] = "cmd-37",
            [typeof(CheckWallsMarkaJ).FullName] = "cmd-45",
            [typeof(SeachDublicateOnView).FullName] = "cmd-36",
            [typeof(ListDuplicateFamiliesByView).FullName] = "cmd-30",
            [typeof(DeleteDublicateFamily).FullName] = "cmd-34",
            [typeof(ReplaceDuplicatesAllViews).FullName] = "cmd-33",
            // САПР и расчёты
            [typeof(NumPiles).FullName] = "cmd-38",
            [typeof(SetPilesByDWG).FullName] = "cmd-47",
            [typeof(PileSymbolOverlayCommand).FullName] = "cmd-102",
            [typeof(Aspirant.CreateGroundColumn).FullName] = "cmd-50",
            [typeof(Aspirant.ConnectGroundColumns2).FullName] = "cmd-49",
            [typeof(Aspirant.ColorizeGroundBeams).FullName] = "cmd-39",
            [typeof(Aspirant.SnapBeamEndToBeam).FullName] = "cmd-48",
            [typeof(GeneratorLestnicaMK).FullName] = "cmd-51",
            [typeof(ReinforcementCalculationCommand).FullName] = "calc-Mesh",
            [typeof(VariatorCommand).FullName] = "calc-Pylons",
            [typeof(HouseVariatorCommand).FullName] = "calc-HouseVariator",
            [typeof(RebarAnchorageCommand).FullName] = "calc-Lap",
            [typeof(GruntCalculationCommand).FullName] = "calc-Soil",
            [typeof(CalculateSteelConsumptionCommand).FullName] = "calc-Steel",
            [typeof(GenerateArmSpecificationCommand).FullName] = "calc-Schedule",
            [typeof(CalculateMaterialVolumeCommand).FullName] = "calc-Volume",
            [typeof(GetLengthElectricalWiring).FullName] = "calc-Wiring",
            // Задания, обмен, КР2
            [typeof(CreateCubesAtIntersections).FullName] = "cmd-55",
            [typeof(CopyTaskFromElectric).FullName] = "cmd-54",
            [typeof(RoundDistanceForOpeningsInSlabs).FullName] = "cmd-56",
            [typeof(ExportImport).FullName] = "cmd-65",
            [typeof(ExportScheduleDiagnosticsCommand).FullName] = "cmd-103",
            [typeof(LiraSapr.Commands.SaprCreateDwgCommand).FullName] = "cmd-104",
            [typeof(CreateExcelModelCommand).FullName] = "cmd-105",
            // АР, ОВ, ЭЛ
            [typeof(CalculateReinforcementArchitectureWallsCommand).FullName] = "cmd-67",
            [typeof(AR_Arm_Wall_LoadWPF).FullName] = "arm",
            [typeof(CreateOpeningMarksCommand).FullName] = "cmd-69",
            [typeof(CalcInsulationCommand).FullName] = "eef",
            [typeof(HeatCommand).FullName] = "heat",
            [typeof(OV_Panel_GetPipes).FullName] = "air",
            [typeof(EL_GusakRoof).FullName] = "cmd-73",
            [typeof(EL_Vvod).FullName] = "cmd-74",
            [typeof(ZacladInSlab).FullName] = "cmd-75",
            [typeof(CubicCircle).FullName] = "cmd-76",
            [typeof(CubicWallCircle).FullName] = "cmd-77",
            [typeof(CubicSlabRectangle).FullName] = "cmd-78",
            [typeof(CubicWallRectangle).FullName] = "cmd-79",
            [typeof(EL_panel_Light_without_boxes).FullName] = "cmd-80",
            // Общее
            [typeof(MemoryViewCorrectSheet).FullName] = "cmd-81",
            [typeof(SectionBoxCorrect).FullName] = "cmd-82",
            [typeof(MemoryViewCorrect).FullName] = "cmd-83",
            [typeof(ViewPositionCopy).FullName] = "cmd-84",
            [typeof(HighOtm).FullName] = "cmd-85",
            [typeof(ViewPositionPaste).FullName] = "cmd-86",
            [typeof(SectionBoxFitHorizontal).FullName] = "cmd-87",
            [typeof(SectionBoxFitVertical).FullName] = "cmd-88",
            [typeof(SectionBoxSave).FullName] = "cmd-89",
            [typeof(MemoryViewSave).FullName] = "cmd-90",
            [typeof(MemoryViewCorrectProject).FullName] = "cmd-106",
            [typeof(MemoryViewsWindowCommand).FullName] = "cmd-107",
            // Опции и справка
            [typeof(FlushOut).FullName] = "cmd-91",
            [typeof(SyncError).FullName] = "cmd-92",
            [typeof(FopAddUsers).FullName] = "cmd-93",
            [typeof(SettingsAllEx).FullName] = "cmd-94",
            [typeof(PropertiesPereop).FullName] = "cmd-95",
            [typeof(Worksets.CmdWorksetManager).FullName] = "cmd-96",
            [typeof(PropertiesSbros).FullName] = "cmd-97",
            [typeof(OpenInstructionCommand).FullName] = "help",
            [typeof(Toska_1).FullName] = "cmd-110",
            [typeof(Toska_2).FullName] = "cmd-111",
            // Дополнительные профили
            [typeof(Statist).FullName] = "admin-stats",
            [typeof(Adm_GenError).FullName] = "admin-log",
            [typeof(CubeDimensionCommand).FullName] = "ov-cube-dimensions",
            [typeof(OvShaftCommand).FullName] = "ov-fragments",
            [typeof(GetAllSizeOV).FullName] = "ov-sizes",
            [typeof(SovpadFloor).FullName] = "ov-floors",
            [typeof(OVParameters).FullName] = "ov-options",
            [typeof(OV_Construct_Command_1before_List_Size_OV).FullName] = "ov-list",
            [typeof(OV_Construct_Command_2before_Povtor_flour).FullName] = "ov-compare",
            [typeof(OV_Construct_Command_3before_Create_plans).FullName] = "ov-plans",
            [typeof(OV_Construct_Command).FullName] = "ov-sheets",
            [typeof(Aspirant.AspFractalSettingsCommand).FullName] = "asp-model",
        };

        internal static string Topic(EPanels panel, string className)
        {
            // Один обработчик может быть доступен под разными кнопками.
            if (panel == EPanels.КР2_панель && className == typeof(CreateCubesAtIntersections).FullName)
                return "cmd-66";
            if (panel == EPanels.Разработчик && className == typeof(FlushOut).FullName)
                return "admin-export";
            if (className != null && Topics.TryGetValue(className, out string topic)) return topic;
            Trace.TraceWarning("ЕС BIM F1: не назначен раздел для {0} / {1}", panel, className);
            return Catalog;
        }

        private readonly List<(EPanels Panel, SplitButton Menu, string Topic)> menus =
            new List<(EPanels, SplitButton, string)>();
        private readonly Dictionary<string, string> paths = new Dictionary<string, string>();

        internal void Attach(UIControlledApplication application, Dictionary<EPanels, RibbonPanel> panels)
        {
            try
            {
                string directory = PluginGuides.PrepareLocal();
                paths[Catalog] = System.IO.Path.Combine(directory, PluginGuides.Commands);
                foreach (var pair in panels)
                {
                    try { BindPanel(pair.Key, pair.Value, directory); }
                    catch (Exception ex) { Report(ex); }
                }
                if (menus.Count != 0) application.Idling += RefreshMenus;
            }
            catch (Exception ex) { Report(ex); }
        }

        private void BindPanel(EPanels panel, RibbonPanel ribbon, string directory)
        {
            foreach (var item in ribbon.GetItems())
            {
                try
                {
                    if (item is PushButton push)
                        Bind(push, Topic(panel, push.ClassName), directory);
                    else if (item is PulldownButton menu)
                        BindMenu(panel, menu, directory);
                }
                catch (Exception ex) { Report(ex); }
            }
        }

        private void BindMenu(EPanels panel, PulldownButton menu, string directory)
        {
            string first = null;
            foreach (var button in menu.GetItems())
            {
                if (button == null) continue;
                try
                {
                    string topic = Topic(panel, button.ClassName);
                    if (first == null) first = topic;
                    Bind(button, topic, directory);
                }
                catch (Exception ex) { Report(ex); }
            }

            // У «Калькулятора» нет собственной команды. F1 показывает раздел со всеми расчётами.
            if (!(menu is SplitButton split))
            {
                Bind(menu, panel == EPanels.Расчёт ? "calculator" : Catalog, directory);
                return;
            }

            if (first == null) return;
            if (split.IsSynchronizedWithCurrentItem)
            {
                // Пока панель не показана, Revit может ещё не назначить CurrentButton.
                try
                {
                    var selected = split.CurrentButton;
                    if (selected != null) first = Topic(panel, selected.ClassName);
                }
                catch (Exception ex) { Report(ex); }
                menus.Add((panel, split, first));
            }
            Bind(split, first, directory);
        }

        private void Bind(RibbonItem item, string topic, string directory)
        {
            if (!paths.TryGetValue(topic, out string path))
            {
                try { path = PluginGuides.PrepareTopic(directory, topic); }
                catch (Exception ex) { Report(ex); path = paths[Catalog]; }
                paths[topic] = path;
            }
            try { item.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, path)); }
            catch (Exception ex) { Report(ex); }
        }

        // В API Revit 2024 нет события смены CurrentButton у SplitButton.
        // На штатном Idling читаем только видимые меню. Файлы уже подготовлены.
        private void RefreshMenus(object sender, IdlingEventArgs args)
        {
            for (int i = menus.Count - 1; i >= 0; --i)
            {
                var entry = menus[i];
                try
                {
                    var split = entry.Menu;
                    if (!split.Visible || !split.IsSynchronizedWithCurrentItem) continue;
                    var selected = split.CurrentButton;
                    if (selected == null) continue;
                    string topic = Topic(entry.Panel, selected.ClassName);
                    if (entry.Topic == topic) continue;
                    string path = paths.TryGetValue(topic, out string found) ? found : paths[Catalog];
                    split.SetContextualHelp(new ContextualHelp(ContextualHelpType.Url, path));
                    menus[i] = (entry.Panel, split, topic);
                }
                catch (Exception ex)
                {
                    menus.RemoveAt(i);
                    Report(ex);
                }
            }
        }

        internal void Detach(UIControlledApplication application)
        {
            try { application.Idling -= RefreshMenus; }
            catch (Exception ex) { Report(ex); }
            menus.Clear();
            paths.Clear();
        }

        private static void Report(Exception ex)
        {
            Trace.TraceWarning("ЕС BIM F1: {0}", ex.Message);
        }
    }
}
