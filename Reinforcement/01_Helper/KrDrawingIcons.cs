using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reinforcement
{
    internal enum KrGlyph
    {
        BreakLine, Leader25, Leader35, ConcreteJoint, Axis, SoilBorder, Waterproofing,
        Section, Elevation, Tick, ViewArrow, WallPerforation, SlabPerforation,
        AdditionalBars, BackgroundMesh, BarDistribution, StirrupDistribution,
        BarEnd, BarSide, Stirrup, EqualUBar, UnequalUBar, LBar, Tie
    }

    internal static class KrDrawingIcons
    {
        internal static void CreateButton(string name, string text, string className, KrGlyph glyph,
            string toolTip, string longDescription, RibbonPanel panel)
        {
            panel.AddItem(CreateButtonData(name, text, className, glyph, toolTip, longDescription));
        }

        internal static PushButtonData CreateButtonData(string name, string text, string className,
            KrGlyph glyph, string toolTip, string longDescription) =>
            App_Helper_Button.CreateButtonDataWithIcons(name, text, className,
                Icon(glyph, 16), Icon(glyph, 32), toolTip, longDescription);

        // Координаты и палитра панели «Расчёт». На 16 px оставляем только основные линии.
        private static BitmapSource Icon(KrGlyph glyph, int size)
        {
            bool small = size == 16;
            return RibbonImageHelper.RenderTile(size, dc =>
            {
                var ink = new SolidColorBrush(Color.FromRgb(24, 67, 117));
                var blue = new SolidColorBrush(Color.FromRgb(36, 108, 205));
                var pale = new SolidColorBrush(Color.FromRgb(211, 232, 255));
                var teal = new SolidColorBrush(Color.FromRgb(0, 143, 140));
                var gold = new SolidColorBrush(Color.FromRgb(239, 148, 34));
                var white = Brushes.White;

                void Stroke(Brush color, double width, string path)
                {
                    var pen = new Pen(color, width)
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round
                    };
                    dc.DrawGeometry(null, pen, Geometry.Parse(path));
                }
                void Fill(Brush color, string path) => dc.DrawGeometry(color, null, Geometry.Parse(path));
                void Dot(Brush color, double x, double y, double r) =>
                    dc.DrawEllipse(color, null, new Point(x, y), r, r);
                void Box(Brush color, double x, double y, double w, double h, double r = 0) =>
                    dc.DrawRoundedRectangle(color, null, new Rect(x, y, w, h), r, r);

                switch (glyph)
                {
                    case KrGlyph.BreakLine:
                        Box(pale, 5, 9, 22, 14, 2);
                        Stroke(ink, 3, "M5,16 H11 M21,16 H27");
                        Stroke(blue, 3, "M11,16 L14,6 L18,26 L21,16");
                        break;

                    case KrGlyph.Leader25:
                    case KrGlyph.Leader35:
                        bool is25 = glyph == KrGlyph.Leader25;
                        var accent = is25 ? teal : blue;
                        Stroke(ink, small ? 3 : 2.4, "M6,25 L13,18 H27");
                        Dot(accent, 6.5, 24.5, 3);

                        double width = small ? 2.6 : 2.2;
                        Stroke(accent, width, is25
                            ? "M6,7 C7,4 14,4 12,8 Q12,9 6,14 H12"
                            : "M6,5.5 H12 L8.5,9 Q13,9 12,12 Q11,15 6,13.5");
                        Stroke(accent, width, "M26.5,5.5 H20.5 V9.5 Q27,8 27,11.5 Q27,15 20.5,13.5");
                        Stroke(ink, width, "M16.5,12.5 L15.5,15");
                        break;

                    case KrGlyph.ConcreteJoint:
                        Fill(pale, "M4,7 H28 V11 L22,17 L16,11 L10,17 L4,11 Z");
                        Fill(blue, "M4,17 L10,23 L16,17 L22,23 L28,17 V26 H4 Z");
                        Stroke(ink, 2.8, "M5,14 L10,19 L16,13 L22,19 L27,14");
                        break;

                    case KrGlyph.Axis:
                        Stroke(blue, 2.6, "M16,18 V27");
                        Dot(ink, 16, 12, 8.5);
                        Dot(pale, 16, 12, 6.3);
                        Stroke(ink, 2, "M13,15 L16,8.5 L19,15 M14,13 H18");
                        Stroke(teal, 2.6, "M6,24 H26");
                        break;

                    case KrGlyph.SoilBorder:
                        Fill(pale, "M5,12 H27 V25 H5 Z");
                        Stroke(teal, 3, "M11,13 L6,22 M19,13 L14,22 M27,13 L22,22");
                        Stroke(ink, 3.5, "M5,11 H27");
                        break;

                    case KrGlyph.Waterproofing:
                        Box(pale, 5, 21, 22, 6, 1);
                        Stroke(ink, 3, "M5,20 H27");
                        Stroke(teal, 2.5, "M6,25 H11 M16,25 H19 M24,25 H26");
                        Fill(blue, "M16,4 C15,6 10,10 10,13 A6,5 0 0 0 22,13 C22,10 17,6 16,4 Z");
                        if (!small) Stroke(white, 1.6, "M13,12 Q12,14 15,15");
                        break;

                    case KrGlyph.Section:
                        Stroke(ink, 4, "M7,6 V26");
                        Stroke(blue, 3, "M16,17 H27");
                        Fill(blue, "M10,17 L19,11 V23 Z");
                        if (!small) Stroke(teal, 2.3, "M21,7 L24,5 V12");
                        break;

                    case KrGlyph.Elevation:
                        Stroke(ink, 3, "M5,25 H26");
                        Stroke(blue, 2.6, "M12,23 V13 H27");
                        Stroke(blue, 3, "M6,17 L12,23 L18,17");
                        if (small) Stroke(teal, 2.6, "M16,7 H26");
                        else
                        {
                            foreach (int x in new[] { 11, 19, 25 })
                                dc.DrawEllipse(null, new Pen(teal, 1.7), new Point(x, 7), 1.8, 2.5);
                            Stroke(ink, 1.5, "M15.5,9 L15,10");
                        }
                        break;

                    case KrGlyph.Tick:
                        Stroke(blue, 2.3, "M16,5 V27");
                        Stroke(ink, 2.8, "M5,16 H27");
                        Stroke(white, 6, "M9,24 L23,8");
                        Stroke(teal, 4, "M9,24 L23,8");
                        break;

                    case KrGlyph.ViewArrow:
                        Fill(blue, "M11,4 L19,15 H13 V27 H9 V15 H4 Z");
                        Stroke(ink, small ? 2.8 : 2.3, "M17,25 L22,13 L27,25 M19,21 H25");
                        break;

                    case KrGlyph.WallPerforation:
                        Fill(pale, "M5,9 L11,5 H27 L21,9 Z");
                        Fill(teal, "M21,9 L27,5 V23 L21,27 Z");
                        Box(ink, 4, 9, 17, 18, 1);
                        Box(white, 7, 12, 4, 5);
                        Box(white, 14, 12, 4, 5);
                        Box(white, 7, 20, 4, 4);
                        Box(white, 14, 20, 4, 4);
                        Stroke(blue, 1.8, "M5,9 L11,5 H27");
                        break;

                    case KrGlyph.SlabPerforation:
                        Fill(teal, "M4,8 L11,19 V25 L4,14 Z");
                        Fill(ink, "M11,19 H28 V25 H11 Z");
                        Fill(pale, "M4,8 H21 L28,19 H11 Z");
                        Stroke(blue, 1.8, "M4,8 H21 L28,19 H11 Z");
                        Fill(ink, "M9,11 H13 L16,16 H12 Z M16,11 H20 L23,16 H19 Z");
                        break;

                    case KrGlyph.AdditionalBars:
                        Stroke(blue, 2.6, "M5,8 H20 M5,16 H20 M5,24 H20");
                        Stroke(ink, 3, "M11,5 V27");
                        Stroke(gold, 3.4, "M23,12 V20 M19,16 H27");
                        break;

                    case KrGlyph.BackgroundMesh:
                        Fill(pale, "M16,4 L28,16 L16,28 L4,16 Z");
                        Stroke(blue, 2.5, "M10,10 L22,22 M22,10 L10,22");
                        Stroke(ink, 2.8, "M16,4 L28,16 L16,28 L4,16 Z");
                        Dot(teal, 16, 16, 3);
                        break;

                    case KrGlyph.BarDistribution:
                    case KrGlyph.StirrupDistribution:
                        bool closed = glyph == KrGlyph.StirrupDistribution;
                        Stroke(ink, 3.4, closed
                            ? "M6,10 V23 Q6,26 9,26 H23 Q26,26 26,23 V9 Q26,6 23,6 H9 Q6,6 6,10 Z"
                            : "M26,6 H9 Q6,6 6,9 V23 Q6,26 9,26 H26");
                        if (closed && !small) Stroke(ink, 2.7, "M7,7 L11,11");
                        Stroke(blue, 2.5, closed ? "M11,16 H21" : "M11,16 H27");
                        if (small)
                            Stroke(gold, 3, "M12,13 V19 M20,13 V19");
                        else
                            Stroke(gold, 2.5, closed
                                ? "M11,13.5 V18.5 M16,13.5 V18.5 M21,13.5 V18.5"
                                : "M12,13 V19 M18,13 V19 M24,13 V19");
                        break;

                    case KrGlyph.BarEnd:
                        Stroke(blue, 2.5, "M5,16 H27 M16,5 V27");
                        Dot(white, 16, 16, 9);
                        Dot(ink, 16, 16, 7.5);
                        Dot(teal, 16, 16, 4.5);
                        break;

                    case KrGlyph.BarSide:
                        Box(ink, 4, 12, 24, 8, 3);
                        Stroke(pale, small ? 2.2 : 1.7, small
                            ? "M9,18 L12,14 M15,18 L18,14 M21,18 L24,14"
                            : "M7,18 L10,14 M12,18 L15,14 M17,18 L20,14 M22,18 L25,14");
                        break;

                    case KrGlyph.Stirrup:
                        Stroke(ink, 3.6, "M6,10 V22 Q6,26 10,26 H22 Q26,26 26,22 V10 Q26,6 22,6 H10 Q6,6 6,10 Z");
                        Stroke(teal, 3.6, "M7,7 L14,14");
                        break;

                    case KrGlyph.EqualUBar:
                    case KrGlyph.UnequalUBar:
                        bool equal = glyph == KrGlyph.EqualUBar;
                        Stroke(ink, 3.8, equal
                            ? "M26,7 H10 Q6,7 6,11 V21 Q6,25 10,25 H26"
                            : "M26,7 H10 Q6,7 6,11 V21 Q6,25 10,25 H16");
                        Dot(teal, 25.5, 7, 2.6);
                        Dot(equal ? teal : gold, equal ? 25.5 : 16, 25, 2.6);
                        break;

                    case KrGlyph.LBar:
                        Stroke(ink, 4, "M26,7 H11 Q7,7 7,11 V26");
                        Dot(teal, 26, 7, 2.6);
                        Dot(teal, 7, 26, 2.6);
                        break;

                    case KrGlyph.Tie:
                        Stroke(ink, 3.4, "M23,12 V10 Q23,5 18,5 H14 Q9,5 9,10 V22 Q9,27 14,27 H18 Q23,27 23,22 V20");
                        Dot(teal, 16, 11, 3);
                        Dot(teal, 16, 21, 3);
                        break;
                }
            });
        }
    }
}
