using OpenCvSharp;
namespace VTrack.Recognition;

internal enum Screen { Other, Freestyle, Round, Select, OpenDuel, OpenGroup, MatchResult, Loading, Team }
internal readonly record struct Layout(Screen Kind, Rect Frame, int Gear, int Edge = 0)
{
    // A pinned HUD position is not evidence that a new song has started.
    public int ObservedGear { get; init; }
    public Rect Field(int x, int y, int w, int h, bool side = false)
    {
        double sx = Frame.Width / (Kind == Screen.Round ? 228d : 2560d);
        double sy = Frame.Height / (Kind == Screen.Round ? 407d : 1440d);
        int left = Frame.Left + (int)Math.Round(sx * x);
        int top = Frame.Top + (int)Math.Round(sy * y);
        if (side) left -= Edge;
        return new Rect(left, top, Math.Max(1, (int)Math.Round(sx * w)), Math.Max(1, (int)Math.Round(sy * h)));
    }
    public static bool SingleResult(Screen kind) => kind is Screen.Freestyle or Screen.OpenDuel or Screen.OpenGroup or Screen.Team;
    public bool IsResult => SingleResult(Kind) || Kind == Screen.MatchResult;
    public string Label => Kind switch { Screen.Freestyle => "프리스타일 결과", Screen.Round => "래더 · VS", Screen.Select => "선곡", Screen.Loading => "곡 로딩", Screen.OpenDuel => "오픈 매치 · 2인", Screen.OpenGroup => "오픈 매치 · 다인", Screen.Team => "팀 매치 결과", Screen.MatchResult => "래더 · VS 결과", _ => "결과 대기" };
}

internal static partial class LayoutFinder
{
    public static Layout Find(Mat img, int gear = 0)
    {
        var size = img.Size();
        if (size.Width < 160 || size.Height < 200) return default;
        if (size.Width >= size.Height)
        {
            foreach (var r in Frames(img))
            {
                if (Selection(img, r)) return r with { Kind = Screen.Select };
                if (TeamBoard(img, r)) return r with { Kind = Screen.Team };
                if (ScorePanel(img, r, 626) && ScorePanel(img, r, 1933))
                    return r with { Kind = Screen.OpenDuel };
                if (ScorePanel(img, r, 490) && HasEdges(img, r.Field(1070, 152, 420, 85))
                    && HasEdges(img, r.Field(1070, 746, 420, 85)))
                    return r with { Kind = Screen.OpenGroup };
                if (White(img, r.Field(1186, 806, 188, 47)) < .075 || White(img, r.Field(1044, 950, 472, 110)) < .08) continue;
                if (White(img, r.Field(102, 38, 72, 90, true)) < .11 || !HasEdges(img, r.Field(124, 314, 322, 37, true))) continue;
                if (HasEdges(img, r.Field(1045, 907, 130, 40)) && HasEdges(img, r.Field(938, 108, 136, 38)) &&
                    BreakLabel(img,r)) return r;
            }
        }
        return RoundOrPlay(img, gear);
    }

    // The animated BUTTON banner and the top-left mode icon change with theme and background.
    // Anchor the menu on the navigation keys, Tab/Space and the selected jacket instead.
    static bool Selection(Mat img, Layout r)
    {
        bool Key(int x, int y, int w, int h)
        {
            var box = r.Field(x,y,w,h,true);
            return White(img,box) >= .09 && HasEdges(img,box);
        }
        return Key(103,1350,68,48) && Key(318,1350,68,48) &&
            White(img,r.Field(520,1350,300,48,true)) < .04 &&
            White(img,r.Field(95,224,85,88,true)) > .055 &&
            Key(724,215,60,41) && Key(741,1065,60,40) &&
            HasEdges(img,r.Field(947,711,79,80));
    }

    // Bright notes and BGA can light up both numeric regions during play.
    static bool BreakLabel(Mat img, Layout r)
    {
        var rect = r.Field(1430,228,130,86);
        if (!Inside(img,rect)) return false;
        using var box = new Mat(img,rect);
        using var mask = new Mat();
        Cv2.InRange(box,new Scalar(0,0,120),new Scalar(115,135,255),mask);
        return Cv2.CountNonZero(mask) > .015 * box.Total();
    }

    // The same three keycaps appear further left on the team scoreboard.
    // Check the dark margin above each key so bright scenery cannot pass on its own.
    internal static bool OpenRevealed(Mat img, Layout r)
    {
        bool Key(int x, int width, int offset)
        {
            var box = r.Field(x,1376,width,32);
            box.X += offset;
            var above = r.Field(x,1364,width,8);
            above.X += offset;
            return HasEdges(img,box) && White(img,box) > .25 && White(img,above) < .12;
        }
        int space = r.Kind == Screen.Team ? 1753 : 1859;
        bool Footer(int offset) => Key(space+488,53,offset) && Key(space+229,32,offset) && Key(space,53,offset);
        return Footer(0) || r.Edge != 0 && Footer(r.Edge);
    }

