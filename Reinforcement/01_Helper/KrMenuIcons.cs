using Autodesk.Revit.UI;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Reinforcement
{
    internal enum KrMenuGlyph
    {
        OpeningColors, RebarColors, Plan, Section, WallEnds, Grids2D, GridDimensions, RoundPositions,
        Prefix200, Prefix100, PrefixCustom, SlabViews, RenameViews, RebarLength, HideColumns,
        ReinforcementDrawing,
        Schedules, CopySchedules, EditSchedules, Marks,
        FindElement, FindFamily, CheckWalls, Duplicates, LocateDuplicates, ReplaceInView, ReplaceInProject,
        Piles, NumberPiles, PilesFromDwg, PileFill, SoilColumn, LinkSoil, ColorSoil, JoinBeams, Stairs
    }

    internal static class KrMenuIcons
    {
        internal static PushButtonData CreateButtonData(string name, string text, string className,
            KrMenuGlyph glyph, string toolTip, string longDescription) =>
            App_Helper_Button.CreateButtonDataWithIcons(name, text, className,
                Icon(glyph, 16), Icon(glyph, 32), toolTip, longDescription);

        internal static PushButton AddMenuButton(PulldownButton menu, string name, string className,
            string toolTip, KrMenuGlyph glyph, string text = null, string longDescription = null) =>
            menu.AddPushButton(CreateButtonData(name, text ?? name, className, glyph, toolTip, longDescription));

        internal static SplitButton CreateSplitButton(RibbonPanel panel, string name, string text, KrMenuGlyph glyph)
        {
            var menu = App_Helper_Button.CreateSplitButton(panel, name, text, null);
            if (menu != null) SetIcon(menu, glyph);
            return menu;
        }

        internal static void SetIcon(PulldownButton menu, KrMenuGlyph glyph)
        {
            menu.Image = Icon(glyph, 16);
            menu.LargeImage = Icon(glyph, 32);
        }

        private static BitmapSource Icon(KrMenuGlyph glyph, int size)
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
                void Box(Brush color, double x, double y, double w, double h, double radius = 0) =>
                    dc.DrawRoundedRectangle(color, null, new Rect(x, y, w, h), radius, radius);

                void Dimension() => Stroke(ink, small ? 2.8 : 2.3, "M6,19 V26 M26,19 V26 M6,22.5 H26");

                void Table()
                {
                    Box(ink, 5, 5, 22, 22, 2);
                    Box(blue, 7, 7, 18, 4);
                    Box(white, 7, 12, 18, 13);
                    Stroke(ink, 2, "M13,12 V25 M7,18 H25");
                }

                void Pencil()
                {
                    Stroke(white, 8, "M15,25 L26,14");
                    Fill(ink, "M12,28 L14,21 L19,26 Z");
                    Fill(gold, "M14,21 L23,12 L28,17 L19,26 Z");
                    Stroke(ink, 2.8, "M24,12 L28,16");
                }

                void Cube(double x, double y, Brush side)
                {
                    dc.PushTransform(new TranslateTransform(x, y));
                    Fill(pale, "M0,4 L7,0 L14,4 L7,8 Z");
                    Fill(side, "M0,4 L7,8 V16 L0,12 Z");
                    Fill(side == gold ? gold : ink, "M14,4 L7,8 V16 L14,12 Z");
                    Stroke(ink, 1.7, "M0,4 L7,0 L14,4 V12 L7,16 L0,12 Z");
                    if (!small) Stroke(white, 1.2, "M1,4.5 L7,8 L13,4.5 M7,8 V15");
                    dc.Pop();
                }

                void Layers()
                {
                    Fill(gold, "M5,6 H25 V10 L5,13 Z");
                    Fill(teal, "M5,15 L25,12 V18 L5,21 Z");
                    Fill(blue, "M5,23 L25,20 V27 H5 Z");
                }

                switch (glyph)
                {
                    // Оформление
                    case KrMenuGlyph.OpeningColors:
                        foreach (var p in new[] { new Point(5, 5), new Point(18, 5), new Point(5, 18), new Point(18, 18) })
                        {
                            Brush color = p.Y == 5 ? (p.X == 5 ? gold : blue) : (p.X == 5 ? teal : ink);
                            Box(color, p.X, p.Y, 9.5, 9.5, 2);
                            Box(white, p.X + 3, p.Y + 3, 3.5, 3.5);
                        }
                        break;

                    case KrMenuGlyph.RebarColors:
                        Stroke(blue, 4, "M6,24 L14,8 H18");
                        Stroke(teal, 4, "M14,24 L20,12 H24");
                        Stroke(gold, 4, "M22,24 L26,16");
                        break;

                    case KrMenuGlyph.ReinforcementDrawing:
                        Box(ink, 3, 6, 26, 20, 2);
                        Box(pale, 5, 8, 22, 16, 1);
                        for (int x = 9; x <= 23; x += 7)
                        {
                            Dot(teal, x, 12.5, 2.3);
                            Dot(blue, x, 19.5, 2.3);
                        }
                        break;

                    case KrMenuGlyph.Plan:
                        Box(pale, 6, 6, 20, 10);
                        Stroke(ink, 2.8, "M6,16 V6 H26 V16 H19 M6,16 H12");
                        Stroke(teal, 2.8, "M16,6 V11 H11 V16");
                        Dimension();
                        break;

                    case KrMenuGlyph.Section:
                        Box(pale, 7, 10, 18, 15);
                        Stroke(ink, 3.6, "M5.5,8 H26.5 M10,9 V20 M22,9 V20");
                        Stroke(blue, 2.7, "M5,24 H12 L15,19 L18,27 L20,24 H27");
                        break;

                    case KrMenuGlyph.WallEnds:
                        Box(ink, 4, 7, 9, 18, 1);
                        Box(blue, 19, 7, 9, 18, 1);
                        if (!small) Stroke(pale, 2.2, "M7,10 V22 M25,10 V22");
                        Stroke(white, 6, "M19,6 L13,26");
                        Stroke(gold, 3.3, "M19,6 L13,26");
                        break;

                    case KrMenuGlyph.Grids2D:
                        Stroke(blue, 2.5, "M8,6 V15 M24,6 V15 M5,12 H27");
                        Dot(teal, 8, 7, 3.2);
                        Dot(teal, 24, 7, 3.2);
                        Stroke(ink, small ? 2.8 : 2.3,
                            "M6,20 C7,16 16,17 13,21 L6,26 H14 M19,18 V26 H22 C29,26 29,18 22,18 Z");
                        break;

                    case KrMenuGlyph.GridDimensions:
                        Stroke(blue, 2.6, "M8,8 V27 M24,8 V27");
                        Dot(ink, 8, 8, 4);
                        Dot(ink, 24, 8, 4);
                        if (!small) { Dot(pale, 8, 8, 1.9); Dot(pale, 24, 8, 1.9); }
                        Stroke(teal, 2.6, "M5,20 H27 M5,24 L11,16 M21,24 L27,16");
                        break;

                    case KrMenuGlyph.RoundPositions:
                        Stroke(pale, 2.4, "M9,5 V27 M21,5 V27 M5,9 H27 M5,21 H27");
                        Stroke(ink, 2.8, "M21,13 V27 M13,21 H27");
                        Stroke(blue, 3, "M9,9 L20,20 M14,20 H20 V14");
                        Dot(gold, 8, 8, 3.8);
                        break;

                    case KrMenuGlyph.Prefix200:
                    case KrMenuGlyph.Prefix100:
                    case KrMenuGlyph.PrefixCustom:
                        Dimension();
                        if (glyph == KrMenuGlyph.PrefixCustom)
                        {
                            Stroke(teal, 2.8, "M5,6 L11,15 M11,6 L5,15 M21,15 V8 M21,11 Q27,5 27,11 V15");
                            Stroke(ink, 2, "M14,9 L18,13 M18,9 L14,13");
                        }
                        else
                        {
                            Stroke(glyph == KrMenuGlyph.Prefix100 ? teal : blue, 2.7,
                                glyph == KrMenuGlyph.Prefix100
                                    ? "M6,8 L9,6 V15 M6,15 H11"
                                    : "M5,8 C6,4 13,5 11,9 L5,15 H11");
                            foreach (int x in new[] { 16, 24 })
                                dc.DrawRoundedRectangle(null, new Pen(ink, small ? 2.5 : 2.2),
                                    new Rect(x - 2.5, 6, 5, 9), 2.5, 2.5);
                        }
                        break;

                    case KrMenuGlyph.SlabViews:
                        Fill(ink, "M4,20 L16,26 L28,20 V23 L16,29 L4,23 Z");
                        Fill(teal, "M4,14 L16,20 L28,14 V18 L16,24 L4,18 Z");
                        Fill(pale, "M5,10 L16,5 L27,10 L16,16 Z");
                        Stroke(blue, 2.4, "M5,10 L16,5 L27,10 L16,16 Z");
                        break;

                    case KrMenuGlyph.RenameViews:
                        Box(ink, 4, 6, 22, 19, 2);
                        Box(pale, 6, 8, 18, 15, 1);
                        Stroke(blue, 2.5, "M9,12 H19 M9,17 H13");
                        Pencil();
                        break;

                    case KrMenuGlyph.RebarLength:
                        Box(blue, 4, 7, 24, 7, 3);
                        Stroke(pale, small ? 2.4 : 1.8, "M8,12 L11,9 M14,12 L17,9 M20,12 L23,9");
                        Dimension();
                        break;

                    case KrMenuGlyph.HideColumns:
                        Table();
                        Box(white, 12, 4, 8, 24);
                        Box(white, 7, 11, 18, 11);
                        Stroke(teal, 2.8, "M9,13 L13,17 L9,21 M23,13 L19,17 L23,21");
                        Stroke(gold, 2.4, "M16,6 V10 M16,24 V26");
                        break;

                    case KrMenuGlyph.Schedules:
                        Table();
                        if (!small) Stroke(teal, 2, "M17,15 H22 M17,21.5 H20");
                        break;

                    case KrMenuGlyph.CopySchedules:
                        Box(blue, 4, 4, 17, 18, 2);
                        Box(pale, 6, 9, 13, 11);
                        Box(white, 9, 9, 19, 19, 2);
                        Box(ink, 11, 11, 17, 17, 2);
                        Box(white, 13, 16, 13, 10);
                        Stroke(ink, 2, "M18,16 V26 M13,21 H26");
                        Stroke(teal, 2.6, "M24,4 V10 M21,7 H27");
                        break;

                    case KrMenuGlyph.EditSchedules:
                        Table();
                        Pencil();
                        break;

                    case KrMenuGlyph.Marks:
                        Fill(ink, "M4,5 H17 L28,16 L16,28 L4,16 Z");
                        Dot(pale, 9, 10, 2.5);
                        Stroke(gold, 2.7, "M14,16 L18,12 M16,14 L21,19 M19,21 L23,17");
                        break;

                    // Выбор
                    case KrMenuGlyph.FindElement:
                        Stroke(ink, 4.2, "M19,19 L26,26");
                        Dot(ink, 13.5, 13.5, 9.5);
                        Dot(pale, 13.5, 13.5, 6.5);
                        Dot(teal, 13.5, 13.5, 3);
                        break;

                    case KrMenuGlyph.FindFamily:
                        Cube(5, 4.5, blue);
                        Dot(white, 20, 19, 8);
                        Stroke(ink, 3.5, "M23,22 L27,27");
                        Dot(teal, 20, 19, 6.4);
                        Dot(pale, 20, 19, 3.5);
                        break;

                    case KrMenuGlyph.CheckWalls:
                        Box(ink, 4, 5, 20, 21, 2);
                        Box(pale, 6, 7, 16, 17);
                        Stroke(ink, 2, "M6,12 H22 M6,18 H22 M13,7 V12 M9,12 V18 M14,18 V24");
                        Fill(white, "M20,8 L30,28 H10 Z");
                        Fill(gold, "M20,11 L29,27 H11 Z");
                        Stroke(ink, 2.4, "M20,17 V21");
                        Dot(ink, 20, 24, 1.2);
                        break;

                    case KrMenuGlyph.Duplicates:
                        Cube(13, 5, gold);
                        Stroke(white, 4, "M5,15 L12,11 L19,15 V23 L12,27 L5,23 Z");
                        Cube(5, 11, blue);
                        break;

                    case KrMenuGlyph.LocateDuplicates:
                        Box(blue, 4, 4, 15, 19, 2);
                        Box(white, 7, 7, 16, 20, 1);
                        Box(ink, 9, 9, 15, 18, 1);
                        Box(pale, 11, 11, 11, 14);
                        Fill(gold, "M22,28 C21,26 15,21 15,17 A7,7 0 0 1 29,17 C29,21 23,26 22,28 Z");
                        Dot(ink, 22, 17, 3);
                        break;

                    case KrMenuGlyph.ReplaceInView:
                    case KrMenuGlyph.ReplaceInProject:
                        if (glyph == KrMenuGlyph.ReplaceInView)
                        {
                            Fill(pale, "M5,11 Q16,0 27,11 Q16,22 5,11 Z");
                            Stroke(ink, 2.4, "M5,11 Q16,0 27,11 Q16,22 5,11 Z");
                            Dot(blue, 16, 11, 3.5);
                        }
                        else
                        {
                            Box(blue, 6, 4, 16, 10, 1);
                            Box(white, 9, 6, 17, 11, 1);
                            Box(ink, 11, 8, 15, 10, 1);
                            Box(pale, 13, 10, 11, 6);
                        }
                        Box(gold, 4, 20, 7, 7, 1);
                        Stroke(ink, 2.4, "M13,23.5 H19 M16,20.5 L19,23.5 L16,26.5");
                        Box(teal, 22, 20, 6, 7, 1);
                        break;

                    // САПР
                    case KrMenuGlyph.Piles:
                        Fill(blue, "M6,11 H11 V24 L8.5,28 L6,24 Z M21,11 H26 V24 L23.5,28 L21,24 Z");
                        Fill(teal, "M13.5,11 H18.5 V24 L16,28 L13.5,24 Z");
                        Box(ink, 4, 6, 24, 7, 1.5);
                        if (!small) Stroke(pale, 1.8, "M8,9 H24");
                        break;

                    case KrMenuGlyph.NumberPiles:
                        Stroke(ink, small ? 2.6 : 2.1,
                            "M5,9 L7,7 V15 M13,9 C14,5 21,7 17,11 L13,15 H19 M22,7 H27 L24,10 Q28,10 27,13 Q26,16 22,14");
                        Dot(blue, 7, 22, 3.5);
                        Dot(teal, 16, 22, 3.5);
                        Dot(gold, 25, 22, 3.5);
                        break;

                    case KrMenuGlyph.PilesFromDwg:
                        Fill(pale, "M6,5 H17 L23,11 V26 H6 Z");
                        Stroke(ink, 2.6, "M6,5 H17 L23,11 V26 H6 Z M17,5 V11 H23");
                        Stroke(blue, 2.4, "M9,20 L13,14 L17,17");
                        Dot(white, 22, 21, 7);
                        Dot(teal, 22, 21, 5.8);
                        Dot(white, 22, 21, 2.2);
                        break;

                    case KrMenuGlyph.PileFill:
                        Dot(ink, 14, 17, 10);
                        Dot(pale, 14, 17, 7.5);
                        Fill(teal, "M6.5,17 H21.5 A7.5,7.5 0 0 1 6.5,17 Z");
                        Fill(white, "M23,3 Q11,16 23,17 Q34,16 23,3 Z");
                        Fill(gold, "M23,4 C22,6 18,9 18,11 A5,4 0 0 0 28,11 C28,9 24,6 23,4 Z");
                        break;

                    case KrMenuGlyph.SoilColumn:
                        Stroke(blue, 2.5, "M5,12 H27 M5,21 H27");
                        Box(ink, 9, 4, 14, 24, 2);
                        Box(gold, 11.5, 6.5, 9, 5);
                        Box(pale, 11.5, 13.5, 9, 5);
                        Box(teal, 11.5, 20.5, 9, 5);
                        break;

                    case KrMenuGlyph.LinkSoil:
                        Fill(gold, "M6,7 L26,11 V17 L6,13 Z");
                        Fill(teal, "M6,15 L26,19 V25 L6,21 Z");
                        Stroke(ink, 3.5, "M6,5 V24 M26,8 V27");
                        break;

                    case KrMenuGlyph.ColorSoil:
                        Layers();
                        Stroke(white, 7, "M17,18 L26,8");
                        Stroke(ink, 4.6, "M17,18 L26,8");
                        Fill(white, "M8,25 Q11,24 11,20 Q12,15 16,16 L20,20 Q20,27 8,25 Z");
                        Fill(ink, "M10,24 Q13,23 13,20 Q14,17 17,18 Q21,24 10,24 Z");
                        break;

                    case KrMenuGlyph.JoinBeams:
                        Box(ink, 20, 4, 7, 24, 1);
                        Box(blue, 4, 17, 14, 8, 1);
                        if (!small) Stroke(pale, 2, "M23.5,8 V24 M7,21 H15");
                        Stroke(teal, 3, "M5,10 H16 M12,6 L16,10 L12,14");
                        break;

                    case KrMenuGlyph.Stairs:
                        Stroke(blue, 2.5, "M5,23 V16 L23,5 V9");
                        if (!small) Stroke(blue, 2.2, "M14,11 V16");
                        Stroke(ink, 3, "M5,26 H11 V21 H17 V16 H23 V11 H27");
                        Stroke(teal, 2.8, "M17,27 L27,18");
                        break;
                }
            });
        }
    }
}
