using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;

namespace VTrack.Ui;

internal sealed class ResultStatus
{
    public string? Id => Current?.Play.Id;
    public LedgerRow? Current { get; private set; }
    long until;
    public bool Visible(long now) => Current != null && now < until;
    public void Clear() { Current = null; until = 0; }
    public static bool Allowed(LedgerRow row) => row.Play is { Source: "live", Trusted: true, Ended: true,
        Reviewed: false, Conflict: false, Late: false, Rate: not null, Mc: not null } &&
        row.Status is not (States.Review or States.Excluded);
    public void Saved(LedgerRow row,long now,int seconds = 8)
    {
        if (row.Play.Late) return;
        Clear();
        if (!Allowed(row)) return;
        Current = row;
        until = now + 1000L * seconds;
    }
    public void Refresh(LedgerRow? row,long now)
    {
        if (row == null || !Visible(now)) { Clear(); return; }
        if (row.Play.Id == Id && Allowed(row)) Current = row;
    }
    public void Observe(Feed frame)
    {
        if (frame.Suspended) return;
        if (frame.Width == 0 || frame.InPlay || frame.Retrying > 0 ||
            frame.MissingRoundData || frame.Layout.IsResult && frame.Layout.Kind != Screen.MatchResult && !frame.Settled) Clear();
    }
}
