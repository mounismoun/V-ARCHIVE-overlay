using VTrack.Recognition;
using VTrack.Storage;
using OpenCvSharp;
using VTrack.Archive;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Tests;

internal static partial class Program
{
    sealed class CoverServer(byte[] data) : HttpMessageHandler
    {
        public int Requests;
        public bool Block;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri == "https://v-archive.net/s3/images/jackets/0.jpg" &&
                request.Headers.Authorization == null, "public jacket request for ID zero");
            Requests++;
            var reply = new HttpResponseMessage(Block ? System.Net.HttpStatusCode.TooManyRequests : System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(data) };
            reply.Content.Headers.ContentType = new("image/jpeg");
            return Task.FromResult(reply);
        }
    }

    static async Task JacketChecks(Play sample, Catalog db)
    {
        var frame = new Layout(Screen.Freestyle, new Rect(0, 0, 1920, 1080), 0);
        var bad = sample with { Trusted = false, Jacket = new(81, "Nightmare", false, true) };
        var good = sample with { Jacket = new(0, sample.Name, true, false) };
        var t = new Tracker();
        for (int i = 0; i < 5; i++)
            Check(t.Observe(frame, i == 3 ? sample : bad, 400*i).Count == 0 && t.Retrying == i+1, "five new frames required");
        var refused = t.Observe(frame, bad, 2000).Single();
        Check(!refused.Trusted && refused.Conflict && refused.Reason.Contains("Nightmare") && !refused.CanAuto(new()), "both candidates retained");
        Check(t.Observe(frame, good, 2500).Count == 0 && t.Flush() == null, "one review after five retries");
        var resolved = new Tracker();
        resolved.Observe(frame, bad, 100);
        for (int i = 1; i <= 4; i++) resolved.Observe(frame, bad, 100+i*300);
        Check(resolved.Observe(frame, good, 1600).Count == 0 && resolved.Retrying == 0, "resolve on final retry");
        Check(resolved.Observe(frame, good, 1900).Count == 0 && resolved.Observe(frame, good, 2200).Single().Trusted, "three stable measurements after recovery");
        var early = new Tracker();
        early.Observe(frame, bad, 0);
        Check(early.Flush() is { Conflict: true, Trusted: false }, "early exit stays review only");
        var battle = new Tracker();
        var board = frame with { Kind = Screen.Round };
        for (int i = 0; i < 8; i++)
        {
            var live = bad with { Ended = false, Round = 1, Left = new("A", 9950+i, 1), Side = 1, Rate = 9950+i };
            Check(battle.Observe(board, live, 300*i).Count == 0, "retry exhaustion cannot end gameplay");
        }
        Check(battle.Current is { Rate: 9957, Conflict: true } && battle.Flush()==null, "retain live rate after conflict");
        var summary = frame with { Kind = Screen.MatchResult };
        var row = bad with { Round = 1, Left = new("", null, null, Raw: 995700), Right = new("", null, null, Raw: 999000), Rate = null };
        var matched = new Tracker();
        matched.Observe(board, good with { Round = 1, Ended = false, Side = 1, Left = new("A", 9957, 0) }, 0);
        for (int i = 1; i <= 5; i++)
            Check(matched.ObserveSummary(summary, [row], 300*i, false).Count == 0 && matched.Retrying == i, "summary retries by row");
        Check(matched.ObserveSummary(summary, [row], 1800, false).Single() is { Rate: 9957, Conflict: true, Trusted: false }, "summary keeps gameplay rate");

        string folder = Path.Combine(Path.GetTempPath(), "VTrackJacket-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var s = new Store(folder);
            var small = new Catalog([db.Get(0)!, db.Get(81)!], s.Jackets);
            using var white = new Mat(120, 120, MatType.CV_8UC3, Scalar.White);
            Check(JacketMatcher.Feature(white) == null, "blank frame has no signature");
            white.Rectangle(new Rect(0, 0, 60, 120), Scalar.Black, -1);
            var server = new CoverServer(white.ImEncode(".jpg"));
            using var client = new Api(server);
            var one = new Catalog([db.Get(0)!], s.Jackets);
            Check((await s.Jackets.Load(one, client, null, default)).Fetched == 1, "first download");
            Check((await s.Jackets.Load(one, client, null, default)).Fetched == 0 && server.Requests == 1, "reuse cache");
            Check(s.Jackets.Image(0)?.IsFrozen == true && s.Jackets.Match(white) is { Title: 0, Strong: true }, "tile and identity");
            Check(Analyzer.Identify((null, "", false), white, small) is { Song.Title: 0, Certain: false }, "image alone needs review");
            Check(Analyzer.Identify((small.Get(81), "Nightmare", true), white, small) is { Jacket.Conflict: true, Certain: false }, "strong disagreement");
            Check(s.Save(bad with { Trusted = true }, small, false, true)?.Status == States.Review && s.Counts(7).Pending == 0, "conflict cannot queue");
            string file = Path.Combine(folder, "Jackets", "0.jpg");
            File.WriteAllText(file, "corrupt");
            Check((await s.Jackets.Load(one, client, null, default)).Fetched == 1 && server.Requests == 2, "repair damaged cache");
            File.Copy(file, Path.Combine(folder, "Jackets", "81.jpg"));
            await s.Jackets.Load(small, null, null, default);
            Check(s.Jackets.Match(white) is { Strong: false }, "identical jackets abstain");
            File.Delete(file);
            server.Block = true;
            Check((await s.Jackets.Load(small, client, null, default)) is { Stopped: true, Ready: 1, Failed: 1 }, "stop on rate limit");
        }
        finally { Directory.Delete(folder, true); }
    }

    static int JacketCases(string folder, string[] paths)
    {
        using var analyzer = new Analyzer();
        var cache = new JacketCache(folder);
        var db = new Catalog(Catalog.Load().Songs, cache);
        Console.WriteLine(cache.Load(db, null, null, default).GetAwaiter().GetResult());
        int count = 0, correct = 0, conflict = 0;
        foreach (var path in paths)
        {
            using var image = Cv2.ImRead(path);
            var a = analyzer.Read(image, db, new());
            foreach (var p in a.Rounds ?? (a.Result == null ? [] : new[] { a.Result }))
            {
                count++;
                if (p.Jacket?.Agrees == true) correct++;
                if (p.Conflict) conflict++;
                Console.WriteLine($"{p.Title} {p.Name} hit={p.Jacket?.Title} {p.SongCheck}");
            }
        }
        Console.WriteLine($"checked={count} agree={correct} conflict={conflict}");
        return count > 0 && correct == count ? 0 : 1;
    }
}
