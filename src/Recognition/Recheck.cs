using OpenCvSharp;
using VTrack.Storage;

namespace VTrack.Recognition;

// Inbox retries require DB-linked originals. The live chart retry uses the matching
// panel and summary before saving. Open group identity can only be recovered
// from the same local card on an explicit retry.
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
        return Verify(catalog,cfg,p,analyzer,explicitRetry,bytes,() =>
            captures.FirstOrDefault(c => c.Kind == "summary") is { } summary ? store.Original(summary) : null);
    }

    // Only newly completed, otherwise verified rounds receive this one retry. Never
    // scan unrelated inbox items or promote conflicting chart/identity readings.
    internal static Play RetryChart(Play p,Catalog catalog,Preferences cfg,Analyzer analyzer)
    {
        if (p is not { Reason:RoundState.ChartIssue, Trusted:false, ChartSeen:false, Round:not null,
            Picture.Kind:"panel", Summary.Kind:"summary", Ended:true, ResultsMatched:true, IdentitySeen:true } ||
            p.Profile != cfg.Profile) return p;
        try
        {
            return Verify(catalog,cfg,p,analyzer,true,p.Picture.Bytes,() => p.Summary.Bytes) ?? p;
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidDataException or ArgumentException or
            Microsoft.ML.OnnxRuntime.OnnxRuntimeException or OverflowException)
        {
            return p with { ChartDetail = p.ChartDetail + "\n원본 이미지 재판독에 실패했습니다." };
        }
    }

    static Play? Verify(Catalog catalog,Preferences cfg,Play p,Analyzer analyzer,bool explicitRetry,
        byte[] bytes,Func<byte[]?> summaryBytesForRound)
    {
        using var image = Cv2.ImDecode(bytes,ImreadModes.Color);
        if (image.Empty()) return null;
        var scan = analyzer.Read(image,catalog,cfg);
        var read = scan.Result;
        if (read?.Rewind == true && !cfg.SaveRewind || p.Rewind && read?.Rewind != true) return null;
        if (explicitRetry && read is { Rewind:true, ValuesVerified:true } && !p.Battle &&
            p.Mc == null && p.Title == read.Title && p.Breaks == read.Breaks)
            p = p with { Mc = read.Mc };
        // Older builds could lose both fields together on the Enter fade. Fill only
        // missing values on explicit retry of a fully verified, otherwise identical play.
        if (explicitRetry && !p.Battle && !p.Conflict && p.Ended && !p.AwaitingReveal &&
            p.StableReadings >= 1 && p.Breaks == null && p.Mc == null &&
            read != null && p.Title == read.Title && Tracker.VerifiedFrame(read))
            p = p with { Breaks = read.Breaks, Mc = read.Mc };
        // Correct an old SC guess only when the same original reproduces the
        // uncertain narrow guess AND independently confirms the full MX label.
        bool clipped = explicitRetry && p.Pattern == "SC" && read is { OpenClippedMx:true, Pattern:"MX" };
        if (read is not { Title: not null, Conflict: false } ||
            p.Round != read.Round && !(explicitRetry && p.Round != null && read.Round == null && scan.Layout.Kind == Screen.Round) ||
            p.OpenMatch != read.OpenMatch || (p.MatchMode == "team") != (read.MatchMode == "team") ||
            p.Button != read.Button || p.Pattern != read.Pattern && !clipped ||
            read.Rate != p.Rate || p.Breaks != read.Breaks || p.Side != read.Side ||
            p.Round == null && (read.Mc != p.Mc || read.Raw != p.Raw || read.Judge != p.Judge)) return null;
        if (p.Round != null && (p.Left?.Rate != read.Left?.Rate || p.Right?.Rate != read.Right?.Rate ||
            p.Left?.Breaks != read.Left?.Breaks || p.Right?.Breaks != read.Right?.Breaks ||
            p.Lead != read.Lead || p.Leader != read.Leader || read.Judge != null && p.Judge != read.Judge)) return null;
        if (explicitRetry && p.Round != null && !p.OpenMatch &&
            p.Reason is RoundState.ComboIssue or RoundState.JudgeIssue or RoundState.ChartIssue)
        {
            if (!p.Ended || !p.ResultsMatched || !p.IdentitySeen || p.Conflict || read.Title != p.Title ||
                !read.IdentitySeen || !read.ChartSeen || read.JudgeClash ||
                !(read.Jacket?.Agrees == true || read.ClippedRoundTitle && read.Jacket?.Title == p.Title) ||
                scan.Layout.Kind != Screen.Round || summaryBytesForRound() is not { } summaryBytes) return null;
            var restored = RestoreRoundField(p,read,analyzer,image,scan.Layout);
            if (restored == null) return null;
            using var final = Cv2.ImDecode(summaryBytes,ImreadModes.Color);
            if (final.Empty()) return null;
            var row = analyzer.Read(final,catalog,cfg,wanted:n => n == p.Round).Rounds?.SingleOrDefault();
            if (row is not { Conflict:false, Ended:true } || row.Title != p.Title || !RoundState.RowChart(read,row) ||
                read.ClippedRoundTitle && !row.ExactResultTitle ||
                row.Button != p.Button || row.Pattern != p.Pattern || !RoundState.Aligned(read,row) ||
                row.Left?.Raw != p.Left?.Raw || row.Right?.Raw != p.Right?.Raw ||
                (p.Side == 1 ? row.Left?.Raw : row.Right?.Raw) != p.Raw) return null;
            if (read.ClippedRoundTitle && read.Jacket is { } jacket)
                restored = restored with { Jacket = jacket with { Agrees=true } };
            restored = restored with { Trusted = true, Reason = "", ChartDetail = null };
            return restored.CanAuto(cfg) && restored.Complete(catalog) ? restored : null;
        }
        bool enough = p.StableReadings >= ReviewIssues.Required ||
            explicitRetry && p.StableReadings >= 1 && p.Title == read.Title &&
            (Tracker.VerifiedFrame(read) || Tracker.VerifiedOpen(read) && p.MainPanel == read.MainPanel && !p.Conflict);
        bool recoverCard = explicitRetry && enough && CanRecoverOpenCard(p,read);
        bool ready = p.Ended && !p.AwaitingReveal || explicitRetry && read.ValuesVerified;
        bool verified = ready && p.Round == null && enough && read.Trusted && read.Ended && read.Jacket?.Agrees == true &&
            !p.Conflict && (p.Title == null || p.Title == read.Title) &&
            (!p.Battle || recoverCard || p.IdentitySeen && read.IdentitySeen && p.Player == read.Player);
        if (clipped && !(verified && recoverCard)) return null;
        if (!verified && p.Conflict) return null;
        if (verified && recoverCard) p = p with { IdentitySeen = true, Left = read.Left, Pattern = read.Pattern };
        if (verified) p = p with { Ended = true, AwaitingReveal = false, PositionVerified = read.PositionVerified };
        var next = p with { Rewind = read.Rewind, Title = read.Title, Name = read.Name, Jacket = read.Jacket, Trusted = verified };
        var reason = p.Battle ? p.Reason : read.Reason;
        if (!p.Battle && read.Jacket?.Agrees != true) reason = (reason + "\n곡명과 재킷 일치 여부 확인 필요").Trim();
        return next with { Reason = verified ? "" : ReviewIssues.Describe(next, reason) };
    }

    static bool CanRecoverOpenCard(Play p, Play read) =>
        p is { OpenMatch:true, MainPanel:true, Side:1, Round:null, MatchMode:"", Trusted:false,
               Left:not null, Right:null, Conflict:false, StableReadings:>=1 } &&
        read is { OpenMatch:true, MainPanel:true, Side:1, PositionVerified:true, IdentitySeen:true, Left:not null } &&
        p.Title == read.Title && (p.Jacket == null || p.Jacket.Title == p.Title) && p.Player == read.Player &&
        !Analyzer.NameConflict(p.Left.Nick,p.Player) &&
        p.Pattern == p.Left.Pattern && (p.Left with { Nick = read.Left.Nick, Pattern = read.Pattern }) == read.Left;

    // Only supply the single missing field. The caller independently checks the
    // original panel, the result row and the saved scores before trusting a retry.
    static Play? RestoreRoundField(Play p, Play read, Analyzer analyzer, Mat image, Layout layout)
    {
        switch (p.Reason)
        {
            case RoundState.ComboIssue when p is { ChartSeen:true, Breaks:0, Mc:null, Gear:1 or 2 or 3,
                    Judge:"NM" or "HD" or "MX" } &&
                    (p.Judge == "NM" ? read.Judge == null && read.CleanGap : read.Judge == p.Judge):
                // NM must have been established live. Only restore the missing combo,
                // using the same brightness correction as the scoreboard reader.
                var other = p.Side == 1 ? read.Right : read.Left;
                using (var corrected = ResultLight.Correct(image,layout))
                {
                    var frame = corrected ?? image;
                    if (analyzer.RateLane(frame,layout,read.Rate,other?.Rate) != p.Gear ||
                        !analyzer.WhiteFinish(frame,layout with { Gear = p.Gear },[])) return null;
                }
                return p with { Mc = true };
            case RoundState.JudgeIssue when p.ChartSeen && p.Judge == null && read.Judge == null && read.CleanGap:
                return p with { Judge = "NM" };
            // NM was already established across live frames. A black end screen is
            // inconclusive, not contradictory. Never infer a missing judge this way.
            case RoundState.ChartIssue when !p.ChartSeen &&
                (p.Judge == "NM" ? read.Judge == null && !read.BadgeTextSeen : read.Judge == p.Judge):
                return p with { ChartSeen = true };
            default:
                return null;
        }
    }
}
