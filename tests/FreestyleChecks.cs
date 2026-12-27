using VTrack.Recognition;
using Tracker = VTrack.Recognition.Tracker;
namespace VTrack.Tests;

internal static partial class Program
{
    static void FreestyleChecks(Play play)
    {
        var layout = new Layout(Screen.Freestyle, new(0,0,2560,1440), 0);
        var select = new Layout(Screen.Select, default, 0);
        var ready = play with { Rate = 9998, Raw = 999894, Breaks = 0, Mc = true, Picture = new([2], 2, "result") };
        var waiting = ready with { Mc = null, Trusted = false, Reason = "MAX COMBO 배지 확인 필요", Picture = new([1], 1, "result") };
        var early = waiting with { AwaitingReveal = true, Ended = false };
        var fast = new Tracker();
        var verified = ready with { Jacket = new(ready.Title!.Value, ready.Name, true, false) };
        var cfg = new Preferences { UserNo = 7, GameNick="fixture" };
        var db = Catalog.Load();
        var score = SelectionScore.FromResult(verified,cfg,db);
        var automatic = new Tracker();
        var sent = automatic.Observe(layout,verified,0).Single();
        var replay = automatic.ClaimResult(layout,verified,score);
        Check(replay.Automatic && replay.ResultId == sent.Id,"automatic and manual never double-submit");
        foreach (var kind in new[] {Screen.Freestyle,Screen.OpenDuel,Screen.OpenGroup})
        {
            var target = layout with { Kind = kind };
            var manual = new Tracker();
            var read = kind == Screen.Freestyle ? ready : ready with { OpenMatch=true, OpenControls=true, Side=1, Player="fixture", IdentitySeen=true };
            var value = SelectionScore.FromResult(read,cfg,db);
            manual.Observe(target,read,0);
            var claimed = manual.ClaimResult(target,read,value);
            Check(!claimed.Automatic && claimed.ResultId != null && manual.ClaimResult(target,read,value) == claimed,
                "manual ownership survives repeat");
            Check(manual.Observe(target,read,500).Count == 0 && manual.Flush() == null,"manual result adds no play");
            if (read.OpenMatch)
                Throws<InvalidDataException>(()=>SelectionScore.FromResult(read with { IdentitySeen=false },cfg,db));
        }
        Check(fast.Observe(layout, verified, 0).Single() is { Trusted:true, StableReadings:1 } &&
            fast.Observe(select,null,100).Count == 0 && fast.Observe(select,null,300).Count == 0 && fast.Flush() == null,
            "immediate Enter after one complete result");
        Check(Tracker.VerifiedFrame(verified with { Mc=false, Breaks=3 }) &&
            !Tracker.VerifiedFrame(verified with { AwaitingReveal=true }) &&
            !Tracker.VerifiedFrame(verified with { Breaks=null }) && !Tracker.VerifiedFrame(verified with { Rate=9999 }) &&
            !Tracker.VerifiedFrame(verified with { OpenMatch=true }), "single-frame evidence only for verified freestyle");
        foreach (var kind in new[] { Screen.OpenDuel, Screen.OpenGroup })
        {
            var target = layout with { Kind=kind };
            var panel = new SideResult(cfg.GameNick,verified.Rate,verified.Breaks,verified.Button,verified.Pattern,verified.Raw,verified.Mc);
            var open = verified with { OpenMatch=true, MainPanel=kind==Screen.OpenGroup, Left=panel, Side=1,
                Player=cfg.GameNick, IdentitySeen=true, OpenPower=true };
            var final = open with { OpenControls=true, Picture=new([3],3,"result") };
            var pending = new Tracker();
            var unknown = final with { Trusted=false, IdentitySeen=false };
            for (int i=0;i<10;i++)
                Check(pending.Observe(target,unknown,i*300).Count==0 && !pending.Settled,"keep reading online name");
            Check(pending.Observe(target,final,3000).Single() is { Trusted:true, Picture.At:3 } &&
                pending.Flush()==null,"recover on complete result once");
            var delayed = new Tracker();
            for (int i=0;i<5;i++) Check(delayed.Observe(target,open,i*300).Count==0,"prefer final controls");
            Check(delayed.Observe(target,final,1400).Single().OpenControls,"capture after reveal");
            var quickExit = new Tracker();
            for (int i=0;i<3;i++) quickExit.Observe(target,open,i*160);
            Check(quickExit.Flush()==null,"stable online numbers are not completion evidence");
            quickExit = new Tracker();
            quickExit.Observe(target,open,0);
            Check(quickExit.Flush()==null,"one animation frame never enters the inbox");
            var hidden = new Tracker();
            for (int i=0;i<12;i++)
                Check(hidden.Observe(target,open,i*420).Count==0 && hidden.Current==null && hidden.Samples==0,
                    "even a long animation is never stored");
            Check(hidden.Observe(target,open with { Jacket=new(81,"Nightmare",false,true) },5200).Count==0 &&
                hidden.Retrying==0 && hidden.Observe(target,final,5400).Single().Picture?.At==3,
                "obscured jacket does not spend retries before controls");
            Throws<InvalidDataException>(()=>SelectionScore.FromResult(open,cfg,db));
            var failed = new Tracker();
            failed.Observe(target,unknown with { OpenControls=true, Picture=final.Picture },0);
            failed.Observe(target,open,300);
            failed.Observe(select,null,600);
            Check(failed.Observe(select,null,800).Single() is { Trusted:false, Picture.At:3 } &&
                failed.Flush()==null,"use complete review frame once");
        }
        var t = new Tracker();
        for (int i = 0; i < 12; i++)
            Check(t.Observe(layout, i < 5 ? early : waiting, i * 300).Count == 0 && !t.Settled,
                "animation and delayed MC cannot close a result");
        t.Observe(layout, ready, 3600);
        t.Observe(layout, ready, 3800);
        Check(t.Observe(layout, ready, 4000).Single() is { Trusted:true, StableReadings:3, Picture.At:2, Mc:true }
            && t.Flush() == null, "late MC keeps final JPEG exactly once");

        var skip = new Tracker();
        skip.Observe(layout, early, 0);
        skip.Observe(select, null, 180);
        Check(skip.Observe(select, null, 500).Count==0 && skip.Flush()==null,"no partial freestyle capture");
        var exit = new Capture.FreestyleExit();
        Check(!exit.Observe(layout,early,false,0) && !exit.Observe(default,null,false,150) &&
            !exit.Observe(select,null,false,300) && exit.Observe(select,null,false,500) &&
            !exit.Observe(select,null,false,650),"short result warns once after a fade and confirmed selection");
        Check(!exit.Observe(layout,verified,true,0) && !exit.Observe(select,null,true,200) &&
            !exit.Observe(select,null,false,400),"quick success has no Enter warning");
        var level = ready with { Trusted=false, Reason="레벨 확인 필요",StableReadings=1 };
        exit.Observe(layout,early,false,0);
        exit.Observe(layout,level,false,2200);
        exit.Observe(select,null,false,2500);
        Check(exit.Observe(select,null,false,2700) &&
            ReviewIssues.Explain(level with { ShortResult=true }).Contains("레벨") &&
            ReviewIssues.Explain(level with { ShortResult=true }).Contains("Enter") &&
            !ReviewIssues.Explain(level).Contains("Enter"),"time the revealed result separately from animation");
        exit.Observe(layout,level,false,0);
        exit.Observe(layout,level,false,2500);
        exit.Observe(select,null,false,2600);
        Check(!exit.Observe(select,null,false,2800),"persistent OCR issue keeps original diagnosis");
        exit.Observe(layout,early,false,0);
        exit.Observe(default,null,false,6000);
        exit.Observe(select,null,false,6200);
        Check(!exit.Observe(select,null,false,6400),"reward occlusion is not a fast skip");
        exit.Observe(layout,level,false,0);
        exit.Reset();
        exit.Observe(select,null,false,150);
        Check(!exit.Observe(select,null,false,300),"capture restart clears early exit");
        exit.Observe(layout,level with { Rate=null,Raw=null },false,0);
        exit.Observe(select,null,false,160);
        Check(exit.Observe(select,null,false,320),"recognizable result without score still gets exit tip");
        exit.Observe(layout,level with { OpenMatch=true },false,0);
        exit.Observe(select,null,false,160);
        Check(!exit.Observe(select,null,false,320),"no freestyle tip for online results");
        Check(!exit.Observe(layout,null,false,0,true) && !exit.Observe(select,null,false,150) &&
            exit.Observe(select,null,false,320),"early exit warning without OCR or a review");
        var old = ReviewIssues.Describe(waiting with { StableReadings = 1 }, "원본 재판독 · 곡과 채보를 확인해 주세요.");
        Check(old.Contains("MAX COMBO") && old.Contains("1/3") && !old.Contains("채보"), "legacy review shows actual blockers");

        var fade = new Tracker();
        fade.Observe(layout, early, 0);
        fade.Observe(default, null, 200);
        Check(fade.Observe(default, null, 1650).Count == 0, "short transition preserves draft");
        fade.Observe(layout, ready, 1800);
        fade.Observe(layout, ready, 2000);
        fade.Observe(layout, waiting, 2200);
        fade.Observe(layout, early, 2400);
        var best = fade.Flush()!;
        Check(!best.Trusted && best.Mc == true && best.Picture?.At == 2 && best.Reason.Contains("2/3"),
            "fading frame does not replace the better review capture");

        var clear = new Tracker();
        var broken = ready with { Breaks = 1, Mc = false };
        for (int i = 0; i < 6; i++)
            Check(clear.Observe(layout, broken with { AwaitingReveal = true }, i * 300).Count == 0, "non-MC still waits for UI");
        clear.Observe(layout, broken, 1800);
        clear.Observe(layout, broken, 2000);
        Check(clear.Observe(layout, broken, 2200).Single() is { Trusted:true, Mc:false }, "non-MC needs no badge");

        var reward = new Tracker();
        reward.Observe(layout, early, 0);
        reward.Observe(layout, ready, 200);
        reward.Observe(layout, ready, 400);
        for (int i = 1; i <= 10; i++)
            Check(reward.Observe(new Layout(Screen.Other, default, 2), null, 400 + i * 3000).Count == 0,
                "long reward screen with pinned gear is not an exit");
        Check(reward.Observe(layout, ready, 31000).Count == 0 && reward.Samples == 1, "restart votes after reward");
        reward.Observe(layout, ready, 31200);
        Check(reward.Observe(layout, ready, 31400).Single().Trusted, "recover after reward");
        reward.Observe(default, null, 32000);
        reward.Observe(default, null, 56000);
        Check(reward.Settled && reward.Observe(layout, ready, 57000).Count == 0, "reward after save keeps duplicate guard");
        var gameplay = new Layout(Screen.Other, default, 2) { ObservedGear = 2 };
        for (int i = 0; i < 8; i++) reward.Observe(gameplay, null, 58000 + i * 1000);
        Check(!reward.Settled && reward.LastScreen == Screen.Other, "direct retry releases previous play");
    }
}
