using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;

namespace VTrack.Tests;

internal static partial class Program
{
    // Isolate title OCR from artwork and score extraction. The positive case
    // supplies a known jacket match, so this is not a full gameplay test.
    static int TitleSweep(Analyzer analyzer, Catalog db)
    {
        static Mat Render(string text, int width, int height, int size)
        {
            var line = new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),size,Brushes.White,1);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black,null,new System.Windows.Rect(0,0,width,height));
                dc.PushTransform(new ScaleTransform(Math.Min(1,(width-14)/line.Width),1));
                dc.DrawText(line,new System.Windows.Point(7,(height-line.Height)/2));
                dc.Pop();
            }
            var target = new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            target.Render(visual);
            using var pixels = new Mat(height,width,MatType.CV_8UC4);
            target.CopyPixels(Int32Rect.Empty,pixels.Data,width*height*4,width*4);
            return pixels.CvtColor(ColorConversionCodes.BGRA2BGR);
        }

        int passed = 0;
        analyzer.SetLiveCache(true,true);
        foreach (var song in db.Songs.OrderBy(s => s.Title))
        {
            using var title = Render(song.Name,755,49,36);
            using var artist = Render(song.Composer,725,34,27);
            var match = analyzer.ReadChartName(title,artist,new JacketMatch(song.Title,.96f,.3f),db);
            if (match.Certain && match.Song?.Title == song.Title && match.Jacket?.Agrees == true) passed++;
            else Console.WriteLine($"REVIEW {song.Title} {song.Name} => {match.Label}");
            if (song.Title is 248 or 419 or 469 or 620 or 838)
            {
                var other = new JacketMatch(1,.96f,.3f);
                Check(!analyzer.ReadChartName(title,artist,other,db).Certain,"wrong jacket "+song.Name);
                Check(!analyzer.ReadChartName(title,artist,null,db).Certain,"absent jacket "+song.Name);
            }
        }
        Console.WriteLine($"Synthetic title OCR with matching jackets {passed}/{db.Songs.Length}");
        return passed == db.Songs.Length ? 0 : 1;
    }
}
