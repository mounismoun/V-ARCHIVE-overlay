namespace VTrack.Recognition;

// A RESULT can reveal R1/R2 several frames before the R3 scores. Track each row independently.
internal sealed class Tracker
{
    Layout lastLayout;
    Play? draft;
    string signature = "";
    int votes, missing;
    int observedLane;
    bool committed;
    long first, lastValid, firstMissing;
    readonly JacketRetry retry = new();
    readonly Dictionary<int, RoundState> rounds = [];
    string match = Guid.NewGuid().ToString("N"), mode = "";
    int number;
    (Play Sample, long At)? advance;
    bool spectator, rematchNotice, interrupted;
    string lastHint = "";
    int hintVotes;
    long lastHintAt = -1;
    public int Retrying { get; private set; }
    public Play? Current => draft ?? Active?.Last;
    RoundState? Active => rounds.GetValueOrDefault(number);
    public bool MissingRoundData { get; private set; }
    public bool Settled => lastLayout.Kind == Screen.MatchResult ? rounds.Count > 0 && rounds.Values.All(r => r.Final) : committed;
    public Screen LastScreen => lastLayout.Kind;
    public int Samples => votes;
    public bool InMatch => rounds.Count > 0;
    public bool Spectator => spectator;
    // The same visible result may already have an automatic upload in progress.
    // Otherwise reserve it for the shortcut, without emitting a second play on exit.
    public SelectionScore ClaimResult(Layout layout, Play read, SelectionScore score)
    {
        if (lastLayout.Kind != layout.Kind || layout.Kind is not (Screen.Freestyle or Screen.OpenDuel or Screen.OpenGroup))
            throw new InvalidDataException("결과 화면이 바뀌었습니다. 결과가 완전히 표시된 뒤 다시 눌러 주세요.");
        if (committed && draft is { Trusted: true } prior)
        {
            if (prior.Fingerprint != read.Fingerprint)
                throw new InvalidDataException("이미 확인한 기록과 현재 결과가 다릅니다. 중복 전송을 막기 위해 등록하지 않았습니다.");
            return score with { ResultId = prior.Id, Automatic = prior.Source == "live" };
        }
        if (draft?.Conflict == true && read.Jacket?.Agrees != true)
            throw new InvalidDataException("앞서 확인한 곡명과 재킷이 달라 재확인이 필요합니다.");
        committed = true;
        retry.Reset();
        draft = read with { Source = "shortcut" };
        return score with { ResultId = read.Id };
    }
    // Trusted includes independent title OCR, chart level, button and difficulty checks.
    internal static bool VerifiedFrame(Play p) =>
        !p.Battle && p.Source == "live" && p.Trusted && p.Ended && !p.AwaitingReveal && !p.Reviewed &&
        p.Judge == "NM" && p.Jacket is { Agrees: true, Conflict: false } cover && cover.Title == p.Title &&
        p.Button.HasValue && p.Pattern != null && p.Raw is > 0 and <= 1000000 && p.Raw / 100 == p.Rate &&
        (p.Breaks == 0 && p.Mc == true || p.Breaks > 0 && p.Mc == false && p.Rate < 10000);
    public int VerifiedLane(int? round) => round == number && !rematchNotice ? Active?.VerifiedLane ?? 0 : 0;
    public void ResetLane() => Active?.ResetLane();
    public bool CouldRematch => Active?.Tied == true;
    public bool WantRow(int round) => rounds.TryGetValue(round, out var r) && !r.Final;
    public bool NeedSummary => InMatch && rounds.Values.Any(r => !r.Final);

    public void ResetVotes()
    {
        votes = missing = hintVotes = 0;
        signature = ""; advance = null;
        foreach (var state in rounds.Values) state.Interrupt();
    }

    public void ResetIdentity()
    {
        ResetVotes();
        foreach (var state in rounds.Values.Where(x => !x.Paired)) state.ResetIdentity();
        if (draft?.OpenMatch == true && !committed) draft = null;
    }
    public Play? Flush()
    {
        var pending = draft;
        draft = null;
        if (!committed && pending is { HasReading: true })
            return pending with { Trusted = false, Reason = ReviewIssues.Describe(pending, pending.Reason) };
        return Active?.Pending("종료 결과 미확인");
    }

    void ClearMatch()
    {
        match = Guid.NewGuid().ToString("N");
        number = 0; rounds.Clear(); advance = null;
        spectator = rematchNotice = interrupted = false;
        mode = "";
    }

