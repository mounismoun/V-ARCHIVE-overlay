using System.Net;
using VTrack.Archive;
using VTrack.Storage;
using VTrack.Recognition;
namespace VTrack.Tests;

internal static partial class Program
{
    private static int assertions;
    static void Check(bool ok, string issue)
    {
        if (!ok) throw new InvalidOperationException("FAIL " + issue);
        assertions++;
    }
    static void Throws<T>(Action a) where T : Exception
    {
        try { a(); } catch (T) { assertions++; return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private sealed class Fake : HttpMessageHandler
    {
        public decimal? Best;
        public bool Combo, Wrong, Timeout, NoUpdate, AuthFail, Throttled;
        public int Posts, BadButton;
        public List<int> GetButtons = [];
        public string Body = "", Path = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri?.Scheme == "https" && request.RequestUri.Host == "v-archive.net", "host");
            Path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get)
            {
                Check(!request.Headers.Contains("Authorization"), "private token in GET");
                int button = int.Parse(request.RequestUri!.AbsolutePath.Split('/').Last());
                GetButtons.Add(button);
                if (button == BadButton) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                if (Throttled) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                RemoteRecord[] records = Best is decimal score ? [new RemoteRecord(0, "NM", score, Combo, null)] : [];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Format.Encode(new RemoteSet(true, Wrong ? 8 : 7, "fixture", button, records.Length, records))) };
            }
            Check(request.Headers.GetValues("Authorization").Single() == "fixture-key-not-real" && Path == "/client/open/7/score", "token header");
            Posts++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            var requestBody = Format.Decode<ScoreRequest>(Body);
            if (AuthFail) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (!NoUpdate) { Best = requestBody.Score; Combo = requestBody.MaxCombo == 1; }
            if (Timeout) throw new HttpRequestException("simulated timeout");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Format.Encode(new Response(true, !NoUpdate))) };
        }
    }
    static void TitleAliasChecks(Catalog db)
    {
        const string game = "Cata (feat. 앤씨아)";
        var song = db.Get(657)!;
        Check(db.Resolve("Cata (feat. NC.A)") == (song,true) &&
            db.Resolve("CATA (feat.앤씨아)") == (song,true),"exact game and archive titles");
        Check(!db.Resolve("앤씨아").Exact && !db.Resolve("Cata (feat. 앤시아)").Exact,
            "partial or similar aliases cannot verify a score");
        var changed = new Catalog([song with { Name="Different song" }]);
        Check(!changed.Resolve(game).Exact,"alias requires the expected archive title");
        var other = song with { Title=99999, Name=game };
        var collision = new Catalog([song,other]);
        Check(collision.Resolve(game).Song?.Title==other.Title &&
            !collision.Search("앤씨아").Any(s=>s.Title==song.Title),"canonical title takes precedence");
        var play = new Play { Title=song.Title, Button=4, Pattern="SC", Judge="NM", Rate=9997,
            Raw=999716, Breaks=0, Mc=true, Ended=true };
        var row = new Ui.Row(new(play,States.Review,""),db);
        Check(db.Search("앤씨아").Any(s=>s.Title==song.Title) &&
            new Ui.Criteria(Search:"앤씨아").Accept(row,0),"alias search in catalog and history");
        Check(ScoreRequest.From(play,db).Name=="Cata (feat. NC.A)","archive request keeps canonical name");
    }

    static void Core()
    {
        Catalog db = Catalog.Load();
        Check(!Capture.MonitorLoop.UseClient(CaptureMode.Auto,true) &&
            Capture.MonitorLoop.UseClient(CaptureMode.Auto,false),"auto borderless capture by OS support");
        Check(Capture.MonitorLoop.UseClient(CaptureMode.Client,true) &&
            !Capture.MonitorLoop.UseClient(CaptureMode.Windows,false),"capture overrides");
        Check(db.Songs.Length > 600, "db missing");
        TitleAliasChecks(db);
        TitleRecognitionChecks(db);
        Check(Analyzer.RoundTitlePrefix([new("Long Title",.98),new("long title",.97)])=="LONGTITLE" &&
            Analyzer.IsClippedTitle("LONGTITLE","Long Title (Extended Mix)") &&
            !Analyzer.IsClippedTitle("LONGTITLE","Another Long Title") &&
            !Analyzer.IsClippedTitle("LONGTITLE","Long Title"),"proper scoreboard prefix only");
        Check(Analyzer.RoundTitlePrefix([new("Short",.99),new("Short",.99)])==null &&
            Analyzer.RoundTitlePrefix([new("Long Title",.99),new("Long Title",.4)])==null &&
            Analyzer.RoundTitlePrefix([new("Long Title",.99),new("Long Title",.99),
                new("Other Title",.95),new("Other Title",.95)])==null,"short, weak or conflicting scoreboard titles");
        Check(db.Resolve("Alone").Song == null && db.Resolve("Alone", "Nauts").Song?.Title == 441, "duplicate song");
        Check(db.Get(0)?.ChartAt(6, "NM") != null, "id zero");
        Check(Analyzer.ParseRate("99.98%") == 9998 && Analyzer.ParseRate("100.01%") == null && Analyzer.ParseRate("9987") == null, "rate");
        Check(Analyzer.JudgeOf(new("HARD JUDGEMENT", .9), new("MAX JUDGEMENT", .99)) == null, "conflicting badge");
        Check(Analyzer.JudgeOf(new("MAX JUDGEMENT", .96), new("", 0)) == "MX", "max badge");
        Check(Analyzer.JudgeOf(new("", 0), new("", 0)) == null, "missing judge");
        Check(Analyzer.SelectSide(new Preferences { GameNick = "ME" }, "me", "other") == 1 && Analyzer.SelectSide(new Preferences { GameNick = "ME" }, "me", "me") == 0, "nick");
        Check(Analyzer.SelectSide(new Preferences { GameNick = "ME", Side = 1 }, "other", "ME") == 0, "conflicting side");
        Check(Vault.Parse("7\r\nfixture-key-not-real\r\n") == (7, "fixture-key-not-real"), "client account");
        using (var stage = new OpenCvSharp.Mat(540, 960, OpenCvSharp.MatType.CV_8UC3))
        {
            for (int side = 1; side <= 3; side++)
            {
                stage.SetTo(OpenCvSharp.Scalar.Black);
                int left = 40 + (side - 1) * 315;
                var lane = new OpenCvSharp.Rect(left, 0, 250, 481);
                stage.Rectangle(lane, OpenCvSharp.Scalar.White, 3);
                stage.Line(new(left, 414), new(left + 249, 414), OpenCvSharp.Scalar.White, 4);
                Check(LayoutFinder.Find(stage).Gear == side, "automatic gear position " + side);
                Check(LayoutFinder.Find(stage, 2).Gear == 2, "manual gear position " + side);
            }
        }
        Throws<InvalidDataException>(() => Vault.Parse("2 token\nextra"));
        Play sample = new() { Title = 0, Name = db.Get(0)!.Name, Profile = 7, Rate = 9957, Mc = true, Judge = "NM", Button = 6, Pattern = "NM", Trusted = true, Ended = true };
        Check(sample.Complete(db) && !(sample with { Rate = 10001 }).Complete(db) && !(sample with { Button = 7 }).Complete(db), "bounds");
        var payload = ScoreRequest.From(sample, db);
        Check(payload.Pattern == "NORMAL" && payload.Score == 99.57m && payload.MaxCombo == 1, "body types");
        Check(ScoreRequest.From(sample with { Judge = "HD", Pattern = "MX" }, db).Pattern == "MAXIMUM", "pattern vs judge");
        Check(ScoreRequest.From(sample with { Title = 441, Button = 4, Pattern = "NM" }, db).Composer == "Nauts", "disambiguation");
        var tracker = new Tracker();
        var result = new Layout(Screen.Freestyle, new(0, 0, 1280, 720), 0);
        var wide = result with { Frame = new(0, 0, 1920, 1080) };
        var select = new Layout(Screen.Select, default, 0);
        int count = 0;
        for (int i = 0; i < 30; i++) count += tracker.Observe(i >= 8 ? wide : result, sample, i * 220).Count;
        Check(count == 1, "same result after resize");
        tracker.Observe(select, null, 7200); tracker.Observe(select, null, 7600);
        for (int i = 0; i < 6; i++) count += tracker.Observe(result, sample, i * 220 + 8200).Count;
        Check(count == 2, "same score new play");
        var battle = new Layout(Screen.Round, new(0, 0, 228, 407), 1);
        Play b = sample with { Round = 1, Side = 1, Judge = "HD", Ended = false, Left = new("me", 9957, 0) };
        for (int i = 0; i < 6; i++) Check(tracker.Observe(battle, b, i * 500 + 12000).Count == 0, "mid-round snapshot");
        tracker.Observe(battle, b with { Round = 2, Judge = "MX" }, 15700);
        Check(tracker.Observe(battle, b with { Round = 2, Judge = "MX" }, 16000).Count == 0,
            "a later round cannot certify the previous live values");
        Check(tracker.Current is { Round: 2, Judge: "MX" } && tracker.Flush()==null, "new round stays in memory");
        var strict = new Tracker();
        strict.Observe(result, sample with { Trusted = false }, 10);
        strict.Observe(result, sample with { Trusted = false }, 220);
        Check(strict.Observe(result, sample, 460).Count == 0, "unverified samples do not count towards three trusted readings");
        strict.Observe(result, sample, 650);
        Check(strict.Observe(result, sample, 850).Count == 1, "trusted sample sequence");
        Check(strict.Observe(result, sample, 990, true).Count == 0, "manual trigger dedup");
        var end = new Tracker();
        var final = b with { Ended = true, Trusted = false, Gear=1, Breaks=0, IdentitySeen=true, Player="me" };
        end.Observe(battle, final, 0); end.Observe(battle, final, 350);
        Check(end.Observe(battle, final, 700).Count == 0, "MC effect alone cannot close a round");
        Check(end.Observe(battle, final with { Round = 2 }, 1100).Count == 0, "first transition sample");
        Check(end.Observe(battle, final with { Round = 2 }, 1400).Single() is { Round: 1, Trusted: false }, "preserve unresolved round");
        Check(end.Flush()?.Round == 2, "pending round");
        RoundChecks();
        FreestyleChecks(sample);
        BattleChecks(db);
        StorageChecks(sample,db);
        MatchChecks(sample);
        ProfileChecks();
        JacketChecks(sample, db).GetAwaiter().GetResult();
        Transactions(sample, db).GetAwaiter().GetResult();
        Console.WriteLine($"PASS {assertions} core, persistence, API and state checks. External calls: 0");
    }
    static async Task Transactions(Play sample,Catalog db)
    {
        var prefs = new Preferences { Nick = "fixture", UserNo = 7 };
        string folder = Scratch();
        try
        {
            var mock = new Fake();
            using var api = new Api(mock);
            using (var store = new Store(folder))
            {
                var vault = new Vault(store);
                var connect = new Sync(store,api,vault);
                string file = Path.Combine(folder,"account.txt");
                File.WriteAllText(file,"7\nfixture-key-not-real");
                mock.Wrong = true;
                try { await connect.Connect("fixture",Vault.ReadFile(file),default); throw new Exception("mismatched account accepted"); }
                catch (ApiFailure e) { Check(e.Auth && store.Settings.Profile == 0 && vault.Load(7) == null,"mismatched credentials leave no account"); }
                mock.Wrong = false;
                var linked = await connect.Connect("fixture",Vault.ReadFile(file),default);
                File.Delete(file);
                Check(linked.Profile == 7 && mock.Posts == 0 && vault.Load(7) == "fixture-key-not-real","one-time import");
                store.Dark = true;
                mock.GetButtons.Clear();
                mock.BadButton = 5;
                var partial = await connect.Refresh(prefs,true,default);
                Check(partial.Failed.SequenceEqual([5]) && mock.GetButtons.SequenceEqual(Format.Buttons) &&
                    store.Synced(7,8) != null && store.Synced(7,5) == null,"full sync continues after one failure");
                mock.GetButtons.Clear(); mock.BadButton = 0;
                await connect.Refresh(prefs,true,default,partial.Failed);
                Check(mock.GetButtons.SequenceEqual([5]) && store.Synced(7,5) != null,"retry missing buttons only");
                var p = sample with { SourceId = "1" };
                store.Save(p,db,false,true);
                Check(store.Save(p,db,false,true) == null && store.Save(p with { Id="2" },db,false,true) == null,"id and image dedup");
                Check(store.Take(8) == null && store.Take(7) != null && store.Take(7) == null,"exclusive queue lease by user");
                store.MarkPost(p.Id);
            }
            using var s = new Store(folder);
            var keys = new Vault(s);
            Check(s.Dark && keys.Load(7) == "fixture-key-not-real" && s.Backup == null,"DPAPI round trip and persisted theme");
            s.SaveKey(8,s.ProtectedKey(7)!);
            Check(keys.Load(8) == null,"protected key bound to account");
            Check(s.Counts(7) == (1,0,1) && s.Recent(7)[0].Status == States.Checking,"lost response recovery");
            mock.Best = 99.58m; mock.Combo = true;
            var sync = new Sync(s,api,keys);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Path.Contains("title=0") && mock.Posts == 0 && s.Counts(7).Pending == 0 &&
                s.Get(sample.Id)?.Status == States.Manual,"read only after possible submission");
            s.Merge(new RemoteSet(true,7,"fixture",6,0,[])); mock.Best = null;
            Play Next(string id) => sample with { Id = id, Session = "test" };
            Check(s.Save(new Play { Profile = 7 },db,true,true) == null,"no blank review row");
            var live = Next("round") with { MatchId="match",Round=1,Side=1,Left=new("me",9957,1),Mc=false,Ended=false };
            s.Save(live,db,true,true);
            Check(s.Save(live with { Ended=true },db,true,true)?.Play is { Ended:true,Rate:9957 } && s.Counts(7).Review == 1,"update pending round");
            var summary = live with { Id="final",Ended=true,Rate=null,Left=new("",null,null,Raw:995750),Right=new("",null,null,Raw:991020) };
            s.Save(summary,db,true,true);
            Check(s.Get("round")?.Play is { Rate:9957,Ended:true,Raw:995750 } && s.Get("final")==null,"summary enriches one row");
            Check(s.Save(summary,db,true,true) == null && s.Counts(7).Review == 1,"summary dedup");
            s.Exclude("round",7);
            s.Save(Next("versus") with { Round=1,Side=2 },db,false,true);
            Check(s.Get("versus")!.Status == States.Local && s.Counts(7).Pending == 0,"unverified battle blocked");
            s.Save(Next("3"),db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 1 && s.Get("3")!.Status == States.Posted,"upload success");
            Check(s.Remote(sample) == new Best(sample.Rate!.Value,true),"acknowledged update refreshes the right baseline immediately");
            s.Save(Next("4") with { Rate = 9991,Mc = false },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 2 && s.Get("4")!.Status == States.Posted &&
                Format.Decode<ScoreRequest>(mock.Body) is { Score:99.91m, MaxCombo:0 },"higher accuracy without MC submitted unchanged");
            mock.NoUpdate = true;
            s.Save(Next("mc-only") with { Rate=9980,Mc=true },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 3 && s.Get("mc-only")!.Status == States.Unchanged &&
                Format.Decode<ScoreRequest>(mock.Body) is { Score:99.80m, MaxCombo:1 },"lower accuracy with MC follows server decision");
            s.Save(Next("lower") with { Rate=9700,Mc=false },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 4 && s.Get("lower")?.Status == States.Unchanged,"lower score still submitted");
            foreach (string judge in new[] { "HD","MX" })
            {
                var special = Next(judge) with { Rate=9992,Judge=judge };
                s.Save(special,db,false,true);
                Check(s.Get(judge)!.Status == States.Pending && s.Get(judge)!.Play.Prior == null,"independent special judge");
                await sync.ProcessOne(prefs,db,default);
                Check(s.Get(judge)!.Status == States.Unchanged && Format.Decode<ScoreRequest>(mock.Body).Judge == judge,"actual judge sent");
            }
            mock.NoUpdate = false;
            var filePlay = Next("6") with { Rate=9993,Source="file",Trusted=false };
            s.Save(filePlay,db,true,true);
            Check(s.Get("6")!.Status == States.Review,"file review");
            Throws<InvalidDataException>(() => s.Save(filePlay with { Rate=10000,Reviewed=true },db,false,true,true));
            Check(s.Correct("6",7,db,db.Get(0)!,6,"NM")?.Status == States.Local &&
                s.Correct("6",7,db,db.Get(0)!,6,"NM") == null && s.Counts(7).Pending == 0,"manual correction only once and local");
            Check(s.Local(Next("local"))?.Rate != 9993,"manual results excluded from baseline");
            mock.Wrong = true;
            s.Save(Next("7") with { Rate=9994 },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 6 && s.NeedsKey(7) && s.Counts(7).Pending == 1,"wrong account halted without losing job");
            mock.Wrong = false; s.Activate(prefs);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 7 && s.Get("7")?.Status == States.Posted,"reconnected account resumes");
            mock.Timeout = true;
            s.Save(Next("8") with { Rate=9995 },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 8 && s.Get("8")!.Status == States.Checking,"lost response");
            s.Finish("8",States.Checking,"",0);
            await sync.ProcessOne(prefs,db,default);
            Check(mock.Posts == 8 && s.Counts(7).Pending == 0 && s.Get("8")!.Status == States.Manual,"re-read after timeout");
            mock.Timeout = false; mock.Throttled = true;
            s.Save(Next("9") with { Rate=9996 },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(s.Get("9")!.Attempts == 1 && s.Get("9")!.Status == States.Pending,"429 backoff");
            s.Delete("9",7);
            sync = new Sync(s,api,keys);
            mock.Throttled = false; mock.AuthFail = true;
            s.Save(Next("10") with { Rate=9998 },db,false,true);
            s.Save(Next("11") with { Rate=9999 },db,false,true);
            await sync.ProcessOne(prefs,db,default);
            Check(s.NeedsKey(7) && s.Get("10")!.Status == States.Error,"auth failure");
            Check(s.Get("11")!.Status == States.Error && s.Counts(7).Pending == 2,"hold all jobs for failed account");
            mock.AuthFail = false;
            s.Activate(prefs);
            await sync.ProcessOne(prefs,db,default); await sync.ProcessOne(prefs,db,default);
            Check(s.Counts(7).Pending == 0 && s.Get("11")!.Status == States.Posted,"reauthenticate held jobs");
            var selection = new SelectionScore(7,db.Get(0)!,6,"NM",9995,999569,true);
            var counts = s.Counts(7);
            var photos = s.Captures(7).Count;
            int posts = mock.Posts;
            Check(await sync.SendSelection(selection,prefs,db,default) &&
                Format.Decode<ScoreRequest>(mock.Body) is { Score:99.95m, MaxCombo:1, Pattern:"NORMAL", Judge:"NM", Button:6 },
                "selection submits displayed score");
            Check(s.Remote(sample) == new Best(9995,true),"selection refreshes remote cache");
            mock.NoUpdate = true;
            Check(!await sync.SendSelection(selection with { Mc=false },prefs,db,default),"manual best unchanged");
            mock.Wrong = true;
            try { await sync.SendSelection(selection,prefs,db,default); throw new Exception("wrong account"); }
            catch (ApiFailure e) { Check(e.Auth,"selection verifies profile before POST"); }
            Check(mock.Posts == posts+2 && s.Counts(7) == counts && s.Captures(7).Count == photos,
                "shortcut has no play, review, queue or photo");
            s.Dispose();
            Check(!File.ReadAllText(Path.Combine(folder,"vtrack.db")).Contains("fixture-key-not-real"),"no plaintext credentials in DB");
        }
        finally { Clean(folder); }
    }
    static string Scratch() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"VTrackTests-" + Guid.NewGuid().ToString("N"))).FullName;
    static void Clean(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.Exists && info.Name.StartsWith("VTrackTests-") && info.Parent!.FullName == new DirectoryInfo(Path.GetTempPath()).FullName.TrimEnd(Path.DirectorySeparatorChar))
            info.Delete(true);
    }
}
