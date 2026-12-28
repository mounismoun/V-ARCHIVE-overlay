using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    // Local-only inputs: a one-player result, the lobby and an earlier team
    // result for the same song as the lobby. Never import the displayed best.
    static int OpenSoloChecks(Analyzer analyzer,Catalog catalog,string[] args)
    {
        var cache = new JacketCache(args[1]);
        var db = new Catalog(catalog.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        using var solo = Cv2.ImRead(args[3]);
        using var room = Cv2.ImRead(args[4]);
        using var team = Cv2.ImRead(args[5]);
        using var cover = new Mat(room,new Rect(885,711,80,80));
        Check(cache.Match(cover) is { Title:781,Strong:true },"lobby jacket");
        Check(analyzer.Read(room,db,cfg).Result==null,"lobby personal best is not a play");
        var previous = analyzer.Read(solo,db,cfg);
        Check(previous.Layout.Kind==Screen.OpenGroup && previous.Result is { Trusted:true, MainPanel:true },"original solo");
        using var stability = new ResultStability();
        Check(stability.Waiting(solo,previous.Layout,0,out _),"first frame must wait");
        analyzer.SetLiveCache(true,result:true);
        var cleared = new Rect(1070,152,420,85);
        Cv2.Rectangle(solo,cleared,Scalar.All(32),-1);
        var plain = analyzer.Read(solo,db,cfg);
        Check(!stability.Waiting(solo,plain.Layout,100,out var sharper),"empty slot must not reset stability");
        sharper?.Dispose();
        Check(plain.Layout.Kind==Screen.OpenGroup && plain.Result?.Fingerprint==previous.Result!.Fingerprint &&
            plain.Result.CanAuto(cfg),"empty opponent area must not prevent recognition");

        // Exercise the Japanese title using only real glyphs from the two captures.
        using var originalHeader = new Mat(team,new Rect(1732,124,615,80));
        using var title = new Mat(solo,new Rect(1030,18,760,80));
        title.SetTo(Scalar.All(20));
        using var credit = new Mat(title,new Rect(0,0,615,80));
        originalHeader.CopyTo(credit);
        using var target = new Mat(solo,new Rect(940,19,80,80));
        cover.CopyTo(target);
        foreach (int height in new[]{1440,1080,720})
        {
            using var frame = solo.Resize(new Size(height*16/9,height),0,0,InterpolationFlags.Area);
            var scan = analyzer.Read(frame,db,cfg);
            var p = scan.Result ?? throw new Exception($"missing solo panel {height}");
            Check(p is { Title:781, Button:4, Pattern:"SC", Jacket.Agrees:true, IdentitySeen:true } &&
                p.Raw==previous.Result!.Raw && p.CanAuto(cfg),$"solo {height} {p.Name} {p.Reason}");
            var tracker = new Tracker();
            Check(tracker.Observe(scan.Layout,p,0).Single().Trusted && tracker.Flush()==null,"one result");
            Check(SelectionScore.FromResult(p,cfg,db).Raw==p.Raw,"manual score");
            Cv2.Rectangle(frame,scan.Layout.Field(1030,16,760,84),Scalar.Black,-1);
            Cv2.Rectangle(frame,scan.Layout.Field(1740,1345,805,92),Scalar.Black,-1);
            var uncertain = analyzer.Read(frame,db,cfg).Result!;
            Check(!uncertain.CanAuto(cfg),"never trust jacket alone");
            var pending = new Tracker();
            pending.Observe(scan.Layout,uncertain,0);
            pending.Observe(default,null,300);
            Check(pending.Observe(default,null,1600).Single() is { Trusted:false } && pending.Flush()==null,
                "unreadable title retained for review on exit");
        }
        analyzer.SetLiveCache(false);
        Console.WriteLine($"PASS {assertions} solo checks");
        return 0;
    }
}
