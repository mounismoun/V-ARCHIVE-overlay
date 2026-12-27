using OpenCvSharp;
namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
    // Some gears display two slanted white words without a coloured crown.
    // Read both lines only within the player's verified lane, outside the scoreboard.
    internal bool WhiteFinish(Mat frame, Layout layout, List<Region> regions)
    {
        if (layout.Gear is not (1 or 2 or 3) || frame.Width < frame.Height) return false;
        var game = LayoutFinder.Frames(frame,false).First();
        int center = layout.Gear switch { 1 => 435, 2 => 1280, _ => 2125 };
        var rect = game.Field(center-240,210,480,460);
        if (rect.IntersectsWith(layout.Frame) || !LayoutFinder.Inside(frame,rect)) return false;
        using var crop = new Mat(frame,rect);
        using var mask = new Mat();
        Cv2.InRange(crop,Scalar.All(205),Scalar.All(255),mask);
        double white = Cv2.CountNonZero(mask) / (double)mask.Total();
        if (white is < .14 or > .58) return false;
        Point2f At(float x,float y) => new(x*rect.Width/480,y*rect.Height/460);
        using var transform = Cv2.GetAffineTransform(
            new[] { At(6,103),At(486,7),At(-6,453) },
            new[] { new Point2f(0,0),new Point2f(480,0),new Point2f(0,350) });
        using var upright = new Mat();
        Cv2.WarpAffine(mask,upright,transform,new Size(480,350));
        using var top = new Mat(upright,new Rect(80,0,320,170));
        var a = En.Read(top,stretch:1.5);
        if (a.Confidence < .8 || Catalog.Key(a.Text) != "MAX") return false;
        using var bottom = new Mat(upright,new Rect(0,175,480,175));
        var b = En.Read(bottom,stretch:1.5);
        if (b.Confidence < .8 || Catalog.Key(b.Text) != "COMBO") return false;
        regions.Add(new Region("MAX COMBO",rect));
        return true;
    }
}

// A large result emblem above a lane is additional end evidence only. Never derive the
// player's MC or identity from the side of the panel where an emblem happens to be.
internal static class RoundEnd
{
    public static bool HasFinishMark(Mat frame, Layout layout, List<Region> regions)
    {
        int h = layout.Frame.Height;
        if (h < 160 || frame.Width < layout.Frame.Width * 1.65) return false;
        using var small = new Mat();
        double k = 270d / h;
        Cv2.Resize(frame, small, new Size(), k, k, InterpolationFlags.Linear);
        using var hsv = small.CvtColor(ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        Cv2.InRange(hsv, new Scalar(19, 100, 180), new Scalar(39, 255, 255), mask);
        Cv2.FindContours(mask, out Point[][] crowns, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var c in crowns)
        {
            var b = Cv2.BoundingRect(c);
            if (b.Width is < 13 or > 52 || b.Height is < 7 or > 35 || b.Top > small.Height * .52) continue;
            int mid = b.X + b.Width / 2;
            if (mid / k >= layout.Frame.Left && mid / k <= layout.Frame.Right) continue;
            int lane = mid < small.Width * .365 ? 1 : mid > small.Width * .635 ? 3 : 2;
            if (layout.Gear == 0 || lane != layout.Gear) continue;
            var region = new Rect(mid - 52, b.Top - 3, 104, 110);
            if (!LayoutFinder.Inside(small, region)) continue;
            using var block = new Mat(hsv, region);
            using var color = new Mat();
            Cv2.InRange(block, new Scalar(75, 90, 110), new Scalar(165, 255, 255), color);
            var hue = Cv2.CountNonZero(color) / (double)block.Total();
            if (hue < .14 || LayoutFinder.White(small, region) < .12) continue;
            regions.Add(new Region("END?", new Rect((int)(region.X / k), (int)(region.Y / k), (int)(region.Width / k), (int)(region.Height / k))));
            return true;
        }
        return false;
    }
}
