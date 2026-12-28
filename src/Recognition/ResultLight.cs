using OpenCvSharp;

namespace VTrack.Recognition;

// Estimate the fade from the white score glyphs, independent of BGA and FPS counters.
// During layout search sample only tiny regions. Correct the full OCR input only
// after a result has been located, leaving the stored capture unchanged.
internal static class ResultLight
{
    internal static unsafe double Gain(Mat image, Rect box, int coverageDivisor = 25)
    {
        if (!LayoutFinder.Inside(image,box) || image.Type()!=MatType.CV_8UC3) return 1;
        Span<int> histogram = stackalloc int[256];
        histogram.Clear();
        int stepX = Math.Max(1,box.Width/80), stepY = Math.Max(1,box.Height/20);
        int total = 0;
        for (int y=box.Y;y<box.Bottom;y+=stepY)
        {
            byte* row = (byte*)image.Ptr(y);
            for (int x=box.X;x<box.Right;x+=stepX)
            {
                byte* p = row + x*3;
                int min = Math.Min(p[0],Math.Min(p[1],p[2]));
                int max = Math.Max(p[0],Math.Max(p[1],p[2]));
                if (max-min <= 14) histogram[min]++;
                total++;
            }
        }
        int bright = 0;
        for (int i=255;i>=78;i--)
        {
            bright += histogram[i];
            if (bright*coverageDivisor >= total) return i >= 230 ? 1 : 255d/i;
        }
        return 1;
    }

    // Before locating the panel, sample the brightest neutral 0.2% of the
    // preview. The lead disc and the final table's white title bars exceed that.
    internal static double MatchGain(Mat image) => Gain(image,new Rect(0,0,image.Width,image.Height),500);

    internal static double Gain(Mat image,Layout layout) => layout.Kind switch
    {
        Screen.Round => Gain(image,layout.Field(83,161,61,32)),
        Screen.MatchResult => MatchGain(image),
        Screen.Freestyle => Gain(image,layout.Field(1044,950,472,110)),
        Screen.OpenGroup => Gain(image,layout.Field(292,1007,396,85)),
        Screen.OpenDuel => Gain(image,layout.Field(428,1007,396,85)),
        Screen.Team => Gain(image,layout.Field(210,105,440,104)),
        _ => 1
    };

    internal static Mat? Correct(Mat image,Layout layout)
    {
        double gain = Gain(image,layout);
        if (gain == 1) return null;
        return image.ConvertScaleAbs(gain,0);
    }
}
