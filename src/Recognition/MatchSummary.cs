using OpenCvSharp;
using System.Text.RegularExpressions;
namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
    private static int? RoundNumber(string text)
    {
        string key = Catalog.Key(text);
        if (key is "FINALROUND" or "ROUNDFINAL") return 3;
        var m = Regex.Match(key, @"^R?OUND([1-9])$");
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    string? SummaryPattern(Mat field)
    {
        var first = Pattern(field).Value;
        if (first != null) return first;
        // On a small jacket the pattern can occupy less than half of the strip.
        using var trimmed = TrimInk(field,122,Math.Max(2,field.Height/6));
        if (trimmed.Width < field.Width) return Pattern(trimmed).Value;
        return null;
    }

    Analysis ReadSummary(Mat img, Layout layout, Catalog catalog, Preferences prefs, Predicate<int>? wanted)
    {
        var boxes = new List<Region>();
        var rows = new List<Play>();
        foreach (var bar in LayoutFinder.SummaryBars(img))
        {
            double scale = bar.Width / 320d;
            int Px(int v) => (int)Math.Round(v * scale);
            Mat Crop(string label, int x, int y, int w, int h)
            {
                var rect = new Rect(bar.X + Px(x), bar.Y + Px(y), Px(w), Px(h));
                if (!LayoutFinder.Inside(img, rect)) throw new InvalidDataException("결과 행이 잘렸습니다.");
                boxes.Add(new(label, rect));
                return new Mat(img, rect);
            }
            if (bar.X < Px(170) || bar.X + Px(490) > img.Width) continue;
            using var header = Crop("ROUND", 27, 0, 266, 28);
            int? n = RoundNumber(Ko.Read(header).Text) ?? RoundNumber(En.Read(header).Text);
            if (n == null || wanted?.Invoke(n.Value) == false || rows.Any(r => r.Round == n)) continue;
            using var songBox = Crop("SONG", 0, 29, 320, 26);
            using var key = Crop("KEY", 100, 172, 32, 22);
            using var diff = Crop("PATTERN", 140, 172, 78, 22);
            using var first = Crop("SCORE 1", -160, 112, 225, 50);
            using var second = Crop("SCORE 2", 256, 112, 225, 50);
            using var white = new Mat();
            Cv2.BitwiseNot(songBox, white);
            using var title = TrimInk(white, 134, 4);
            var names = new List<Reading> { Ko.Read(title), En.Read(title), En.Read(songBox) };
            var text = names.Select(read => catalog.Resolve(read.Text)).Where(m => m.Song != null).OrderByDescending(m => m.Exact).FirstOrDefault();
            bool anyExact = text.Exact;
            // A one-pixel border at the edge of the white strip can be mistaken for
            // part of the title. Retry inside the border without truncating long titles.
            if (!text.Exact)
            {
                int pad = Math.Max(1,Px(2));
                using var inner = new Mat(white,new Rect(pad,0,white.Width-2*pad,white.Height));
                using var clean = TrimInk(inner,134,4);
                var english = En.Read(clean);
                var korean = Ko.Read(clean);
                names.Add(english);
                names.Add(korean);
                var a = catalog.Resolve(english.Text);
                var b = catalog.Resolve(korean.Text);
                anyExact |= a.Exact || b.Exact;
                if (text.Song == null && (a.Exact || b.Exact))
                    text = (a.Exact ? a.Song : b.Song,false);
                if (a.Exact && b.Exact && a.Song?.Title == b.Song?.Title &&
                    Math.Max(english.Confidence,korean.Confidence) >= .8) text = a;
            }
            using var cover = Crop("JACKET", 100, 74, 120, 120);
            var printed = anyExact ? null : PrintedVotes(catalog,names);
            var hit = catalog.Jackets?.Match(cover);
            if (hit is not { Strong:true } && catalog.Jackets?.Count > 0)
            {
                boxes.RemoveAt(boxes.Count - 1);
                using var inset = Crop("JACKET", 101, 78, 117, 117);
                hit = catalog.Jackets.Match(inset);
                if (hit is not { Strong:true } && (text.Song == null || printed != null))
                    hit = catalog.Jackets.Match(cover,summary:true);
            }
            var identified = IdentifyTitle(new(text.Song,names[0].Text,text.Exact,printed),hit,catalog);
            // A result row has no composer. For duplicate titles require both
            // the exact name and a strong jacket match. Pair still checks the
            // specific song ID against the in-game panel.
            if (text.Song == null && printed == null)
            {
                var candidate = identified.Song;
                if (candidate != null && names.Any(r => r.Confidence >= .8 &&
                    Catalog.Key(r.Text) == Catalog.Key(candidate.Name)))
                    identified = new(candidate,candidate.Name,true,new(candidate.Title,candidate.Name,true,false),null);
            }
            var song = identified.Song;
            var button = Button(key).Value;
            var pattern = SummaryPattern(diff);
            var leftRaw = Number(first, 7);
            var rightRaw = Number(second, 7);
            if (song == null || leftRaw is not (>= 0 and <= 1000000) || rightRaw is not (>= 0 and <= 1000000)) continue;
            // A RESULT row proves the round completed. Only the in-game panel supplies RATE and BREAK.
            var left = new SideResult("", null, null, Raw: leftRaw);
            var right = new SideResult("", null, null, Raw: rightRaw);

            rows.Add(new Play
            {
                Profile = prefs.Profile, Round = n, Title = song.Title, Name = song.Name,
                Button = button, Pattern = pattern, Left = left, Right = right,
                Jacket = identified.Jacket,
                ExactResultTitle = identified.Certain,
                ChartSeen = identified.Certain || identified.Jacket?.Agrees == true, Ended = true, Reason = identified.Issue ?? "대전 결과 · 본인 열, 정확도, 판정, MC 확인"
            });
        }
        return new(layout, rows.LastOrDefault(), boxes, string.Join(" / ", rows.Select(r => $"R{r.Round} {r.Name} {r.Left?.Raw} · {r.Right?.Raw}")), rows);
    }
}
