using OpenCvSharp;

namespace VTrack.Recognition;

// One instance per live capture stream. A stored original has no temporal evidence.
internal sealed class ResultStability : IDisposable
{
    Layout previous;
    long at;
    int? seat;
    bool controls;
    public bool HasControls => patches != null && controls;
    Mat? candidate;
    List<Patch>? patches;
    readonly record struct Patch(byte[] Pixels,int Width,double Sharpness);

    public void Reset()
    {
        candidate?.Dispose();
        candidate = null;
        patches = null;
    }

    public void Dispose() => Reset();

    // Transfer the retained frame only once. Later comparisons keep the small
    // measurements, never a second OCR vote for an already delivered picture.
    public bool Waiting(Mat image,Layout layout,long now,out Mat? sharper)
    {
        sharper = null;
        if (!Layout.SingleResult(layout.Kind)) { Reset(); return false; }
        int? row = layout.Kind == Screen.Team ? LayoutFinder.TeamRow(image,layout) : null;
        if (layout.Kind == Screen.Team && row == null)
        {
            Reset();
            return true;
        }
        // The detected YOU centroid can move a pixel when the gold border fades.
        if (patches != null && row is int y && seat is int last && Math.Abs(y-last)<=2) row = last;
        bool footer = ResultFooter.Match(image,layout);
        var current = Measure(image,layout,row);
        bool stable = patches != null && previous == layout && seat == row && footer == controls &&
            now-at is > 0 and <= 300 && current.Zip(patches,Similar).All(same => same);
        if (stable && candidate != null && patches!.Sum(p=>p.Sharpness) > current.Sum(p=>p.Sharpness)*1.02)
        {
            sharper = candidate;
            candidate = null;
        }
        candidate?.Dispose();
        // A second OpenCV header shares the captured pixels while the waiting
        // notification is in the channel. Capture backends return owned frames.
        candidate = stable ? null : new Mat(image,new Rect(0,0,image.Width,image.Height));
        previous = layout;
        controls = footer;
        at = now;
        seat = row;
        patches = current;
        return !stable;
    }

    static List<Patch> Measure(Mat image,Layout r,int? row)
    {
        var result = new List<Patch>(12);
        double gain = ResultLight.Gain(image,r);
        void Add(int x,int y,int w,int h,int offset=0)
        {
            var rect = r.Field(x,y,w,h);
            rect.X += offset;
            using var field = new Mat(image,rect);
            using var gray = field.CvtColor(ColorConversionCodes.BGR2GRAY);
            int width = w/2;
            using var small = gray.Resize(new Size(width,h/2),0,0,InterpolationFlags.Area);
            if (gain > 1) small.ConvertTo(small,-1,gain);
            small.GetArray(out byte[] pixels);
            // Measure edge energy separately per field so a large score doesn't
            // drown out the smaller nickname or jacket.
            long energy = 0;
            for (int i=width;i<pixels.Length;i++)
            {
                int dy = pixels[i]-pixels[i-width];
                int dx = i%width == 0 ? 0 : pixels[i]-pixels[i-1];
                energy += dx*dx+dy*dy;
            }
            result.Add(new Patch(pixels,width,Math.Sqrt((double)energy/pixels.Length)));
        }
        void Panel(int cx)
        {
            Add(cx-123,241,304,30);
            Add(cx-221,1002,439,96);
            Add(cx-100,896,200,46);
            Add(cx+154,336,121,47);
        }
        if (row is int y)
        {
            Add(1732,124,615,45);
            Add(1599,107,120,120);
            Add(373,y-40,330,28);
            Add(2035,y-36,265,57);
            Add(1865,y-30,172,44);
            Add(1705,y-31,107,44);
        }
        else
        {
            Add(1030,16,760,50);
            Add(940,19,80,80);
            if (r.Kind == Screen.Freestyle)
            {
                Add(2120,37,250,26,r.Edge);
                Add(1970,296,302,46,r.Edge);
                Add(1032,945,498,124);
                Add(1176,806,207,47);
                Add(1438,229,119,46);
            }
            else if (r.Kind == Screen.OpenGroup) Panel(490);
            else { Panel(626); Panel(1933); }
        }
        return result;
    }

    static bool Similar(Patch a,Patch b)
    {
        // Test local blocks as well as the entire field. A short flash on one
        // character can be almost invisible in the average of a long title.
        int width = a.Width, height = a.Pixels.Length/width;
        int sum = 0, changed = 0;
        for (int y=0;y<height;y+=16)
        for (int x=0;x<width;x+=24)
        {
            int local = 0;
            for (int j=y;j<Math.Min(y+16,height);j++)
            for (int i=j*width+x;i<j*width+Math.Min(x+24,width);i++)
            {
                int delta = Math.Abs(a.Pixels[i]-b.Pixels[i]);
                sum += delta;
                if (delta>24) local++;
            }
            if (local>48) return false;
            changed += local;
        }
        return sum <= 7*a.Pixels.Length && changed <= .045*a.Pixels.Length;
    }
}
