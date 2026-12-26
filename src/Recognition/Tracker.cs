namespace VTrack.Recognition;

// A captured screen is a sample, not necessarily a finished play.
internal sealed class Tracker
{
    Layout lastLayout;
    Play? draft;
    string signature = "";
    int votes, missing;
    bool committed;
    long first, lastValid, firstMissing;
    int? lastRound;
    long lastBattle;
    string match = "";
    public bool Settled => committed;
    public Screen LastScreen => lastLayout.Kind;
    public int Samples => votes;

    public void ResetVotes()
    {
        votes = 0; signature = ""; missing = 0;
    }
    public Play? Flush()
    {
        var pending = draft;
        draft = null;
        if (committed || pending == null) return null;
        return pending with { Trusted = false, Reason = pending.Battle ? pending.Reason : "표본 부족 · 최종 기록 확인" };
    }
    public List<Play> Observe(Layout layout, Play? sample, long ms, bool manual = false)
    {
        var events = new List<Play>();
        void Close()
        {
            if (Flush() is { } p) events.Add(p);
            ResetVotes(); committed = false;
        }
        if (layout.Kind is Screen.Other or Screen.Select)
        {
            if (missing++ == 0) firstMissing = ms;
            if (missing >= 2 && (layout.Kind == Screen.Select || ms - firstMissing > 1150))
            {
                Close();
                if (layout.Kind == Screen.Select) lastRound = null;
            }
            return events;
        }
        missing = 0;
        if (lastLayout.Kind != layout.Kind) Close();
        if (lastLayout != layout) ResetVotes();
        lastLayout = layout;
        if (sample?.Battle == true && sample.Round.HasValue && lastRound != sample.Round) Close();
        if (sample == null || committed) return events;
        if (sample.Battle)
        {
            if (sample.Round == null && draft?.Round != null) return events;

            if (match == "" || lastRound == null || sample.Round < lastRound || ms - lastBattle > 90000)
                match = Guid.NewGuid().ToString("N");
            lastRound = sample.Round; lastBattle = ms;
            if (sample.Round == draft?.Round && draft != null)
            {
                if (sample.Title.HasValue && draft.Title.HasValue && sample.Title != draft.Title)
                {
                    Close(); match = Guid.NewGuid().ToString("N");
                }
                else if (sample.Side == 0 && draft.Side > 0 && sample.Gear == draft.Gear && ms - lastValid < 1500)
                {
                    var own = draft.Side == 1 ? sample.Left : sample.Right;
                    if (own != null && string.IsNullOrWhiteSpace(own.Nick))
                        sample = sample with { Side = draft.Side, Rate = own.Rate, Breaks = own.Breaks, Mc = own.Breaks > 0 ? false : null };
                }
            }
            sample = sample with { MatchId = match };
        }
        string next = $"{sample.Fingerprint}/{sample.Trusted}/{sample.Ended}";
        if (next != signature || ms - lastValid > 1400)
        {
            signature = next; votes = 0; first = ms;
        }
        votes++; lastValid = ms;
        draft = sample;
        if (manual)
        {
            committed = true;
            events.Add(sample with { Trusted = false, Source = "hotkey", Reason = "단축키 캡처 · 직접 확인" });
        }
        else if (sample.Battle && sample.Ended && sample.Round != null && votes >= 3 && ms - first >= 600)
        {
            committed = true;
            events.Add(sample with { Trusted = false });
        }
        else if (!sample.Battle && votes >= 3 && ms - first >= 260 && (sample.Trusted || ms - first >= 1300))
        {
            committed = true;
            events.Add(sample);
        }
        return events;
    }
}
