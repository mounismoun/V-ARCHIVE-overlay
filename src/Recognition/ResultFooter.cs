using OpenCvSharp;

namespace VTrack.Recognition;

internal static class ResultFooter
{
    // Hand-drawn strokes in 1440p coordinates. Match only the ink and its immediate
    // surround so an empty keycap or a bright band cannot dominate correlation.
    static readonly Mat Enter = Glyph(53, m =>
    {
        Cv2.FillConvexPoly(m, [new Point(16,18),new Point(23,13),new Point(23,23)], Scalar.Black);
        Cv2.Rectangle(m,new Rect(22,17,12,3),Scalar.Black,-1);
        Cv2.Rectangle(m,new Rect(31,9,3,10),Scalar.Black,-1);
    });
    static readonly Mat F9 = Glyph(32,m => Letters(m,7,9,18,14,
        "1111.01110","1100.11011","1100.11011","1111.01111","1100.00011","1100.00011","1100.01110"));
    static readonly Mat Space = Glyph(53,m => Letters(m,5,9,43,17,
        "01111.00000.00000.0000.00000",
        "11000.00000.00000.0000.00000",
        "11000.11110.11110.0111.01110",
        "01110.11011.00011.1100.11011",
        "00011.11011.01111.1100.11111",
        "00011.11011.11011.1100.11000",
        "11110.11110.01111.0111.01111",
        "00000.11000.00000.0000.00000",
        "00000.11000.00000.0000.00000"));

    static void Letters(Mat m,int x,int y,int w,int h,params string[] rows)
    {
        using var bits = new Mat(rows.Length,rows[0].Length,MatType.CV_8UC1);
        for (int i=0;i<rows.Length;i++)
            for (int j=0;j<rows[i].Length;j++)
                bits.Set(i,j,rows[i][j]=='1' ? (byte)0 : (byte)255);
        using var roi = new Mat(m,new Rect(x,y,w,h));
        Cv2.Resize(bits,roi,roi.Size());
    }

    static Mat Glyph(int width,Action<Mat> draw)
    {
        using var m = new Mat(32,width,MatType.CV_8UC1,Scalar.White);
        draw(m);
        using var center = new Mat(m,new Rect(4,4,width-8,24));
        return center.GaussianBlur(new Size(5,5),1);
    }

    public static bool Match(Mat img,Layout layout)
    {
        if (!Layout.SingleResult(layout.Kind)) return false;
        bool free = layout.Kind == Screen.Freestyle;
        int x = layout.Kind == Screen.Team ? 1753 : 1859;
        int slide = free ? 28 : 0;

        bool Key(int left,Mat template,int offset,ref int? row)
        {
            int width = template.Width+8;
            var rect = layout.Field(left,1372,width,40+slide);
            rect.X += offset;
            if (rect.Left<0 || rect.Right>img.Width || rect.Top<0 || rect.Bottom>img.Height) return false;
            using var crop = new Mat(img,rect);
            using var gray = crop.CvtColor(ColorConversionCodes.BGR2GRAY);
            using var key = gray.Resize(new Size(width,40+slide));
            Cv2.GaussianBlur(key,key,new Size(5,5),.85);
            using var scores = key.MatchTemplate(template,TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(scores,out _,out double score,out _,out Point loc);
            if (score < .52 || Math.Abs(loc.X-4)>3 || loc.Y < 5 || loc.Y>11+slide ||
                row.HasValue && Math.Abs(loc.Y-row.Value)>3) return false;
            using var glyph = new Mat(key,new Rect(loc,template.Size()));
            using var above = new Mat(key,new Rect(2,Math.Max(0,loc.Y-8),width-4,2));
            Cv2.MeanStdDev(glyph,out var mean,out var sd);
            if (sd.Val0 < 16 || mean.Val0 < 80 || mean.Val0 - above.Mean().Val0 < 40) return false;
            row ??= loc.Y;
            return true;
        }
        bool Strip(int offset)
        {
            int? row = null;
            return Key(free ? 2379 : x+488,Enter,offset,ref row) &&
                Key(free ? 2139 : x+229,F9,offset,ref row) &&
                (free || Key(x,Space,offset,ref row));
        }
        return Strip(0) || layout.Edge != 0 && Strip(layout.Edge);
    }
}
