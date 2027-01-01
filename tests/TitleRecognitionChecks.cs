using OpenCvSharp;
using VTrack.Recognition;
using VTrack.Storage;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    static void TitleRecognitionChecks(Catalog db)
    {
        var cases = new (int Id,string Text)[] {
            (690,"Gregorius I Symphony"), (690,"Gregorius l Symphony"), (690,"Gregorius 1 Symphony"),
            (751,"ALTER/ΘgØ"), (751,"ALTER/∂gØ"), (751,"ALTER/EgO"), (751,"ALTER/Əg0"),
            (702,"kohiodoshi"), (740,"Loschen"), (767,"The Castle of Bathory"),
            (794,"MEGATONiX PHANTOM"), (824,"Just Let It All Go (feat. TRIANGLE)"),
            (191,"WONDER SLOT 777"), (770,"DATAMOSHTT"), (163,"POPISTARS"),
            (491,"LoveXPanic"), (694,"OperationODOTABATA!"),
            (469,"DataErrOr"), (469,"DataError"), (469,"DataErrＯr"),
            (704,"CHiNEMATiC"), (692,"HIGHSLANDER"), (699,"Tokg Train"),
            (699,"Tokq Train"), (733,"#IfleEE"), (861,"PARALLAX TRACE (feat. HlAH)"),
            (301,"ADZZZZ"), (332,"DZ"), (588,"E:EE"), (323,"Supersonic ZOIl"),
            (191,"WONDER SLOT TTT"), (838,"샐로우 컵 보스 ~RVNBAEK Remix~"),
            (549,"IINew Game Startll"), (9,"BoomI")
        };
        foreach (var (id,text) in cases)
        {
            Check(!db.Resolve(text).Exact && db.PrintedCandidate(text)?.Title == id,"OCR-only candidate "+text);
            Check(Analyzer.PrintedVotes(db,[new(text,.9),new(text,.88)])?.Title == id,"two readings "+text);
        }
        Check(db.PrintedCandidate("ALTER/g")==null && db.PrintedCandidate("Gregorius II Symphony")==null,
            "incomplete or extra letters");
        Check(Analyzer.PrintedVotes(db,[new(cases[0].Text,.99),new(cases[0].Text,.79)])==null &&
            Analyzer.PrintedVotes(db,[new(cases[0].Text,.99),new(cases[0].Text,.99),new(cases[4].Text,.9)])==null,
            "weak or conflicting OCR alternatives");
        Check(Analyzer.PrintedVotes(db,[new("DataErrOr",.99),new("DataErr0r",.92)])?.Title==469 &&
            Analyzer.PrintedVotes(db,[new("DataErrOr",.99),new("DataErrOr",.99),new("D2",.95)])==null,
            "original readings can support but never contradict an alternative");
        Check(db.PrintedCandidate("Tok6 Train")==null && db.PrintedCandidate("TokQ Train")?.Title==699 &&
            db.PrintedCandidate("Permutation Part.3")==null &&
            db.PrintedCandidate("Permutation Part.I")?.Title==829 && db.PrintedCandidate("Permutation Part.Z")?.Title==826,
            "different digit or edition cannot match");
        var data = db.Get(469)!;
        var other = data with { Title=10002, Name="DataError" };
        Check(new Catalog([data,other]).PrintedCandidate("DataError")==null &&
            new Catalog([data,other]).Resolve("DataError")==(other,true),"a real alternate title wins");
        var near = new Catalog([data with { Name="Test1" },other with { Name="TestI" }]);
        Check(near.PrintedCandidate("Testl")==null,"do not guess colliding shapes");
        var original = db.Get(690)!;
        var exact = original with { Title=10001,Name=cases[0].Text };
        var clash = new Catalog([original,exact]);
        Check(clash.PrintedCandidate(exact.Name)==null && clash.Resolve(exact.Name)==(exact,true),
            "canonical names take priority");
        var two = new Catalog([original,exact with { Name="Gregorius / Symphony" }]);
        Check(two.PrintedCandidate(exact.Name)==null,"ambiguous alternative");
        foreach (var song in db.Songs)
        {
            Check(db.PrintedCandidate(song.Name)==null,"never replace "+song.Name);
            // Exercise every numeric position, including multiple occurrences of the same digit.
            const string letters = "OIZEASGTBG";
            for (int i=0; i<song.Name.Length; i++)
            {
                if (!char.IsAsciiDigit(song.Name[i])) continue;
                var chars = song.Name.ToCharArray();
                chars[i] = letters[chars[i]-'0'];
                var read = new string(chars);
                Check(db.PrintedCandidate(read)?.Title==song.Title,"digit substitution "+read);
            }
            foreach (var key in PrintedTitle.Keys(song.Name))
                Check(db.PrintedCandidate(key) is not { } found || found.Title == song.Title,"collision "+key);
        }
        Check(!PrintedTitle.Keys(new string('|',100)+"suffix").Any(),"bounded expansion");

        string folder = Scratch();
        try
        {
            using (var log = new Capture.RecognitionLog(folder))
            {
                var p = new Play { Title=595, Round=3, Player="private-player", Reason="private-message" };
                log.Observe(Screen.Round,p,false,0);
                log.Observe(Screen.Round,p,false,0);
                log.Observe(Screen.Other,p,true,0);
            }
            var lines = File.ReadAllLines(Path.Combine(folder,"recognition.log"));
            Check(lines.Length==2 && lines.All(s=>!s.Contains("private")) && lines[1].Contains("waitingForTable=True"),
                "log state changes without private fields");
        }
        finally { Clean(folder); }
    }

    static int TitleEvidence(Analyzer analyzer, Catalog catalog, string[] args)
    {
        var cache = new JacketCache(args[1]);
        var db = new Catalog(catalog.Songs,cache);
        cache.Load(db,null,null,default).GetAwaiter().GetResult();
        var cfg = new Preferences { UserNo=7, GameNick=args[2] };
        var cases = new List<(string File,int Id,int Raw,int Breaks)> { (args[3],690,983891,9), (args[4],751,991967,2) };
        if (args.Length>7) cases.Add((args[7],469,997914,0));
        foreach (var (file,id,raw,breaks) in cases)
        {
            var bytes = File.ReadAllBytes(file);
            using var image = Cv2.ImDecode(bytes,ImreadModes.Color);
            Check(analyzer.Read(image,catalog,cfg).Result?.Trusted==false,"OCR alternative requires a jacket "+id);
            var scan = analyzer.Read(image,db,cfg);
            var p = scan.Result ?? throw new Exception("no result");
            Check(p.Title==id && p.Raw==raw && p.Rate==raw/100 && p.Breaks==breaks && p.Mc==(breaks==0) &&
                p.Button==4 && p.Pattern=="SC" && p.Judge=="NM" && Tracker.VerifiedFrame(p) &&
                new Tracker().Observe(scan.Layout,p,100).Single().CanAuto(cfg),"original "+id);
            string folder = Scratch();
            try
            {
                using var store = new Store(folder);
                store.Settings = cfg;
                var old = p with { Trusted=false, ValuesVerified=false, StableReadings=id==469 ? 2 : 3,
                    Reason="곡명 확인 필요", Picture=new(bytes,p.At,"result") };
                Check(store.Save(old,db,true,false)?.Status==States.Review && store.Attach(old)==null,"review "+id);
                var saved = Recheck.Apply(store,db,cfg,store.Get(old.Id)!.Play,analyzer,true,default);
                Check(saved?.Status==States.Pending && saved.Play.CanAuto(cfg) && saved.Play.Raw==raw &&
                    saved.Play.Title==id && saved.Play.Name==db.Get(id)!.Name,"retry "+id);
                Console.WriteLine($"PASS {p.Name} {p.Raw} {p.Rate} BREAK {p.Breaks} live + retry");
            }
            finally { Clean(folder); }
        }
        using var god = Cv2.ImRead(args[5]);
        var board = analyzer.Read(god,db,cfg);
        Check(board.Layout.Kind==Screen.Round && board.Result is { Title:595, Round:3, Rate:9684, Breaks:1, Ended:false },
            "God Machine mid-round frame");
        foreach (var kind in new[] {Screen.Select,Screen.Other})
        {
            var t = new Tracker();
            t.Context("ladder",0); t.Context("ladder",300);
            t.Observe(board.Layout,board.Result,500); t.Observe(board.Layout,board.Result,850);
            var missing = new Layout(kind,default,0);
            Check(t.Current?.Title==595 && new long[]{1000,1400,1800,6200,7000}.All(ms =>
                t.Observe(missing,null,ms).Count==0) && t.Flush()==null && t.InMatch==(kind==Screen.Other),
                "discard mid-play score on "+kind);
        }
        Console.WriteLine("PASS God Machine no premature review");
        using var team = Cv2.ImRead(args[6]);
        Check(analyzer.Read(team,db,cfg).Result is { Title:781, Raw:996974, Trusted:true, Jacket.Agrees:true },
            "kanji team result");
        Console.WriteLine("PASS 脳天直撃 996974");
        return 0;
    }
}
