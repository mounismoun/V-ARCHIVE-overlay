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

    Analysis ReadSummary(Mat img, Layout layout, Catalog catalog, Preferences prefs)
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
            if (n == null || rows.Any(r => r.Round == n)) continue;
            using var songBox = Crop("SONG", 0, 29, 320, 26);
            using var key = Crop("KEY", 100, 172, 32, 22);
            using var diff = Crop("PATTERN", 140, 172, 78, 22);
            using var first = Crop("SCORE 1", -160, 112, 225, 50);
            using var second = Crop("SCORE 2", 256, 112, 225, 50);
            using var white = new Mat();
            Cv2.BitwiseNot(songBox, white);
            using var title = TrimInk(white, 134, 4);
            var names = new[] { Ko.Read(title), En.Read(title), En.Read(songBox) };
            var text = names.Select(read => catalog.Resolve(read.Text)).Where(m => m.Song != null).OrderByDescending(m => m.Exact).FirstOrDefault();
            using var cover = Crop("JACKET", 100, 74, 120, 120);
            var identified = Identify((text.Song, names[0].Text, text.Exact), cover, catalog);
            if (identified.Jacket == null && catalog.Jackets?.Count > 0)
            {
                boxes.RemoveAt(boxes.Count - 1);
                using var inset = Crop("JACKET", 101, 78, 117, 117);
                identified = Identify((text.Song, names[0].Text, text.Exact), inset, catalog);
            }
            var song = identified.Song;
            var button = Button(key).Value;
            var pattern = Pattern(diff).Value;
            var leftRaw = Number(first, 7);
            var rightRaw = Number(second, 7);
            if (song == null || leftRaw is not (>= 0 and <= 1000000) || rightRaw is not (>= 0 and <= 1000000)) continue;
            // A RESULT row proves the round completed. Only the in-game panel supplies RATE and BREAK.
            var left = new SideResult("", null, null, Raw: leftRaw);
            var right = new SideResult("", null, null, Raw: rightRaw);
            int side = prefs.Side;
            var own = side == 1 ? left : side == 2 ? right : null;
            rows.Add(new Play
            {
                Profile = prefs.Profile, Round = n, Side = side, Title = song.Title, Name = song.Name,
                Button = button, Pattern = pattern, Left = left, Right = right, Rate = own?.Rate,
                Jacket = identified.Jacket,
                Raw = own?.Raw, Ended = true, Reason = identified.Issue ?? "대전 결과 · 본인 열, 정확도, 판정, MC 확인"
            });
        }
        return new(layout, rows.LastOrDefault(), boxes, string.Join(" / ", rows.Select(r => $"R{r.Round} {r.Name} {r.Left?.Raw} · {r.Right?.Raw}")), rows);
    }
}