    internal static bool WaitingForResult(Mat img, Layout r) => r.Kind switch
    {
        Screen.OpenDuel or Screen.OpenGroup or Screen.Team => !OpenRevealed(img,r),
        Screen.Freestyle => !FreestyleRevealed(img,r),
        _ => false
    };

    // The central score appears before the controls, DJ POWER number and MC stamp.
    // Check the actual bottom keycaps, not the always-visible DJ POWER label.
    internal static bool FreestyleRevealed(Mat img, Layout r)
    {
        bool Key(int x, int width, int offset, int y)
        {
            var rect = r.Field(x, y, width, 41);
            rect.X += offset;
            if (!HasEdges(img,rect)) return false;
            using var roi = new Mat(img,rect);
            using var mask = new Mat();
            Cv2.InRange(roi,Scalar.All(128),Scalar.All(255),mask);
            return Cv2.CountNonZero(mask) > .16 * roi.Total();
        }
        // The navigation strip can slide down while the completed result fades on Enter.
        bool Footer(int offset) => Key(2375,62,offset,1371) && Key(2134,42,offset,1371) ||
            Key(2375,62,offset,1394) && Key(2134,42,offset,1394);
        bool controls = Footer(0) || r.Edge != 0 && Footer(r.Edge);
        var power = r.Field(1220, 1211, 160, 46);
        bool digits = White(img, power) > .018 && HasEdges(img, power);
        return controls || digits && HasEdges(img, r.Field(127, 382, 125, 100, true));
    }

    private static bool ScorePanel(Mat img, Layout r, int cx)
    {
        // Large score, SCORE label, button strip and a red BREAK counter above it.
        if (White(img, r.Field(cx - 198, 1007, 396, 85)) < .093 ||
            White(img, r.Field(cx - 207, 962, 137, 37)) < .065 ||
            White(img, r.Field(cx - 204, 1115, 68, 39)) < .12) return false;
        var box = r.Field(cx + 161, 335, 117, 50);
        if (!Inside(img, box)) return false;
        using var count = new Mat(img, box);
        using var red = new Mat();
        Cv2.InRange(count, new Scalar(0, 0, 152), new Scalar(126, 155, 255), red);
        return Cv2.CountNonZero(red) > count.Total() * .017;
    }

    // Try centered 16:9, native, and edge-anchored side panels. Each candidate must pass independent visual checks.
    internal static IEnumerable<Layout> Frames(Mat img, bool borders = true)
    {
        int w = img.Width, h = img.Height;
        int vw = Math.Min(w, (int)Math.Round(h * 16d / 9)), vh = Math.Min(h, (int)Math.Round(w * 9d / 16));
        int x = (w - vw) / 2, y = (h - vh) / 2;
        var fit = new Layout(Screen.Freestyle, new Rect(x, y, vw, vh), 0);
        yield return fit;
        if (x > 1) yield return fit with { Edge = x };
        if (y > 1) yield return fit with { Frame = new Rect(0, 0, vw, vh) };
        if (x != 0 || y != 0) yield return new Layout(Screen.Freestyle, new Rect(0, 0, w, h), 0);
        if (!borders) yield break;
        // Extra borders, including boxed stream/screenshot crops.
        using var small = new Mat();
        Cv2.Resize(img, small, new Size(320, 180));
        using var grey = new Mat();
        Cv2.CvtColor(small, grey, ColorConversionCodes.BGR2GRAY);
        using var mask = grey.Threshold(9, 255, ThresholdTypes.Binary);
        var box = Cv2.BoundingRect(mask);
        if (box.Width > 210 && box.Height > 100 && (box.Width < 316 || box.Height < 176))
            yield return new Layout(Screen.Freestyle, new Rect(box.X * w / 320, box.Y * h / 180, box.Width * w / 320, box.Height * h / 180), 0);
    }

