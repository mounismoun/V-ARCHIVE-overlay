namespace VTrack.Recognition;

// All changing values, including both columns, stay attached to one camera frame.
// Only identity, chart and judgement can be voted across frames of the same attempt.
internal sealed class RoundState(string match, int attempt, string mode)
{
    internal const string ComboIssue = "본인 BREAK·콤보 미확인";
    internal const string ChartIssue = "곡·채보 대조 필요";
    internal const string JudgeIssue = "판정 미확인";
    readonly List<(long Time, Play Panel)> recent = [];
    readonly JacketRetry live = new(), result = new();
    readonly string id = Guid.NewGuid().ToString("N");
    int lane, laneVotes, unmatchedTables;
    public int VerifiedLane => laneVotes >= 2 && sideVotes >= 2 && !sideConflict ? lane : 0;
    public void ResetLane() { lane = laneVotes = 0; mc = false; }
    int side, sideVotes, chartVotes, fullChartVotes, badgeVotes, normalVotes, tieVotes, rowVotes;
    long firstNormal, lastNormal, lastTime = -1, rowAt = -1;
    string? badge, rowKey, emitted, player;
    bool sideConflict, judgeConflict, chartConflict, mc, retryNextTable;
    long finishAt;
    int? finishRate;
    bool OwnFinish(int? rate) => mc && finishRate == rate && rate != null && lastTime - finishAt <= 3800;
    Play? chart, endRow;
    public Play? Last { get; private set; }
    public bool Paired { get; private set; }
    public bool Final { get; private set; }
    public int Retrying => Math.Max(live.Pending, result.Pending);
    public bool Tied => tieVotes >= 2;
    public int Attempt => attempt;
    public bool SameChart(Play p) => Last is { Title:not null, Button:not null, Pattern:not null } last &&
        p.Title == last.Title && p.Button == last.Button && p.Pattern == last.Pattern && p.Profile == last.Profile;
    public void Bind(int round)
    {
        if (Last != null) Last = Last with { Round=round };
        for (int i=0;i<recent.Count;i++) recent[i] = (recent[i].Time,recent[i].Panel with { Round=round });
    }
    public void Confirm(Play p)
    {
        if (p.Id != id || !p.Trusted) return;
        Final = true;
        recent.Clear();
        Last = p with { Picture = null, Summary = null };
        live.Reset(); result.Reset();
    }
    public void NextTable()
    {
        if (Final || !retryNextTable) return;
        retryNextTable = false;
        rowVotes = 0;
        emitted = "pending";
    }
    public void Interrupt(bool resumeCapture)
    {
        normalVotes = 0;
        // Retain a verified first table observation for the same attempt only.
        // Pair still requires a second identical row and checks both scores.
        if (!resumeCapture || rowVotes != 1 || Last is not { ChartSeen:true, IdentitySeen:true })
            rowVotes = 0;
        if (sideVotes < 2) sideVotes = 0;
    }
    public void ResetIdentity()
    {
        ResetLane();
        sideVotes = side = tieVotes = 0;
        player = null;
        sideConflict = mc = false;
        recent.Clear();
        if (Last != null) Last = Last with { IdentitySeen = false, Side = 0, Player = "", Rate = null, Mc = null, Breaks = null };
    }

