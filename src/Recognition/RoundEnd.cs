using OpenCvSharp;
namespace VTrack.Recognition;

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
