namespace VTrack.Recognition;

internal static class ReviewIssues
{
    public const int Required = 3;
    public static string Combo(int? breaks, int? rate) => breaks switch
    {
        null => "BREAK 횟수",
        0 => rate == 10000 ? "PERFECT PLAY 배지" : "MAX COMBO 배지",
        _ => "BREAK 횟수와 콤보 표시 불일치"
    };

    public static string Fields(bool revealed, List<string> fields)
    {
        var lines = new List<string>();
        if (!revealed) lines.Add("리절트 연출 완료를 확인하지 못했습니다.");
        if (fields.Count > 0) lines.Add(string.Join(", ", fields) + " 확인 필요");
        return string.Join("\n", lines);
    }

    // Also reconstruct missing details for records re-read by older versions.
    public static string Describe(Play p, string reason)
    {
        if (p.Conflict) return $"곡명과 재킷이 일치하지 않습니다.\n{p.SongCheck}";
        if (p.Battle || p.Source != "live") return reason;
        var lines = new List<string>();
        if (reason.StartsWith("원본 재판독 ·") || reason == "표본 부족 · 최종 기록 확인" ||
            reason == "콤보·BREAK 확인 필요") reason = "";
        if (reason.Length > 0) lines.Add(reason);
        if (p.AwaitingReveal && !reason.Contains("연출 완료"))
            lines.Add("리절트 연출 완료를 확인하지 못했습니다.");
        if (p.Mc == null && !reason.Contains(Combo(p.Breaks, p.Rate)))
            lines.Add(Combo(p.Breaks, p.Rate) + " 확인 필요");
        if (!p.AwaitingReveal && p.StableReadings < Required && !reason.Contains("연속 인식"))
            lines.Add($"동일한 결과 연속 인식 {p.StableReadings}/{Required}회");
        return lines.Count > 0 ? string.Join("\n", lines) : "곡명과 채보를 확인해 주세요.";
    }
}
