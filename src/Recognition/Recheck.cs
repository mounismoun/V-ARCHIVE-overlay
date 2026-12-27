using OpenCvSharp;
using VTrack.Storage;

namespace VTrack.Recognition;

// Re-read only a DB-linked original. One fully verified Freestyle frame may
// qualify on explicit retry, never as a substitute for online identity or round evidence.
internal static class Recheck
{
    internal readonly record struct BatchResult(int Processed, int Queued, int Skipped, int Errors);

    internal static LedgerRow? Apply(Store store,Catalog catalog,Preferences cfg,Play play,Analyzer analyzer,
        bool explicitRetry,CancellationToken ct)
    {
        var read = Read(store,catalog,cfg,play,analyzer,explicitRetry);
        if (read == null || ct.IsCancellationRequested || store.Settings.Profile != cfg.Profile) return null;
        bool allow = read.Complete(catalog) && read.CanAuto(cfg);
        return store.Save(read,catalog,!allow,allow,replaceReview:true);
    }

    // Only the IDs confirmed at the start are eligible. A new live play never joins a running batch.
    internal static BatchResult Batch(Store store,Catalog catalog,Preferences cfg,IReadOnlyList<string> ids,
        Action<BatchResult> progress,CancellationToken ct)
    {
        using var analyzer = new Analyzer();
        int processed = 0, queued = 0, skipped = 0, errors = 0;
        foreach (var id in ids)
        {
            if (ct.IsCancellationRequested || store.Settings.Profile != cfg.Profile) break;
            try
            {
                var row = store.Get(id);
                var saved = row is { Status:States.Review } ?
                    Apply(store,catalog,cfg,row.Play,analyzer,true,ct) : null;
                if (saved == null && ct.IsCancellationRequested) break;
                if (saved == null) skipped++;
                else if (saved.Status == States.Pending) queued++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                OpenCVException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or ArgumentException or OverflowException)
            {
                errors++;
            }
            progress(new(++processed,queued,skipped,errors));
        }
        return new(processed,queued,skipped,errors);
    }

    internal static Play? Read(Store store,Catalog catalog,Preferences cfg,Play p,Analyzer analyzer,bool explicitRetry = false)
    {
        if (p.Profile != cfg.Profile || p.Source != "live" || p.Reviewed ||
            store.Get(p.Id)?.Status != States.Review) return null;
        var captures = store.Captures(cfg.Profile,p.Id);
        var original = captures.FirstOrDefault(c => c.Kind == (p.Round == null ? "result" : "panel"));
        if (original == null || store.Original(original) is not { } bytes) return null;
        using var image = Cv2.ImDecode(bytes,ImreadModes.Color);
        if (image.Empty()) return null;
        var read = analyzer.Read(image,catalog,cfg).Result;
        // Older builds could lose both fields together on the Enter fade. Fill only
        // missing values on explicit retry of a fully verified, otherwise identical play.
        if (explicitRetry && !p.Battle && !p.Conflict && p.Ended && !p.AwaitingReveal &&
            p.StableReadings >= 1 && p.Breaks == null && p.Mc == null &&
            read != null && p.Title == read.Title && Tracker.VerifiedFrame(read))
            p = p with { Breaks = read.Breaks, Mc = read.Mc };
        if (read is not { Title: not null, Conflict: false } || p.Round != read.Round ||
            p.OpenMatch != read.OpenMatch || (p.MatchMode == "team") != (read.MatchMode == "team") ||
            p.Button != read.Button || p.Pattern != read.Pattern ||
            read.Rate != p.Rate || p.Breaks != read.Breaks || p.Side != read.Side ||
            p.Round == null && (read.Mc != p.Mc || read.Raw != p.Raw || read.Judge != p.Judge)) return null;
        if (p.Round != null && (p.Left?.Rate != read.Left?.Rate || p.Right?.Rate != read.Right?.Rate ||
            p.Left?.Breaks != read.Left?.Breaks || p.Right?.Breaks != read.Right?.Breaks ||
            p.Lead != read.Lead || p.Leader != read.Leader || read.Judge != null && p.Judge != read.Judge)) return null;
        bool enough = p.StableReadings >= ReviewIssues.Required ||
            explicitRetry && p.StableReadings >= 1 && p.Title == read.Title && Tracker.VerifiedFrame(read);
        bool verified = p.Ended && !p.AwaitingReveal && p.Round == null && enough && read.Trusted && read.Jacket?.Agrees == true &&
            !p.Conflict && (p.Title == null || p.Title == read.Title) &&
            (!p.Battle || p.IdentitySeen && read.IdentitySeen && p.Player == read.Player);
        if (!verified && p.Conflict) return null;
        var next = p with { Title = read.Title, Name = read.Name, Jacket = read.Jacket, Trusted = verified };
        var reason = p.Battle ? p.Reason : read.Reason;
        if (!p.Battle && read.Jacket?.Agrees != true) reason = (reason + "\n곡명과 재킷 일치 여부 확인 필요").Trim();
        return next with { Reason = verified ? "" : ReviewIssues.Describe(next, reason) };
    }
}
