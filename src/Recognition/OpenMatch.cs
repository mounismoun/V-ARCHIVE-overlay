using OpenCvSharp;
namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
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
        var song = Identify(text, cover, catalog);
        if (song.Jacket == null && catalog.Jackets?.Count > 0)
        {
            // Older result screens placed the same jacket higher in the header.
            boxes.RemoveAt(boxes.Count - 1);
            using var alternate = Field("JACKET", 940, 5, 80, 80);
            song = Identify(text, alternate, catalog);
        }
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
            string name = Nickname(nick, prefs.GameNick);
            bool certain = keyOk && patternOk && badgeOk && raw != null && raw / 100 == pct && count != null;
            return (new(name, rate, count, keys, chart, raw, mc), local, certain);
        }
        var l = Panel(group ? 490 : 626, 107);
        var r = group ? default : Panel(1933, 2323);
        int marked = group ? 1 : l.Local == r.Local ? 0 : l.Local ? 1 : 2;
        int named = SelectSide(prefs with { Side = 0 }, l.Data.Nick, r.Data?.Nick ?? "");
        int side = group ? 1 : SelectSide(prefs, l.Data.Nick, r.Data!.Nick);
        if (!group && prefs.Side == 0 && named == 0) side = marked;
        if (marked != 0 && side != marked) side = 0;
        var own = side == 1 ? l.Data : side == 2 ? r.Data : null;
        bool trusted = own != null && side == named && named == marked && song.Certain &&
            (side == 1 ? l.Certain : r.Certain) && song.Song?.ChartAt(own.Button, own.Pattern) != null;
        // In Open Match the final navigation bar has Space, F9 and Enter.
        // Do not accept an early animation as a single verified frame.
        bool Keycap(int x, int w)
        {
            var box = layout.Field(x,1376,w,33);
            return LayoutFinder.HasEdges(img,box) && LayoutFinder.White(img,box) > .25;
        }
        var play = new Play
        {
            Profile = prefs.Profile, OpenMatch = true, MainPanel = group, Ended = true,
            Jacket = song.Jacket,
            Title = song.Song?.Title, Name = song.Song?.Name ?? song.Label, Judge = "NM",
            Button = own?.Button, Pattern = own?.Pattern, Rate = own?.Rate, Breaks = own?.Breaks,
            Mc = own?.Mc, Raw = own?.Raw, Left = l.Data, Right = r.Data, Side = side,
            IdentitySeen = side > 0 && named == side && marked == side, Player = prefs.GameNick,
            Trusted = trusted,
            OpenControls = trusted && (side == 1 ? l.Local : r.Local) &&
                Keycap(2088,32) && Keycap(2347,53) && Keycap(1859,53),
            Reason = song.Issue ?? (trusted ? "" : side == 0 ? "본인 기록 선택 필요" : named == 0 ? "게임 닉네임과 본인 기록 확인" : "오픈 매치 기록 확인")
        };
        return new(layout, play, boxes, $"{play.Name} · {play.ChartLabel} · {Format.Rate(play.Rate)}");
    }
}
