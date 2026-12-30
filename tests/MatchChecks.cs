using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Capture;
using VTrack.Storage;
using VTrack.Ui;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;
internal static partial class Program
{
    static void MatchChecks(Play sample)
    {
        var cfg = new Preferences { UserNo = 7, GameNick = "test" };
        foreach (var kind in new[] { Screen.Round, Screen.MatchResult })
        {
            Check(MonitorLoop.CanReadCaptured(kind,1,2,cfg,cfg),"process queued match frame after blur");
            Check(!MonitorLoop.CanReadCaptured(kind,1,2,cfg,cfg with { UserNo=8 }) &&
                !MonitorLoop.CanReadCaptured(kind,1,2,cfg,cfg with { GameNick="other" }) &&
                !MonitorLoop.CanReadCaptured(kind,1,2,cfg,cfg with { Gear=2 }),"reject stale match evidence");
        }
        Check(!MonitorLoop.CanReadCaptured(Screen.Select,1,2,cfg,cfg),"no shortcut while unfocused");
        var blank = new Tracker();
        var result = new Layout(Screen.Freestyle, new(0, 0, 1920, 1080), 0);
        var other = new Layout(Screen.Other, default, 0);
        var board = new Layout(Screen.Round, new(400, 140, 228, 407), 1);
        var summary = new Layout(Screen.MatchResult, new(0, 0, 1920, 1080), 0);
        using (var menu = new Mat(1440,2560,MatType.CV_8UC3,Scalar.All(12)))
        {
            // A monochrome selection banner and a covered top-left corner.
            foreach (var box in new[] {new Rect(12,12,380,120), new Rect(125,175,70,94),
                new Rect(108,1357,59,32), new Rect(323,1357,59,32), new Rect(727,218,52,32),
                new Rect(744,1069,52,32), new Rect(949,711,40,80)})
                Cv2.Rectangle(menu,box,Scalar.All(210),-1);
            Check(LayoutFinder.Find(menu).Kind == Screen.Select,"selection ignores animated banner and corner");
            Cv2.Rectangle(menu,new Rect(741,1065,60,40),Scalar.All(0),-1);
            Check(LayoutFinder.Find(menu).Kind != Screen.Select,"require selection controls");
        }
        using (var bga = new Mat(1440,2560,MatType.CV_8UC3,Scalar.All(12)))
        {
            foreach (var box in new[] {new Rect(1186,806,188,47),new Rect(1044,950,472,110),
                new Rect(102,38,72,90),new Rect(124,314,110,37),new Rect(1045,907,60,40),new Rect(938,108,60,38)})
                Cv2.Rectangle(bga,box,Scalar.All(240),-1);
            Check(LayoutFinder.Find(bga).Kind != Screen.Freestyle,"bright BGA without BREAK is not a result");
            // A red effect plus bright regions fools the coarse layout search even
            // on two identical frames. It must not enable the pre-OCR message.
            Cv2.Rectangle(bga,new Rect(1460,239,30,30),Scalar.Red,-1);
            var falseResult = LayoutFinder.Find(bga);
            using var gate = new ResultStability();
            Check(falseResult.Kind==Screen.Freestyle && gate.Waiting(bga,falseResult,0,out _) &&
                !gate.Waiting(bga,falseResult,40,out _),"reproduce a stable false result");
            Check(ResultView.Observe(null,falseResult.Kind,gate.HasControls)==null,"no progress for a BGA lookalike");
        }
        blank.Observe(result, new Play { Judge = "NM" }, 0);
        blank.Observe(other, null, 300);
        Check(blank.Observe(other, null, 1750).Count == 0, "ignore invalid splash");
        Check(blank.Observe(board, new Play { Left = new("",null,null) }, 2200, true).Count == 0, "ignore empty round");
        Play start = sample with { Side = 1, Round = 1, Judge = "HD", Ended = false, Trusted = false,
            Left = new("me", 9957, 1), Right = new("other", 9997, 0), Breaks = 1, Mc = false };
        var t = new Tracker();
        for (int i = 0; i < 16; i++) Check(t.Observe(board, start, 600 * i).Count == 0, "rest is not song end");
        t.Observe(other, null, 9600);
        Check(t.Observe(other, null, 11000).Count == 0, "temporary loss kept in memory");
        var late = start with { Rate = 9910, Left = new("me",9910,2), Breaks = 2 };
        t.Observe(board, late, 11300);
        t.Observe(board, late with { Rate = null, Judge = null, Left = new("",null,null), Side = 0 }, 11500);
        Check(t.Current?.Left?.Rate == 9910 && t.Current.Judge == "HD", "preserve last valid values");
        var row = start with { Rate = null, Judge = null, Left = new("",null,null,Raw:991088), Right = new("",null,null,Raw:999750), Side = 0, Ended = true, Mc = null };
        Check(t.ObserveSummary(summary,[row],11800,false).Count == 0, "two summary reads");
        var final = t.ObserveSummary(summary,[row],12150,false).Single();
        Check(final is { Rate: 9910, Judge: "HD", Side: 1, Breaks: 2, Mc: false, Ended: true, Trusted: false }, "ordinary non-MC finish");
        Check(t.ObserveSummary(summary,[row],12600,false).Count == 0 && t.Flush() == null, "no duplicate");
        var noPanel = new Tracker();
        noPanel.ObserveSummary(summary,[row],100,false);
        Check(noPanel.ObserveSummary(summary,[row],600,false).Count == 0 && noPanel.MissingRoundData, "raw alone cannot establish rate");
        var two = new Tracker();
        two.Observe(board, start, 100);
        var next = start with { Round = 2, Title = 81, Judge = "MX" };
        Check(two.Observe(board,next,700).Count == 0 && two.Current?.Round == 1, "ignore single changed round");
        two.Observe(board,start,900);
        two.Observe(other,null,1000);
        Check(two.Observe(other,null,6500).Count==0, "loading alone is inconclusive");
        Check(two.Observe(board,next,8000).Count == 0, "require consecutive round readings");
        Check(two.Observe(board,next,8500).Count == 0 && two.Current?.Round == 2, "advance without duplicating unresolved play");
        Check(two.Current?.Judge == "MX" && two.Flush()==null, "judge isolated per round");
        var mismatch = Tracker.MergeRound(start,row);
        Check(mismatch.Rate == start.Rate && mismatch.Reason.Contains("불일치"),"do not overwrite rate with raw");
        var filter = new GearFilter();
        foreach (var g in new[] { 1,2,1,0,1,2,3,1 }) Check(filter.Read(g) == 0, "ignore gear jitter");
        filter.Read(1);
        Check(filter.Read(1) == 1 && filter.Read(0) == 1 && filter.Read(3) == 1, "gear debounce");
        Rect? first = null;
        int? locked = null;
        foreach (int g in new[] { 0,1,2,1,3,1,0 })
        {
            var pos = Overlay.Position(new Rect(0,0,2560,1440),new Preferences { Corner = 0 },96,board with { Gear = g },ref locked);
            first ??= pos;
            Check(pos == first && pos.X == 16, "fixed overlay corner");
        }
        var progress = new ResultProgress(7,new ResultView(Screen.OpenGroup),150,false);
        Check(progress.Visible(7,150) && !progress.Visible(9,160) && !progress.Visible(7,5150),
            "reading progress belongs to one profile and expires");
        Check(progress.Body.Contains("Enter") && !(progress with { Checking=true }).Body.Contains("Enter"),
            "no early exit advice while comparing additional frames");
        foreach (var kind in new[] { Screen.Select, Screen.Other, Screen.Round, Screen.Loading })
        {
            var view = ResultView.Observe(null,Screen.OpenGroup,true)!;
            var live = progress with { View=view };
            Check(view!=null && ResultView.Observe(view,Screen.OpenGroup,true)==view && live.Visible(7,151),
                "keep the same visible result while reading");
            Check(ResultView.Observe(view,kind,true)==null && !live.Visible(7,152) &&
                !(live with { Checking=true }).Visible(7,152),"screen exit hides queued and current HUD");
            Check(ResultView.Observe(null,Screen.OpenGroup,true)!=view && !live.Visible(7,153),
                "same mode cannot revive old progress");
        }
        var hud = new ResultStatus();
        var queued = new LedgerRow(sample,States.Pending,"");
        hud.Saved(queued, 50);
        hud.Refresh(queued with { Status = States.Posted },7300);
        Check(hud.Visible(7400) && hud.Current!.Status == States.Posted && !hud.Visible(8100),"update within fixed duration");
        hud.Saved(queued,9000);
        var inactive = new Feed(1,"게임 비활성",Suspended:true);
        hud.Observe(inactive);
        hud.Observe(new Feed(1,"",1920,1080,result,Settled:true));
        Check(hud.Visible(9550) && !hud.Visible(17000),"refocus restores HUD without extending timer");
        var transition = new Feed(1,"",1920,1080,other);
        Check(MainWindow.CanBind(inactive,0x2D,1200) && MainWindow.CanBind(transition,0x2D,1200),
            "Insert available on return before classification");
        Check(MainWindow.CanBind(transition,0x75,200) && !MainWindow.CanBind(transition,0x75,900),
            "custom keys tolerate transient menu misses");
        var gear = transition with { Layout=other with { ObservedGear=2 } };
        Check(gear.InPlay && !MainWindow.CanBind(gear,0x2D,50) && !MainWindow.CanBind(gear,0x75,50),
            "gameplay releases shortcuts even within grace");
        hud.Observe(gear);
        Check(!hud.Visible(9600),"gear clears stale result");
        hud.Saved(queued,9700);
        hud.Observe(new Feed(1,"",1920,1080,board));
        Check(hud.Id == null,"do not show a stale score");
        hud.Saved(queued with { Status=States.Review },9800);
        Check(!hud.Visible(9900),"no unverified HUD");
        var open = sample with { OpenMatch = true, Side = 1, Raw = 995761, Player = "test" };
        Check(!open.CanAuto(cfg) && (open with { IdentitySeen = true }).CanAuto(cfg),"verified open match only");
        Check(!start.CanAuto(cfg),"round cannot auto-upload");
    }

