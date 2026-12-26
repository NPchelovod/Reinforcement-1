using System.Windows;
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
            bool small = size == 16;
            bool tilted = configuration == EPanelSelf.Admin || configuration == EPanelSelf.Test ||
                          configuration == EPanelSelf.Asper;
            var face = new SolidColorBrush(DepartmentColor(configuration));

            return RibbonImageHelper.RenderTile(size, dc =>
            {
                // Наклоняем только здание. Цифры и знаки должны остаться вертикальными.
                if (tilted)
                {
                    var transform = Matrix.Identity;
                    transform.RotateAt(45, 16, 16);
                    transform.ScaleAt(0.9, 0.9, 16, 16);
                    transform.Translate(3.2, -3.4);
                    dc.PushTransform(new MatrixTransform(transform));
                }

                DrawBuilding(dc, face, small, tilted, configuration == EPanelSelf.EL);
                if (tilted) dc.Pop();
                DrawBadge(dc, configuration, face, small);
            });
        }

        private static Color DepartmentColor(EPanelSelf configuration)
        {
            switch (configuration)
            {
                case EPanelSelf.AR: return Color.FromRgb(0x81, 0x92, 0x9D);
                case EPanelSelf.OV: return Color.FromRgb(0x22, 0x7A, 0x45);
                case EPanelSelf.VK: return Color.FromRgb(0x24, 0x68, 0xD4);
                case EPanelSelf.EL: return Color.FromRgb(0xFF, 0xCC, 0x0A);
                case EPanelSelf.General: return Color.FromRgb(0xA7, 0x71, 0x00);
                case EPanelSelf.Admin: return Color.FromRgb(0x54, 0x8B, 0x5D);
                case EPanelSelf.Test: return Color.FromRgb(0x75, 0x54, 0xB3);
                case EPanelSelf.Asper: return Color.FromRgb(0xAE, 0x48, 0x88);
                default: return Colors.Black;
            }
        }

        private static void DrawBuilding(DrawingContext dc, Brush face, bool small, bool tilted, bool electrical)
        {
            Brush edge = electrical ? new SolidColorBrush(Color.FromRgb(0xAB, 0x71, 0)) : face;
            Brush clock = electrical ? edge : Brushes.White;
            void Window(double x, double y, double w, double h) =>
                dc.DrawRectangle(Brushes.White, null, new Rect(x, y, w, h));

            if (small)
            {
                dc.DrawGeometry(face, null, Geometry.Parse(
                    "M4,26 V18 H8 V14 H12 V10 H14 L16,3 L18,10 H20 V14 H24 V18 H28 V26 Z"));
                Window(14, 20, 4, 6);
                Window(7, 20, 2, 4);
                Window(23, 20, 2, 4);
                dc.DrawEllipse(clock, null, new Point(16, 15), 1.6, 1.6);
                if (electrical) dc.DrawRectangle(edge, null, new Rect(4, 26, 24, 1.4));
                return;
            }

            // У вертикального здания правое крыло закрыто знаком отдела.
            const string tower = "M4,26 V18 H6 V15 H7 V13 H8 V15 H9 V18 H11 V13 H12 V10 H14 V8 H15 " +
                                 "L16,3.5 L17,8 H18 V10 H20 V13 H21 V18 ";
            var outline = electrical ? new Pen(edge, 1) { LineJoin = PenLineJoin.Round } : null;
            dc.DrawGeometry(face, outline, Geometry.Parse(tower +
                (tilted ? "H23 V15 H24 V13 H25 V15 H26 V18 H28 V26 Z" : "H23 V26 Z")));
            dc.DrawRectangle(edge, null, new Rect(3.8, 26, 24.4, 1.5));
            dc.DrawEllipse(clock, null, new Point(16, 13), 1.85, 1.85);
            Stroke(dc, electrical ? Brushes.White : face, 0.65, "M16,11.9 V13 L16.9,13.5");
            foreach (int x in new[] { 6, 9, 22, 25 }) Window(x, 20, 1.2, 4.5);
            foreach (double x in new[] { 12.5, 15.4, 18.3 }) Window(x, 16, 1.2, 4.5);
            dc.DrawGeometry(Brushes.White, null, Geometry.Parse("M14,26 V24 A2,2 0 0 1 18,24 V26 Z"));
        }

        private static void DrawBadge(DrawingContext dc, EPanelSelf configuration, Brush face, bool small)
        {
            dc.PushTransform(new TranslateTransform(22.4, 22.3));
            if (small) dc.PushTransform(new ScaleTransform(1.1, 1.1));

            Brush background = configuration == EPanelSelf.EL
                ? new SolidColorBrush(Color.FromRgb(0x28, 0x34, 0x4A)) : face;
            dc.DrawEllipse(Brushes.White, null, new Point(), 8.1, 8.1);
            dc.DrawEllipse(background, null, new Point(), 6.8, 6.8);
            void Mark(string path) => Stroke(dc, Brushes.White, small ? 2.2 : 1.65, path);

            switch (configuration)
            {
                case EPanelSelf.KR:
                case EPanelSelf.Test:
                    Mark("M-2,-2 L0,-4 V4 M-2.5,4 H2.5");
                    break;
                case EPanelSelf.KR2:
                case EPanelSelf.Asper:
                    Mark("M-2.7,-2 Q-2.3,-4 0,-4 C3,-4 4,-1 1,1 L-2.7,3.5 H3");
                    break;
                case EPanelSelf.AR:
                    Mark("M-3,3 L0,-4 L3,3 M-2,1 H2");
                    break;
                case EPanelSelf.OV:
                    var blade = Geometry.Parse("M0,0 Q-4,-3 -1,-4.6 Q3,-6 1,-1 Z");
                    for (int k = 0; k < 3; k++)
                    {
                        dc.PushTransform(new RotateTransform(120 * k));
                        dc.DrawGeometry(Brushes.White, null, blade);
                        dc.Pop();
                    }
                    dc.DrawEllipse(Brushes.White, null, new Point(), 1.1, 1.1);
                    break;
                case EPanelSelf.VK:
                    dc.DrawGeometry(Brushes.White, null, Geometry.Parse(
                        "M0,-4.7 C-1,-3 -3.3,0 -3.3,1 A3.3,3.3 0 0 0 3.3,1 C3.3,0 1,-3 0,-4.7 Z"));
                    break;
                case EPanelSelf.EL:
                    dc.DrawGeometry(face, null, Geometry.Parse("M-0.7,-5 H3 L0.5,-1 H3.8 L-2,5.5 L-0.7,1 H-3.5 Z"));
                    break;
                case EPanelSelf.General:
                    for (int y = -4; y <= 1; y += 5)
                        for (int x = -4; x <= 1; x += 5)
                            dc.DrawRectangle(Brushes.White, null, new Rect(x, y, 3, 3));
                    break;
                case EPanelSelf.Admin:
                    Mark("M-1.6,-2.7 L-4.4,0 L-1.6,2.7 M1.6,-2.7 L4.4,0 L1.6,2.7");
                    break;
            }

            if (small) dc.Pop();
            dc.Pop();
        }

        private static void Stroke(DrawingContext dc, Brush color, double width, string path)
        {
            var pen = new Pen(color, width)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, pen, Geometry.Parse(path));
        }
    }
}
