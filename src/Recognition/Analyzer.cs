using System.Text.RegularExpressions;
using OpenCvSharp;
namespace VTrack.Recognition;

internal record Region(string Name, Rect Bounds);
internal record Analysis(Layout Layout, Play? Result, IReadOnlyList<Region> Regions, string Detail, IReadOnlyList<Play>? Rounds = null);
internal sealed partial class Analyzer : IDisposable
{
    private readonly Lazy<LineReader> english = new(() => new("en"));
    private readonly Lazy<LineReader> korean = new(() => new("korean"));
    private LineReader En => english.Value;
    private LineReader Ko => korean.Value;
    bool parallelPair;
    internal void SetLiveCache(bool active, bool result = false)
    {
        parallelPair = active && result && Environment.ProcessorCount >= 8;
        if (active || english.IsValueCreated) En.ReuseText = active;
        if (active || korean.IsValueCreated) Ko.ReuseText = active;
    }

    // Only overlap independent models when both reads are required. Each model
    // already uses two threads. Keep live gameplay and lower-core PCs sequential.
    (Reading English, Reading Korean) ReadPair(Mat line, double stretch = 1)
    {
        if (!parallelPair) return (En.Read(line,stretch:stretch), Ko.Read(line,stretch:stretch));
        var englishRead = Task.Run(() => En.Read(line,stretch:stretch));
        Reading en, ko;
        try { ko = Ko.Read(line,stretch:stretch); }
        finally { en = englishRead.GetAwaiter().GetResult(); } // join before the Mat can be disposed
        return (en,ko);
    }

