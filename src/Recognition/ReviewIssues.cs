namespace VTrack.Recognition;

internal static class ReviewIssues
{
    public const int Required = 3;
    public const string EnterTip = "결과 화면에서 잠시 기다렸다가 Enter를 눌러 주세요.";
    public static string Explain(Play p)
    {
        if (p.ShortResult && !p.Battle && !p.Conflict)
        {
            string field = p.Reason.Contains("레벨") ? "채보 레벨을" :
                p.Breaks == null ? "BREAK 횟수를" : p.Mc == null ? "콤보를" : "기록을";
            string detail = p.AwaitingReveal ? "결과 연출이 끝나기 전에 화면이 바뀌었습니다." :
                $"{field} 확인하기 전에 리절트가 닫혔습니다.";
            return $"{detail}\n{EnterTip}\n검토함에서 원본 재판독을 시도해 보세요.";
        }
        if (p.AwaitingReveal)
            return "리절트 연출 완료를 확인하지 못했습니다. 아이템 창이 있으면 닫고 하단 조작 안내와 점수가 모두 나올 때까지 기다려 주세요.";
        if (p.Conflict) return $"{p.SongCheck}\n곡 이동이 끝난 뒤 확인하거나 설정에서 곡 DB·재킷을 갱신해 주세요.";
        if (p.Round != null && p.Reason == RoundState.ComboIssue && p.Breaks == 0 && p.Mc == null)
            return "BREAK 0은 확인했지만 본인 기어의 콤보 종료 연출을 확인하지 못했습니다. 검토함에서 원본 재판독을 시도해 주세요.";
        if (p.Battle) return Describe(p,p.Reason) + "\n검토함에서 본인 위치와 판정, 결과 화면을 확인해 주세요.";
        if (p.Breaks == null && p.Mc == null)
            return "BREAK 횟수를 확인하지 못했습니다. 화면이 어두워지기 전 중앙과 왼쪽 판정표의 붉은 숫자가 모두 보이게 해 주세요.";
        if (p.Mc == null)
            return p.Breaks == 0 ? Combo(p.Breaks,p.Rate) + " 확인 실패. BREAK 0만으로 맥스 콤보를 확정할 수 없습니다. 배지가 보일 때까지 기다려 주세요." :
                "BREAK 횟수와 콤보 표시를 대조하지 못했습니다. 붉은 BREAK 숫자와 콤보 배지 영역이 가려졌는지 확인해 주세요.";
        if (p.Reason.Contains("정확도") || p.Raw == null || p.Raw/100 != p.Rate)
            return "정확도와 원점수를 대조하지 못했습니다. 숫자 연출이 끝나고 SCORE와 %가 가리지 않게 해 주세요.";
        if (p.Reason.Contains("곡명") || p.Reason.Contains("채보") || p.Reason.Contains("레벨") ||
            p.Reason.Contains("난이도") || p.Reason.Contains("버튼"))
            return p.Reason + "\n상단 곡 정보가 가려졌는지 확인하고 곡 DB·재킷을 갱신해 주세요.";
        if (p.StableReadings < Required)
            return $"동일한 결과가 {p.StableReadings}/{Required}회 확인됐습니다. 재킷과 성적을 한 화면에서 검증할 수 없어 추가로 확인해야 합니다. 결과 화면을 잠시 유지해 주세요.";
        return Describe(p,p.Reason);
    }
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
        if (p.OpenMatch && p.StableReadings < Required && string.IsNullOrWhiteSpace(reason))
            return $"오픈 매치 결과를 {p.StableReadings}/{Required}회 확인했습니다. 하단 확인 버튼이 보일 때까지 기다려 주세요.";
        if (p.Battle && p.ChartDetail != null && reason.Contains(RoundState.ChartIssue))
            return reason + "\n" + p.ChartDetail;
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
