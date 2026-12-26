using OpenCvSharp;
using VTrack.Storage;

namespace VTrack.Recognition;

// Re-read only a DB-linked original. A single image cannot establish identity, end
// of a round, or a score that was never observed consistently during live capture.
internal static class Recheck
{
    internal static Play? Read(Store store,Catalog catalog,Preferences cfg,Play p,Analyzer analyzer)
    {
        if (p.Profile != cfg.Profile || p.Source != "live" || p.Reviewed ||
            store.Get(p.Id)?.Status != States.Review) return null;
        var captures = store.Captures(cfg.Profile,p.Id);
        var original = captures.FirstOrDefault(c => c.Kind == (p.Round == null ? "result" : "panel"));
        if (original == null || store.Original(original) is not { } bytes) return null;
        using var image = Cv2.ImDecode(bytes,ImreadModes.Color);
        if (image.Empty()) return null;
        var read = analyzer.Read(image,catalog,cfg).Result;
        if (read is not { Title: not null, Conflict: false } || p.Round != read.Round ||
            p.OpenMatch != read.OpenMatch || p.Button != read.Button || p.Pattern != read.Pattern ||
            read.Rate != p.Rate || p.Breaks != read.Breaks || p.Side != read.Side ||
            p.Round == null && (read.Mc != p.Mc || read.Raw != p.Raw || read.Judge != p.Judge)) return null;
        if (p.Round != null && (p.Left?.Rate != read.Left?.Rate || p.Right?.Rate != read.Right?.Rate ||
            p.Left?.Breaks != read.Left?.Breaks || p.Right?.Breaks != read.Right?.Breaks ||
            p.Lead != read.Lead || p.Leader != read.Leader || read.Judge != null && p.Judge != read.Judge)) return null;
        bool verified = p.Ended && p.Round == null && p.StableReadings >= 3 && read.Trusted && read.Jacket?.Agrees == true &&
            !p.Conflict && (p.Title == null || p.Title == read.Title) &&
            (!p.Battle || p.IdentitySeen && read.IdentitySeen && p.Player == read.Player);
        var next = p with { Title = read.Title, Name = read.Name, Jacket = read.Jacket, Trusted = verified,
            Reason = verified ? "" : "원본 재판독 · 곡과 채보를 확인해 주세요." };
        if (!verified && p.Conflict) return null;
        return next;
    }
}