    public List<Play> Context(string hint, long ms)
    {
        var events = new List<Play>();
        if (ms <= lastHintAt) return events;
        if (hint != lastHint || ms - lastHintAt > 2100) hintVotes = 0;
        lastHint = hint; lastHintAt = ms;
        if (hint == "" || ++hintVotes < 2) return events;
        if (hint == "lobby" && spectator) return events;
        if (hint == "rematch") { rematchNotice = Active?.Tied == true; return events; }
        if (hint is not ("vs" or "spectator" or "ladder" or "menu" or "lobby")) return events;
        if (Active?.Pending("경기 복귀 · 종료 결과 미확인") is { } p) events.Add(p);
        ClearMatch();
        spectator = hint == "spectator";
        mode = hint is "vs" or "ladder" ? hint : "";
        return events;
    }

    public List<Play> Observe(Layout layout, Play? sample, long ms, bool manual = false)
    {
        var events = new List<Play>();
        MissingRoundData = false;
        Retrying = 0;
        if (layout.Kind != Screen.Round || sample is not { HasReading: true }) advance = null;
        void CloseResult()
        {
            if (draft != null && Flush() is { } p) events.Add(p);
            retry.Reset(); votes = 0; signature = ""; committed = false;
        }
        if (layout.Kind == Screen.Loading)
        {
            // A verified new loading card also marks a direct retry without song selection.
            if (lastLayout.Kind is Screen.Freestyle or Screen.OpenDuel or Screen.OpenGroup) CloseResult();
            lastLayout = layout;
            missing = 0;
            return events;
        }
        if (layout.Kind is Screen.Other or Screen.Select)
        {
            bool freestylePending = lastLayout.Kind == Screen.Freestyle;
            if (freestylePending)
            {
                // An item award may hide the result indefinitely. Neither time nor
                // a busy background proves that the player has left the result.
                votes = 0; signature = "";
                int lane = layout.Kind == Screen.Other ? layout.ObservedGear : 0;
                if (lane != observedLane) { observedLane = lane; missing = 0; }
                if (layout.Kind == Screen.Other && lane == 0) { missing = 0; return events; }
            }
            if (missing++ == 0) firstMissing = ms;
            bool away = freestylePending ? missing >= 5 && ms - firstMissing > 5000 : ms - firstMissing > 1150;
            if (missing >= 2 && (layout.Kind == Screen.Select || away))
            {
                CloseResult();
                lastLayout = layout;
                interrupted = true;
                if (layout.Kind == Screen.Select || ms - firstMissing > 5000)
                {
                    if (Active?.Pending("화면 전환 · 종료 결과 대기") is { } pending) events.Add(pending);
                    if (layout.Kind == Screen.Select) ClearMatch();
                }
            }
            return events;
        }
        missing = 0;
        if (layout.Kind == Screen.MatchResult) return events;
        if (sample is not { HasReading: true })
        {
            if (layout.Kind == lastLayout.Kind && !committed) { votes = 0; signature = ""; }
            return events;
        }
        if (lastLayout.Kind != layout.Kind) CloseResult();
        if (lastLayout != layout) { votes = 0; signature = ""; }
        lastLayout = layout;
        if (layout.Kind == Screen.Round)
        {
            if (spectator || sample.Round is not (>= 1 and <= 9)) return events;
            var n = sample.Round.Value;
            var old = Active;
            if (old != null && old.Last?.Profile != sample.Profile) { ClearMatch(); old = null; }
            bool sameRoundReset = rematchNotice && n == number && old?.Tied == true &&
                sample.Title != null && sample.Title == old.Last?.Title && sample.Button == old.Last?.Button &&
                sample.Pattern == old.Last?.Pattern && sample.Left is { Breaks: 0, Rate: 0 } && sample.Right is { Breaks: 0, Rate: 0 };
            bool freshOpening = n == 1 && old?.Paired == true && !rematchNotice && interrupted &&
                sample.Left is { Rate: 0, Breaks: 0 } && sample.Right is { Rate: 0, Breaks: 0 };
            if (old != null && (n != number || sameRoundReset || freshOpening))
            {
                if (n < number && !interrupted) return events;
                if (advance is not { } candidate || sample.Round != candidate.Sample.Round ||
                    sample.Title != candidate.Sample.Title || ms - candidate.At > 2200)
                {
                    advance = (sample, ms);
                    return events;
                }
                if (candidate.At >= ms) return events;
                int attempt = 1;
                if (sameRoundReset)
                {
                    if (old.Tie() is { } tie) events.Add(tie);
                    attempt = old.Attempt + 1;
                }
                else
                {
                    if (old.Pending("다음 라운드 시작 · 이전 결과표 대기") is { } pending) events.Add(pending);
                    if (n <= number) ClearMatch();
                }
                rounds[n] = new RoundState(match, attempt, mode);
                rounds[n].Observe(candidate.Sample, candidate.At);
                rematchNotice = false;
            }
            advance = null;
            number = n;
            interrupted = false;
            if (!rounds.TryGetValue(n, out var state)) rounds[n] = state = new(match, 1, mode);
            state.Observe(sample, ms);
            Retrying = state.Retrying;
            return events;
        }
        if (InMatch)
        {
            if (Active?.Pending("종료 결과 미확인") is { } p) events.Add(p);
            ClearMatch();
        }
        if (committed) return events;
        bool freestyle = layout.Kind == Screen.Freestyle && !manual;
        if (freestyle && sample.AwaitingReveal)
        {
            // Keep a fallback for a quick skip. Never spend jacket retries on animation frames.
            votes = 0; signature = "";
            if (draft == null || draft.AwaitingReveal && Quality(sample) >= Quality(draft))
                draft = sample with { Trusted = false, StableReadings = 0 };
            return events;
        }
        var checking = retry.Pending > 0;
        sample = retry.Observe(sample);
        Retrying = manual ? 0 : retry.Pending;
        if (checking || Retrying > 0) { votes = 0; signature = ""; }
        if (!sample.Conflict && draft != null && !draft.AwaitingReveal &&
            (draft.Trusted && !sample.Trusted || draft.Rate != null && sample.Rate == null))
        {
            votes = 0; signature = "";
            if (!manual) return events;
            sample = draft;
        }
        string next = $"{sample.Fingerprint}/{sample.Trusted}/{sample.Ended}/{sample.Player}";
        if (next != signature || ms - lastValid > 1400)
        {
            signature = next; votes = 0; first = ms;
        }
        if (votes > 0 && ms <= lastValid) return events;
        votes++; lastValid = ms;
        sample = sample with { StableReadings = votes };
        if (!freestyle || draft == null || draft.AwaitingReveal || sample.Conflict || draft.Conflict ||
            Quality(sample) >= Quality(draft)) draft = sample;
        if (manual)
        {
            committed = true;
            events.Add(sample with { Trusted = false, Source = "hotkey", Reason = sample.Conflict ? sample.SongCheck : "단축키 캡처 · 직접 확인" });
        }
        else if (Retrying > 0) return events;
        else if (retry.Exhausted)
        {
            committed = true;
            events.Add(sample with { Trusted = false, Reason = sample.SongCheck });
        }
        // A missing badge may arrive well after the digits stop changing. Keep reading
        // until we have a complete result or leave the screen, even after 1.1 s.
        else if (freestyle && VerifiedFrame(sample) ||
            votes >= ReviewIssues.Required && ms - first >= 260 && (sample.Trusted || !freestyle && ms - first >= 1100))
        {
            committed = true;
            events.Add(sample);
        }
        return events;
    }