    public void Dispose()
    {
        if (english.IsValueCreated) En.Dispose();
        if (korean.IsValueCreated) Ko.Dispose();
    }
    public Analysis Read(Mat bgr, Catalog catalog, Preferences prefs, Layout? found = null, Func<int?,int>? verifiedLane = null, Predicate<int>? wanted = null)
    {
        Layout layout = found ?? LayoutFinder.Find(bgr, prefs.Gear);
        using var corrected = ResultLight.Correct(bgr,layout);
        bgr = corrected ?? bgr;
        List<Region> boxes = [];
        if (layout.Kind == Screen.Team) return ReadTeam(bgr, layout, catalog, prefs);
        if (layout.Kind is Screen.OpenDuel or Screen.OpenGroup) return ReadOpen(bgr, layout, catalog, prefs);
        if (layout.Kind == Screen.MatchResult) return ReadSummary(bgr, layout, catalog, prefs, wanted);
        if (layout.Kind is not (Screen.Freestyle or Screen.Round)) return new Analysis(layout, null, boxes, layout.Label);
        Mat Field(string label, int x, int y, int w, int h, bool side = false)
        {
            var rect = layout.Field(x, y, w, h, side);
            if (!LayoutFinder.Inside(bgr, rect)) throw new InvalidDataException("화면 일부가 잘렸습니다.");
            boxes.Add(new Region(label, rect));
            return new Mat(bgr, rect);
        }
        if (layout.Kind == Screen.Round)
        {
            using var header = Field("ROUND", 4, 3, 220, 31);
            using var cover = Field("JACKET", 8, 38, 41, 41);
            using var title = Field("SONG", 52, 36, 167, 17);
            using var composer = Field("ARTIST", 52, 52, 162, 14);
            using var keys = Field("KEY", 6, 86, 23, 16);
            using var level = Field("PATTERN", 162, 86, 57, 16);
            using var judge = Field("JUDGE", 64, 287, 100, 16);
            using var name1 = Field("P1", 9, 307, 94, 22);
            using var name2 = Field("P2", 120, 307, 98, 22);
            using var rate1 = Field("RATE 1", 23, 340, 62, 20);
            using var rate2 = Field("RATE 2", 147, 340, 63, 20);
            using var break1 = Field("BRK 1", 38, 373, 29, 22);
            using var break2 = Field("BRK 2", 161, 373, 26, 22);
            var round = Ko.Read(header);
            var roundMatch = Regex.Match(Catalog.Key(round.Text), @"^R?OUND([1-9])$");
            int? n = roundMatch.Success ? int.Parse(roundMatch.Groups[1].Value) : RoundNumber(En.Read(header).Text) ?? RoundNumber(round.Text);
            var j1 = En.Read(judge);
            var j2 = Ko.Read(judge);
            var j = JudgeOf(j1, j2);
            using var leadBox = Field("SCORE LEAD", 70, 188, 88, 31);
            var (lead, leader) = ScoreLead(leadBox);
            bool clearGap = j == null && !BadgeText(j1) && !BadgeText(j2) &&
                ClearBadgeGap(bgr, layout, judge);
            var text = FindSong(title, composer, catalog, out var prefix, roundPanel:true);
            var song = IdentifyChart(text,catalog.Jackets?.Match(cover),composer,catalog);
            var (button, buttonOk) = Button(keys);
            var (pattern, patternOk) = Pattern(level);
            // A prefix is provisional. Only a matching result row can complete this round.
            bool clipped = prefix != null && buttonOk && patternOk &&
                song.Jacket is { Conflict:false } && song.Song is { } candidate &&
                IsClippedTitle(prefix,candidate.Name);
            var left = new SideResult(Nickname(name1, prefs.GameNick), Rate(rate1).Value, Number(break1, 4));
            var right = new SideResult(Nickname(name2, prefs.GameNick), Rate(rate2).Value, Number(break2, 4));
            int side = SelectSide(prefs, left.Nick, right.Nick);
            var own = side == 1 ? left : side == 2 ? right : null;
            bool ambiguous = !string.IsNullOrEmpty(prefs.GameNick) && left.Nick.Trim().Normalize().Equals(prefs.GameNick.Trim().Normalize(), StringComparison.OrdinalIgnoreCase)
                && right.Nick.Trim().Normalize().Equals(prefs.GameNick.Trim().Normalize(), StringComparison.OrdinalIgnoreCase);
            int gear = prefs.Gear != 0 ? prefs.Gear : verifiedLane?.Invoke(n) ?? 0;
            int laneReading = gear == 0 && own?.Breaks == 0 && side != 0
                ? RateLane(bgr, layout, own.Rate, (side == 1 ? right : left).Rate) : 0;
            // A visually prominent lane may belong to the opponent. Use the explicitly
            // configured lane, or two prior RATE matches to the uniquely named side.
            var lane = layout with { Gear = gear };
            bool end = gear > 0 && own?.Breaks == 0 && (RoundEnd.HasFinishMark(bgr,lane,boxes) ||
                WhiteFinish(bgr,lane,boxes));
            var reason = string.Join(" · ", new[]{
                !end?"라운드 종료":null,side==0?"본인 열":null,!end && own?.Breaks is not >0?"MC":null,
                j==null||clearGap?"판정":null,!song.Certain||!buttonOk||!patternOk?"채보":null
            }.Where(t => t != null));
            if (reason.Length == 0) reason = "대전 최종 기록";
            var play = new Play
            {
                Profile = prefs.Profile,
                Name = song.Song?.Name ?? song.Label,
                Title = song.Song?.Title,
                Jacket = song.Jacket,
                Button = button,
                Pattern = pattern,
                Judge = j,
                Round = n,
                Lead = lead, Leader = leader, Player = prefs.GameNick,
                AmbiguousSide = ambiguous, IdentitySeen = side > 0 && !ambiguous && left.Nick.Length > 0 && right.Nick.Length > 0,
                CleanGap = clearGap && left.Rate != null && right.Rate != null && left.Nick.Length > 0 && right.Nick.Length > 0,
                BadgeTextSeen = BadgeText(j1) || BadgeText(j2),
                JudgeClash = j == null && JudgeOf(j1, default) != null && JudgeOf(j2, default) != null,
                ClippedRoundTitle = clipped,
                ChartSeen = (clipped || song.Certain || song.Jacket?.Agrees == true) &&
                    song.Song?.ChartAt(button, pattern) != null && song.Jacket?.Conflict != true,
                Left = left,
                Right = right,
                Side = side,
                Gear = gear != 0 ? gear : layout.Gear, LaneReading = laneReading,
                Rate = own?.Rate,
                Breaks = own?.Breaks,
                Mc = own?.Breaks > 0 ? false : end ? true : null,
                Ended = end,
                Reason = clipped ? "긴 곡명 · 최종 결과표 대조 필요" : song.Issue ?? reason + " 확인 필요"
            };
            return new(layout, play, boxes, $"{round.Text} · {song.Label} {play.ChartLabel} · {j1.Text} / {j2.Text} · {left.Nick} {Format.Rate(left.Rate)} / {right.Nick} {Format.Rate(right.Rate)}");
        }
        else
        {
            using var title = Field("SONG", 1031, 16, 755, 49);
            using var cover = Field("JACKET", 941, 20, 78, 78);
            using var composer = Field("ARTIST", 1030, 63, 725, 34);
            using var keys = Field("KEY", 100, 34, 75, 94, true);
            using var patternBox = Field("PATTERN", 940, 109, 131, 35);
            using var rateBox = Field("RATE", 1176, 806, 207, 47);
            using var rawBox = Field("SCORE", 1032, 945, 498, 124);
            using var breakBox = Field("BREAK", 1438, 229, 119, 46);
            using var badge = Field("MC", 1340, 632, 132, 154);
            var song = ReadChartName(title,composer,catalog.Jackets?.Match(cover),catalog);
            if (!song.Certain && song.Jacket?.Agrees == true && title.Height < 32)
            {
                // A flash crossing small text can merge strokes after fade correction.
                // Keep the same title and require the normal exact OCR votes again.
                using var larger = title.Resize(new Size(),2,2,InterpolationFlags.Cubic);
                var retry = FindSong(larger,composer,catalog);
                if (retry.Certain && retry.Song?.Title == song.Jacket.Title)
                    song = song with { Certain = true };
            }
            var (button, buttonOk) = Button(keys);
            var (pattern, patternOk) = Pattern(patternBox, out bool conflict);
            if (!patternOk && !conflict && buttonOk && song.Song != null)
            {
                using var stars = Field("LEVEL", 1083, 111, 540, 32);
                var candidate = UniquePattern(song.Song, button, CountStars(stars));
                // Stars can corroborate a weak label or suggest a review choice, never decide alone.
                patternOk = pattern != null && pattern == candidate;
                pattern ??= candidate;
            }
            var acc = Rate(rateBox);
            var raw = RawScore(rawBox, acc.Value);
            bool controls = ResultFooter.Match(bgr, layout);
            var breaks = RedNumber(breakBox);
            if (breaks == null)
            {
                // Enter can dim the entire frame before the full-brightness sample arrives.
                // Only recover a faded counter if both separate BREAK fields agree.
                using var details = Field("BREAK DETAILS",468,813,100,39,true);
                if (FadedBreak(breakBox) is int n && FadedBreak(details) == n) breaks = n;
            }
            var (mc, badgeOk) = Badge(badge, breaks, acc.Value);
            // The game already applied the penalty to both displayed values.
            // BREAK 0 by itself is not a rewind indicator.
            var panel = layout.Field(1970,296,302,46);
            panel.X += layout.Edge;
            boxes.Add(new Region("REWIND SUPPORT",panel));
            using var support = new Mat(bgr,panel);
            bool rewind = Catalog.Key(En.Read(support).Text) == "REWINDSUPPORT" ||
                Catalog.Key(Ko.Read(support).Text) == "REWINDSUPPORT";
            if (rewind) (mc, badgeOk) = (false, breaks != null && acc.Value < 10000);
            var reasons = new List<string>();
            if (song.Song == null || !song.Certain) reasons.Add(song.Issue ?? "곡명");
            if (!buttonOk) reasons.Add("버튼");
            if (!patternOk) reasons.Add("난이도");
            if (song.Song?.ChartAt(button, pattern) == null) reasons.Add("채보");
            if (acc.Value == null || !acc.Certain || raw == null || raw.Value / 100 != acc.Value) reasons.Add("정확도·원점수");
            if (mc == null || !badgeOk || breaks == null) reasons.Add(ReviewIssues.Combo(breaks, acc.Value));
            bool verified = reasons.Count == 0 && song.Jacket?.Agrees == true && raw > 0;
            bool revealed = controls || verified;
            var play = new Play
            {
                Profile = prefs.Profile,
                Name = song.Song?.Name ?? song.Label,
                Title = song.Song?.Title,
                Jacket = song.Jacket,
                Button = button,
                Pattern = pattern,
                Judge = "NM",
                Rate = acc.Value,
                Raw = raw,
                Breaks = breaks,
                Mc = mc,
                Rewind = rewind,
                ValuesVerified = verified,
                Ended = revealed,
                Gear = layout.Gear,
                AwaitingReveal = !revealed,
                Trusted = revealed && reasons.Count == 0,
                Reason = ReviewIssues.Fields(revealed, reasons)
            };
            return new(layout, play, boxes, $"{song.Label} · {play.ChartLabel} · {Format.Rate(play.Rate)} · {raw} · {play.Combo}");
        }
    }

