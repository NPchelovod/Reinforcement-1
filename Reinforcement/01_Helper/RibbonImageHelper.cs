using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Autodesk.Revit.UI;
using WpfColor = System.Windows.Media.Color;
using System.Windows.Media.Imaging;
namespace Reinforcement
{
    internal static class RibbonImageHelper
    {
        private static readonly ConditionalWeakTable<Image, BitmapImage> Cache = new ConditionalWeakTable<Image, BitmapImage>();

        // Опорные тона исходных сине-бирюзовых иконок от контура к светлой заливке.
        private static readonly int[] SourceTones = { 0x45, 0x75, 0x9C, 0xDE, 0xF9 };
        private static readonly WpfColor[] Blue = BuildPalette(new[]
        {
            WpfColor.FromRgb(0x17, 0x4B, 0xAA),
            WpfColor.FromRgb(0x24, 0x68, 0xD4),
            WpfColor.FromRgb(0x4B, 0x85, 0xDD),
            WpfColor.FromRgb(0xAE, 0xD0, 0xFF),
            WpfColor.FromRgb(0xDF, 0xED, 0xFF)
        });

        internal static void StyleKr1Panel(RibbonPanel panel)
        {
            foreach (RibbonItem item in panel.GetItems())
            {
                if (!(item is PushButton button)) continue;
                var bitmap = button.LargeImage as BitmapSource ?? button.Image as BitmapSource;
                if (bitmap == null) continue;

                BitmapSource icon = CreateKr1Tile(bitmap);
                button.Image = icon;
                button.LargeImage = icon;
            }
        }

        internal static BitmapSource CreateKr1Tile(BitmapSource source) =>
            RenderBitmapTile(RecolorKr1(source), 32);

        internal static BitmapSource CreateWhiteTile(Image image, int size) =>
            RenderBitmapTile(Convert(image), size);

        private static readonly Rect TileGlyphBounds = new Rect(3.5, 3.5, 25, 25);

        internal static BitmapSource CreateTintedWhiteTile(
            Image image, int size, WpfColor ink, Transform glyphTransform = null)
        {
            var mask = new ImageBrush(Convert(image));
            var fill = new SolidColorBrush(ink);
            return RenderTile(size, drawing =>
            {
                if (glyphTransform != null) drawing.PushTransform(glyphTransform);
                drawing.PushOpacityMask(mask);
                drawing.DrawRectangle(fill, null, TileGlyphBounds);
                drawing.Pop();
                if (glyphTransform != null) drawing.Pop();
            });
        }

        private static BitmapSource RenderBitmapTile(BitmapSource glyph, int size) =>
            RenderTile(size, drawing => drawing.DrawImage(glyph, TileGlyphBounds));

        internal static BitmapSource RenderTile(int size, Action<DrawingContext> drawGlyph)
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (DrawingContext drawing = visual.RenderOpen())
            {
                const double designSize = 32;
                if (size != designSize)
                    drawing.PushTransform(new ScaleTransform(size / designSize, size / designSize));

                var border = new System.Windows.Media.Pen(new SolidColorBrush(WpfColor.FromRgb(0xB8, 0xCF, 0xE8)), 1);
                drawing.DrawRoundedRectangle(System.Windows.Media.Brushes.White, border, new Rect(1.5, 1.5, 29, 29), 5, 5);
                drawGlyph(drawing);

                if (size != designSize) drawing.Pop();
            }

            var icon = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            icon.Render(visual);
            icon.Freeze();
            return icon;
        }

        private static BitmapSource RecolorKr1(BitmapSource source)
        {
            BitmapSource bitmap = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte green = pixels[i + 1];
                if (pixels[i + 3] == 0 || pixels[i] <= green || green <= pixels[i + 2]) continue;

                WpfColor color = Blue[green];
                pixels[i] = color.B;
                pixels[i + 1] = color.G;
                pixels[i + 2] = color.R;
            }

            BitmapSource result = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight,
                bitmap.DpiX, bitmap.DpiY, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }

        private static WpfColor[] BuildPalette(WpfColor[] colors)
        {
            var palette = new WpfColor[256];
            int last = colors.Length - 1;
            for (int tone = 0; tone < palette.Length; tone++)
            {
                if (tone <= SourceTones[0])
                {
                    palette[tone] = colors[0];
                    continue;
                }
                if (tone >= SourceTones[last])
                {
                    palette[tone] = colors[last];
                    continue;
                }

                int high = Array.FindIndex(SourceTones, sourceTone => sourceTone >= tone);
                int low = high - 1;
                double part = (double)(tone - SourceTones[low]) / (SourceTones[high] - SourceTones[low]);
                palette[tone] = WpfColor.FromRgb(
                    Blend(colors[low].R, colors[high].R, part),
                    Blend(colors[low].G, colors[high].G, part),
                    Blend(colors[low].B, colors[high].B, part));
            }
            return palette;
        }

        private static byte Blend(byte start, byte end, double part) =>
            (byte)Math.Round(start + (end - start) * part);

        public static BitmapImage Convert(Image image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            return Cache.GetValue(image, Create);
        }
        private static BitmapImage Create(Image image)
        {
            using (var bitmap = new Bitmap(32, 32))
            using (var memory = new MemoryStream())
            {
                bitmap.SetResolution(96, 96);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                    graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                    graphics.DrawImage(image, 0, 0, 32, 32);
                }
                bitmap.Save(memory, ImageFormat.Png); memory.Position = 0;
                var result = new BitmapImage();
                result.BeginInit(); result.CacheOption = BitmapCacheOption.OnLoad;
                result.StreamSource = memory; result.EndInit(); result.Freeze();
                return result;
            }
        }
    }
}
