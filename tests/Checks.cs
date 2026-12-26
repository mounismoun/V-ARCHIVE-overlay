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
    private sealed class MockVault : IVault
    {
        public string? Load(int id, bool readOnly = false) => readOnly ? null : "fixture-key-not-real";
        public void Put(int id, string token, bool readOnly = false) => throw new NotSupportedException();
        public void Remove(int id, bool readOnly = false) => throw new NotSupportedException();
    }
    private sealed class Fake : HttpMessageHandler
    {
        public decimal? Best;
        public bool Combo, Wrong, Timeout, NoUpdate, AuthFail, Throttled;
        public int Posts;
        public string Body = "", Path = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri?.Scheme == "https" && request.RequestUri.Host == "v-archive.net", "host");
            Path = request.RequestUri!.PathAndQuery;
            if (request.Method == HttpMethod.Get)
            {
                Check(!request.Headers.Contains("Authorization"), "private token in GET");
                if (Throttled) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                RemoteRecord[] records = Best is decimal score ? [new RemoteRecord(0, "NM", score, Combo, null)] : [];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Format.Encode(new RemoteSet(true, Wrong ? 8 : 7, "fixture", 6, records.Length, records))) };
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
    static void Core()
    {
        Catalog db = Catalog.Load();
        Check(db.Songs.Length > 600, "db missing");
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
        Check(Sync.NeedsConfirmation(sample, new Best(9990, false)) && Sync.NeedsConfirmation(sample with { Mc = false }, new Best(9900, true)), "mc-only");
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
        var done = tracker.Observe(battle, b with { Round = 2, Judge = "MX" }, 16000).Single();
        Check(!done.Trusted && !done.Ended && done.Round == 1 && done.Judge == "HD", "round review");
        Check(tracker.Flush() is { Round: 2, Judge: "MX" }, "new round");
        var strict = new Tracker();
        strict.Observe(result, sample with { Trusted = false }, 10);
        strict.Observe(result, sample with { Trusted = false }, 220);
        Check(strict.Observe(result, sample, 460).Count == 0, "unverified samples do not count towards three trusted readings");
        strict.Observe(result, sample, 650);
        Check(strict.Observe(result, sample, 850).Count == 1, "trusted sample sequence");
        Check(strict.Observe(result, sample, 990, true).Count == 0, "manual trigger dedup");
        var end = new Tracker();
        var final = b with { Ended = true, Trusted = false };
        end.Observe(battle, final, 0); end.Observe(battle, final, 350);
        Check(end.Observe(battle, final, 700).Single().Trusted == false, "manual confirmation for versus");
        Check(end.Observe(battle, final with { Round = 2 }, 1100).Count == 0, "avoid duplicate when round changes");
        Check(end.Flush()?.Round == 2, "pending round");
        MatchChecks(sample);
        ProfileChecks();
        JacketChecks(sample, db).GetAwaiter().GetResult();
        Transactions(sample, db).GetAwaiter().GetResult();
        Console.WriteLine($"PASS {assertions} core, persistence, API and state checks. External calls: 0");
    }
    static async Task Transactions(Play sample, Catalog db)
    {
        var prefs = new Preferences { Nick = "fixture", UserNo = 7, AutoUpload = true };
        var folder = Path.Combine(Path.GetTempPath(), "VTrackTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var store = new Store(folder))
            {
                var p = sample with { SourceId = "1" };
                store.Settings = prefs;
                store.Save(p, db, false, true);
                Check(store.Save(p, db, false, true) == null, "duplicate");
                Check(store.Save(p with { Id = "2" }, db, false, false) == null, "duplicate import");
                Check(store.Take(8, true) == null && store.Take(7, false) == null, "profile and auto gates");
                Check(store.Take(7, true) != null, "queue");
                store.MarkPost(p.Id);
            }
            using var s = new Store(folder);
            Check(s.Counts(7) == (1, 0, 1) && s.Recent(7)[0].Status == States.Recheck, "reopen recovery");
            var mock = new Fake { Best = 99.58m, Combo = true };
            using var api = new Api(mock);
            var sync = new Sync(s, api, new MockVault());
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Path.Contains("title=0") && mock.Posts == 0 && s.Counts(7).Pending == 0, "read before retry");
            s.Merge(new RemoteSet(true, 7, "fixture", 6, 0, []));
            mock.Best = null;
            Play Next(string id) => sample with { Id = id, Session = "test" };
            Check(s.Save(new Play { Profile = 7 }, db, true, true) == null, "no blank review row");
            var liveRound = Next("round") with { MatchId = "match", Round = 1, Side = 1, Left = new("me", 9957, 1), Mc = false, Ended = false };
            s.Save(liveRound, db, true, true);
            var advance = liveRound with { Ended = true };
            Check(s.Save(advance, db, true, true)?.Play is { Ended:true, Rate:9957 } && s.Counts(7).Review == 1, "advance updates pending round");
            var summary = liveRound with { Id = "final", Ended = true, Rate = null, Left = new("", null, null, Raw: 995750), Right = new("", null, null, Raw: 991020) };
            s.Save(summary, db, true, true);
            Check(s.Get("round")?.Play is { Rate: 9957, Ended: true, Raw: 995750 } && s.Get("final") == null, "summary enriched one row");
            Check(s.Save(summary, db, true, true) == null && s.Counts(7).Review == 1, "summary dedup");
            s.Delete("round", 7);
            s.Save(Next("versus") with { Round = 1, Side = 2 }, db, false, true);
            Check(s.Get("versus")!.Status == States.Local && s.Counts(7).Pending == 0, "never auto-post a normal judge battle");
            s.Save(Next("filtered"), db, false, true);
            s.Settings = prefs with { Buttons = [4] };
            await sync.ProcessOne(prefs, db, default);
            Check(s.Get("filtered")!.Status == States.Local && mock.Posts == 0, "deselected button blocked before post");
            s.Settings = prefs;
            s.Save(Next("3"), db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Posts == 1 && s.Get("3")!.Status == States.Posted && s.Remote(sample)?.Rate == 9957, "upload and refresh");
            s.Save(Next("4") with { Rate = 9991, Mc = false }, db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Posts == 1 && s.Get("4")!.Status == States.Manual, "protect existing MC");
            s.Save(Next("5") with { Rate = 9992, Judge = "HD" }, db, false, true);
            Check(s.Get("5")!.Status == States.Local, "special judge");
            s.Save(Next("6") with { Rate = 9993, Source = "file", Trusted = false }, db, true, true);
            Check(s.Get("6")!.Status == States.Review, "file review");
            s.Save(Next("6") with { Reviewed = true }, db, false, false, true);
            Check(s.Get("6")!.Status == States.Local, "manual review");
            mock.Wrong = true;
            s.Save(Next("7") with { Rate = 9994 }, db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Posts == 1 && !s.Settings.AutoUpload, "wrong account");
            mock.Wrong = false; s.Settings = prefs;
            mock.Timeout = true;
            s.Save(Next("8") with { Rate = 9995 }, db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Posts == 2 && s.Get("8")!.Status == States.Recheck, "lost response");
            s.Finish("8", States.Recheck, "", 0);
            await sync.ProcessOne(prefs, db, default);
            Check(mock.Posts == 2 && s.Counts(7).Pending == 0, "re-read after timeout");
            mock.Timeout = false; mock.Throttled = true;
            s.Save(Next("9") with { Rate = 9996 }, db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(s.Get("9")!.Attempts == 1, "429 backoff");
            s.Delete("9", 7);
            mock.Throttled = false; mock.AuthFail = true;
            s.Save(Next("10") with { Rate = 9998 }, db, false, true);
            s.Save(Next("11") with { Rate = 9999 }, db, false, true);
            await sync.ProcessOne(prefs, db, default);
            Check(!s.Settings.AutoUpload && s.Get("10")!.Status == States.Error, "auth failure");
            Check(s.Get("11")!.Status == States.Error && s.Counts(7).Pending == 0, "stop all jobs for failed account");
            mock.AuthFail = false; mock.NoUpdate = true;
            s.Settings = prefs;
            s.Enqueue("5", 7);
            await sync.ProcessOne(prefs, db, default);
            Check(s.Get("5")!.Status == States.Unchanged && mock.Body.Contains("\"judge\":\"HD\""), "unchanged special judge");
            s.Dispose();
            Check(!File.ReadAllText(Path.Combine(folder, "vtrack.db")).Contains("fixture-key-not-real"), "credential persisted");
        }
        finally
        {
            foreach (string filename in new[] { "vtrack.db", "vtrack.db-shm", "vtrack.db-wal" }) File.Delete(Path.Combine(folder, filename));
            if (Directory.Exists(folder)) Directory.Delete(folder, false);
        }
    }
}