    // Incomplete OCR is not enough to name the judgement, but rules out a blank strip.
    static bool BadgeText(Reading read)
    {
        var key = Catalog.Key(read.Text);
        return key.Contains("JUDG") || key.Contains("HARD") || key.Contains("MAX");
    }

    internal static string? JudgeOf(Reading a, Reading b)
    {
        static string? Parse(Reading r) => r.Confidence < .70 ? null : Catalog.Key(r.Text) switch
        {
            "HARDJUDGEMENT" or "HARDJUDGMENT" => "HD",
            "MAXJUDGEMENT" or "MAXJUDGMENT" => "MX",
            "NORMALJUDGEMENT" or "NORMALJUDGMENT" => "NM",
            _ => null
        };
        string? one = Parse(a), two = Parse(b);
        if (one != null && two != null && one != two) return null;
        return one ?? two;
    }
    internal static int SelectSide(Preferences prefs, string l, string r)
    {
        static string N(string value) => value.Trim().Normalize().ToUpperInvariant();
        var key = N(prefs.GameNick);
        bool left = key.Length > 0 && N(l) == key, right = key.Length > 0 && N(r) == key;
        if (left && right) return 0;
        int matched = left ? 1 : right ? 2 : 0;
        if (prefs.Side is 1 or 2) return matched == prefs.Side ? matched : 0;
        return matched;
    }
    string Nickname(Mat name, string expected)
    {
        using var crop = TrimInk(name, 150, 4);
        var a = Ko.Read(crop);
        if (a.Text == expected && a.Confidence >= .8) return a.Text;
        var b = En.Read(crop);
        if (b.Text == expected && b.Confidence >= .8) return b.Text;
        if (Math.Max(a.Confidence, b.Confidence) < .72) return "";
        return a.Confidence >= b.Confidence ? a.Text : b.Text;
    }
    static Mat TrimInk(Mat src, int threshold, int pad, bool binary = false)
    {
        using var mask = new Mat();
        Cv2.InRange(src, Scalar.All(threshold), Scalar.All(255), mask);
        Rect box = Cv2.BoundingRect(mask);
        if (box.Width == 0) return src.Clone();
        int l = Math.Max(0, box.Left - pad), r = Math.Min(src.Width, box.Right + pad);
        return new Mat(binary ? mask : src, new Rect(l, 0, r - l, src.Height));
    }