    public void Observe(Play input, long ms)
    {
        if (ms <= lastTime || Final) return;
        lastTime = ms;
        endRow = null;
        var p = live.Observe(input);
        if (p.AmbiguousSide) sideConflict = true;
        if (p is { Side: 1 or 2, IdentitySeen: true } && !string.IsNullOrWhiteSpace(p.Player))
        {
            if (side != 0 && (side != p.Side || !StringComparer.OrdinalIgnoreCase.Equals(player, p.Player))) sideConflict = true;
            side = p.Side;
            player = p.Player;
            sideVotes++;
            if (p.LaneReading is 1 or 2 or 3)
            {
                if (lane != p.LaneReading) { laneVotes = 0; lane = p.LaneReading; }
                laneVotes++;
            }
        }
        if (p.ChartSeen && !p.Conflict && p.Title != null && p.Button != null && p.Pattern != null)
        {
            if (chart != null && (p.Title != chart.Title || p.Button != chart.Button || p.Pattern != chart.Pattern))
                chartConflict = true;
            chart = p with { Picture = null };
            chartVotes++;
            if (!p.ClippedRoundTitle) fullChartVotes++;
        }
        if (p.JudgeClash) judgeConflict = true;
        if (p.Judge is "HD" or "MX")
        {
            if (badge != null && p.Judge != badge) judgeConflict = true;
            badge = p.Judge;
            badgeVotes++;
        }
        if (p.CleanGap && badge == null && p.Judge == null)
        {
            if (normalVotes == 0 || ms - lastNormal > 900) { firstNormal = ms; normalVotes = 0; }
            normalVotes++;
            lastNormal = ms;
        }
        else normalVotes = 0;
        if (normalVotes >= 5 && ms - firstNormal >= 1000) normalSeen = true;
        if (p.Mc == true && p.Ended && side != 0 && p.Side == side && p.Breaks == 0 && p.Gear != 0 && p.IdentitySeen)
        {
            mc = true; finishAt = ms;
            finishRate = side == 1 ? p.Left?.Rate : p.Right?.Rate;
        }
        if (mc && ms - finishAt > 3800) mc = false;
        var effective = sideVotes >= 2 && !sideConflict ? side : p.Side;
        var own = effective == 1 ? p.Left : effective == 2 ? p.Right : null;
        var judge = judgeConflict ? null : badgeVotes >= 2 ? badge : normalSeen && badge == null ? "NM" : null;
        p = p with
        {
            Id = id, MatchId = match, Attempt = attempt, MatchMode = mode, Side = effective,
            Title = p.Conflict ? p.Title : chart?.Title ?? p.Title ?? Last?.Title,
            Name = p.Conflict ? p.Name : chart?.Name ?? (p.Title != null ? p.Name : Last?.Name ?? p.Name),
            Button = chart?.Button ?? p.Button ?? Last?.Button, Pattern = chart?.Pattern ?? p.Pattern ?? Last?.Pattern,
            Player = player ?? p.Player, IdentitySeen = sideVotes >= 2 && !sideConflict,
            ChartSeen = chartVotes >= 2 && !chartConflict && !p.Conflict,
            ClippedRoundTitle = chartVotes >= 2 && fullChartVotes < 2,
            Judge = judge, Rate = own?.Rate, Breaks = own?.Breaks,
            Mc = own?.Breaks > 0 ? false : own?.Breaks == 0 && OwnFinish(own.Rate) ? true : null,
            Ended = false, Trusted = false
        };
        if (p.Left is { Rate: not null, Breaks: not null } && p.Right is { Rate: not null, Breaks: not null })
        {
            if (p is { Lead: 0, Leader: 0 } && p.Left.Rate == p.Right.Rate && p.Left.Rate > 0)
            {
                bool repeats = recent.Count > 0 && recent[^1].Panel.Left?.Rate == p.Left.Rate &&
                    recent[^1].Panel.Left?.Breaks == p.Left.Breaks && recent[^1].Panel.Right?.Breaks == p.Right.Breaks;
                tieVotes = repeats ? tieVotes + 1 : 1;
            }
            else tieVotes = 0;
            recent.Add((ms, p));
            // Bound memory even on a 4K display. A score rarely persists for more than a few seconds.
            while (recent.Count > 12 || ms - recent[0].Time > 3800) recent.RemoveAt(0);
        }
        // A missed digit never patches only part of a column into the last complete observation.
        if (Last == null || own?.Rate != null && own.Breaks != null || Last.Rate == null)
            Last = p;
        else Last = Last with { Judge = judge, IdentitySeen = p.IdentitySeen, ChartSeen = p.ChartSeen,
            ClippedRoundTitle = p.ClippedRoundTitle,
            Jacket = p.Conflict ? p.Jacket : Last.Jacket, Reason = p.Conflict ? p.SongCheck : Last.Reason };
    }
    bool normalSeen;
    public Play? Pending(string reason)
    {
        if (Last == null || Final || emitted != null) return null;
        // Losing the panel (including a focus change or the next round) says
        // nothing about the last captured score. Keep tracking it in memory only.
        bool finished = Last is { Mc:true, Breaks:0 } && OwnFinish(Last.Rate);
        if (!finished && endRow == null) return null;
        emitted = "pending";
        if (Last.Round == null) reason = "라운드 번호 미표시 · " + reason;
        return Last with { Trusted = false, Ended = false, Provisional = true, Summary = endRow?.Summary,
            Reason = Last.Conflict ? Last.SongCheck : reason };
    }

