using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;

namespace VTrack.Ui;

// This is scoped to a live play. Imports, old history and unrelated queue jobs never become the HUD.
internal sealed class ResultStatus
{
    public string? Id { get; private set; }
    public string? Phase { get; private set; }
    public Play? Candidate { get; private set; }
    string? state;
    long until;
    int misses;
    public bool Visible(long now) => now < until;
    public void Clear()
    {
        Id = Phase = state = null; Candidate = null; until = 0; misses = 0;
    }
    public void Saved(LedgerRow row, long now)
    {
        Clear(); Id = row.Play.Id; state = row.Status; until = now + 9500;
    }
    public void Refresh(LedgerRow? row, long now)
    {
        if (Id == null) return;
        if (row == null) { Clear(); return; }
        if (row.Play.Id != Id || state == row.Status) return;
        state = row.Status;
        if (now < until + 4000) until = Math.Max(until, now + 5500);
    }
    public bool Observe(Feed frame, long now)
    {
        if (frame.MissingRoundData && Phase != "RATE 미확인")
        {
            Clear(); Phase = "RATE 미확인"; until = now + 6500; return true;
        }
        if (frame.Manual && frame.Scan?.Result is not { HasReading: true })
        {
            Clear(); Phase = "인식 실패"; until = now + 6000; return true;
        }
        if (frame.Settled) { misses = 0; return false; }
        if (frame.Retrying > 0)
        {
            Clear(); Candidate = frame.Scan?.Result;
            Phase = $"재확인 {frame.Retrying}/{JacketRetry.Limit}";
            until = now + 2500;
            return true;
        }
        if (frame.Scan?.Result is { HasReading: true } p)
        {
            bool round = frame.Layout.Kind == Screen.Round && !p.Ended;
            if (round && Id != null && Visible(now)) return false;
            Clear(); Candidate = p; Phase = round ? "라운드 진행 중" : "결과 확인 중";
            if (!round) until = now + 3500;
            return true;
        }
        if (frame.Layout.IsResult && frame.Scan != null)
        {
            if (++misses == 3) { Id = null; Candidate = null; Phase = "인식 실패"; until = now + 5000; return true; }
        }
        else misses = 0;
        if (Candidate != null && Phase == "라운드 진행 중" && frame.Layout.Kind != Screen.Round)
        {
            Phase = "종료 확인 중"; return true;
        }
        return false;
    }
}
