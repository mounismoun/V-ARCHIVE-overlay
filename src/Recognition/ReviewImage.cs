using OpenCvSharp;
namespace VTrack.Recognition;

internal static class ReviewImage
{
    public static Mat Mark(Mat frame, Analysis a)
    {
        var canvas = new Mat();
        var scale = Math.Min(1, 1152d / frame.Width);
        Cv2.Resize(frame, canvas, new Size(), scale, scale, InterpolationFlags.Area);
        foreach (var roi in a.Regions)
        {
            var b = roi.Bounds;
            var rect = new Rect((int)(b.X * scale), (int)(b.Y * scale), (int)(b.Width * scale), (int)(b.Height * scale));
            var color = new Scalar(195, 255, 41);
            Cv2.Rectangle(canvas, rect, color, 1);
            if (canvas.Width > 700 && rect.Top > 14) Cv2.PutText(canvas, roi.Name, new Point(rect.Left, rect.Top - 2), HersheyFonts.HersheySimplex, .35, color);
        }
        return canvas;
    }
    // Optional local review sheet: only recognized fields, no desktop or entire game frame.
    public static string? Crops(Mat frame, Analysis a)
    {
        if (a.Regions.Count == 0) return null;
        using var sheet = new Mat(a.Regions.Count * 52, 580, MatType.CV_8UC3, new Scalar(32, 26, 22));
        int i = 0;
        foreach (var roi in a.Regions)
        {
            using var part = new Mat(frame, roi.Bounds);
            var scale = Math.Min(44.0 / part.Height, 435.0 / part.Width);
            int w = Math.Max(1, (int)(part.Width * scale)), h = Math.Max(1, (int)(part.Height * scale));
            using var dest = new Mat(sheet, new Rect(138, i * 52 + 4, w, h));
            Cv2.Resize(part, dest, dest.Size());
            Cv2.PutText(sheet, roi.Name, new Point(10, i * 52 + 31), HersheyFonts.HersheySimplex, .53, new Scalar(220, 220, 195));
            i++;
        }
        return Convert.ToBase64String(sheet.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 88)));
    }
}
