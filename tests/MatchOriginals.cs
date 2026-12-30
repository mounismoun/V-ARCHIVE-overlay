using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    // The external capture shows the panel, not the table. Render a matching
    // result from the on-screen scores to exercise pairing and explicit retries.
    static int LadderStop(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[3] };
        using var original = Cv2.ImRead(args[2]);
        using var table = BoardSample(1920,2,"",true,2,stop:true);
        Check(engine.Read(table,db,cfg).Result?.ChartSeen != true,"ambiguous title alone cannot identify STOP");
        using (var cover = new Mat(original,LayoutFinder.Find(original).Field(8,38,41,41)))
        using (var target = new Mat(table,new Rect(900,574,120,120)))
        {
            using var scaled = cover.Resize(target.Size());
            var visible = new Rect(0,0,120,96);
            using var src = new Mat(scaled,visible);
            using var dst = new Mat(target,visible);
            src.CopyTo(dst);
            Check(cache.Match(target,summary:true) is { Strong:true, Title:213 },"covered chart strip");
        }
        foreach (double light in new[] { 1, .6 })
        {
            using var final = table.ConvertScaleAbs(light,0);
            var summary = engine.Read(final,db,cfg);
            Check(summary.Rounds?.SingleOrDefault() is { Round:2, Title:213, ChartSeen:true, Jacket.Agrees:true,
                Left.Raw:992985, Right.Raw:980093 },$"STOP summary {light} {summary.Detail}");
            foreach (int h in new[] {1440,1080,720})
            {
                using var frame = original.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                using var image = frame.ConvertScaleAbs(light,0);
                var t = new Tracker();
                t.Context("ladder",0); t.Context("ladder",500);
                engine.SetLiveCache(true);
                for (int i=0;i<5;i++)
                {
                    var scan = engine.Read(image,db,cfg,verifiedLane:t.VerifiedLane);
                    Check(scan.Result is { Round:2, Name:"STOP", Button:4, Pattern:"HD", Side:1, Rate:9929,
                        Breaks:0, Right.Rate:9800, Lead:12892, Jacket.Agrees:true } && (i>0 || scan.Result.Mc==null),
                        $"STOP panel {h} {light} {scan.Detail}");
                    t.Observe(scan.Layout,scan.Result,800+i*265);
                }
                engine.SetLiveCache(false);
                if (h==1440) t.ResetVotes(resumeCapture:true);
                Check(t.ObserveSummary(summary.Layout,summary.Rounds!,h==1080 ? 2200 : 12000).Count==0,"first result");
                if (h==1080) t.ResetVotes(resumeCapture:true);
                var play = t.ObserveSummary(summary.Layout,summary.Rounds!,12300).Single();
                Check(play is { Round:2, Judge:"NM", Mc:true, Raw:992985, Rate:9929, Gear:2 } &&
                    play.CanAuto(cfg) && play.Complete(db), $"STOP match {h} {light} {play.Reason} {play.Gear}");
                if (h!=1440) continue;
                var folder = Scratch();
                try
                {
                    using var store = new Store(folder);
                    store.Settings = cfg;
                    var old = play with { Trusted=false, Mc=null, Reason=RoundState.ComboIssue,
                        Picture=new(image.ImEncode(".png"),1000,"panel"), Summary=new(final.ImEncode(".png"),3000,"summary") };
                    Check(store.Save(old,db,true,false)!=null && store.Attach(old)==null,"store STOP review");
                    old = store.Get(old.Id)!.Play;
                    Check(Recheck.Read(store,db,cfg,old,engine)?.Trusted!=true &&
                        Recheck.Read(store,db,cfg,old with { Judge=null },engine,true)==null &&
                        Recheck.Read(store,db,cfg,old with { Gear=3 },engine,true)==null &&
                        Recheck.Read(store,db,cfg,old,engine,true) is { Trusted:true, Mc:true, Judge:"NM" },
                        "only restore a verified lane with known judgement");
                }
                finally { Clean(folder); }
            }
        }
        Console.WriteLine("PASS STOP panel and simulated table at 1440/1080/720p, full and 60% brightness");
        return 0;
    }

    static int OpenReveal(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        for (int i=3;i<args.Length;i++)
        {
            using var original = Cv2.ImRead(args[i]);
            foreach (int h in new[] {1440,1080,720})
            {
                using var frame = original.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                var scan = engine.Read(frame,db,cfg);
                var layout = scan.Layout;
                var p = scan.Result!;
                var tracker = new Tracker();
                if (i==3)
                {
                    Check(layout.Kind==Screen.OpenGroup && !ResultFooter.Match(frame,layout) &&
                        p.ValuesVerified && p.CanAuto(cfg),$"O'men complete without controls {h}");
                    if (h==1440) Check(p is { Name:"O'men", Button:4, Pattern:"SC", Rate:9858, Raw:985869,
                        Breaks:7, IdentitySeen:true, Jacket.Agrees:true },"complete numbers on incomplete screen");
                    Check(tracker.Observe(layout,p,0).Single().Trusted && tracker.Flush()==null,"complete without controls");
                    Check(SelectionScore.FromResult(p,cfg,db).Raw==p.Raw,"shortcut without controls");
                    continue;
                }
                Check(layout.Kind is Screen.OpenGroup or Screen.OpenDuel or Screen.Team &&
                    ResultFooter.Match(frame,layout) && p.OpenControls,$"full result {i} {h}");
                if (h==1440 && layout.Kind==Screen.OpenGroup)
                    Check(tracker.Observe(layout,p,0).Single().Trusted && tracker.Flush()==null,"ready on first skippable frame");
                foreach (var x in new[]{1859,2088,2347})
                {
                    using var hidden = frame.Clone();
                    Cv2.Rectangle(hidden,layout.Field(x-(layout.Kind==Screen.Team?106:0),1372,55,39),Scalar.Black,-1);
                    Check(!ResultFooter.Match(hidden,layout),$"missing key {x} {h}");
                }
            }
            Console.WriteLine($"PASS result evidence {i-2} at 1440/1080/720p");
        }
        return 0;
    }

    static int OpenCards(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        var shorter = cfg with { GameNick=cfg.GameNick[..^1] };
        (int Button,string Chart,int Score,int Breaks,bool Footer)[] expected =
        [
            (4,"SC",998327,0,false), (8,"MX",956677,18,false), (4,"SC",993107,2,true),
            (8,"HD",996236,1,false), (4,"SC",998541,0,true)
        ];
        for (int i=0;i<expected.Length;i++)
        {
            var (button,chart,score,breaks,footer) = expected[i];
            using var original = Cv2.ImRead(args[3+i]);
            foreach (int h in new[] {1440,1080,720})
            {
                using var frame = original.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                using var jpeg = Cv2.ImDecode(frame.ImEncode(".jpg",new ImageEncodingParam(ImwriteFlags.JpegQuality,95)),ImreadModes.Color);
                foreach (var image in new[] {frame,jpeg})
                {
                    var read = engine.Read(image,db,cfg).Result!;
                    Check(read is { MainPanel:true, IdentitySeen:true, Jacket.Agrees:true } && read.CanAuto(cfg) && read.OpenControls==footer &&
                        read.Button==button && read.Pattern==chart && read.Raw==score && read.Rate==score/100 &&
                        read.Breaks==breaks && read.Mc==(breaks==0) && Tracker.VerifiedOpen(read),
                        $"open card {i+1} {h}p JPEG={image==jpeg} {read.Reason}");
                    Check(engine.Read(image,db,shorter).Result is { IdentitySeen:true, Trusted:true },
                        "one missing character on a fixed panel");
                    if (chart=="MX" && h==1440 && image==frame)
                    {
                        var folder=Scratch();
                        try
                        {
                            using var store=new Store(folder);
                            store.Settings=cfg;
                            var old=read with { Trusted=false, IdentitySeen=false, Pattern="SC", StableReadings=3, Ended=true, AwaitingReveal=false,
                                Left=read.Left! with { Nick=cfg.GameNick+"+e",Pattern="SC" },
                                Picture=new(File.ReadAllBytes(args[3+i]),5000,"result") };
                            Check(store.Save(old,db,true,false)!=null && store.Attach(old)==null,"save clipped MX review");
                            old = store.Get(old.Id)!.Play;
                    Check(Recheck.Read(store,db,cfg,old,engine)?.Trusted!=true &&
                                Recheck.Read(store,db,cfg,old with { Pattern="HD" },engine,true)==null &&
                                Recheck.Read(store,db,cfg,old with { StableReadings=0 },engine,true)==null &&
                                Recheck.Read(store,db,cfg,old,engine,true) is { IdentitySeen:true, Trusted:true, Pattern:"MX" },
                                "repair only a reproduced short-label misread with enough observations");
                        }
                        finally { Clean(folder); }
                    }
                }
            }
        }
        Console.WriteLine("PASS decorated open cards and name collisions at three resolutions");
        return 0;
    }

    static int OnlineRecovery(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        using var panel = Cv2.ImRead(args[3]);
        using var table = Cv2.ImRead(args[4]);
        using var group = Cv2.ImRead(args[5]);
        var folder=Scratch();
        try
        {
            using var store=new Store(folder);
            store.Settings=cfg;
            foreach (int h in new[]{1440,1080,720})
            {
                Mat Resize(Mat img) => img.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                using var frame=Resize(panel);
                using var final=Resize(table);
                using var open=Resize(group);
                var first=engine.Read(frame,db,cfg,verifiedLane:_=>2);
                var summary=engine.Read(final,db,cfg);
                var tracker=new Tracker();
                tracker.Context("ladder",0); tracker.Context("ladder",500);
                // Replay earlier NM votes, then the actual black finish frame and a partial summary.
                var p=first.Result! with { Picture=new(File.ReadAllBytes(args[3]),1000,"panel") };
                Check(!p.CleanGap && p is { Round:1, Mc:true, Breaks:0, Title:782 },"black finish is not NM proof");
                for(int i=0;i<5;i++) tracker.Observe(first.Layout,p with { CleanGap=true,Mc=null,Ended=false },800+i*260);
                tracker.Observe(first.Layout,p,2200);
                var partial=summary.Result! with { Pattern=null, Summary=new(File.ReadAllBytes(args[4]),3000,"summary") };
                tracker.ObserveSummary(summary.Layout,[partial],3000);
                var old=tracker.ObserveSummary(summary.Layout,[partial],3300).Single();
                Check(old is { Judge:"NM",Trusted:false,Reason:RoundState.ChartIssue,Mc:true,Raw:1000000 },"isolated chart failure");
                if (h==1440)
                {
                    var recovered=Recheck.RetryChart(old,db,cfg,engine);
                    Check(recovered.CanAuto(cfg) && recovered.ChartSeen && recovered.Id==old.Id,"recheck preserves established normal");
                    tracker.ConfirmRetry(recovered);
                    Check(!tracker.NeedSummary && tracker.ObserveSummary(summary.Layout,[partial],3600).Count==0,"no duplicate");
                    Check(!Recheck.RetryChart(old with {Judge=null},db,cfg,engine).Trusted &&
                        !Recheck.RetryChart(old with {Judge="HD"},db,cfg,engine).Trusted &&
                        !Recheck.RetryChart(old with {Raw=999999},db,cfg,engine).Trusted,"no judge or score substitution");
                    Check(store.Save(old,db,true,false)!=null && store.Attach(old)==null &&
                        Recheck.Apply(store,db,cfg,old,engine,true,default)?.Status==States.Pending,"old chart review");
                }

                Cv2.Rectangle(frame,first.Layout.Field(0,0,228,35),Scalar.Black,-1);
                var missing=engine.Read(frame,db,cfg,verifiedLane:_=>2).Result;
                Check(missing is { Round:null, Title:782, Button:4, Pattern:"MX", IdentitySeen:true, Mc:true } &&
                    RoundState.Aligned(missing,summary.Result!),$"missing header {h}");

                var scan=engine.Read(open,db,cfg);
                var one=new Tracker();
                var saved=one.Observe(scan.Layout,scan.Result,1000).Single();
                Check(saved is { OpenMatch:true,MainPanel:true,Title:699,Button:4,Pattern:"SC",Raw:999014,Rate:9990,Mc:true }
                    && saved.CanAuto(cfg) && one.Flush()==null,"complete open result once");
                Check(!Tracker.VerifiedOpen(saved with { IdentitySeen=false }) &&
                    !Tracker.VerifiedOpen(saved with { Raw=999015 }) && !Tracker.VerifiedOpen(saved with { Jacket=null }),
                    "unverified open result cannot fast-track");
                Cv2.Rectangle(open,scan.Layout.Field(2347,1376,53,33),Scalar.Black,-1);
                Check(!Tracker.VerifiedOpen(engine.Read(open,db,cfg).Result!),"no Enter keycap");
                if (h==1440)
                {
                    var missed=saved with {Trusted=false,Picture=new(File.ReadAllBytes(args[5]),5000,"result")};
                    Check(store.Save(missed,db,true,false)!=null && store.Attach(missed)==null &&
                        Recheck.Read(store,db,cfg,missed,engine)?.Trusted!=true &&
                        Recheck.Apply(store,db,cfg,missed,engine,true,default)?.Status==States.Pending,"open single-frame retry");
                    var misread=missed with { Id=Guid.NewGuid().ToString("N"), IdentitySeen=false,
                        Left=missed.Left! with { Nick=cfg.GameNick+"상" } };
                    Check(store.Save(misread,db,true,false)!=null && store.Attach(misread)==null,
                        "open review with extra letters");
                    Check(Recheck.Read(store,db,cfg,misread,engine)?.Trusted!=true &&
                        Recheck.Read(store,db,cfg,misread with { Player="another" },engine,true)?.Trusted!=true &&
                        Recheck.Read(store,db,cfg,misread with { Raw=999013 },engine,true)==null &&
                        Recheck.Read(store,db,cfg,misread with { Left=misread.Left with {Nick="other"} },engine,true)?.Trusted!=true &&
                        Recheck.Read(store,db,cfg,misread,engine,true) is { Trusted:true, IdentitySeen:true },
                        "explicit identity recovery requires an unchanged score, profile and matching prefix");
                    Check(store.Counts(7)==(2,1,2),"read-only checks do not submit");
                }
                Console.WriteLine($"PASS {h}p ladder black finish, absent header and open single frame");
            }
            Check(store.Counts(7)==(2,1,2),"only two original reviews promoted");
            return 0;
        }
        finally { Clean(folder); }
    }

    static int ClippedRoundChecks(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        var catalog = new Catalog(db.Songs,cache);
        cache.Load(catalog,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2], Gear=2 };
        var panelBytes = File.ReadAllBytes(args[3]);
        var rowBytes = File.ReadAllBytes(args[4]);
        using var panel = Cv2.ImDecode(panelBytes,ImreadModes.Color);
        using var table = Cv2.ImDecode(rowBytes,ImreadModes.Color);
        Check(engine.Read(panel,db,cfg).Result?.ChartSeen==false,"prefix cannot identify a chart without artwork");
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            store.Settings = cfg;
            foreach (int h in new[]{1440,1080,720})
            {
                var size = new Size(h*16/9,h);
                using var frame = panel.Resize(size,0,0,InterpolationFlags.Area);
                using var final = table.Resize(size,0,0,InterpolationFlags.Area);
                var sample = engine.Read(frame,catalog,cfg).Result!;
                var row = engine.Read(final,catalog,cfg,wanted:n=>n==3).Rounds!.Single();
                Check(sample is { ChartSeen:true, ClippedRoundTitle:true, Title:426, Trusted:false } &&
                    row is { ExactResultTitle:true, Title:426, ChartSeen:true },$"prefix and full title {h}");
                RoundState Observe(string mode, Play p)
                {
                    var state = new RoundState("test",1,mode);
                    for (int i=0; i<4; i++) state.Observe(p,1000+i*260);
                    return state;
                }
                Play Pair(string mode, Play result)
                {
                    var state = Observe(mode,sample);
                    Check(state.Pair(result,2000,false)==null,"require repeated summary");
                    return state.Pair(result,2300,false)!;
                }
                foreach (var mode in new[]{"ladder","vs"})
                {
                    var p = Pair(mode,row);
                    Check(p is { Round:3, Button:4, Pattern:"SC", Judge:"HD", Rate:9811, Raw:981131,
                        Breaks:0, Mc:true } && p.CanAuto(cfg),$"{mode} {h}p {p.Reason}");
                    Check(!Pair(mode,row with { ExactResultTitle=false }).Trusted &&
                        !Pair(mode,row with { Title=657 }).Trusted &&
                        !Pair(mode,row with { Pattern="MX" }).Trusted &&
                        !Pair(mode,row with { Left=row.Left! with { Raw=981132 } }).Trusted,
                        "require full title, same song, pattern and scores");
                    if (h!=1440 || mode!="ladder") continue;
                    var tied = sample with { Lead=0, Leader=0, Right=sample.Right! with { Rate=sample.Left!.Rate } };
                    Check(Observe(mode,tied).Tie() is { Trusted:false },"no prefix-only rematch");
                    var old = p with { Trusted=false, ChartSeen=false, Reason=RoundState.ChartIssue,
                        Jacket=p.Jacket! with { Agrees=false },
                        Picture=new(panelBytes,p.At,"panel"), Summary=new(rowBytes,p.At+1000,"summary") };
                    Check(store.Save(old,catalog,true,false)?.Status==States.Review && store.Attach(old)==null,"seed clipped review");
                    Check(Recheck.RetryChart(old with { Summary=null },catalog,cfg,engine).Trusted==false,
                        "cannot retry without summary");
                    var saved = Recheck.Apply(store,catalog,cfg,store.Get(old.Id)!.Play,engine,true,default);
                    Check(saved?.Status==States.Pending && saved.Play.CanAuto(cfg) && saved.Play.Raw==981131 &&
                        saved.Play.Jacket?.Agrees==true,
                        "clipped title retry");
                }
                Console.WriteLine($"PASS {h}p ladder and VS {row.Name}");
            }
        }
        finally { Clean(folder); }
        return 0;
    }

    static int LadderOriginals(Analyzer engine, Catalog db, string[] args)
    {
        var cache = new JacketCache(args[1]);
        db = new Catalog(db.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2], Gear=2 };
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            store.Settings = cfg;
            var ids = new List<string>();
            foreach (int round in new[]{1,2})
            {
                var panelBytes = File.ReadAllBytes(args[round*2+1]);
                var rowBytes = File.ReadAllBytes(args[round*2+2]);
                using var panel = Cv2.ImDecode(panelBytes,ImreadModes.Color);
                using var summary = Cv2.ImDecode(rowBytes,ImreadModes.Color);
                foreach (int h in new[]{1440,1080,720})
                {
                    var size = new Size(h*16/9,h);
                    using var frame = panel.Resize(size,0,0,InterpolationFlags.Area);
                    using var result = summary.Resize(size,0,0,InterpolationFlags.Area);
                    var live = engine.Read(frame,db,cfg);
                    var final = engine.Read(result,db,cfg,wanted:n => n == round);
                    Check(live.Result is { CleanGap:true, Judge:null, ChartSeen:true } &&
                        final.Result is {ChartSeen:true, Conflict:false},$"ladder R{round} {h}p panel and summary");
                    var tracker = new Tracker();
                    tracker.Context("ladder",0); tracker.Context("ladder",500);
                    for(int i=0;i<5;i++) tracker.Observe(live.Layout,live.Result,1000+i*260);
                    tracker.ObserveSummary(final.Layout,final.Rounds!,2400);
                    var p = tracker.ObserveSummary(final.Layout,final.Rounds!,2700).Single();
                    Check(p.CanAuto(cfg) && p.Judge=="NM" && p.Button==4 && (round==1
                        ? p is {Title:474, Pattern:"SC", Rate:9986, Raw:998692, Breaks:1, Mc:false}
                        : p is {Title:312, Pattern:"MX", Rate:9995, Raw:999530, Breaks:0, Mc:true}),
                        $"ladder R{round} {h}p {p.Reason}");
                    if (h!=1440) continue;
                    var old = p with { Trusted=false, Judge=round==1 ? null : "NM", ChartSeen=round==1,
                        Reason=round==1 ? RoundState.JudgeIssue : RoundState.ChartIssue,
                        Picture=new(panelBytes,p.At,"panel"), Summary=new(rowBytes,p.At+1000,"summary") };
                    Check(store.Save(old,db,true,false)?.Status == States.Review && store.Attach(old)==null,"seed ladder review");
                    ids.Add(old.Id);
                    Check(Recheck.Read(store,db,cfg,old,engine)?.Trusted != true &&
                        Recheck.Read(store,db,cfg,old with { Raw=old.Raw+1 },engine,true)==null &&
                        Recheck.Read(store,db,cfg,old with { Title=0 },engine,true)==null,
                        "no automatic promotion or changed score/title");
                }
            }
            var batch = Recheck.Batch(store,db,cfg,ids,_=>{},default);
            Check(batch.Queued==2 && store.Counts(7).Review==0 &&
                ids.All(id=>store.Get(id)?.Play is { Trusted:true, ChartSeen:true, Judge:"NM" }) &&
                Recheck.Batch(store,db,cfg,ids,_=>{},default).Queued==0,"ladder recheck queues each verified round once");
            Console.WriteLine("PASS ladder originals 1440/1080/720p and two isolated review retries");
            return 0;
        }
        finally { Clean(folder); }
    }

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
