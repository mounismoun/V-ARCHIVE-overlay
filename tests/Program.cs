using VTrack.Recognition;
using OpenCvSharp;
using System.Diagnostics;
namespace VTrack.Tests;

internal static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        Cv2.SetNumThreads(2);
        if (args.Length == 0) { Core(); return 0; }
        if (args[0] == "--result-evidence") return ResultEvidenceChecks(args);
        if (args[0] == "--stability") return StabilityChecks(args);
        if (args[0] == "--cache-jackets")
        {
            using var client = new Archive.Api();
            var data = client.Songs(default).GetAwaiter().GetResult();
            var cache = new Storage.JacketCache(args[1]);
            var status = cache.Load(data.Songs, client, new Progress<Storage.JacketProgress>(s =>
            {
                if (s.Ready % 100 == 0 || s.Failed > 0) Console.WriteLine(s);
            }), default).GetAwaiter().GetResult();
            Console.WriteLine(status);
            return status.Ready == status.Total ? 0 : 1;
        }
        if (args[0] == "--playback") return PlaybackProbe.Run(args[1], args[2],
            animation: args.ElementAtOrDefault(3), loading: args.ElementAtOrDefault(4));
        if (args[0] == "--early-exit") return PlaybackProbe.Run(args[1],args[2],earlyExit:true);
        if (args[0] == "--conflict-playback") return PlaybackProbe.Run(args[1], args[1], conflictingImage: args[2]);
        if (args[0] == "--open-playback") return PlaybackProbe.Run(args[1], args[2], true);
        if (args[0] == "--selection-playback") return PlaybackProbe.Run(args[1], args[1],selectionJackets:args[2]);
        if (args[0] == "--focus-playback") return PlaybackProbe.Run(args[1],args[2],selectionJackets:args[3],focusPlay:args[4]);
        if (args[0] == "--client-progress") return PlaybackProbe.Run(args[1],args[2],selectionJackets:args[3],focusPlay:args[4],clientMode:true,exitOnReading:true);
        if (args[0] == "--client-focus") return PlaybackProbe.Run(args[1],args[2],selectionJackets:args[3],focusPlay:args[4],clientMode:true);
        if (args[0] == "--result-shortcut") return PlaybackProbe.Run(args[1], args[1],selectionJackets:args[2],
            resultShortcut:true,clientMode:args.ElementAtOrDefault(3)=="--client");
        if (args[0] == "--gear") return GearCases(args[1], args[2]);
        if (args[0] == "--online") return Online(args[1], args[2], args[3]);
        if (args[0] == "--menus") return Menus(args[1], args[2], args[3]);
        if (args[0] == "--jacket-cases") return JacketCases(args[1], args.Skip(2).ToArray());
        if (args[0] == "--menu-playback") return PlaybackProbe.Run(args[2], args[2], expectedNick: args[1]);
        if (args[0] == "--ui") { UI(args.ElementAtOrDefault(1), args.ElementAtOrDefault(2)); return 0; }
        if (args[0] == "--cues") return Cues();
        if (args[0] == "--team") return TeamChecks();
        if (args[0] == "--battle-ocr") return BattleOcr();
        if (args[0] == "--battle-playback") return BattlePlayback();
        if (args[0] == "--public")
        {
            using var api = new Archive.Api();
            var songs = api.Songs(default).GetAwaiter().GetResult().Songs;
            var packs = api.Packs(default).GetAwaiter().GetResult();
            Console.WriteLine($"GET OK {songs.Songs.Length} songs, {packs.Length} DLCs");
            foreach (int button in Format.Buttons)
            {
                var batch = api.Get("DEV",button,default,1).GetAwaiter().GetResult();
                Console.WriteLine($"GET {batch.Button}B user {batch.UserNo} records {batch.Count}");
            }
            var song = api.Get("DEV",6,default,1,0).GetAwaiter().GetResult();
            var delta = api.Get("DEV",6,default,1,since:DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds()).GetAwaiter().GetResult();
            Console.WriteLine($"By title {song.Count} records, incremental {delta.Count}");
            return 0;
        }
        if (args.FirstOrDefault() == "--window") return WindowProbe.Run(args.ElementAtOrDefault(1));
        if (args.FirstOrDefault() == "--client-window") return WindowProbe.Run(args.ElementAtOrDefault(1),true);
        using var engine = new Analyzer();
        var db = Catalog.Load();
        if (args[0] == "--ladder-stop") return LadderStop(engine,db,args);
        if (args[0] == "--title-sweep") return TitleSweep(engine,db);
        if (args[0] == "--title-evidence") return TitleEvidence(engine,db,args);
        if (args[0] == "--alias-evidence") return AliasEvidenceChecks(engine,db,args);
        if (args[0] == "--chart-evidence") return ChartEvidenceChecks(engine,db,args);
        if (args[0] == "--match-originals") return MatchOriginals(engine,db,args);
        if (args[0] == "--clipped-round") return ClippedRoundChecks(engine,db,args);
        if (args[0] == "--ladder-originals") return LadderOriginals(engine,db,args);
        if (args[0] == "--online-recovery") return OnlineRecovery(engine,db,args);
        if (args[0] == "--open-solo") return OpenSoloChecks(engine,db,args);
        if (args[0] == "--open-cards") return OpenCards(engine,db,args);
        if (args[0] == "--open-reveal") return OpenReveal(engine,db,args);
        if (args[0] == "--batch-review")
        {
            var cache = new Storage.JacketCache(args[1]);
            db = new Catalog(db.Songs, cache);
            cache.Load(db, null, null, default).GetAwaiter().GetResult();
            BatchReviewChecks(engine,db,args[2],args[3]);
            return 0;
        }
        if (args[0] == "--quick-result")
        {
            var cache = new Storage.JacketCache(args[1]);
            db = new Catalog(db.Songs, cache);
            cache.Load(db, null, null, default).GetAwaiter().GetResult();
            using var image = Cv2.ImRead(args[2]);
            var cfg = new Preferences { UserNo = 7 };
            var read = engine.Read(image, db, cfg);
            var tracker = new Recognition.Tracker();
            var result = tracker.Observe(read.Layout,read.Result,0).Single();
            Check(result.CanAuto(cfg) && result.StableReadings == 1 && tracker.Flush()==null, "single result");
            if (args.Length > 3)
            {
                Check(result.Breaks == int.Parse(args[3]),"BREAK count");
                using var obscured = image.Clone();
                Cv2.Rectangle(obscured,read.Layout.Field(468,813,100,39,true),Scalar.All(0),-1);
                Check(engine.Read(obscured,db,cfg).Result is {Trusted:false,Breaks:null},
                    "faded BREAK needs agreement with the details panel");
            }
            Console.WriteLine($"PASS quick result {read.Detail} · {result.StableReadings} frame");
            var dir = Scratch();
            try
            {
                using var store = new Storage.Store(dir);
                store.Settings = cfg;
                var old = result with { Trusted=false, Reason="표본 부족 · 최종 기록 확인",
                    Picture=new(File.ReadAllBytes(args[2]),result.At,"result") };
                if (args.Length > 3) old = old with { Breaks=null, Mc=null, Reason="BREAK 횟수 확인 필요" };
                store.Save(old,db,true,false);
                store.Attach(old);
                var restored = Recheck.Read(store,db,cfg,old,engine,true);
                Check(Recheck.Read(store,db,cfg,old,engine)?.Trusted != true && restored?.CanAuto(cfg)==true &&
                    restored.Breaks == result.Breaks && restored.Mc == result.Mc,"explicit retry only");
                if (args.Length > 3)
                {
                    Check(Recheck.Read(store,db,cfg,old with {Breaks=0,Mc=true},engine,true)==null &&
                        Recheck.Read(store,db,cfg,old with {Raw=old.Raw+1},engine,true)==null,"no overwrite or score change");
                    Check(store.Save(restored!,db,false,true,true)?.Status == Storage.States.Pending &&
                        store.Counts(7).Pending==1 && store.Counts(7).Review==0 &&
                        Recheck.Read(store,db,cfg,old,engine,true)==null,"promote once, temporary queue only");
                }
                Console.WriteLine("PASS verified original, explicit retry only");
            }
            finally { Clean(dir); }
            return 0;
        }
        if (args[0] == "--selection")
        {
            var jackets = new Storage.JacketCache(args[1]);
            db = new Catalog(db.Songs, jackets);
            jackets.Load(db, null, null, default).GetAwaiter().GetResult();
            foreach (var file in args.Skip(2))
            {
                using var original = Cv2.ImRead(file);
                foreach (int h in new[] {original.Height,1440,1080,720,540}.Distinct())
                {
                    using var frame = h == original.Height ? original.Clone() :
                        original.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                    try
                    {
                        var score = engine.ReadSelection(frame,LayoutFinder.Find(frame),db,7);
                        Check(h>=720 && score.Raw/100 == score.Rate, "minimum selection size and score");
                        Console.WriteLine($"{h} {score.Detail} · {score.Raw}");
                    }
                    catch (InvalidDataException e) { Console.WriteLine($"{h} {e.Message}"); }
                }
            }
            return 0;
        }
        if (args[0] == "--loading")
        {
            using var input = Cv2.ImRead(args[1]);
            foreach (var h in new[] { 540,720,900,1080,1440,2160 })
            {
                using var img = input.Resize(new Size(h*16/9,h),0,0,InterpolationFlags.Area);
                var selected = engine.ReadLoading(img, db);
                Console.WriteLine($"{h}p {selected?.Name} {selected?.Composer}");
                Check(LayoutFinder.Find(img).Kind == Screen.Other && selected?.Title == int.Parse(args[2]),"loading song");
                img.Rectangle(new Rect(0,h*54/100,img.Width,h/20),Scalar.Black,-1);
                Check(engine.ReadLoading(img,db) == null, "missing credits");
            }
            return 0;
        }
        if (args[0] == "--lanes")
        {
            using var frame = Cv2.ImRead(args[1]);
            int errors = 0;
            if (args.Length > 2)
            {
                using var final = Cv2.ImRead(args[2]);
                var panel = LayoutFinder.Find(final);
                var regions = new List<Region>();
                bool other = RoundEnd.HasFinishMark(final,panel with { Gear = 1 },regions);
                bool own = RoundEnd.HasFinishMark(final,panel with { Gear = 3 },regions);
                Console.WriteLine($"MAX COMBO left={other} right={own}");
                if (other || !own) errors++;
            }
            foreach (int h in new[] { frame.Height,720,1080,1440 })
            {
                using var sample = frame.Resize(new Size(h * 16 / 9,h));
                var a = engine.Read(sample,db,new());
                var p = a.Result!;
                int gear = engine.RateLane(sample,a.Layout,p.Left?.Rate,p.Right?.Rate);
                int wrong = engine.RateLane(sample,a.Layout,p.Right?.Rate,p.Left?.Rate);
                Console.WriteLine($"h={h} gear={gear} wrong={wrong} lead={p.Lead} dir={p.Leader} chart={p.ChartSeen}");
                if (gear != 1 || wrong != 0) errors++;
            }
            return errors;
        }
        if (args[0] == "--cached-cases")
        {
            var jackets = new Storage.JacketCache(args[1]);
            db = new Catalog(db.Songs, jackets);
            jackets.Load(db, null, null, default).GetAwaiter().GetResult();
            return Cases(engine, db, args[2], args.Skip(3).ToArray());
        }
        if (args[0] == "--cases") return Cases(engine, db, args[1], args.Skip(2).ToArray());
        foreach (string file in args)
        {
            using var img = Cv2.ImRead(file);
            if (img.Empty()) throw new InvalidDataException("Empty image");
            var a = engine.Read(img, db, new());
            if (a.Rounds != null)
                foreach (var row in a.Rounds) Console.WriteLine($"Round {row.Round} {row.Name} {row.Button} {row.Pattern} {row.Left?.Raw} {row.Right?.Raw}");
            if (a.Result is { OpenMatch: true } p)
            {
                foreach (var side in new[] { p.Left, p.Right }.OfType<SideResult>())
                    Console.WriteLine($"{side.Button}B {side.Pattern} {side.Rate} raw={side.Raw} break={side.Breaks} MC={side.Mc}");
            }
            Console.WriteLine($"{Path.GetFileName(file)} · {a.Layout.Label} · {a.Detail} · {a.Result?.Reason}");
        }
        return 0;
    }
    // Shift an in-play frame with a centered lane and pair it with a cropped ROUND panel in memory.
    static int GearCases(string gameplay, string panel)
    {
        using var game = Cv2.ImRead(gameplay);
        using var board = Cv2.ImRead(panel);
        using var engine = new Analyzer();
        var db = Catalog.Load();
        int errors = 0;
        foreach (int height in new[] { 720, 1080, 1440 })
        {
            int w = height * 16 / 9;
            using var background = game.Resize(new Size(w, height));
            using var score = board.Resize(new Size(height * 228 / 720, height * 407 / 720));
            for (int gear = 1; gear <= 3; gear++)
            {
                int offset = (gear - 2) * w * 28 / 100;
                using var stage = new Mat(background.Size(), background.Type(), Scalar.Black);
                using var src = new Mat(background, new Rect(Math.Max(-offset, 0), 0, w - Math.Abs(offset), height));
                using var dst = new Mat(stage, new Rect(Math.Max(offset, 0), 0, src.Width, height));
                src.CopyTo(dst);
                int actual = LayoutFinder.Find(stage).Gear;
                int x = (gear == 2 ? w / 6 : w / 2) - score.Width / 2;
                using var target = new Mat(stage, new Rect(x, (height - score.Height) / 2, score.Width, score.Height));
                score.CopyTo(target);
                var read = engine.Read(stage, db, new());
                bool ok = actual == gear && read.Layout.Gear == gear && read.Result?.Judge == "HD"
                    && read.Result.Left?.Rate == 9998 && read.Result.Right?.Rate == 9932;
                if (!ok) errors++;
                Console.WriteLine($"{height}p expected={gear} lane={actual} withBoard={read.Layout.Gear} judge={read.Result?.Judge} ok={ok}");
            }
        }
        return errors == 0 ? 0 : 1;
    }

    // Local-only regression manifest, pipe separated. Never bundle real screenshots or names.
    static int Cases(Analyzer engine, Catalog db, string data, string[] sizes)
    {
        int errors = 0;
        foreach (var size in sizes.Length > 0 ? sizes : new[] { "original" })
        {
            int count = 0, trusted = 0, bad = 0, agreements = 0;
            var watch = Stopwatch.StartNew();
            foreach (var row in File.ReadLines(data))
            {
                var fields = row.Split('|'); count++;
                using var src = Cv2.ImRead(fields[0]);
                using var mat = new Mat();
                if (size == "original") src.CopyTo(mat);
                else
                {
                    int[] dim = size.Split('x').Select(int.Parse).ToArray();
                    mat.Create(dim[1], dim[0], src.Type());
                    mat.SetTo(Scalar.Black);
                    double ratio = Math.Min((double)dim[0] / src.Width, (double)dim[1] / src.Height);
                    int width = (int)Math.Round(src.Width * ratio), height = (int)Math.Round(src.Height * ratio);
                    int x = (dim[0] - width) / 2;
                    if (fields[1] == "Round")
                    {
                        width = (int)(width * .65); height = (int)(height * .65);
                        x = dim.Length > 2 ? dim[2] : (dim[0] - width) / 2;
                    }
                    using var box = new Mat(mat, new Rect(x, (dim[1] - height) / 2, width, height));
                    Cv2.Resize(src, box, box.Size(), 0, 0, InterpolationFlags.Area);
                }
                var result = engine.Read(mat, db, new());
                if (engine.ReadLoading(mat, db) != null) throw new Exception($"unexpected loading card {count}");
                var p = result.Result;
                string actual = result.Layout.Kind.ToString();
                if (p?.OpenMatch == true) actual += $"|{p.Name}|{p.Left?.Button}|{p.Left?.Pattern}|{p.Left?.Rate}|{p.Left?.Breaks}|{p.Left?.Mc}|{p.Right?.Button}|{p.Right?.Pattern}|{p.Right?.Rate}|{p.Right?.Breaks}|{p.Right?.Mc}";
                else if (p?.Battle == true) actual += $"|{p.Round}|{p.Name}|{p.Button}|{p.Pattern}|{p.Judge}|{p.Left?.Rate}|{p.Right?.Rate}|{p.Left?.Breaks}|{p.Right?.Breaks}";
                else if (p != null) actual += $"|{p.Name}|{p.Button}|{p.Pattern}|{p.Rate}|{p.Breaks}|{p.Mc}";
                if (p?.Trusted == true) trusted++;
                if (p?.Jacket?.Agrees == true) agreements++;
                if (actual != string.Join("|", fields.Skip(1)) || p is { Battle: false, Trusted: false } or { Conflict: true })
                {
                    Console.WriteLine($"case {count} {actual} {p?.Reason}");
                    errors++; bad++;
                }
            }
            Console.WriteLine($"{size} tested={count} auto={trusted} agreements={agreements} failed={bad} {watch.Elapsed.TotalSeconds:F2}s");
        }
        return errors == 0 ? 0 : 1;
    }
}