    public static bool Aligned(Play p, Play row)
    {
        if (row.Left?.Raw is not (>= 0 and <= 1000000) || row.Right?.Raw is not (>= 0 and <= 1000000)) return false;
        int l = row.Left.Raw.Value, r = row.Right.Raw.Value;
        return p.Left?.Rate == l / 100 && p.Right?.Rate == r / 100 &&
            p.Lead == Math.Abs(l - r) && p.Leader == (l > r ? 1 : l < r ? 2 : 0);
    }

    Play? AlignedPanel(Play row)
    {
        var aligned = recent.LastOrDefault(x => Aligned(x.Panel,row));
        if (aligned.Panel == null || lastTime-aligned.Time > 3800 ||
            recent.Count(x => x.Time > aligned.Time && x.Panel.Lead != null) >= 2) return null;
        return aligned.Panel;
    }
    public Play? UnmatchedTable(bool ambiguous, IReadOnlyList<Play> rows)
    {
        rowVotes = 0;
        // A cumulative table can show earlier rounds before the current row fades in.
        if (!ambiguous && ++unmatchedTables < 5) return null;
        endRow = rows.FirstOrDefault(r => Last != null && r.Ended && r.Profile == Last.Profile &&
            r.Title == Last.Title && Aligned(Last,r));
        return Pending("결과표에서 일치하는 라운드를 하나로 확정하지 못했습니다.");
    }
    // A kanji-only summary has no readable credit. Its jacket must match a
    // separately verified panel as well as both final scores and the lead.
    internal static bool RowChart(Play panel, Play row) => row.ChartSeen ||
        row.Jacket is { Conflict:false } jacket && jacket.Title == row.Title &&
        row.Name.Any(PrintedTitle.IsHan) && panel.Title == row.Title &&
        panel is { ChartSeen:true, ClippedRoundTitle:false, Jacket.Agrees:true } &&
        panel.Jacket.Title == row.Title && Aligned(panel,row);

    public bool MatchesUnnumbered(Play row) =>
        Last is { Round:null, ChartSeen:true, Conflict:false } && !Final && SameChart(row) &&
        row is { Round:>=1 and <=9, Conflict:false, Ended:true } && RowChart(Last,row) &&
        (!Last.ClippedRoundTitle || row.ExactResultTitle) && AlignedPanel(row) != null;

    public Play? Pair(Play input, long ms, bool late)
    {
        if (Last == null || Final || ms <= rowAt || input.Profile != Last.Profile ||
            (Last.Round == null ? !MatchesUnnumbered(input) : input.Round != Last.Round) ||
            input.Left?.Raw is not (>= 0 and <= 1000000) || input.Right?.Raw is not (>= 0 and <= 1000000) ||
            !input.Ended || input.Title == null) return null;
        unmatchedTables = 0;
        rowAt = ms;
        var row = result.Observe(input);
        endRow = SameChart(row) && Aligned(Last,row) ? row : null;
        bool titleConfirmed = !Last.ClippedRoundTitle || row.ExactResultTitle;
        string key = $"{row.Round}/{row.Title}/{row.Button}/{row.Pattern}/{row.Left!.Raw}/{row.Right!.Raw}/{row.Conflict}/{row.ChartSeen}/{titleConfirmed}";
        if (key != rowKey) { rowVotes = 0; rowKey = key; }
        if (++rowVotes < 2 || result.Pending > 0 || emitted == key) return null;
        bool inferred = Last.Round == null;
        if (inferred) Bind(row.Round!.Value);
        // A long screen loss or repeated, different readings at the end invalidate an old match.
        // Never combine the rate from that earlier image with a later break count.
        var panel = AlignedPanel(row);
        var p = panel ?? Last;
        bool sameChart = row.Title == p.Title && row.Button != null && row.Button == p.Button &&
            row.Pattern != null && row.Pattern == p.Pattern && RowChart(p,row) && titleConfirmed;
        var merged = Tracker.MergeRound(p, row) with
        {
            Id = id, Profile = p.Profile, MatchId = match, Attempt = attempt, MatchMode = mode, At = p.At,
            Picture = p.Picture, Summary = row.Summary, Late = late, Judge = Last.Judge,
            Player = Last.Player, IdentitySeen = Last.IdentitySeen && p.Side == Last.Side,
            ChartSeen = sameChart && Last.ChartSeen, ResultsMatched = panel != null,
            Mc = p.Breaks > 0 ? false : p.Breaks == 0 && OwnFinish(p.Rate) ? true : null,
            Jacket = Last.Conflict ? Last.Jacket : row.Conflict ? row.Jacket : p.Jacket,
            ChartDetail = ChartDiagnostic(p,row),
            Evidence = inferred ? "양쪽 점수와 채보로 라운드 확인" : "점수판과 결과표 대조"
        };
        if (sameChart && Last.ClippedRoundTitle && merged.Jacket is { Conflict:false } jacket && jacket.Title == row.Title)
            merged = merged with { Jacket = jacket with { Agrees=true } };
        Paired = true;
        emitted = key;
        return Decide(merged, sameChart, panel != null);
    }

