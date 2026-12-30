using OpenCvSharp;

namespace VTrack.Recognition;

// A shortcut request is never persisted as a play, even when it refers to an automatic result.
internal sealed record SelectionScore(int Profile, Song Song, int Button, string Pattern, int Rate, int Raw, bool Mc,
    string? ResultId = null, bool Automatic = false, bool Rewind = false)
{
    public static SelectionScore FromResult(Play p, Preferences cfg, Catalog db)
    {
        if (p.Rewind && !cfg.SaveRewind)
            throw new InvalidDataException("설정에서 리와인드 기록 저장을 켜 주세요.");
        if (p.AwaitingReveal || p.OpenMatch && !p.OpenReady)
            throw new InvalidDataException("결과 화면에서 점수와 판정이 모두 보인 뒤 다시 눌러 주세요.");
        if (p.Round != null || p.Battle && !p.OpenMatch || p.Judge != "NM")
            throw new InvalidDataException("프리스타일, 일반 오픈 매치, 팀 매치 결과에서만 전송할 수 있습니다.");
        if (p.MatchMode == "team" && !p.IdentitySeen)
            throw new InvalidDataException("팀 매치의 YOU 행과 게임 닉네임이 일치하는지 확인해 주세요. 설정에서 닉네임을 고정할 수 있습니다.");
        if (p.OpenMatch && (!p.IdentitySeen || p.Side is not (1 or 2) || !p.PositionVerified && cfg.GameNick.Length == 0))
            throw new InvalidDataException("오픈 매치에서 본인 기록을 구분하지 못했습니다. 게임 닉네임과 DJ POWER 표시가 같은 칸에 있는지 확인하고 설정에서 닉네임을 고정해 주세요.");
        if (!p.Complete(db) || !p.CanAuto(cfg) || p.Raw == null || p.Raw / 100 != p.Rate ||
            p.Breaks == null || p.Mc != (!p.Rewind && p.Breaks == 0))
            throw new InvalidDataException(ReviewIssues.Explain(p));
        return new(cfg.Profile,db.Get(p.Title)!,p.Button!.Value,p.Pattern!,p.Rate!.Value,p.Raw.Value,p.Mc!.Value, Rewind:p.Rewind);
    }

    public string Detail => $"{Song.Name}  ·  {Button}B {Pattern}  ·  {Format.Rate(Rate)}  {(Rate == 10000 ? "PERFECT PLAY" : Rewind ? "리와인드" : Mc ? "MAX COMBO" : "CLEAR")}";
}

