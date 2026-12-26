using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;
using Rect = System.Windows.Rect;
using Point = System.Windows.Point;

namespace VTrack.Tests;

internal static partial class Program
{
    // Synthetic text, colours and normalized positions only. No game assets or recorded players.
    static void Label(DrawingContext dc,string text,double x,double y,double w,double h,Brush ink)
    {
        var line = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            new Typeface("Segoe UI Bold"),32,ink,1);
        var shape = line.BuildGeometry(new Point(0,0));
        var bounds = shape.Bounds;
        double sx = w / bounds.Width, sy = h / bounds.Height;
        dc.PushTransform(new MatrixTransform(sx,0,0,sy,x - bounds.X * sx,y - bounds.Y * sy));
        dc.DrawGeometry(ink,null,shape);
        dc.Pop();
    }
    static Mat LobbySample(int width,string scene)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(width / 880d,width / 880d));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,21,34)),null,new Rect(0,0,880,495));
            if (scene == "ladder") Label(dc,"LADDER MATCH",69,23,106,11,Brushes.DimGray);
            else if (scene == "rematch") Label(dc,"MAX JUDGEMENT",336,384,247,22,Brushes.MediumPurple);
            else if (scene is "p1" or "p2" or "spectator" or "lobby")
            {
                dc.DrawRectangle(Brushes.Indigo,null,new Rect(314,14,43,21));
                Label(dc,"VERSUS",318,18,34,7,Brushes.White);
                Label(dc,"MATCH",319,27,26,6,Brushes.White);
                Label(dc,"PLAYERS",624,62,68,14,Brushes.Gold);
                void Tag(int y)
                {
                    dc.DrawRectangle(Brushes.DeepPink,null,new Rect(602,y-5,18,10));
                    Label(dc,"YOU",604,y-2.5,13,5,Brushes.White);
                }
                Tag(373);
                if (scene != "lobby") Tag(scene == "p1" ? 96 : scene == "p2" ? 135 : 180);
            }
            else Label(dc,"MAX",330,400,53,20,Brushes.Gold);
            dc.Pop();
        }
        var surface = new RenderTargetBitmap(width,width * 9 / 16,96,96,PixelFormats.Pbgra32);
        surface.Render(v);
        using var pixels = new Mat(surface.PixelHeight,width,MatType.CV_8UC4);
        surface.CopyPixels(Int32Rect.Empty,pixels.Data,checked((int)(pixels.Total() * 4)),width*4);
        return pixels.CvtColor(ColorConversionCodes.BGRA2BGR);
    }

    static int Cues()
    {
        using var engine = new Analyzer();
        int passed = 0, total = 0;
        foreach (int width in new[] { 1280,1920,2560 })
        foreach (var scene in new[] { "ladder","p1","p2","spectator","lobby","rematch","game" })
        {
            using var frame = LobbySample(width,scene);
            string expected = scene switch { "p1" or "p2" => "vs", "game" => "", _ => scene };
            string actual = engine.ReadMatchHint(frame,true);
            total++;
            if (actual == expected) passed++;
            else Console.WriteLine($"Mismatch {scene} at {width} expected [{expected}], received [{actual}]");
        }
        Console.WriteLine($"Synthetic OCR lobby, player, spectator, rematch {passed}/{total}");
        return passed == total ? 0 : 1;
    }
}
