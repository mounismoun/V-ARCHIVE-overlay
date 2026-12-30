using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    static int AliasEvidenceChecks(Analyzer analyzer, Catalog catalog, string[] args)
    {
        var cache = new JacketCache(args[1]);
        var db = new Catalog(catalog.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7 };
        var bytes = File.ReadAllBytes(args[2]);
        using var frame = Cv2.ImDecode(bytes,ImreadModes.Color);
        var p = analyzer.Read(frame,db,cfg).Result ?? throw new Exception("Missing Cata result");
        Check(p is { Title:657, Button:4, Pattern:"SC", Raw:999716, Rate:9997, Breaks:0, Mc:true,
            Jacket.Agrees:true } && Tracker.VerifiedFrame(p),"Cata game title matches archive jacket");
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            store.Settings = cfg;
            var old = p with { Trusted=false, ValuesVerified=false, StableReadings=5,
                Jacket=p.Jacket! with { Agrees=false }, Reason="곡명과 재킷 일치 여부 확인 필요",
                Picture=new(bytes,p.At,"result") };
            Check(store.Save(old,db,true,false)?.Status==States.Review && store.Attach(old)==null,"Cata review");
            var saved = Recheck.Apply(store,db,cfg,store.Get(old.Id)!.Play,analyzer,true,default);
            Check(saved?.Status==States.Pending && saved.Play.CanAuto(cfg) && saved.Play.Raw==p.Raw &&
                saved.Play.Title==657 && saved.Play.Name==db.Get(657)!.Name && saved.Play.Jacket?.Agrees==true,
                "Cata retry preserves canonical song and queues locally");
            Console.WriteLine($"PASS {saved!.Play.Name} {p.Button}B {p.Pattern} {p.Raw} {saved.Status}");
        }
        finally { Clean(folder); }
        return 0;
    }

    static int ChartEvidenceChecks(Analyzer analyzer, Catalog catalog, string[] args)
    {
        var cache = new JacketCache(args[1]);
        var db = new Catalog(catalog.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7 };
        using var frame = Cv2.ImRead(args[2]);
        var scan = analyzer.Read(frame,db,cfg);
        var p = scan.Result ?? throw new Exception("Missing freestyle result");
        Check(p is { Title:864, Button:4, Pattern:"SC", Raw:999626, Rate:9996, Breaks:0, Mc:true } &&
            Tracker.VerifiedFrame(p) && scan.Regions.All(r=>r.Name!="LEVEL"),"Sync-Holic SC with extra star");
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            store.Settings = cfg;
            var old = p with { Trusted=false, ValuesVerified=false, StableReadings=2, Reason="레벨 확인 필요",
                Picture=new(File.ReadAllBytes(args[2]),p.At,"result") };
            Check(store.Save(old,db,true,false)!=null && store.Attach(old)==null,"save original for retry");
            var saved = Recheck.Apply(store,db,cfg,store.Get(old.Id)!.Play,analyzer,true,default);
            Check(saved?.Status==States.Pending && saved.Play.CanAuto(cfg) && saved.Play.Raw==p.Raw,"retry to local queue");
        }
        finally { Clean(folder); }
        Console.WriteLine($"PASS {p.Name} {p.Button}B {p.Pattern} {p.Raw} retry");
        var stars = scan.Layout.Field(1083,111,540,32);
        Cv2.Rectangle(frame,stars,Scalar.Black,-1);
        Check(analyzer.Read(frame,db,cfg).Result is { Pattern:"SC", Trusted:true },"clear SC without stars");
        // Keep the colored border, mask just the SC text.
        Cv2.Rectangle(frame,scan.Layout.Field(945,114,121,25),Scalar.Black,-1);
        Check(analyzer.Read(frame,db,cfg).Result is { Trusted:false },"color alone cannot confirm SC");
        Cv2.Rectangle(frame,new Rect(stars.X,stars.Y,stars.Width*8/15,stars.Height),new Scalar(150,0,180),-1);
        Check(analyzer.Read(frame,db,cfg).Result is { Pattern:"SC", Trusted:true },"weak SC with unique level");
        Cv2.Rectangle(frame,scan.Layout.Field(940,109,131,35),Scalar.Black,-1);
        Cv2.Rectangle(frame,scan.Layout.Field(941,110,129,33),Scalar.White,3);
        Check(analyzer.Read(frame,db,cfg).Result is { Trusted:false },"stars alone cannot confirm SC");
        var duplicate = new Song(1,"","","",new() { ["4B"]=new() { ["HD"]=new(8,null), ["MX"]=new(8,null) } });
        Check(Analyzer.UniquePattern(duplicate,4,8)==null,"duplicate level");
        using var selection = Cv2.ImRead(args[3]);
        var layout = LayoutFinder.Find(selection);
        SelectionScore Read() => analyzer.ReadSelection(selection,layout,db,cfg.Profile);
        var baseline = Read();
        Console.WriteLine($"Selection {baseline.Detail} {baseline.Raw}");
        using var original = selection.Clone();
        var left = layout.Field(134+Array.IndexOf(Format.Patterns,baseline.Pattern)*160,655,10,27,true);
        Cv2.Rectangle(selection,left,Scalar.Black,-1);
        Check(Read()==baseline,"partial tab with unique level");
        var strip = layout.Field(136,704,487,35,true);
        Cv2.Rectangle(selection,strip,Scalar.Black,-1);
        Throws<InvalidDataException>(()=>Read());
        original.CopyTo(selection);
        Cv2.Rectangle(selection,strip,Scalar.Black,-1);
        Check(Read()==baseline,"clear tab without stars");
        Console.WriteLine("PASS chart evidence");
        return 0;
    }

    static int ResultEvidenceChecks(string[] args)
    {
        Check(args.Length==8,"cache, nickname and five result images required");
        var jackets = new JacketCache(args[1]);
        var db = new Catalog(Catalog.Load().Songs,jackets);
        jackets.Load(db,null,null,default).GetAwaiter().GetResult();
        using var analyzer = new Analyzer();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        var off = cfg with { SaveRewind=false };
        var folder = Scratch();
        try
        {
            using var store = new Store(folder);
            store.Settings = cfg;
            analyzer.SetLiveCache(true,result:true);
            (int Title,int Raw,int Breaks)[] expected = [(861,993241,2),(741,897470,0),(830,999201,0),(672,999259,0),(635,977358,10)];
            for (int i=0;i<expected.Length;i++)
            {
                var (id,raw,breaks) = expected[i];
                using var source = Cv2.ImRead(args[i+3]);
                foreach (var (brightness,height) in new[]{(1d,1440),(.6,1440),(.45,1440),(1d,1080),(1d,720)})
                {
                    using var frame = new Mat();
                    if (height==1440) source.ConvertTo(frame,-1,brightness);
                    else Cv2.Resize(source,frame,new Size(height*16/9,height),0,0,InterpolationFlags.Area);
                    var scan = analyzer.Read(frame,db,cfg);
                    var p = scan.Result ?? throw new Exception($"Missing result {id} at {brightness}");
                    string label = $"{id} {height}p brightness={brightness}";
                    Check(p is { Button:4, Pattern:"SC", Jacket.Agrees:true, ValuesVerified:true } &&
                        p.Title==id && p.Raw==raw && p.Rate==raw/100 && p.Breaks==breaks &&
                        p.Rewind==(i==1) && p.Mc==(breaks==0 && i!=1) && p.CanAuto(cfg),label+" "+p.Reason);
                    var tracker = new Tracker();
                    Check(tracker.Observe(scan.Layout,p,0).Single().Trusted && tracker.Flush()==null,label+" once");
                    Check(SelectionScore.FromResult(p,cfg,db).Raw==raw,label+" shortcut");
                    if (brightness!=1 || height!=1440) continue;

                    if (i==1)
                    {
                        store.Settings = off;
                        Check(!p.CanAuto(off) && store.Save(p,db,false,true)==null && store.Save(p,db,true,false)==null,
                            "disabled rewind creates neither play nor review");
                        Throws<InvalidDataException>(()=>SelectionScore.FromResult(p,off,db));
                        store.Settings = cfg;
                        using var hidden = frame.Clone();
                        Cv2.Rectangle(hidden,scan.Layout.Field(1947,280,533,133),Scalar.Black,-1);
                        Check(analyzer.Read(hidden,db,cfg).Result is { Rewind:false, Trusted:false },
                            "missing MC badge alone cannot establish rewind");
                    }
                    if (i==2)
                    {
                        using var hidden = frame.Clone();
                        Cv2.Rectangle(hidden,scan.Layout.Field(367,241,304,30),Scalar.Black,-1);
                        Check(analyzer.Read(hidden,db,cfg).Result?.CanAuto(cfg)==true,"unreadable name on fixed panel");
                        var empty = cfg with { GameNick="" };
                        Check(analyzer.Read(frame,db,empty).Result?.CanAuto(empty)==true,"fixed panel without configured name");
                    }
                    if (i==3)
                    {
                        Check(!p.OpenControls && p.OpenReady,"verified without footer");
                        using var hidden = frame.Clone();
                        Cv2.Rectangle(hidden,scan.Layout.Field(609,1119,78,30),Scalar.Black,-1);
                        Check(analyzer.Read(hidden,db,cfg).Result?.CanAuto(cfg)!=true,"incomplete without footer");
                    }
                    if (i==4)
                    {
                        var wrong = cfg with { GameNick="OtherPlayer" };
                        var conflict = analyzer.Read(frame,db,wrong).Result!;
                        Check(!conflict.IdentitySeen && !conflict.CanAuto(wrong),"different nickname");
                        var review = new Tracker();
                        review.Observe(scan.Layout,conflict,0);
                        Check(review.Flush() is { Trusted:false },"keep mismatch for review");
                    }
                    var old = p with { Trusted=false, StableReadings=1, Rewind=false,
                        Mc=i==1 ? null : p.Mc, IdentitySeen=i==2 ? false : p.IdentitySeen, PositionVerified=false,
                        Left=i==2 ? p.Left! with { Nick="" } : p.Left, Jacket=i is 0 or 2 ? null : p.Jacket,
                        Ended=i!=3, AwaitingReveal=i==3, Picture=new(File.ReadAllBytes(args[i+3]),5000,"result") };
                    Check(store.Save(old,db,true,false)!=null && store.Attach(old)==null,label+" review");
                    if (i==1) Check(Recheck.Read(store,db,off,old,analyzer,true)==null,"disabled rewind retry");
                    var saved = Recheck.Apply(store,db,cfg,store.Get(old.Id)!.Play,analyzer,true,default);
                    Check(saved?.Status==States.Pending && store.Get(old.Id)?.Play is { } persisted &&
                        persisted.Rewind==p.Rewind && persisted.Raw==p.Raw && persisted.Mc==p.Mc && persisted.CanAuto(cfg),
                        label+" recheck and local queue");
                }
                Console.WriteLine($"PASS {id} {raw}");
            }
        }
        finally { Clean(folder); }
        Console.WriteLine($"PASS {assertions} evidence checks, no external calls");
        return 0;
    }
}
