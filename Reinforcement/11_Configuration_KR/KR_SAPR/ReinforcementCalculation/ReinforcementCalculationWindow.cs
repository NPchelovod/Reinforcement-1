using System;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;

namespace Reinforcement
{
    internal sealed class ReinforcementCalculationWindow : Window
    {
        private readonly SlabArmCalculationWindow _slabWindow;
        private readonly WallArmCalculationWindow _wallWindow;
        private readonly PileRaftArmCalculationWindow _raftWindow;

        internal ReinforcementCalculationWindow(RevitModelessWindow session,
            ElementId preselectedFloorId, ElementId preselectedWallId, int initialTab)
        {
            Title = "Армирование — расчёт";
            Width = 1120;
            Height = 900;
            MinWidth = 900;
            MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            ShowInTaskbar = false;

            _slabWindow = new SlabArmCalculationWindow(session, preselectedFloorId);
            _wallWindow = new WallArmCalculationWindow(session, preselectedWallId);
            _raftWindow = new PileRaftArmCalculationWindow(session, preselectedFloorId);

            var tabs = new TabControl { Margin = new Thickness(6) };
            tabs.Items.Add(CreateTab("Перекрытие", _slabWindow));
            tabs.Items.Add(CreateTab("Стены", _wallWindow));
            tabs.Items.Add(CreateTab("Фундамент", _raftWindow));
            tabs.Items.Add(new TabItem { Header = "Нагрузки", Content = new LoadReferencePanel() });
            tabs.SelectedIndex = Math.Max(0, Math.Min(initialTab, tabs.Items.Count - 1));
            Content = tabs;
        }

        private static TabItem CreateTab(string header, Window source)
        {
            object content = source.Content;
            source.Content = null;
            return new TabItem
            {
                Header = header,
                Content = content
            };
        }
    }
}