    string? ChartDiagnostic(Play panel, Play row)
    {
        var issues = new List<string>();
        if (chartVotes < 2) issues.Add($"점수판에서 곡과 채보를 {chartVotes}/2회 확인했습니다.");
        if (row.Title != panel.Title) issues.Add($"곡명이 다릅니다. 점수판 {panel.Name}, 결과표 {row.Name}");
        if (row.Button == null) issues.Add("결과표에서 버튼 수를 읽지 못했습니다.");
        else if (row.Button != panel.Button) issues.Add($"버튼 수가 다릅니다. 점수판 {panel.Button}B, 결과표 {row.Button}B");
        if (row.Pattern == null) issues.Add("결과표에서 난이도를 읽지 못했습니다.");
        else if (row.Pattern != panel.Pattern) issues.Add($"난이도가 다릅니다. 점수판 {panel.Pattern}, 결과표 {row.Pattern}");
        if (!RowChart(panel,row)) issues.Add("결과표의 곡명과 재킷으로 곡을 확정하지 못했습니다.");
        else if (panel.ClippedRoundTitle && !row.ExactResultTitle) issues.Add("결과표에서 전체 곡명을 확인하지 못했습니다.");
        return issues.Count == 0 ? null : string.Join("\n",issues);
    }

    public Play? Tie()
    {
        if (Last == null || Final || !Tied || recent.Count == 0) return null;
        Paired = true;
        emitted = "tie";
        var p = recent[^1].Panel;
        // A rematch has no independent summary to corroborate a clipped title.
        return Decide(p with { Ended = true, ResultsMatched = true, Evidence = "동점·재경기 안내와 점수판 초기화" },
            fullChartVotes >= 2, true);
    }

    Play Decide(Play p, bool sameChart, bool aligned)
    {
        var issues = new List<string>();
        if (mode is not ("ladder" or "vs")) issues.Add("참가 모드 미확인");
        if (sideConflict || !p.IdentitySeen || p.Side == 0) issues.Add("본인 닉네임 또는 참가 위치 미확인");
        if (p.Conflict) issues.Add(p.SongCheck);
        else if (chartConflict) issues.Add("점수판의 곡·채보가 서로 다름");
        else if (!sameChart || !p.ChartSeen) issues.Add(ChartIssue);
        if (judgeConflict) issues.Add("점수판의 판정 표시가 서로 다름");
        else if (p.Judge == null && badge != null) issues.Add("특수 판정 표시 반복 확인 필요");
        else if (p.Judge == null) issues.Add(JudgeIssue);
        if (!aligned) issues.Add("양쪽 RATE·점수 차이 불일치");
        if (p.Breaks == null || p.Mc == null || p.Breaks > 0 && OwnFinish(p.Rate) || p.Rate == 10000 && p.Mc != true)
            issues.Add(ComboIssue);
        var decision = p with { Ended = true, Trusted = issues.Count == 0, Reason = string.Join(" · ", issues) };
        retryNextTable = decision.Reason == ChartIssue;
        Confirm(decision);
        return decision;
    }
}