    internal record Identification(Song? Song, string Label, bool Certain, JacketHit? Jacket, string? Issue);
    internal static Identification Identify((Song? Song, string Label, bool Certain) text, Mat region, Catalog db)
        => Identify(text,db.Jackets?.Match(region),db);

    static Identification Identify((Song? Song, string Label, bool Certain) text, JacketMatch? hit, Catalog db)
    {
        if (hit is not { Strong: true } || db.Get(hit.Title) is not { } cover)
            return new(text.Song, text.Label, text.Certain, null, null);
        bool agree = text.Song?.Title == cover.Title;
        bool conflict = text.Song != null && !agree;
        var jacket = new JacketHit(cover.Title, cover.Name, agree, conflict);
        string? issue = conflict ? $"곡명 {text.Song!.Name} / 재킷 {cover.Name} 불일치" :
            !agree ? "재킷 후보 · 곡명 확인" : null;
        return new(text.Song ?? cover, text.Label, text.Certain && agree, jacket, issue);
    }

    readonly record struct TitleRead(Song? Song, string Label, bool Certain, Song? Printed);

    internal static Song? PrintedVotes(Catalog db, IReadOnlyList<Reading> reads)
    {
        Song? song = null;
        int votes = 0;
        foreach (var read in reads)
        {
            if (read.Confidence < .8 || db.PrintedCandidate(read.Text) is not { } candidate) continue;
            if (song != null && song.Title != candidate.Title) return null;
            song = candidate;
            votes++;
        }
        if (song == null) return null;
        // A clear original and a corrected reading can corroborate each other.
        // Any exact reading of another catalog title blocks this path.
        foreach (var read in reads)
        {
            if (!db.IsKnownTitle(read.Text)) continue;
            var exact = db.Resolve(read.Text);
            if (exact.Song?.Title != song.Title || !exact.Exact) return null;
            if (read.Confidence >= .8) votes++;
        }
        return votes >= 2 ? song : null;
    }

