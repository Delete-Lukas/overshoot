using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Overshoot.App.Services;

/// <summary>Turns a part of the window into a picture.</summary>
public static class ImageExport
{
    private const double HeaderHeight = 30;

    /// <param name="header">Written above the picture, so it stays clear which flight it shows.</param>
    /// <param name="scale">2 = twice as sharp as the screen.</param>
    public static BitmapSource Render(FrameworkElement element, string header, double scale = 2)
    {
        double width = Math.Max(1, element.ActualWidth), height = Math.Max(1, element.ActualHeight);
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            var background = (Brush)Application.Current.FindResource("WindowBrush");
            var text = new FormattedText(header, Localization.Loc.Instance.Culture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13,
                (Brush)Application.Current.FindResource("TextBrush"), scale) { MaxTextWidth = Math.Max(1, width - 20), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            context.DrawRectangle(background, null, new Rect(0, 0, width, height + HeaderHeight));
            context.DrawText(text, new Point(10, 7));
            context.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(0, HeaderHeight, width, height));
        }
        var picture = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling((height + HeaderHeight) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(drawing);
        picture.Freeze();
        return picture;
    }

    public static void SavePng(BitmapSource picture, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