internal sealed partial class Analyzer
{
    internal SelectionScore ReadSelection(Mat image, Layout layout, Catalog db, int profile)
    {
        if (Math.Min(image.Width * 9 / 16, image.Height) < 720)
            throw new InvalidDataException($"현재 {image.Width}×{image.Height}에서는 선곡 기록의 작은 숫자를 검증할 수 없습니다. 1280×720 이상으로 변경해 주세요.");
        if (layout.Kind != Screen.Select)
            throw new InvalidDataException($"선곡 화면을 확인하지 못했습니다({image.Width}×{image.Height}). 곡 목록과 하단 선택 키 안내가 모두 표시되면 다시 눌러 주세요.");
        Mat Crop(int x, int y, int w, int h, bool left = true)
        {
            var rect = layout.Field(x,y,w,h,left);
            if (!LayoutFinder.Inside(image, rect)) throw new InvalidDataException("선곡 화면 일부가 잘렸습니다. 창 크기와 화면 비율을 확인해 주세요.");
            return new Mat(image,rect);
        }
        using var art = Crop(947,711,79,80,false);
        var hit = db.Jackets?.Match(art);
        if (hit is not { Strong: true } || db.Get(hit.Title) is not { } song)
            throw new InvalidDataException("선택한 행의 재킷을 확인할 수 없습니다. 곡 이동이 끝난 뒤 다시 누르거나 설정에서 곡 DB·재킷을 갱신해 주세요.");

        using var title = Crop(1036,720,995,60,false);
        using var artist = Crop(116,410,650,44);
        var text = IdentifyChart(FindSong(title,artist,db),hit,artist,db);
        if (!text.Certain)
            throw new InvalidDataException($"재킷은 {song.Name}으로 인식했지만 곡 정보를 확정하지 못했습니다. 선택 행의 글자가 선명할 때 다시 눌러 주세요.");
        if (text.Song?.Title != song.Title)
            throw new InvalidDataException($"선택 행의 곡명({text.Label})과 재킷({song.Name})이 다릅니다. 곡 이동이 끝난 뒤 다시 눌러 주세요.");
        using var key = Crop(112,193,100,96);
        var (button, certain) = Button(key);
        if (!certain || button == null) throw new InvalidDataException("왼쪽 위 버튼 수를 읽지 못했습니다. 4·5·6·8 BUTTON 표시가 보이는지 확인해 주세요.");
        // Only the active tab has a filled background. Sample both ends away from text.
        bool Filled(int x)
        {
            using var end = Crop(x,655,10,27);
            using var hsv = end.CvtColor(ColorConversionCodes.BGR2HSV);
            return Cv2.Mean(hsv).Val2 > 128;
        }
        var tabs = Format.Patterns.Select((pattern,i) =>
            (Pattern:pattern, Left:Filled(134+i*160), Right:Filled(264+i*160))).ToArray();
        var active = tabs.Where(t => t.Left && t.Right).ToArray();
        string pattern;
        if (active.Length == 1) pattern = active[0].Pattern;
        else
        {
            var partial = tabs.Where(t => t.Left || t.Right).ToArray();
            const string unclear = "활성 난이도 탭을 구분하지 못했습니다. 난이도 변경 연출이 끝난 뒤 다시 눌러 주세요.";
            if (partial.Length != 1) throw new InvalidDataException(unclear);
            pattern = partial[0].Pattern;
            using var stars = Crop(136,704,487,35);
            if (UniquePattern(song, button, CountStars(stars)) != pattern) throw new InvalidDataException(unclear);
        }
        if (song.ChartAt(button, pattern) == null)
            throw new InvalidDataException($"{song.Name} {button}B {pattern} 채보를 찾지 못했습니다. 곡 DB를 갱신한 뒤 다시 시도해 주세요.");

        using var scoreBox = Crop(231,745,164,31);
        using var rateBox = Crop(231,777,155,31);
        using var trailingDigits = Crop(285,746,83,27);
        if (!LayoutFinder.HasEdges(trailingDigits,new Rect(0,0,trailingDigits.Width,trailingDigits.Height)))
            throw new InvalidDataException("점수가 비어 있거나 가려져 있습니다. 플레이한 채보의 Score와 Rate가 표시되는지 확인해 주세요.");
        using var score = TrimInk(scoreBox,120,4);
        using var rate = TrimInk(rateBox,120,4);
        var accuracy = Rate(rate);
        var raw = RawScore(score,accuracy.Value);
        if (raw == 0 || accuracy.Value == 0) throw new InvalidDataException("선택한 채보에 등록할 기록이 없습니다. 점수가 있는 채보를 선택해 주세요.");
        if (raw == null || !accuracy.Certain || accuracy.Value == null || raw / 100 != accuracy.Value)
            throw new InvalidDataException("왼쪽 Score와 Rate를 대조하지 못했습니다. 두 수치가 선명하게 보일 때 다시 눌러 주세요.");
        using var badge = Crop(535,764,70,77);
        var (mc, _) = Badge(badge,0,accuracy.Value);
        double white = LayoutFinder.White(badge, new Rect(0,0,badge.Width,badge.Height));
        if (mc == null && (accuracy.Value == 10000 || white > .02 || LayoutFinder.HasEdges(badge,new Rect(0,0,badge.Width,badge.Height))))
            throw new InvalidDataException("MAX COMBO 또는 PERFECT PLAY 배지가 불명확합니다. 기록 표시가 끝난 뒤 다시 눌러 주세요.");
        return new(profile,song,button.Value,pattern,accuracy.Value.Value,raw.Value,mc == true);
    }
}