    static Identification IdentifyTitle(TitleRead text, JacketMatch? hit, Catalog db)
    {
        var printed = hit is { Strong:true } ? text.Printed : null;
        return Identify((printed ?? text.Song, text.Label, text.Certain || printed != null),hit,db);
    }

    internal Identification ReadChartName(Mat line, Mat artist, JacketMatch? hit, Catalog db) =>
        IdentifyChart(FindSong(line,artist,db),hit,artist,db);

    Identification IdentifyChart(TitleRead text, JacketMatch? hit, Mat artist, Catalog db, bool online = false)
    {
        var song = IdentifyTitle(text,hit,db);
        // A strong jacket plus a unique composer can recover a title outside the OCR alphabet.
        if (text.Song == null && text.Printed == null &&
            song is { Song: { } candidate, Jacket: { Conflict: false } jacket } &&
            (online || candidate.Name.Any(c => PrintedTitle.IsHan(c) || c is '☆' or 'Ə' or 'ə')))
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

    TitleRead FindSong(Mat line, Mat artist, Catalog db) =>
        FindSong(line,artist,db,out _,roundPanel:false);

    TitleRead FindSong(Mat line, Mat artist, Catalog db,
        out string? prefix, bool roundPanel)
    {
        prefix = null;
        using var mask = TrimInk(line, 180, Math.Max(2, line.Height / 7), true);
        using var crop = TrimInk(line, 165, Math.Max(2, line.Height / 5));
        var initial = ReadPair(mask);
        var reads = new List<Reading> { initial.English, initial.Korean };
        string? composer = null;
        (Song? Song, bool Exact) Match(Reading read)
        {
            var hit = db.Resolve(read.Text);
            if (hit.Song != null || read.Confidence < .44) return hit;
            if (composer == null)
            {
                using var shortArtist = TrimInk(artist, 86, 4);
                var (en,ko) = ReadPair(shortArtist);
                composer = ko.Confidence > en.Confidence ? ko.Text : en.Text;
            }
            return db.Resolve(read.Text, composer);
        }
        var matches = reads.Select(Match).ToList();
        if (!matches[0].Exact || !matches[1].Exact || line.Height < 22 || reads.Any(r => r.Confidence < .75))
        {
            var cropped = ReadPair(crop);
            reads.Add(cropped.Korean);
            reads.Add(cropped.English);
            using var soft = TrimInk(line, 158, Math.Max(2, line.Height / 6), true);
            var softened = ReadPair(soft);
            reads.Add(softened.English);
            reads.Add(softened.Korean);
            // Long titles can cross the selection artwork or be tightly kerned on RESULT.
            // Keep full-title, exact agreement and conflict checks across all variants.
            if (crop.Width >= 9 * crop.Height && reads.Any(r => r.Text.Length >= 18))
            {
                reads.Add(En.Read(crop, invert:true));
                var wide = ReadPair(crop,stretch:1.25);
                reads.Add(wide.English);
                reads.Add(wide.Korean);
            }
            matches.AddRange(reads.Skip(2).Select(Match));
        }
        var candidates = Enumerable.Range(0, reads.Count).Where(i => matches[i].Song != null && reads[i].Confidence > .42)
            .OrderByDescending(i => matches[i].Exact).ThenByDescending(i => reads[i].Confidence).ToList();
        if (roundPanel && crop.Width >= line.Width * .88 && !matches.Any(m => m.Exact))
            prefix = RoundTitlePrefix(reads);
        var printed = matches.All(m => m.Exact) ? null : PrintedVotes(db,reads);
        if (candidates.Count == 0)
        {
            // A single Hangul syllable can be lost to the OCR model's horizontal padding.
            // Only retry a tiny crop, with two matching reads, exact credit and a jacket.
            if (printed == null && crop.Width <= line.Height * 1.6)
            {
                var first = Ko.Read(mask,invert:true,stretch:1.8);
                if (first.Confidence >= .8 && first.Text.Trim() is [>= '가' and <= '힣'] &&
                    db.Resolve(first.Text) is { Exact:true, Song: { } single })
                {
                    var second = Ko.Read(mask,stretch:1.5);
                    using var tight = TrimInk(artist,86,Math.Max(2,artist.Height/6));
                    var credit = Catalog.Key(single.Composer);
                    bool Confirms(Reading r) => r.Confidence >= .85 && Catalog.Key(r.Text) == credit;
                    if (second.Confidence >= .7 && second.Text.Trim() == first.Text.Trim() &&
                        credit.Length >= 3 && Confirms(Ko.Read(tight)) && Confirms(Ko.Read(tight,invert:true)))
                        printed = single;
                }
            }
            return new(null, reads.MaxBy(r => r.Confidence).Text, false, printed);
        }
        int best = candidates[0];
        var song = matches[best].Song!;
        int votes = candidates.Count(i => matches[i].Exact && matches[i].Song!.Title == song.Title && reads[i].Confidence >= .65);
        // A low-confidence fragment of a long line can itself be a short catalog title.
        // Ignore it only when three full reads agree, including two high-confidence reads.
        bool longTitle = votes >= 3 && Catalog.Key(song.Name).Length >= 18 && candidates.Count(i =>
            matches[i].Exact && matches[i].Song!.Title == song.Title && reads[i].Confidence >= .85) >= 2;
        bool unique = !candidates.Any(i => matches[i].Exact && matches[i].Song!.Title != song.Title &&
            !(longTitle && reads[i].Confidence < .55 && Catalog.Key(reads[i].Text).Length <= 4));
        bool certain = unique && matches[best].Exact && reads[best].Confidence >= .80 && votes >= 2;
        // English OCR sometimes reads an entire Korean line as the one-letter song L.
        // Override only that weak fragment, and only with an agreeing jacket.
        if (!unique && printed == null && song.Name.Any(c => c is >= '가' and <= '힣') &&
            candidates.Count(i => matches[i].Exact && matches[i].Song!.Title == song.Title && reads[i].Confidence >= .9) >= 3 &&
            candidates.All(i => !matches[i].Exact || matches[i].Song!.Title == song.Title ||
                reads[i].Confidence < .75 && Catalog.Key(reads[i].Text) is [>= 'A' and <= 'Z']))
            printed = song;
        return new(song, reads[best].Text, certain, printed);
    }

    internal static string? RoundTitlePrefix(IEnumerable<Reading> reads)
    {
        // The English reader may return only the Latin part of a mixed-language title.
        var keys = reads.Where(r => r.Confidence >= .8).Select(r => Catalog.Key(r.Text))
            .Where(key => key.Length >= 8).GroupBy(key => key).Where(g => g.Count() >= 2)
            .Select(g => g.Key).ToArray();
        var longest = keys.MaxBy(key => key.Length);
        return longest != null && keys.All(key => longest.Contains(key,StringComparison.Ordinal)) ? longest : null;
    }

    internal static bool IsClippedTitle(string prefix, string title)
    {
        var full = Catalog.Key(title);
        return full.Length > prefix.Length && full.StartsWith(prefix,StringComparison.Ordinal);
    }

    (int? Value, bool Certain) Button(Mat img)
    {
        static int? Parse(Reading r) => Regex.Match(r.Text.ToUpperInvariant(), @"^\s*([4568])\s*B?\s*$") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;
        var (a,b) = ReadPair(img);
        int? n = Parse(a), k = Parse(b);
        return (n ?? k, n != null && n == k && Math.Max(a.Confidence, b.Confidence) > .85);
    }

    (string? Value, bool Certain) Pattern(Mat img) => Pattern(img, out _);

    (string? Value, bool Certain) Pattern(Mat img, out bool conflict)
    {
        conflict = false;
        static string? Parse(string s) => Catalog.Key(s) switch
        {
            "NORMAL" or "NM" => "NM",
            "HARD" or "HD" => "HD",
            "MAXIMUM" or "MX" => "MX",
            "SC" => "SC",
            _ => null
        };
        using var hsv = new Mat();
        Cv2.CvtColor(img, hsv, ColorConversionCodes.BGR2HSV);
        using var pink = new Mat();
        Cv2.InRange(hsv, new Scalar(149, 105, 106), new Scalar(174, 255, 255), pink);
        bool isPink = Cv2.CountNonZero(pink) > img.Total() * .07;
        int x = Math.Max(1, img.Width / 22), y = Math.Max(1, img.Height / 8);
        using var line = new Mat(img, new Rect(x, y, img.Width - 2 * x, img.Height - 2 * y));
        var (a,b) = ReadPair(line);
        string? p = Parse(a.Text), q = Parse(b.Text);
        if (isPink && (p == null || p == "SC") && (q == null || q == "SC")) return ("SC", p == "SC" || q == "SC");
        if (p != null && p == q) return (p, Math.Max(a.Confidence, b.Confidence) > .76);
        using var orange = new Mat();
        Cv2.InRange(hsv, new Scalar(5, 155, 100), new Scalar(21, 255, 255), orange);
        bool hard = Cv2.CountNonZero(orange) > img.Total() * .12;
        if (hard && (p == null || p == "HD") && (q == null || q == "HD")) return ("HD", p == "HD" || q == "HD");
        using var saturation = hsv.ExtractChannel(1);
        using var text = new Mat(saturation, new Rect(x, y, img.Width - 2 * x, img.Height - 2 * y));
        var c = En.Read(text);
        var third = Parse(c.Text);
        var label = p ?? q ?? third;
        conflict = (q != null && q != label) || (third != null && third != label);
        return (label ?? (isPink ? "SC" : null), !conflict && third != null && (p == third || q == third));
    }

    internal static int? ParseRate(string text)
    {
        var m = Regex.Match(text.Trim().Replace(" ", ""), @"^(100|[0-9]{1,2})[.,]([0-9]{2})%?$");
        if (!m.Success) return null;
        int value = int.Parse(m.Groups[1].Value) * 100 + int.Parse(m.Groups[2].Value);
        return value <= 10000 ? value : null;
    }
    (int? Value, bool Certain) Rate(Mat img)
    {
        var (a,b) = ReadPair(img);
        int? x = ParseRate(a.Text), y = ParseRate(b.Text);
        if (x != null && x == y) return (x, Math.Max(a.Confidence, b.Confidence) > .9);
        using var binary = new Mat();
        Cv2.InRange(img, Scalar.All(170), Scalar.All(255), binary);
        var z = ParseRate(En.Read(binary).Text);
        return (z != null && (z == x || z == y) ? z : x ?? y ?? z, z != null && (z == x || z == y) && (x == null || y == null || x == y));
    }
    int? RawScore(Mat img, int? rate)
    {
        static int? Parse(Reading r) => r.Confidence >= .84 && Regex.IsMatch(r.Text, @"^\d{1,7}$") && int.TryParse(r.Text, out int n) && n <= 1000000 ? n : null;
        var a = Parse(Ko.Read(img));
        if (a != null && a / 100 == rate) return a;
        return Parse(En.Read(img)) ?? a;
    }
    int? Number(Mat img, int digits)
    {
        var (b,a) = ReadPair(img);
        foreach (var r in new[] { a, b }.OrderByDescending(x => x.Confidence))
        {
            if (r.Confidence >= .7 && r.Text.Length <= digits && r.Text.All(char.IsAsciiDigit) && int.TryParse(r.Text, out int n)) return n;
        }
        return null;
    }
    int? RedNumber(Mat img)
    {
        using var mask = new Mat();
        Cv2.InRange(img, new Scalar(0, 15, 197), new Scalar(120, 142, 255), mask);
        return ReadCounter(img,mask);
    }
    int? FadedBreak(Mat img)
    {
        using var hsv = img.CvtColor(ColorConversionCodes.BGR2HSV);
        using var mask = new Mat();
        using var high = new Mat();
        Cv2.InRange(hsv,new Scalar(0,110,82),new Scalar(12,255,255),mask);
        Cv2.InRange(hsv,new Scalar(172,110,82),new Scalar(180,255,255),high);
        Cv2.BitwiseOr(mask,high,mask);
        return ReadCounter(img,mask);
    }
    int? ReadCounter(Mat img, Mat mask)
    {
        Cv2.FindContours(mask, out Point[][] components, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var glyphs = components.Select(c => Cv2.BoundingRect(c)).Where(r => r.Height > img.Height * .41 && r.Width < img.Height * .86 && r.Top > 0 && r.Bottom < img.Height).ToList();
        if (glyphs.Count == 0) return null;
        int extra = Math.Max(2, img.Height / 5);
        int x = Math.Max(0, glyphs.Min(r => r.X) - extra);
        using var crop = new Mat(img, new Rect(x, 0, img.Width - x, img.Height));
        int maxDigits = glyphs.Count;
        var digit = Number(crop, maxDigits);
        if (digit != null) return digit;
        using var binary = new Mat(mask, new Rect(x, 0, img.Width - x, img.Height));
        return Number(binary, maxDigits);
    }
    internal static string? UniquePattern(Song song, int? button, int level)
    {
        if (level <= 0 || song.Patterns.GetValueOrDefault($"{button}B") is not { } charts) return null;
        string? match = null;
        foreach (var (pattern, chart) in charts)
        {
            if (chart.Level != level) continue;
            if (match != null) return null;
            match = pattern;
        }
        return match;
    }

    static int CountStars(Mat line)
    {
        using var hsv = new Mat(); Cv2.CvtColor(line, hsv, ColorConversionCodes.BGR2HSV);
        using var mask = new Mat(); Cv2.InRange(hsv, new Scalar(0, 102, 105), new Scalar(180, 255, 255), mask);
        int n = 0;
        for (int i = 0; i < 15; i++)
        {
            using var star = new Mat(mask, new Rect(i * line.Width / 15, 0, line.Width / 15, line.Height));
            if (Cv2.CountNonZero(star) < .25 * star.Total()) break;
            n++;
        }
        return n;
    }
    static (bool? Value, bool Certain) Badge(Mat img, int? breaks, int? rate)
    {
        using var hsv = new Mat(); Cv2.CvtColor(img, hsv, ColorConversionCodes.BGR2HSV);
        using var blue = new Mat();
        Cv2.InRange(hsv, new Scalar(80, 95, 105), new Scalar(155, 255, 255), blue);
        double color = Cv2.CountNonZero(blue) / (double)blue.Total();
        double white = LayoutFinder.White(img, new Rect(0, 0, img.Width, img.Height));
        bool found = color > .07 && white > .12;
        if (found && (breaks == 0 || rate == 10000)) return (true, breaks is 0 or null);
        if (breaks > 0 && !found && rate != 10000) return (false, true);
        return (null, false);
    }
}
