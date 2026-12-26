using OpenCvSharp;

namespace VTrack.Recognition;

internal readonly record struct MenuProfile(string Menu, string Name);

internal sealed partial class Analyzer
{
    // Only the local card on the two mode menus is a source of identity.
    internal MenuProfile? ReadMenu(Mat image)
    {
        if (image.Height < 500 || image.Width < image.Height) return null;
        foreach (var frame in LayoutFinder.Frames(image, borders: false))
        {
            if (frame.Frame.Height < 500) continue;
            foreach (var (menu, offset, width) in new[] { ("FREESTYLE", 0, 180), ("ONLINE", 14, 130) })
            {
                // On wider displays the header and profile may anchor to opposite screen edges.
                Rect Card(int x, int y, int w, int h)
                {
                    var r = frame.Field(x - offset, y, w, h);
                    return r with { X = r.X + frame.Edge };
                }
                var level = Card(2119, 61, 28, 17);
                var heading = frame.Field(220 - offset, 25, width, 43, true);
                var line = Card(2120, 36, 330, 27);
                if (!LayoutFinder.Inside(image, line) || !LayoutFinder.Inside(image, heading) ||
                    LayoutFinder.White(image, level) is < .04 or > .64 ||
                    !LayoutFinder.HasEdges(image, heading) ||
                    LayoutFinder.White(image, Card(2123, 40, 26, 21)) < .026) continue;
                using var title = new Mat(image, heading);
                var label = En.Read(title);
                if (label.Confidence < .88 || label.Text != menu) continue;
                using var lv = new Mat(image, level);
                var anchor = En.Read(lv);
                if (anchor.Confidence < .65 || Catalog.Key(anchor.Text) != "LV") continue;
                using var strip = new Mat(image, line);
                string? name = ReadCardName(strip);
                if (name != null) return new(menu, name);
            }
        }
        return null;
    }

    string? ReadCardName(Mat strip)
    {
        using var normalized = strip.Resize(new Size(330, 27));
        using var pink = new Mat();
        Cv2.InRange(normalized, new Scalar(105, 0, 150), new Scalar(255, 105, 255), pink);
        // The gold plus splits the magenta badge into several components.
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(6, 6));
        Cv2.MorphologyEx(pink, pink, MorphTypes.Close, kernel);
        Cv2.FindContours(pink, out Point[][] parts, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var badge = parts.Select(c => Cv2.BoundingRect(c))
            .Where(r => r.Width is >= 10 and <= 26 && r.Height >= 13 && r.X >= 12)
            .OrderBy(r => r.Left).FirstOrDefault();
        int end = badge.Width > 0 ? badge.Left : normalized.Width;
        if (badge.Width == 0)
        {
            // Without the badge, require an unambiguous end to the white text.
            using var ink = new Mat();
            Cv2.InRange(normalized, Scalar.All(185), Scalar.All(255), ink);
            var bounds = Cv2.BoundingRect(ink);
            if (bounds.Width < 6 || bounds.X > 12 || bounds.Right >= normalized.Width - 3) return null;
            end = bounds.Right + 3;
        }
        using var name = new Mat(strip, new Rect(0, 0, (int)Math.Round(end * strip.Width / 330d), strip.Height));
        var ko = Ko.Read(name);
        var en = En.Read(name);
        var best = ko.Confidence >= en.Confidence ? ko : en;
        if (best.Confidence < .92 || best.Text.Length is < 1 or > 48 ||
            !best.Text.Any(char.IsLetterOrDigit) || best.Text.Any(char.IsControl) ||
            best.Text.EndsWith("...") || best.Text.EndsWith('…')) return null;
        if (!ko.Text.Equals(en.Text, StringComparison.OrdinalIgnoreCase))
        {
            if (ko.Confidence < .96 || !ko.Text.Any(c => c is >= '가' and <= '힣')) return null;
            best = ko;
        }
        return best.Text;
    }
}

// Count independent live frames only. Changing menus, losing focus or resizing restarts the vote.
internal sealed class ProfileReader
{
    MenuProfile? prior;
    int count;
    long next;
    public void Reset() { count = 0; prior = null; next = 0; }
    public bool Due(long now) => now >= next;
    public string? Observe(MenuProfile? card, string saved, long now)
    {
        if (card == null) { Reset(); return null; }
        if (prior != card) count = 0;
        prior = card;
        if (++count < (saved.Length == 0 ? 3 : 5)) return null;
        Reset();
        next = now + 5000;
        return saved.Equals(card.Value.Name, StringComparison.OrdinalIgnoreCase) ? null : card.Value.Name;
    }
}
