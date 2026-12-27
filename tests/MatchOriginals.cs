using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    // Local fixtures only. Never start sync or open the player's database.
    static int MatchOriginals(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7,GameNick=args[2] };
        using var team = Cv2.ImRead(args[3]);
        using var early = Cv2.ImRead(args[4]);
        using var finish = Cv2.ImRead(args[5]);
        using var final = Cv2.ImRead(args[6]);
        foreach (int h in new[]{1440,1080,720})
        {
            Mat Resize(Mat source) => source.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
            using var board = Resize(team);
            var a = engine.Read(board,db,cfg);
            var tracker = new Tracker();
            var teamPlay = Enumerable.Range(0,6).SelectMany(i => tracker.Observe(a.Layout,a.Result,i*180)).Single();
            Check(teamPlay is { MatchMode:"team", Judge:"NM", Pattern:"SC", Button:4, Title:781,
                Rate:9969, Raw:996974, Breaks:1, Mc:false } && teamPlay.CanAuto(cfg),$"team {h} {teamPlay.Reason}");
            if (h==1440)
            {
                Cv2.Rectangle(board,a.Layout.Field(1732,170,615,34),Scalar.Black,-1);
                Check(engine.Read(board,db,cfg).Result?.Trusted != true,"jacket alone is insufficient");
            }

            tracker = new Tracker();
            tracker.Context("vs",0); tracker.Context("vs",500);
            using var start = Resize(early);
            var first = engine.Read(start,db,cfg);
            Check(first.Result is { LaneReading:2, Mc:null },"gear RATE prior to finish");
            tracker.Observe(first.Layout,first.Result,1000);
            tracker.Observe(first.Layout,first.Result,1300);
            using var end = Resize(finish);
            var last = engine.Read(end,db,cfg,verifiedLane:tracker.VerifiedLane);
            Check(last.Result is { Mc:true, Ended:true, Judge:"MX" } &&
                !engine.WhiteFinish(end,last.Layout with {Gear=3},[]),"white combo on own gear only");
            using var partial = end.Clone();
            Cv2.Rectangle(partial,LayoutFinder.Frames(partial,false).First().Field(1040,448,480,230),Scalar.Black,-1);
            Check(!engine.WhiteFinish(partial,last.Layout with {Gear=2},[]),"MAX alone is not MAX COMBO");
            tracker.Observe(last.Layout,last.Result,131000);
            tracker.ResetVotes(); // focus loss and return before the result
            using var summary = Resize(final);
            var rows = engine.Read(summary,db,cfg,wanted:tracker.WantRow);
            tracker.ObserveSummary(rows.Layout,rows.Rounds ?? [],137000);
            var play = tracker.ObserveSummary(rows.Layout,rows.Rounds ?? [],137300).Single();
            Check(play is { MatchMode:"vs", Round:3, Judge:"MX", Rate:9038, Raw:903826, Breaks:0, Mc:true }
                && play.CanAuto(cfg) && play.Complete(db),$"VS {h} {play.Reason}");
            Console.WriteLine($"{h}p team and VS after focus change passed");
            if (h != 1440) continue;
            var folder = Scratch();
            try
            {
                using var store = new Store(folder);
                store.Settings = cfg;
                var old = play with { Trusted=false, Mc=null, Reason=RoundState.ComboIssue,
                    Picture=new(File.ReadAllBytes(args[5]),play.At,"panel"),
                    Summary=new(File.ReadAllBytes(args[6]),play.At+6000,"summary") };
                store.Save(old,db,true,false);
                store.Attach(old);
                Check(Recheck.Read(store,db,cfg,old,engine)?.Trusted != true,"no background promotion");
                Check(Recheck.Read(store,db,cfg,old with {Raw=old.Raw+1},engine,true)==null,"reject changed score");
                var restored = Recheck.Apply(store,db,cfg,store.Get(old.Id)!.Play,engine,true,default);
                Check(restored is {Status:States.Pending, Play.Mc:true} && store.Counts(7).Pending==1 &&
                    Recheck.Apply(store,db,cfg,old,engine,true,default)==null,"one validated retry");
                Console.WriteLine("VS original recheck passed in temporary queue");
            }
            finally { Clean(folder); }
        }
        return 0;
    }
}