    static int Quality(Play p) =>
        (p.Trusted ? 32 : 0) + (p.Raw != null && p.Raw / 100 == p.Rate ? 8 : 0) +
        (p.Mc.HasValue ? 4 : 0) + (p.Breaks.HasValue ? 2 : 0) +
        (p.Title.HasValue ? 2 : 0) + (p.Jacket?.Agrees == true ? 1 : 0) +
        (p.Button != null && p.Pattern != null ? 1 : 0) + Math.Min(p.StableReadings, ReviewIssues.Required);

    internal static Play MergeRound(Play prior, Play next)
    {
        if (prior.Round != next.Round || prior.Profile != next.Profile) return next;
        if (next.Left?.Raw == null || next.Right?.Raw == null) return next;
        int? raw = prior.Side == 1 ? next.Left.Raw : prior.Side == 2 ? next.Right.Raw : null;
        return prior with
        {
            Left = prior.Left is { } l ? l with { Raw = next.Left.Raw } : next.Left,
            Right = prior.Right is { } r ? r with { Raw = next.Right.Raw } : next.Right,
            Raw = raw, Trusted = false, Ended = true, Summary = next.Summary,
            Reason = raw / 100 != prior.Rate ? "마지막 RATE와 결과 점수 불일치" : "결과 행 확인"
        };
    }

    public List<Play> ObserveSummary(Layout layout, IReadOnlyList<Play> rows, long ms, bool manual = false)
    {
        var events = new List<Play>();
        advance = null;
        Retrying = missing = 0;
        if (draft != null && Flush() is { } pending) events.Add(pending);
        committed = false;
        lastLayout = layout;
        interrupted = true;
        MissingRoundData = !spectator && rows.Count > 0 && !InMatch;
        if (spectator) return events;
        foreach (var row in rows.OrderBy(r => r.Round))
        {
            if (row.Round is not int n || !rounds.TryGetValue(n, out var state)) continue;
            var paired = state.Pair(row, ms, n != number);
            Retrying = Math.Max(Retrying, state.Retrying);
            if (paired != null) events.Add(paired);
        }
        return events;
    }
}
