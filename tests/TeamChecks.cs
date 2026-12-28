using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    // Exercise the actual OCR models without shipping anyone's profile or screenshots.
    static Mat TeamSample(int width, int seat, string scene)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(width/2560d,width/2560d));
            void Box(Brush b,int x,int top,int w,int h) => dc.DrawRectangle(b,null,new System.Windows.Rect(x,top,w,h));
            void Line(string text,int x,int top,int w,int h,Brush? b=null) => Label(dc,text,x,top,w,h,b ?? Brushes.White);
            Box(Brushes.Black,0,0,2560,1440);
            foreach (var (x,w) in new[] { (1753,53),(1982,32),(2241,53) })
                Box(Brushes.LightGray,x,1376,w,32);
            Line("Space",1758,1385,43,17,Brushes.Black);
            Line("F9",1989,1385,18,14,Brushes.Black);
            Box(Brushes.Black,2272,1385,3,11);
            Box(Brushes.Black,2260,1393,14,3);
            for (int i=0;i<8;i++) Box(Brushes.Black,2257+i,1394-i*2/3,1,1+i*2/3*2);
            Line("VICTORY",212,116,412,80);
            Box(Brushes.Gray,1600,106,120,120);
            Box(Brushes.Blue,1620,146,60,60);
            Line("Zero to the hunnit",1740,132,301,28);
            Line("SiNA",1740,175,66,21);
            Box(Brushes.Gold,568,406,696,9);
            if (scene != "unrelated") Box(scene == "combo" ? Brushes.DarkTurquoise : Brushes.DeepPink,1291,406,696,9);
            Line("999999",844,440,224,50);
            Line("988888",1560,440,224,50);
            void Tag(int cy)
            {
                int x = seat == 0 ? 142 : 135;
                Box(Brushes.Gold,x,cy-13,61,26);
                Line("YOU",x+5,cy-8,47,16,Brushes.Black);
            }
            int y = 616 + seat * 120;
            if (scene != "missing") Tag(y);
            if (scene == "duplicate") Tag(y-120);
            Line("PLAYER",377,y-34,91,20);
            bool combo = scene is "combo" or "no-badge";
            Line(combo ? "6" : "5",790,y-29,38,58,Brushes.DeepSkyBlue);
            if (combo) Line("HARD",1015,y-10,72,20,Brushes.Orange);
            else Line("SC",1036,y-10,30,20,Brushes.HotPink);
            Line(combo ? "0" : "3",1715,y-22,21,28,Brushes.Tomato);
            if (scene == "combo")
            {
                Box(Brushes.Blue,1287,y-6,55,56);
                Line("MAX",1290,y+1,49,18);
                Line("COMBO",1290,y+24,49,18);
            }
            Line("98.61%",1877,y-21,130,28,Brushes.HotPink);
            Line(scene == "mismatch" ? "999999" : "986178",2110,y-25,181,40);
            if (scene == "observe")
            {
                Box(Brushes.Black,750,y-53,1540,110);
                Line("NOT PLAYING",978,y-20,148,27);
                Line("0.00%",1877,y-21,102,28);
                Line("0",2258,y-25,32,40);
            }
            dc.Pop();
        }
        var surface = new RenderTargetBitmap(width,width*9/16,96,96,PixelFormats.Pbgra32);
        surface.Render(v);
        using var pixels = new Mat(surface.PixelHeight,width,MatType.CV_8UC4);
        surface.CopyPixels(Int32Rect.Empty,pixels.Data,checked((int)(pixels.Total()*4)),width*4);
        return pixels.CvtColor(ColorConversionCodes.BGRA2BGR);
    }

    static int TeamChecks()
    {
        using var engine = new Analyzer();
        var db = Catalog.Load();
        var cfg = new Preferences { UserNo = 7, GameNick = "PLAYER", Side = 2 };
        foreach (int width in new[]{1280,1920,2560})
        {
            using var sample = TeamSample(width,width == 1280 ? 0 : width == 1920 ? 2 : 5,"active");
            var a = engine.Read(sample,db,cfg);
            Check(a.Layout.Kind == Screen.Team && a.Layout.IsResult && new Capture.Feed(0,"",Layout:a.Layout).ShortcutScreen,"team layout");
            using var gate = new ResultStability();
            Check(gate.Waiting(sample,a.Layout,0,out _) && !gate.Waiting(sample,a.Layout,40,out _),"team waits for stable pair");
            using var hidden = sample.Clone();
            Cv2.Rectangle(hidden,a.Layout.Field(1980,1374,36,36),Scalar.Black,-1);
            Check(gate.Waiting(hidden,a.Layout,80,out _) && gate.Waiting(sample,a.Layout,120,out _),"missing F9 resets pair");
            var p = a.Result ?? throw new InvalidOperationException($"team {width} {a.Detail}");
            Check(p is { Title:461, Button:5, Pattern:"SC", Judge:"NM", Breaks:3, Mc:false, Raw:986178, Rate:9861, Category:"팀 매치" }
                && p.CanAuto(cfg) && p.Complete(db),$"team {width} {a.Detail} {p.Left} {p.Reason}");
            var tracker = new Tracker();
            var play = Enumerable.Range(0,6).SelectMany(i => tracker.Observe(a.Layout,p,i*180)).Single();
            Check(!(play with { Judge="HD" }).CanAuto(cfg),"team only permits normal judgement");
            var shortcut = tracker.ClaimResult(a.Layout,play,SelectionScore.FromResult(play,cfg,db));
            Check(shortcut.Automatic && shortcut.ResultId == play.Id,"team shortcut uses automatic record");
            if (width != 1920) continue;
            var manual = new Tracker();
            Check(manual.Observe(a.Layout,p,0).Count == 0,"team waits for agreement");
            var claim = manual.ClaimResult(a.Layout,p,SelectionScore.FromResult(p,cfg,db));
            Check(!claim.Automatic && claim.ResultId == p.Id && manual.Observe(a.Layout,p,180).Count == 0 &&
                manual.Flush() == null,"team shortcut before automatic result does not create a play");
            var folder = Scratch();
            try
            {
                using var store = new Store(folder);
                store.Settings = cfg;
                Check(store.Save(play,db,false,true,visibleResult:true)?.Status == States.Pending,"team queued");
                Check(store.Save(play with { Id="duplicate" },db,false,true,visibleResult:true) == null &&
                    store.Counts(cfg.Profile).Pending == 1,"one team upload");
            }
            finally { Clean(folder); }
            var other = cfg with { GameNick = "OTHER" };
            var mismatch = engine.Read(sample,db,other).Result!;
            Check(!mismatch.IdentitySeen && !mismatch.CanAuto(other),"wrong team player");
            Throws<InvalidDataException>(() => SelectionScore.FromResult(mismatch,other,db));
        }
        foreach (var scene in new[]{"missing","duplicate","observe","unrelated","mismatch","no-badge","combo"})
        {
            using var sample = TeamSample(1920,4,scene);
            var a = engine.Read(sample,db,cfg);
            if (scene == "combo")
                Check(a.Result is { Button:6, Pattern:"HD", Judge:"NM", Breaks:0, Mc:true } && a.Result.CanAuto(cfg),
                    $"team MC with HARD chart, normal judgement {a.Detail} {a.Result?.Reason}");
            else if (scene is "mismatch" or "no-badge")
            {
                Check(a.Result is { Trusted:false } && !a.Result.CanAuto(cfg) &&
                    (scene != "no-badge" || a.Result is { Breaks:0, Mc:null }),scene);
                Throws<InvalidDataException>(() => SelectionScore.FromResult(a.Result!,cfg,db));
            }
            else Check(a.Result == null && (a.Layout.Kind == Screen.Team) == (scene != "unrelated"),scene);
        }
        Console.WriteLine($"Team OCR, identity, shortcut and queue checks: {assertions}");
        return 0;
    }
}
