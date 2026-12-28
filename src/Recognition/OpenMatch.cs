using OpenCvSharp;
namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
    // Only use this on a panel independently located by the game UI.
    internal static bool NameConflict(string observed, string expected)
    {
        var a = Catalog.Key(observed);
        var b = Catalog.Key(expected);
        if (a.Length == 0 || b.Length == 0 || a == b) return false;
        if (Math.Min(a.Length,b.Length) == 1) return a.Length == b.Length;
        return Catalog.Distance(a,b) * 5 > Math.Max(a.Length,b.Length) * 3;
    }

    // A decorated profile can add arbitrary letters after the name. Never trim to
    // the configured length: a different player's name can start the same way.
    string OpenNickname(Mat strip, string expected)
    {
        var full = Nickname(strip, expected);
        if (expected.Length == 0 || full.Equals(expected,StringComparison.OrdinalIgnoreCase)) return full;

        using var card = strip.Resize(new Size(304,30));
        using var gold = new Mat();
        using var pink = new Mat();
        Cv2.InRange(card,new Scalar(0,125,155),new Scalar(155,255,255),gold);
        Cv2.InRange(card,new Scalar(105,0,150),new Scalar(255,105,255),pink);
        Cv2.FindContours(gold,out Point[][] parts,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
        int end = 0;
        foreach (var box in parts.Select(c => Cv2.BoundingRect(c)).OrderBy(r => r.X))
        {
            int x = box.X + box.Width / 2;
            if (box.Width is < 5 or > 17 || box.Height is < 4 or > 17 ||
                x < 20 || x > 292 || Math.Abs(box.Y + box.Height / 2 - 14) > 3) continue;
            // A moving highlight can wash out one side of the magenta field.
            using var upper = new Mat(pink,new Rect(x-10,5,20,8));
            using var lower = new Mat(pink,new Rect(x-10,17,20,8));
            int a = Cv2.CountNonZero(upper), b = Cv2.CountNonZero(lower);
            if (Math.Min(a,b) < 18 || a+b < 90) continue;
            end = x - 11;
            break;
        }
        if (end == 0)
        {
            // Ignore bright artwork along the top and bottom of an unbadged card.
            using var band = new Mat(card,new Rect(0,7,304,17));
            using var ink = new Mat();
            Cv2.InRange(band,Scalar.All(185),Scalar.All(255),ink);
            var text = Cv2.BoundingRect(ink);
            if (text.Width < 6 || text.X > 14 || text.Right >= 300) return full;
            end = text.Right + 4;
        }
        using var section = new Mat(strip,new Rect(0,0,(int)Math.Round(end*strip.Width/304d),strip.Height));
        using var name = section.Resize(new Size(end,30),0,0,InterpolationFlags.Cubic);
        var ko = Ko.Read(name);
        if (ko.Confidence >= .85 && ko.Text.Equals(expected,StringComparison.OrdinalIgnoreCase)) return ko.Text;
        var en = En.Read(name);
        if (en.Confidence >= .90 && en.Text.Equals(expected,StringComparison.OrdinalIgnoreCase)) return en.Text;
        return full;
    }

    Identification IdentifyOnline((Song? Song,string Label,bool Certain) text,Mat cover,Mat artist,Catalog db)
    {
        var song = Identify(text,cover,db);
        // The English/Korean OCR models may return no title for a kanji-only song.
        // Only accept a strong jacket corroborated by a unique, exact composer credit.
        if (text.Song == null && song is { Song: { } candidate, Jacket: { Conflict: false } jacket })
        {
            var credit = Catalog.Key(candidate.Composer);
            bool Matches(Reading r) => r.Confidence >= .85 && Catalog.Key(r.Text) == credit;
            bool Confirm(Mat line) => Matches(Ko.Read(line)) &&
                (Matches(En.Read(line)) || Matches(Ko.Read(line,invert:true)));
            if (credit.Length < 5 || db.Songs.Count(s => Catalog.Key(s.Composer) == credit) != 1) return song;
            if (!Confirm(artist))
            {
                // Discard the empty tail of the wide artist field before the OCR model scales it.
                using var tight = TrimInk(artist,86,Math.Max(2,artist.Height/6));
                if (!Confirm(tight)) return song;
            }
            song = song with { Certain = true, Jacket = jacket with { Agrees = true }, Issue = null };
        }
        return song;
    }

    Analysis ReadOpen(Mat img, Layout layout, Catalog catalog, Preferences prefs)
    {
        bool group = layout.Kind == Screen.OpenGroup;
        var boxes = new List<Region>();
        Mat Field(string label, int x, int y, int w, int h)
        {
            var r = layout.Field(x, y, w, h);
            if (!LayoutFinder.Inside(img, r)) throw new InvalidDataException("결과 패널이 잘렸습니다.");
            boxes.Add(new Region(label, r));
            return new Mat(img, r);
        }
        using var line = Field("SONG", 1030, 16, 760, 50);
        using var artist = Field("ARTIST", 1030, 63, 725, 34);
        using var cover = Field("JACKET", 940, 19, 80, 80);
        var text = FindSong(line, artist, catalog);
        var song = IdentifyOnline(text,cover,artist,catalog);
        if (song.Jacket == null && catalog.Jackets?.Count > 0)
        {
            // Older result screens placed the same jacket higher in the header.
            boxes.RemoveAt(boxes.Count - 1);
            using var alternate = Field("JACKET", 940, 5, 80, 80);
            song = IdentifyOnline(text,alternate,artist,catalog);
        }
        bool clippedMx = false;
        (SideResult Data, bool Local, bool Certain) Panel(int cx, int header)
        {
            using var score = Field("SCORE", cx - 221, 1002, 439, 96);
            using var acc = Field("RATE", cx - 100, 896, 200, 46);
            using var breaks = Field("BREAK", cx + 154, 336, 121, 47);
            using var nick = Field("NAME", cx - 123, 241, 304, 30);
            using var badge = Field("MC", cx + 57, 727, 142, 157);
            using var button = Field("KEY", cx - 202, 1110, 64, 46);
            using var pattern = Field("PATTERN", cx + 119, 1119, 78, 30);
            using var power = Field("DJ POWER", cx - 213, 1263, 122, 32);
            var count = RedNumber(breaks) ?? Number(breaks, 4);
            var pct = Rate(acc).Value;
            var raw = RawScore(score, pct);
            int? rate = pct ?? (raw >= 100000 ? raw / 100 : null);
            var (mc, badgeOk) = Badge(badge, count, rate);
            var (keys, keyOk) = Button(button);
            var (chart, patternOk) = Pattern(pattern);
            if (!patternOk)
            {
                // MAXIMUM extends left of the short badge. Its tail alone ("IMUM")
                // can look like an unconfirmed pink SC.
                using var wide = Field("PATTERN FULL",cx+49,1119,148,30);
                if (Pattern(wide) is ("MX",true))
                {
                    clippedMx = group && chart == "SC";
                    (chart,patternOk) = ("MX",true);
                }
            }
            if (!group)
            {
                using var key2 = Field("KEY TOP", header - 4, 27, 44, 36);
                using var pattern2 = Field("PATTERN TOP", header, 62, 130, 36);
                var (k, kOk) = Button(key2);
                var (p, pOk) = Pattern(pattern2);
                keyOk = (keys == k && k != null) || (keys == null && kOk) || (k == null && keyOk);
                patternOk = (chart == p && p != null) || (chart == null && pOk) || (p == null && patternOk);
                keys ??= k;
                chart ??= p;
            }
            bool local = Catalog.Key(En.Read(power).Text) == "DJPOWER" || Catalog.Key(Ko.Read(power).Text) == "DJPOWER";
            string name = OpenNickname(nick, prefs.GameNick);
            bool certain = keyOk && patternOk && badgeOk && raw > 0 && raw / 100 == pct && count != null;
            return (new(name, rate, count, keys, chart, raw, mc), local, certain);
        }
        var l = Panel(group ? 490 : 626, 107);
        var r = group ? default : Panel(1933, 2323);
        int marked = group ? 1 : l.Local == r.Local ? 0 : l.Local ? 1 : 2;
        int named = SelectSide(prefs with { Side = 0 }, l.Data.Nick, r.Data?.Nick ?? "");
        int side = group ? 1 : SelectSide(prefs, l.Data.Nick, r.Data!.Nick);
        if (!group && named == 0 && (prefs.Side == 0 || prefs.Side == marked)) side = marked;
        if (marked != 0 && side != marked) side = 0;
        var own = side == 1 ? l.Data : side == 2 ? r.Data : null;
        bool located = side > 0 && side == marked;
        bool identity = located && own != null && !NameConflict(own.Nick,prefs.GameNick);
        bool personalScore = located && own != null && (side == 1 ? l.Certain : r.Certain);
        bool certain = personalScore && song.Certain && song.Song?.ChartAt(own!.Button,own.Pattern) != null;
        bool revealed = ResultFooter.Match(img,layout);
        // Retain a complete personal panel for review even if the title could not be
        // verified before exit. Only a matching jacket can bypass the footer for upload.
        bool verified = personalScore && (song.Jacket?.Agrees == true ||
            group && l.Local && !song.Certain && song.Jacket?.Conflict != true);
        bool ready = revealed || verified;
        bool trusted = ready && identity && certain;
        var play = new Play
        {
            Profile = prefs.Profile, OpenMatch = true, MainPanel = group, Ended = ready, AwaitingReveal = !ready,
            PositionVerified = located, ValuesVerified = verified,
            Jacket = song.Jacket,
            Title = song.Song?.Title, Name = song.Song?.Name ?? song.Label, Judge = "NM",
            Button = own?.Button, Pattern = own?.Pattern, Rate = own?.Rate, Breaks = own?.Breaks,
            Mc = own?.Mc, Raw = own?.Raw, Left = l.Data, Right = r.Data, Side = side,
            IdentitySeen = identity, Player = prefs.GameNick,
            Trusted = trusted,
            OpenPower = side == 1 ? l.Local : side == 2 && r.Local,
            OpenClippedMx = clippedMx,
            OpenControls = revealed,
            Reason = song.Issue ?? (trusted ? "" : side == 0 ? "본인 기록 선택 필요" : !identity ? "게임 닉네임과 본인 기록 확인" : "오픈 매치 기록 확인")
        };
        return new(layout, play, boxes, $"{play.Name} · {play.ChartLabel} · {Format.Rate(play.Rate)}");
    }
}