    static int Online(string game, string panel, string file)
    {
        using var engine = new Analyzer();
        var db = Catalog.Load();
        using var open = Cv2.ImRead(game);
        var duel = engine.Read(open, db, new()).Result!;
        Check(duel.OpenMatch && duel.Side == 1 && duel.Left?.Rate != null && duel.Right?.Rate != null, "real duel");
        var named = engine.Read(open,db,new Preferences { GameNick = duel.Left!.Nick }).Result!;
        Console.WriteLine($"Open side={named.Side} trusted={named.Trusted} {named.Reason}");
        Check(named.Side == 1 && named.Complete(db), "identified own card");
        var conflict = engine.Read(open,db,new Preferences { GameNick = duel.Right!.Nick }).Result!;
        Check(!conflict.Trusted, "marker and name conflict");
        using var crop = Cv2.ImRead(panel);
        var match = engine.Read(crop,db,new());
        Check(match.Result is { Judge:"HD", Round:1, Left.Rate:9998, Right.Rate:9932 }, "round sample");
        using var summary = Cv2.ImRead(file);
        var rows = engine.Read(summary,db,new()).Rounds!;
        Check(rows.Count == 2 && rows[0] is { Name:"Silver Will", Left.Raw:996167, Right.Raw:999651 } &&
            rows[1] is { Name:"Red Eyes", Left.Raw:992961, Right.Raw:998058 }, "result rows, skip unplayed final");
        Check(rows.All(r=>r.Rate == null && r.Left?.Rate == null && r.Right?.Rate == null && r.Mc == null), "no conversion");
        var staged = new Tracker();
        var play = match.Result! with { Title = rows[0].Title, Name = rows[0].Name, Round = 1, Button = 4, Side = 1, Rate = 9970,
            Left = new("test",9970,1), Right = new("other",9996,0), Mc = false, Breaks = 1, Ended = false };
        for(int i = 0; i < 12; i++) Check(staged.Observe(match.Layout,play,i*400).Count == 0, "no finish mark");
        var changed = play with { Left = new("test",9961,3), Rate = 9961, Breaks = 3 };
        staged.Observe(match.Layout,changed,4900);
        staged.Observe(new Layout(Screen.Other,default,0),null,5200);
        var last = new Layout(Screen.MatchResult,default,0);
        staged.ObserveSummary(last,rows,5850,false);
        var saved = staged.ObserveSummary(last,rows,6300,false).Single();
        Check(saved is { Round:1, Rate:9961, Breaks:3, Mc:false, Judge:"HD", Ended:true, Raw:996167, Trusted:false }, "captured RATE paired to real RESULT");
        Console.WriteLine("PASS online examples"); return 0;
    }
}
