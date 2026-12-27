using OpenCvSharp;

namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
    (int? Lead, int Leader) ScoreLead(Mat screen)
    {
        using var blue = new Mat();
        using var gold = new Mat();
        using var hsv = screen.CvtColor(ColorConversionCodes.BGR2HSV);
        Cv2.InRange(hsv, new Scalar(85, 80, 95), new Scalar(123, 255, 255), blue);
        Cv2.InRange(hsv, new Scalar(3, 91, 120), new Scalar(34, 255, 255), gold);
        int a = Cv2.CountNonZero(blue), b = Cv2.CountNonZero(gold);
        int direction = Math.Max(a,b) < screen.Total() * .028 ? 0 : a > b * 3 ? 1 : b > a * 3 ? 2 : 0;
        using var inverse = new Mat();
        Cv2.BitwiseNot(screen, inverse);
        using var crop = TrimInk(inverse, 50, Math.Max(3,screen.Height / 7));
        int? n = Number(screen, 7) ?? Number(crop, 7);
        if (direction != 0)
        {
            var mask = direction == 1 ? blue : gold;
            var r = Cv2.BoundingRect(mask);
            if (r.Width > 0 && r.Height > 0)
            {
                using var ink = new Mat(mask, r);
                using var digits = new Mat();
                int pad = Math.Max(2, ink.Height / 8);
                Cv2.CopyMakeBorder(ink, digits, pad, pad, pad, pad, BorderTypes.Constant, Scalar.Black);
                n ??= Number(digits, 7);
            }
        }
        return n is >= 0 and <= 1000000 ? (n, n == 0 ? 0 : direction) : (null, 0);
    }

    // Compare the strip with the background on both sides. Uniform black,
    // text strokes, a coloured label or an abrupt cutout are not negative evidence.
    internal static bool ClearBadgeGap(Mat image, Layout panel, Mat gap)
    {
        if (LayoutFinder.White(image, panel.Field(85, 160, 59, 18)) <= .42 ||
            !LayoutFinder.HasEdges(image, panel.Field(15,307,195,20)) ||
            !LayoutFinder.HasEdges(image, panel.Field(15,340,195,20))) return false;
        using var grey = gap.CvtColor(ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(grey, out var mean, out var deviation);
        if (mean.Val0 is < 6 or > 165 || deviation.Val0 is < 1.4 or > 24) return false;
        using var mask = new Mat();
        if (mean.Val0 > 90)
        {
            // The translucent panel can show a bright BGA. Look for white lettering,
            // red/magenta badge fill and sharp strokes, not the BGA's absolute colour.
            Cv2.InRange(gap, Scalar.All(185), Scalar.All(255), mask);
            if (Cv2.CountNonZero(mask) > gap.Total() * .003) return false;
            Cv2.InRange(gap, new Scalar(0,0,110), new Scalar(255,82,255), mask);
            if (Cv2.CountNonZero(mask) > gap.Total() * .03) return false;
            Cv2.Canny(grey,mask,60,120);
            if (Cv2.CountNonZero(mask) > gap.Total() * .012) return false;
            // Local continuity works even when different colours lie behind each end.
            bool Continuous(int x)
            {
                using var before = new Mat(image,panel.Field(x-4,289,4,11));
                using var after = new Mat(image,panel.Field(x,289,4,11));
                var a = Cv2.Mean(before);
                var b = Cv2.Mean(after);
                for (int i = 0; i < 3; i++)
                    if (Math.Abs(a[i]-b[i]) > 24) return false;
                return true;
            }
            return Continuous(64) && Continuous(164);
        }
        using var left = new Mat(image, panel.Field(40,288,23,13));
        using var right = new Mat(image, panel.Field(165,288,23,13));
        using var ink = new Mat();
        Cv2.InRange(gap, Scalar.All(122), Scalar.All(255), ink);
        if (Cv2.CountNonZero(ink) > gap.Total() * .003) return false;
        using var bright = gap.CvtColor(ColorConversionCodes.BGR2HSV);
        Cv2.InRange(bright, new Scalar(0,100,145), new Scalar(180,255,255), mask);
        if (Cv2.CountNonZero(mask) > gap.Total() * .03) return false;
        var a = Cv2.Mean(left); var b = Cv2.Mean(right); var mid = Cv2.Mean(gap);
        for (int i = 0; i < 3; ++i)
            if (Math.Abs((a[i] + b[i]) * .5 - mid[i]) > 24) return false;
        return true;
    }

    // A local gear can be on a different side from the matching name. Look for
    // the small RATE readout under the judgement line, outside the score panel.
    internal int RateLane(Mat frame, Layout panel, int? mine, int? other)
    {
        if (mine is not > 0 || other == null || mine == other || frame.Width < frame.Height) return 0;
        var game = LayoutFinder.Frames(frame,false).First();
        int candidate = 0;
        foreach (int pos in new[] {1,2,3})
        {
            // The percentage is to the right of the lane centre, after RATE.
            int center = pos switch { 1 => 435, 2 => 1280, _ => 2125 };
            var rect = game.Field(center - 7,744,88,30);
            if (!LayoutFinder.Inside(frame,rect) || rect.IntersectsWith(panel.Frame) || !LayoutFinder.HasEdges(frame,rect)) continue;
            using var crop = new Mat(frame,rect);
            var a = En.Read(crop);
            if (a.Confidence < .8 || ParseRate(a.Text) != mine)
            {
                var b = Ko.Read(crop);
                if (b.Confidence < .84 || ParseRate(b.Text) != mine) continue;
            }
            if (candidate > 0) return 0;
            candidate = pos;
        }
        return candidate;
    }

    internal string ReadMatchHint(Mat frame, bool tied)
    {
        if (frame.Width < frame.Height || frame.Height < 440) return "";
        // Menus scale with the 16:9 content. Do not use the position of a lane as a player ID.
        var game = LayoutFinder.Frames(frame, false).First();
        using var content = new Mat(frame,game.Frame);
        string Text(int x, int y, int w, int h)
        {
            var rect = new Rect(x * content.Width / 880, y * content.Height / 495,
                w * content.Width / 880,h * content.Height / 495);
            using var roi = new Mat(content,rect);
            using var mono = roi.CvtColor(ColorConversionCodes.BGR2GRAY);
            Cv2.MeanStdDev(mono,out var _,out var deviation);
            if (deviation.Val0 < 6) return "";
            Cv2.Normalize(mono,mono,0,255,NormTypes.MinMax);
            var r = En.Read(mono);
            return r.Confidence > .74 ? Catalog.Key(r.Text) : "";
        }
        // The lobby label is low contrast, on the second line below ONLINE.
        if (Text(66,20,114,17) == "LADDERMATCH") return "ladder";
        // VERSUS and MATCH are stacked on a narrow purple label next to the room name.
        bool versus = Text(316,16,38,11) == "VERSUS" &&
            (Text(317,25,32,10) == "MATCH" || Text(618,58,82,23) == "PLAYERS");
        if (versus)
        {
            using var small = content.Resize(new Size(880,495));
            // Ignore the duplicate YOU tag on the local profile below the roster.
            using var column = new Mat(small,new Rect(592,78,33,254));
            using var pink = new Mat();
            Cv2.InRange(column,new Scalar(49,0,155),new Scalar(200,124,255),pink);
            using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect,new Size(5,3));
            Cv2.MorphologyEx(pink,pink,MorphTypes.Close,kernel);
            Cv2.FindContours(pink,out Point[][] regions,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            var tags = regions.Select(r => Cv2.BoundingRect(r))
                .Where(b => b.Width is >= 12 and <= 54 && b.Height is >= 6 and <= 26 && b.Width > b.Height * 1.35)
                .Select(b => new Rect(b.X+592,b.Y+78,b.Width,b.Height))
                .Where(b => Text(b.X-1,b.Y-1,b.Width+2,b.Height+2) == "YOU" ||
                            Text(b.X,b.Y,Math.Max(12,b.Width-2),b.Height) == "YOU").ToArray();
            if (tags.Length != 1) return "lobby";
            double y = tags[0].Y + tags[0].Height / 2d;
            if (y >= 156) return "spectator";
            if (Math.Abs(y-96) < 16 || Math.Abs(y-135) < 16) return "vs";
            return "lobby";
        }
        return tied ? RematchHint(frame) : "";
    }

    internal string RematchHint(Mat frame)
    {
        if (frame.Width < frame.Height) return "";
        var game = LayoutFinder.Frames(frame,false).First();
        // The warning over the unplayed final slot can coexist with scored rows.
        foreach (var region in new[] { game.Field(957,1104,758,95),game.Field(868,632,824,144) })
        {
            if (!LayoutFinder.Inside(frame,region)) continue;
            using var strip = new Mat(frame,region);
            using var red = strip.ExtractChannel(2);
            Cv2.MeanStdDev(red,out var _,out var sd);
            if (sd.Val0 < 14) continue;
            Cv2.Normalize(red,red,0,255,NormTypes.MinMax);
            var read = En.Read(red);
            if (read.Confidence < .74) continue;
            if (Catalog.Key(read.Text) is "MAXJUDGEMENT" or "HARDJUDGEMENT" or "REMATCH" or "DRAW" or "REPLAY" or "TIE") return "rematch";
        }
        return "";
    }
}
