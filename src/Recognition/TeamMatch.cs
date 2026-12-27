using OpenCvSharp;
namespace VTrack.Recognition;

internal static partial class LayoutFinder
{
    // TEAM A/B/C have coloured rules above the roster. The number
    // of participating teams can change the width of the summary columns.
    static bool TeamBoard(Mat img, Layout layout)
    {
        if (White(img,layout.Field(210,105,440,104)) < .035 ||
            !HasEdges(img,layout.Field(1596,105,125,125)) ||
            !HasEdges(img,layout.Field(1734,124,600,45))) return false;
        using var band = new Mat(img,layout.Field(210,396,2140,26));
        using var small = band.Resize(new Size(535,7));
        using var mask = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect,new Size(88,1));
        bool Rule(Scalar low,Scalar high)
        {
            Cv2.InRange(small,low,high,mask);
            Cv2.Erode(mask,mask,kernel);
            return Cv2.CountNonZero(mask) > 0;
        }
        bool gold = Rule(new(0,128,170),new(105,255,255));
        bool pink = Rule(new(55,0,155),new(164,95,255));
        return gold && pink || (gold || pink) && Rule(new(130,130,0),new(255,255,100));
    }

    // Anchor every field to the unique gold YOU arrow, never to a fixed seat.
    internal static int? TeamRow(Mat img, Layout layout)
    {
        using var gutter = new Mat(img,layout.Field(120,535,90,765));
        using var strip = gutter.Resize(new Size(90,765));
        using var mask = new Mat();
        Cv2.InRange(strip,new Scalar(0,145,175),new Scalar(125,255,255),mask);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect,new Size(7,5));
        Cv2.MorphologyEx(mask,mask,MorphTypes.Close,kernel);
        Cv2.FindContours(mask,out Point[][] contours,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
        var tags = contours.Select(c => Cv2.BoundingRect(c))
            .Where(r => r.Width is >= 46 and <= 72 && r.Height is >= 19 and <= 34 && r.Left is >= 9 and <= 26).ToArray();
        if (tags.Length != 1) return null;
        return 535 + tags[0].Y + tags[0].Height / 2;
    }
}

internal sealed partial class Analyzer
{
    Analysis ReadTeam(Mat img, Layout layout, Catalog db, Preferences cfg)
    {
        var boxes = new List<Region>();
        Analysis Skip(string detail) => new(layout,null,boxes,detail);
        if (LayoutFinder.TeamRow(img,layout) is not int y)
            return Skip("팀 매치에서 본인 표시(YOU)를 찾지 못했습니다. 왼쪽 참가자 목록을 확인해 주세요.");
        Mat Field(string label,int x,int top,int w,int h)
        {
            var rect = layout.Field(x,top,w,h);
            boxes.Add(new Region(label,rect));
            return new Mat(img,rect);
        }
        using var marker = Field("YOU",132,y-15,72,30);
        using var key = Field("KEY",779,y-37,55,74);
        using var patternBox = Field("PATTERN",974,y-23,154,46);
        using var score = Field("SCORE",2035,y-36,265,57);
        using var acc = Field("RATE",1865,y-30,172,44);
        using var counter = Field("BREAK",1705,y-31,107,44);
        using var stamp = Field("MC",1285,y-8,61,64);
        using var nick = Field("NAME",373,y-40,330,28);

        var tag = En.Read(marker);
        if (Catalog.Key(tag.Text) != "YOU" || tag.Confidence < .7)
            return Skip("팀 매치의 노란색 YOU 표시를 읽지 못했습니다.");
        // OBSERVE MODE / NOT PLAYING replaces the button and difficulty.
        // Without positive personal results there is nothing to review or submit.
        var (button,keyOk) = Button(key);
        if (button == null)
            return Skip("본인 행에 버튼이 보이지 않습니다. 관전하거나 연주하지 않은 곡은 제외합니다.");
        var (pattern,patternOk) = Pattern(patternBox);
        if (!patternOk)
        {
            // The two-letter SC label occupies only a fifth of the badge.
            using var center = Field("PATTERN CENTER",1022,y-18,58,36);
            var (alt,ok) = Pattern(center);
            if (ok && alt == "SC" && pattern is null or "SC") (pattern,patternOk) = (alt,true);
        }
        var rate = Rate(acc).Value;
        var raw = RawScore(score,rate);
        if (raw is not > 0 || rate is not > 0)
            return Skip("팀 매치에서 본인 SCORE와 RATE를 읽지 못했습니다. 개인 점수가 표시된 뒤 다시 눌러 주세요.");
        var breaks = RedNumber(counter) ?? Number(counter,4);
        var (mc,badgeOk) = Badge(stamp,breaks,rate);
        string name = ReadCardName(nick) ?? Nickname(nick,cfg.GameNick);
        bool own = SelectSide(cfg with { Side = 0 },name,"") == 1;
        using var line = Field("SONG",1732,124,615,45);
        using var artist = Field("ARTIST",1732,170,615,34);
        using var cover = Field("JACKET",1599,107,120,120);
        var text = FindSong(line,artist,db);
        var song = Identify(text,cover,db);
        // The English/Korean OCR models may return no title for a kanji-only song.
        // Only accept a strong jacket corroborated by a unique, exact composer credit.
        if (text.Song == null && song is { Song: { } candidate, Jacket: { Conflict: false } jacket })
        {
            var credit = Catalog.Key(candidate.Composer);
            bool Matches(Reading r) => r.Confidence >= .85 && Catalog.Key(r.Text) == credit;
            if (credit.Length >= 5 && Matches(Ko.Read(artist)) &&
                (Matches(En.Read(artist)) || Matches(Ko.Read(artist,invert:true))) &&
                db.Songs.Count(s => Catalog.Key(s.Composer) == credit) == 1)
                song = song with { Certain = true, Jacket = jacket with { Agrees = true }, Issue = null };
        }
        var errors = new List<string>();
        if (!own) errors.Add("YOU 행의 게임 닉네임");
        if (!song.Certain) errors.Add(song.Issue ?? "곡명");
        if (!keyOk) errors.Add("버튼");
        if (!patternOk) errors.Add("난이도");
        if (song.Song?.ChartAt(button,pattern) == null) errors.Add("채보");
        if (raw / 100 != rate) errors.Add("개인 정확도·원점수");
        if (!badgeOk || breaks == null) errors.Add(ReviewIssues.Combo(breaks,rate));
        bool revealed = LayoutFinder.OpenRevealed(img,layout);
        var play = new Play
        {
            Profile = cfg.Profile, MatchMode = "team", OpenMatch = true, MainPanel = true,
            Ended = revealed, AwaitingReveal = !revealed, OpenControls = revealed,
            Title = song.Song?.Title, Name = song.Song?.Name ?? song.Label, Jacket = song.Jacket,
            Judge = "NM", Button = button, Pattern = pattern, Rate = rate, Raw = raw, Breaks = breaks, Mc = mc,
            Left = new(name,rate,breaks,button,pattern,raw,mc), Side = 1, Player = cfg.GameNick,
            IdentitySeen = own, Trusted = errors.Count == 0, Reason = ReviewIssues.Fields(true,errors)
        };
        return new(layout,play,boxes,$"{play.Name} · {play.ChartLabel} · {Format.Rate(rate)}");
    }
}
