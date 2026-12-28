using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;
using Rect = System.Windows.Rect;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;
internal static partial class Program
{
    // Test geometry and real OCR with artificial text, not recordings of players.
    static Mat BoardSample(int width, int position, string judge, bool summary,int round = 1,bool noBreak = false,bool stop = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(width/1920d,width/1920d));
            void Box(Brush b,double x,double y,double w,double h) => dc.DrawRectangle(b,null,new Rect(x,y,w,h));
            void Line(string text,double x,double y,double w,double h,Brush? brush=null) =>
                Label(dc,text,x,y,w,h,brush ?? Brushes.White);
            var red = new SolidColorBrush(Color.FromRgb(221,34,65));
            Box(Brushes.Black,0,0,1920,1080);
            if (summary)
            {
                dc.PushTransform(new TranslateTransform(800,200));
                for(int i = stop ? 2 : 1; i<=round; i++)
                {
                    dc.PushTransform(new TranslateTransform(0,300*(i-1)));
                    Box(red,0,0,320,28);
                    Line($"ROUND {i}",112,6,96,16);
                    Box(Brushes.White,0,28,320,28);
                    Line(stop ? "STOP" : "DIE IN",131,34,58,15,Brushes.Black);
                    Line(stop ? "4B" : "6B",103,175,22,15);
                    Line(stop ? "HD" : "SC",166,175,24,15);
                    Line(stop ? "992985" : "932615",-134,120,168,33);
                    Line(stop ? "980093" : "916564",285,120,168,33);
                    dc.Pop();
                }
            }
            else
            {
                dc.PushTransform(new TranslateTransform(position switch { 1=>100,2=>732,_=>1364 },130));
                dc.PushTransform(new ScaleTransform(2,2));
                Box(new SolidColorBrush(Color.FromRgb(10,20,37)),0,0,228,407);
                if (round >= 0) Box(red,3,3,222,31);
                if (round > 0) Line($"ROUND {round}",67,10,94,16);
                Line("DIE IN",54,39,34,10);
                Line("TAK, Sobrem",54,55,64,9);
                Line("6B",8,89,17,10);
                Line("SC",182,89,16,10,Brushes.DeepPink);
                dc.DrawEllipse(Brushes.White,null,new System.Windows.Point(114,201),51,51);
                Line("SCORE LEAD",87,174,54,8,Brushes.Gray);
                Line("16051",80,192,68,23,Brushes.DeepSkyBlue);
                Box(new LinearGradientBrush(Color.FromRgb(16,29,44),Color.FromRgb(9,18,35),90),36,281,157,24);
                if (judge is "bright" or "covered" or "letters")
                    Box(new LinearGradientBrush(Color.FromRgb(105,140,85),Color.FromRgb(150,150,150),0),36,281,157,24);
                if (judge=="covered") Box(Brushes.LightGray,64,287,100,16);
                if (judge=="letters") Line("MAX JUDG",71,291,62,8);
                if (judge is "MX" or "HD")
                {
                    Box(judge=="HD" ? red : Brushes.Purple,65,288,98,14);
                    Line((judge=="HD" ? "HARD" : "MAX")+" JUDGEMENT",71,291,86,8);
                }
                else if (judge=="masked") Box(Brushes.Black,64,287,100,16);
                Line("PLAYER",24,312,55,11);
                Line("RIVAL",146,312,42,11);
                Box(Brushes.Gold,92,344,44,12);
                Box(red,92,378,44,12);
                Line("93.26%",25,344,53,12,Brushes.Gold);
                Line("91.65%",153,344,53,12,Brushes.Gold);
                Line(noBreak ? "0" : "1",48,378,8,12,Brushes.Red);
                Line("3",169,378,8,12,Brushes.Red);
                dc.Pop();
            }
            dc.Pop(); dc.Pop();
        }
        var canvas = new RenderTargetBitmap(width,width*9/16,96,96,PixelFormats.Pbgra32);
        canvas.Render(visual);
        using var pixels = new Mat(canvas.PixelHeight,width,MatType.CV_8UC4);
        canvas.CopyPixels(Int32Rect.Empty,pixels.Data,checked((int)pixels.Total()*4),width*4);
        return pixels.CvtColor(ColorConversionCodes.BGRA2BGR);
    }

    static void RoundCacheChecks(Analyzer live,Catalog db,Preferences cfg)
    {
        using var reference = new Analyzer();
        live.SetLiveCache(true);
        Play Compare(Mat frame,Preferences preferences)
        {
            var before = reference.Read(frame,db,preferences);
            var after = live.Read(frame,db,preferences);
            var a = before.Result!;
            var b = after.Result!;
            Check(before.Layout.Kind == Screen.Round && before.Layout == after.Layout &&
                a == (b with { Id=a.Id,At=a.At }) && before.Detail == after.Detail &&
                before.Regions.SequenceEqual(after.Regions),"cached and uncached round evidence must match");
            return b;
        }

        using var normal = BoardSample(1920,2,"HD",false,noBreak:true);
        var left = cfg with { Gear=1 };
        Check(Compare(normal,left) is { Breaks:0, Ended:false, Round:1, Judge:"HD" },"pre-finish");
        // Keep the scoreboard unchanged. Only the verified player's lane flashes.
        using var finish = normal.Clone();
        Cv2.Rectangle(finish,new OpenCvSharp.Rect(286,238,80,44),Scalar.Yellow,-1);
        Cv2.Rectangle(finish,new OpenCvSharp.Rect(210,288,232,215),Scalar.Cyan,-1);
        Cv2.Rectangle(finish,new OpenCvSharp.Rect(222,361,205,82),Scalar.White,-1);
        Check(Compare(finish,left) is { Ended:true, Mc:true },"one-frame finish outside the panel");
        Check(!Compare(normal,left).Ended,"finish does not leak into next frame");
        Check(!Compare(finish,left with { Gear=3 }).Ended,"opponent's lane");
        Check(Compare(normal,left with { GameNick="RIVAL" }) is { Side:2,Breaks:3 },"resolve identity again");
        using var changed = BoardSample(1920,2,"MX",false,2);
        Check(Compare(changed,left) is { Breaks:1, Ended:false, Round:2, Judge:"MX" },"changed round, judgement and BREAK");
        using var blank = BoardSample(1920,2,"masked",false,-1);
        Check(Compare(blank,left) is { Round:null, Judge:null },"missing header and badge");
        live.SetLiveCache(false);
        Console.WriteLine("PASS round cache parity and single-frame finish");
    }

    static int BattleOcr()
    {
        using var engine = new Analyzer();
        var cfg = new Preferences { UserNo=7,GameNick="PLAYER" };
        var db = Catalog.Load();
        RoundCacheChecks(engine,db,cfg);
        int passed=0, total=0;
        foreach(int width in new[] {1280,1920,2560})
        {
            using var final = BoardSample(width,2,"",true);
            engine.SetLiveCache(false);
            var summary = engine.Read(final,db,cfg);
            engine.SetLiveCache(true);
            var row = summary.Result;
            Console.WriteLine($"summary {width}: {summary.Detail} {row?.ChartLabel} chart={row?.ChartSeen}");
            foreach(var (pos,judge) in new[] { (1,"HD"),(2,"MX"),(3,"NM"),(2,"masked"),
                (1,"bright"),(1,"covered"),(1,"letters"),(1,"blank"),(2,"no-bar"),(3,"no-bar") })
            {
                total++;
                int round=judge switch { "blank"=>0,"no-bar"=>-1,_=>1 };
                using var img = BoardSample(width,pos,judge,false,round);
                var match = engine.Read(img,db,cfg);
                var p = match.Result;
                var tracker = new Tracker();
                tracker.Context("ladder",0); tracker.Context("ladder",500);
                // Replay the OCR output to exercise the vote thresholds independently of frame timing.
                for(int i=0;i<5;i++) tracker.Observe(match.Layout,p,1000+i*260);
                tracker.ObserveSummary(summary.Layout,summary.Rounds ?? [],2400);
                var saved = tracker.ObserveSummary(summary.Layout,summary.Rounds ?? [],2700).SingleOrDefault();
                string? expected = judge switch { "bright" or "blank" or "no-bar" => "NM", "masked" or "covered" or "letters" => null, _ => judge };
                if (saved is { Rate:9326,Breaks:1,Mc:false,Side:1,ResultsMatched:true } &&
                    (round > 0 || p?.Round == null && saved.Round == 1) &&
                    saved.Judge == expected && (expected==null ? !saved.Trusted : saved.CanAuto(cfg))) passed++;
                else Console.WriteLine($"Mismatch {width} {judge} {match.Layout.Frame.X}/{match.Layout.Frame.Y} {match.Layout.Frame.Width}x{match.Layout.Frame.Height} {match.Detail} brk={p?.Left?.Breaks}/{p?.Right?.Breaks} lead={p?.Lead}/{p?.Leader} gap={p?.CleanGap} chart={p?.ChartSeen} side={p?.Side} {saved?.Reason}");
            }
        }
        Console.WriteLine($"OCR panel and cumulative scores {passed}/{total}");
        return passed==total ? 0 : 1;
    }
}
