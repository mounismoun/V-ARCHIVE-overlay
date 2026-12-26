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
    readonly Dictionary<int, Play> rounds = [];
    string summaryKey = "";
    int summaryVotes;
    (int? Round, int? Title)? advance;
    long advanceAt;
    readonly JacketRetry retry = new();
    readonly Dictionary<int, JacketRetry> summaryRetries = [];
    public int Retrying { get; private set; }
    public Play? Current => draft;
    public bool MissingRoundData { get; private set; }
    public bool Settled => committed;
    public Screen LastScreen => lastLayout.Kind;
    public int Samples => votes;

    public void ResetVotes()
    {
        votes = 0; signature = ""; missing = 0; advance = null; summaryVotes = 0;
    }
    public Play? Flush()
    {
        var pending = draft;
        draft = null;
        if (committed || pending is not { HasReading: true }) return null;
        return pending with { Trusted = false, Reason = pending.Conflict ? pending.SongCheck : pending.Battle ? pending.Reason : "표본 부족 · 최종 기록 확인" };
    }
    public List<Play> Observe(Layout layout, Play? sample, long ms, bool manual = false)
    {
        var events = new List<Play>();
        MissingRoundData = false;
        Retrying = 0;
        if (layout.Kind != Screen.Round || sample is not { HasReading: true }) advance = null;
        void Close()
        {
            if (Flush() is { } p) events.Add(p);
            retry.Reset(); summaryRetries.Clear();
            ResetVotes(); committed = false;
        }
        if (layout.Kind is Screen.Other or Screen.Select)
        {
            if (missing++ == 0) firstMissing = ms;
            bool waitingForEnd = draft is { Round: not null, Ended: false };
            if (missing >= 2 && (layout.Kind == Screen.Select || ms - firstMissing > (waitingForEnd ? 5000 : 1150)))
            {
                Close();
                if (layout.Kind == Screen.Select) { lastRound = null; match = ""; rounds.Clear(); }
                lastLayout = layout;
                summaryKey = ""; summaryVotes = 0;
            }
            return events;
        }
        missing = 0;
        if (layout.Kind == Screen.MatchResult) return events;
        if (sample is not { HasReading: true })
        {
            if (layout.Kind == lastLayout.Kind && !committed) ResetVotes();
            return events;
        }
        if (layout.Kind == Screen.Round && sample.Round == 1 &&
            lastLayout.Kind == Screen.MatchResult && lastRound != null) NewMatch();
        // Keep the last valid panel through loading. A single bad ROUND digit must
        // not close the previous play or carry its judgement into the next one.
        if (layout.Kind == Screen.Round && lastRound is int prior && sample.Round == prior + 1 &&
            ms - lastBattle <= 180000 && rounds.TryGetValue(prior, out var prev) && !prev.Ended && !manual)
        {
            if (advance != (sample.Round, sample.Title) || ms - advanceAt > 2000)
            {
                advance = (sample.Round, sample.Title); advanceAt = ms;
                return events;
            }
            if (prev.Title.HasValue && sample.Title.HasValue && sample.Title != prev.Title && sample.Button.HasValue)
            {
                var finished = prev with { Ended = true, Reason = "다음 라운드 확인 · 마지막 RATE와 MC 확인" };
                rounds[prior] = finished;
                if (draft == null || committed) events.Add(finished);
                else draft = finished;
            }
        }
        advance = null;
        if (lastLayout.Kind != layout.Kind) Close();
        if (lastLayout != layout) ResetVotes();
        lastLayout = layout;
        if (sample.Round.HasValue && lastRound != sample.Round)
            Close();
        if (committed) return events;
        var checking = retry.Pending > 0;
        sample = retry.Observe(sample);
        Retrying = manual ? 0 : retry.Pending;
        if (checking || Retrying > 0) ResetVotes();
        if (sample.Battle && !sample.OpenMatch)
        {
            if (sample.Round == null && draft?.Round != null) return events;

            if (match == "" || sample.Round < lastRound || ms - lastBattle > 180000 ||
                (rounds.TryGetValue(sample.Round!.Value, out var previous) && previous.Title != null &&
                 sample.Title != null && previous.Title != sample.Title && draft == null))
                NewMatch();
            lastRound = sample.Round; lastBattle = ms;
            if (sample.Round == draft?.Round && draft != null)
            {
                if (sample.Title.HasValue && draft.Title.HasValue && sample.Title != draft.Title && !sample.Conflict && !draft.Conflict)
                {
                    if (ms - lastValid < 1500) return events;
                    Close(); NewMatch();
                }
                else if (sample.Side == 0 && draft.Side > 0 && ms - lastValid < 1500)
                {
                    var own = draft.Side == 1 ? sample.Left : sample.Right;
                    if (own != null && string.IsNullOrWhiteSpace(own.Nick))
                        sample = sample with { Side = draft.Side, Rate = own.Rate, Breaks = own.Breaks, Mc = own.Breaks > 0 ? false : null };
                }
                if (draft != null) sample = MergeRound(draft, sample);
            }
            lastRound = sample.Round;
            var column = sample.Side == 1 ? sample.Left : sample.Side == 2 ? sample.Right : null;
            sample = sample with { MatchId = match, Trusted = false, Breaks = column?.Breaks ?? sample.Breaks };
            rounds[sample.Round!.Value] = sample;
        }
        else if (!sample.Conflict && draft != null && (draft.Trusted && !sample.Trusted || draft.Rate != null && sample.Rate == null))
        {
            ResetVotes();
            if (!manual) return events;
            sample = draft;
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
            events.Add(sample with { Trusted = false, Source = "hotkey", Reason = sample.Conflict ? sample.SongCheck : "단축키 캡처 · 직접 확인" });
        }
        else if (Retrying > 0) return events;
        else if (retry.Exhausted && sample.Round == null)
        {
            committed = true;
            events.Add(sample with { Trusted = false, Reason = sample.SongCheck });
        }
        else if (sample.Battle && !sample.OpenMatch && sample.Ended && sample.Round != null && votes >= 3 && ms - first >= 450)
        {
            committed = true;
            events.Add(sample with { Trusted = false });
        }
        else if ((!sample.Battle || sample.OpenMatch) && votes >= 3 && ms - first >= 260 && (sample.Trusted || ms - first >= 1100))
        {
            committed = true;
            events.Add(sample);
        }
        return events;
    }

    void NewMatch()
    {
        match = Guid.NewGuid().ToString("N");
        rounds.Clear();
        lastRound = null;
    }

    internal static Play MergeRound(Play prior, Play next)
    {
        if (prior.Round != next.Round || prior.Profile != next.Profile ||
            prior.Title != null && next.Title != null && prior.Title != next.Title) return next;
        static SideResult? Merge(SideResult? old, SideResult? fresh)
        {
            if (fresh == null || old == null) return fresh ?? old;
            return fresh with
            {
                Nick = string.IsNullOrWhiteSpace(fresh.Nick) ? old.Nick : fresh.Nick,
                Rate = fresh.Rate ?? old.Rate, Breaks = fresh.Breaks ?? old.Breaks,
                Raw = fresh.Raw ?? old.Raw
            };
        }
        var left = Merge(prior.Left, next.Left);
        var right = Merge(prior.Right, next.Right);
        var side = next.Side;
        bool summary = next.Left?.Raw != null && next.Right?.Raw != null;
        if (summary && side == 0) side = prior.Side;
        var own = side == 1 ? left : side == 2 ? right : null;
        bool mismatch = own?.Raw is > 350000 && own.Rate is int rate && Math.Abs(own.Raw.Value / 100 - rate) > 1;
        return next with
        {
            Name = next.Title == null && prior.Title != null ? prior.Name : next.Name,
            Title = next.Title ?? prior.Title, Button = summary ? prior.Button ?? next.Button : next.Button ?? prior.Button,
            Pattern = summary ? prior.Pattern ?? next.Pattern : next.Pattern ?? prior.Pattern,
            Judge = next.Judge ?? prior.Judge, Left = left, Right = right, Side = side, Rate = own?.Rate ?? next.Rate,
            Raw = own?.Raw, Breaks = own?.Breaks, Mc = own?.Breaks > 0 ? false : next.Mc ?? (summary ? prior.Mc : null),
            Jacket = summary && prior.Conflict ? prior.Jacket : next.Jacket ?? (summary ? prior.Jacket : null),
            Reason = next.Conflict ? next.SongCheck : summary && prior.Conflict ? prior.SongCheck :
                summary ? (mismatch ? "마지막 RATE와 결과 점수 불일치 · 직접 확인" : "결과 행 확인 · 본인 열과 최종 기록 확인") : next.Reason,
            Gear = next.Gear == 0 ? prior.Gear : next.Gear, Trusted = false
        };
    }

    static bool Matches(Play old, Play row)
    {
        if (row.Profile != old.Profile || row.Round != old.Round) return false;
        if (old.Title != null) return row.Title == old.Title;
        // A partially obscured song name needs independent evidence from both score columns.
        static bool Aligned(int? rate, int? raw) => rate.HasValue && raw is > 350000 && Math.Abs(raw.Value / 100 - rate.Value) <= 1;
        return Aligned(old.Left?.Rate, row.Left?.Raw) && Aligned(old.Right?.Rate, row.Right?.Raw);
    }
    public List<Play> ObserveSummary(Layout layout, IReadOnlyList<Play> rows, long ms, bool manual)
    {
        var events = new List<Play>();
        advance = null;
        Retrying = 0;
        if (lastLayout.Kind != Screen.MatchResult) { summaryVotes = 0; summaryRetries.Clear(); }
        missing = 0;
        if (rows.Count == 0) { summaryVotes = 0; return events; }
        if (!manual)
        {
            rows = rows.Select(row =>
            {
                int number = row.Round!.Value;
                if (!summaryRetries.TryGetValue(number, out var check)) summaryRetries[number] = check = new();
                var result = check.Observe(row);
                Retrying = Math.Max(Retrying, check.Pending);
                return result;
            }).ToArray();
        }
        string key = string.Join('|', rows.Select(p => $"{p.Round}/{p.Title}/{p.Left?.Raw}/{p.Right?.Raw}"));
        if (key != summaryKey || lastLayout.Kind != Screen.MatchResult) { summaryVotes = 0; summaryKey = key; }
        if (lastLayout.Kind != Screen.MatchResult && committed) draft = null;
        if (lastLayout.Kind != Screen.MatchResult || summaryVotes == 0) committed = false;
        lastLayout = layout;
        if (committed || (++summaryVotes < 2 || Retrying > 0) && !manual) return events;
        if (draft != null && !rows.Any(r => Matches(draft, r)))
        {
            var disputed = rows.FirstOrDefault(r => r.Round == draft.Round && r.Conflict);
            if (disputed != null)
                draft = draft with { Name = disputed.Name, Title = disputed.Title, Jacket = disputed.Jacket, Reason = disputed.SongCheck };
            if (Flush() is { } other) events.Add(other);
        }
        if (match == "" || ms - lastBattle > 180000 ||
            rows.Any(p => rounds.TryGetValue(p.Round!.Value, out var old) && old.Title != null && old.Title != p.Title)) NewMatch();
        foreach (var p in rows)
        {
            int n = p.Round!.Value;
            if (!rounds.TryGetValue(n, out var old) || !Matches(old, p))
            {
                if (!manual) continue;
            }
            var merged = old != null && Matches(old, p) ? MergeRound(old, p) : p;
            merged = merged with { MatchId = match, Trusted = false, Source = manual ? "hotkey" : "live" };
            rounds[n] = merged;
            events.Add(merged);
            draft = merged;
            lastRound = n;
        }
        lastBattle = ms;
        MissingRoundData = events.Count == 0;
        committed = true;
        return events;
    }
}