    internal static double White(Mat img, Rect rect)
    {
        if (!Inside(img, rect)) return 0;
        using var roi = new Mat(img, rect);
        using var mask = new Mat();
        Cv2.InRange(roi, new Scalar(171, 171, 171), Scalar.All(255), mask);
        return Cv2.CountNonZero(mask) / (double)roi.Total();
    }
    internal static bool Inside(Mat img, Rect r) => r.X >= 0 && r.Y >= 0 && r.Width > 0 && r.Height > 0 && r.Right <= img.Width && r.Bottom <= img.Height;
    internal static bool HasEdges(Mat img, Rect rect)
    {
        if (!Inside(img, rect)) return false;
        using var roi = new Mat(img, rect);
        using var grey = new Mat();
        Cv2.CvtColor(roi, grey, ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(grey, out var _, out var s);
        return s.Val0 > 13;
    }
    static Layout RoundOrPlay(Mat img, int gear)
    {
        double scale = Math.Min(1, 540d / img.Height);
        using var small = new Mat();
        Cv2.Resize(img, small, new Size(), scale, scale, InterpolationFlags.Linear);
        using var hsv = new Mat();
        Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
        using var saturated = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 116, 115), new Scalar(180, 255, 255), saturated);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 3));
        Cv2.MorphologyEx(saturated, saturated, MorphTypes.Close, kernel);
        Cv2.FindContours(saturated, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
        // A bright BGA can touch the header's narrow edge after downscaling and merge the
        // saturation contours. Also isolate the ROUND bar's red before checking its geometry.
        using var red = new Mat();
        Cv2.InRange(small, new Scalar(18, 0, 150), new Scalar(136, 100, 255), red);
        Cv2.FindContours(red, out Point[][] bars, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        int observedGear = LocateGear(small);
        int g = gear != 0 ? gear : observedGear;
        if (img.Width > img.Height && SummaryBars(small).Any())
            return new Layout(Screen.MatchResult, new Rect(0, 0, img.Width, img.Height), 0);
        var headers = contours.Concat(bars).Select(c => Cv2.BoundingRect(c)).Where(r => r.Width > small.Height * .12 && r.Width < small.Height * .72
            && r.Width >= 55 && r.Width > r.Height * 5.35 && r.Width < r.Height * 9.6).Distinct().OrderBy(r => Math.Abs((r.X + r.Width / 2d) / small.Width - (g == 2 ? .18 : .50)));
        Layout? panel = null;
        foreach (var head in headers)
        {
            double s = head.Width / 222d;
            int w = (int)Math.Round(228 * s / scale), h = (int)Math.Round(407 * s / scale);
            int x = Math.Max(0, (int)Math.Round((head.X - 3 * s) / scale)), y = Math.Max(0, (int)Math.Round((head.Y - 3 * s) / scale));
            if (x + w > img.Width + 0.025 * w || y + h > img.Height + .025 * h) continue;
            var frame = new Rect(x, y, Math.Min(w, img.Width - x), Math.Min(h, img.Height - y));
            var lay = new Layout(Screen.Round, frame, gear);
            if (!PanelFields(img,lay)) continue;
            if (panel is { } seen)
            {
                if (Math.Abs(seen.Frame.X - x) > w * .08 || Math.Abs(seen.Frame.Y - y) > h * .06)
                    return new Layout(Screen.Other, new Rect(0, 0, img.Width, img.Height), g);
                continue;
            }
            panel = lay with { Gear = g };
        }
        // The entire ROUND bar can disappear. Locate the SCORE LEAD disc and
        // verify the two chips, both name/score rows and the chart above it.
        if (panel == null)
            foreach (var candidate in DiscPanels(img,small,scale,g))
            {
                if (panel != null) return new Layout(Screen.Other,new Rect(0,0,img.Width,img.Height),g);
                panel = candidate;
            }
        if (panel != null) return panel.Value;
        return new Layout(Screen.Other, new Rect(0, 0, img.Width, img.Height), g) { ObservedGear = observedGear };
    }
    static bool PanelFields(Mat img, Layout lay) =>
        HasEdges(img,lay.Field(21,331,185,32)) && White(img,lay.Field(83,161,61,32)) >= .24 &&
        HasChip(img,lay.Field(89,341,50,20),false) && HasChip(img,lay.Field(88,374,52,23),true);

    static IEnumerable<Layout> DiscPanels(Mat img, Mat small, double scale, int gear)
    {
        using var mask = new Mat();
        Cv2.InRange(small,Scalar.All(180),Scalar.All(255),mask);
        Cv2.FindContours(mask,out Point[][] contours,out _,RetrievalModes.List,ContourApproximationModes.ApproxSimple);
        foreach (var contour in contours)
        {
            var r = Cv2.BoundingRect(contour);
            if (r.Width < small.Height*.08 || r.Width > small.Height*.26 ||
                Math.Abs(r.Width-r.Height) > r.Width*.06 || Cv2.ContourArea(contour)/(r.Width*r.Height) is < .69 or > .84)
                continue;
            // Refine at native resolution. A pixel at 540p can shift the OCR boxes several pixels.
            var area = new Rect((int)((r.X-2)/scale),(int)((r.Y-2)/scale),
                (int)((r.Width+4)/scale),(int)((r.Height+4)/scale));
            if (!Inside(img,area)) continue;
            using var crop = new Mat(img,area);
            using var white = new Mat();
            Cv2.InRange(crop,Scalar.All(180),Scalar.All(255),white);
            var disc = Cv2.BoundingRect(white);
            double cx = area.X+disc.X+disc.Width*.5, cy = area.Y+disc.Y+disc.Height*.5;
            foreach (var (diameter,centerY) in new[] { (96,200), (102,201) })
            {
                double s = (disc.Width+disc.Height)*.5/diameter;
                var rect = new Rect((int)Math.Round(cx-114*s),(int)Math.Round(cy-centerY*s),
                    (int)Math.Round(228*s),(int)Math.Round(407*s));
                if (!Inside(img,rect)) continue;
                var candidate = new Layout(Screen.Round,rect,gear);
                if (!PanelFields(img,candidate) || !HasChip(img,candidate.Field(92,347,44,9),false) ||
                    !HasChip(img,candidate.Field(92,381,44,10),true) || !HasEdges(img,candidate.Field(9,307,208,22)) ||
                    !HasEdges(img,candidate.Field(52,36,167,17)) || !HasEdges(img,candidate.Field(6,86,23,16))) continue;
                yield return candidate;
                break;
            }
        }
    }
    // The final scoreboard stacks wide ROUND banners over white song strips in the middle.
    internal static IEnumerable<Rect> SummaryBars(Mat img)
    {
        int half = Math.Min(img.Width / 2, img.Height / 4);
        var band = new Rect(img.Width / 2 - half, 0, half * 2, img.Height);
        using var center = new Mat(img, band);
        using var red = new Mat();
        Cv2.InRange(center, new Scalar(0, 0, 153), new Scalar(154, 122, 255), red);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Math.Max(3, img.Height / 90), 2));
        Cv2.MorphologyEx(red, red, MorphTypes.Close, kernel);
        Cv2.FindContours(red, out Point[][] bars, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var c in bars.Select(b => Cv2.BoundingRect(b)).OrderBy(b => b.Top))
        {
            if (c.Width < img.Height * .21 || c.Width > img.Height * .41 ||
                Math.Abs(c.X + c.Width / 2 - half) > img.Height * .035 ||
                c.Width < 8 * c.Height || c.Width > 15 * c.Height) continue;
            int h = (int)Math.Round(c.Width * 28d / 320);
            var header = new Rect(c.X + band.X, Math.Max(0, c.Y - 1), c.Width, h);
            if (White(img, new Rect(header.X, header.Bottom, c.Width, h)) > .38 &&
                White(img, header) > .032 && header.Top + c.Width * .64 < img.Height) yield return header;
        }
    }
    static bool HasChip(Mat img, Rect r, bool red)
    {
        if (!Inside(img, r)) return false;
        using var roi = new Mat(img, r);
        using var mask = new Mat();
        if (red) Cv2.InRange(roi, new Scalar(0, 0, 82), new Scalar(140, 81, 255), mask);
        else Cv2.InRange(roi, new Scalar(0, 120, 152), new Scalar(144, 255, 255), mask);
        return Cv2.CountNonZero(mask) > roi.Total() * .055;
    }
    // Search for two long vertical lane edges with a common horizontal judgement line in the lower third.
    internal static int LocateGear(Mat small)
    {
        int w = small.Width, h = small.Height;
        if (w < h) return 0;
        using var grey = new Mat();
        Cv2.CvtColor(small, grey, ColorConversionCodes.BGR2GRAY);
        using var grad = new Mat();
        Cv2.Sobel(grey, grad, MatType.CV_16S, 1, 0);
        Cv2.ConvertScaleAbs(grad, grad);
        Cv2.Threshold(grad, grad, 100, 255, ThresholdTypes.Binary);
        using var sums = new Mat();
        Cv2.Reduce(grad, sums, ReduceDimension.Row, ReduceTypes.Avg, MatType.CV_32F);
        var peaks = Enumerable.Range(0, w).Where(x => sums.At<float>(0, x) > 70).OrderByDescending(x => sums.At<float>(0, x)).Take(32).ToList();
        if (peaks.Count < 2) return 0;
        Cv2.Sobel(grey, grad, MatType.CV_16S, 0, 1);
        Cv2.ConvertScaleAbs(grad, grad);
        double best = 0;
        int result = 0;
        foreach (int a in peaks) foreach (int b in peaks)
        {
            if (b - a < h * .26 || b - a > h * .78) continue;
            using var box = new Mat(grad, new Rect(a, h * 2 / 3, b - a, h / 4));
            using var rows = new Mat();
            Cv2.Reduce(box, rows, ReduceDimension.Column, ReduceTypes.Avg, MatType.CV_32F);
            Cv2.MinMaxLoc(rows, out double _, out double edge);
            var rank = sums.At<float>(0, a) + sums.At<float>(0, b) + edge;
            if (edge < 90 || rank <= best) continue;
            best = rank;
            var mid = (a + b) / 2d / w;
            result = mid < .365 ? 1 : mid > .635 ? 3 : 2;
        }
        return result;
    }
}
