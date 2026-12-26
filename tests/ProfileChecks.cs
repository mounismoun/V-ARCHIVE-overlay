using OpenCvSharp;
using VTrack.Recognition;
namespace VTrack.Tests;

internal static partial class Program
{
    static void ProfileChecks()
    {
        var reader = new ProfileReader();
        var first = new MenuProfile("ONLINE", "Player1");
        var other = new MenuProfile("FREESTYLE", "Player1");
        var prefs = new Preferences { UserNo = 7, Nick = "Archive" };
        Check(prefs.ReadProfile, "empty name opts into detection");
        var manual = prefs with { GameNick = "Pinned" };
        Check(!manual.ReadProfile && manual.WithProfileName("Other") == manual, "preserve legacy manual entry");
        Check(reader.Observe(first, "", 0) == null && reader.Observe(first, "", 350) == null, "wait for third frame");
        Check(reader.Observe(null, "", 700) == null && reader.Observe(first, "", 1000) == null, "interruption resets votes");
        Check(reader.Observe(other, "", 1300) == null && reader.Observe(other, "", 1700) == null, "menu transition restarts votes");
        var detected = reader.Observe(other, "", 2050);
        Check(detected == first.Name && !reader.Due(2500), "repeated name and cooldown");
        var saved = prefs.WithProfileName(detected!);
        Check(saved is { GameNick: "Player1", Nick: "Archive", Profile: 7, ReadProfile: true }, "separate game and archive");
        Check(Analyzer.SelectSide(saved, "other", "PLAYER1") == 2, "use detected identity in match");
        Check(saved.PinName("lock").ReleaseName() is { GameNick:"", FixedNick:"lock",DetectedNick:"Player1" },"reset pin before new automatic vote");
        Check(saved.WithProfileName("player1") == saved, "unchanged identity");
        var changed = first with { Name = "Player2" };
        for (int i = 0; i < 4; i++) Check(reader.Observe(changed, saved.GameNick, 8000+i*350) == null, "stronger rename check");
        string? renamed = reader.Observe(changed, saved.GameNick, 9500);
        Check(renamed == changed.Name && saved.WithProfileName(renamed) is { GameNick: "Player2", DetectedNick: "Player2" }, "rename after five reads");
    }

    static int Menus(string expected, string freestyle, string online)
    {
        using var engine = new Analyzer();
        int failures = 0;
        foreach (var (file, menu) in new[] { (freestyle, "FREESTYLE"), (online, "ONLINE") })
        {
            using var image = Cv2.ImRead(file);
            foreach (var size in new[] { image.Size(), new Size(1280,720), new Size(1366,768), new Size(1600,900),
                new Size(1920,1080), new Size(1920,1200), new Size(2560,1440), new Size(3440,1440), new Size(3840,2160) })
            {
                using var screen = new Mat(size, image.Type(), Scalar.Black);
                var k = Math.Min((double)size.Width / image.Width, (double)size.Height / image.Height);
                int w = (int)Math.Round(image.Width * k), h = (int)Math.Round(image.Height * k);
                using var box = new Mat(screen, new Rect((size.Width-w)/2, (size.Height-h)/2, w, h));
                Cv2.Resize(image, box, box.Size(), 0, 0, InterpolationFlags.Area);
                var layout = LayoutFinder.Find(screen);
                var actual = engine.ReadMenu(screen);
                bool ok = actual == new MenuProfile(menu, expected) && layout.Kind is Screen.Select or Screen.Other;
                Console.WriteLine($"{menu} {size.Width}x{size.Height} {layout.Kind} ok={ok}");
                if (!ok) failures++;
                Cv2.Rectangle(screen, new Rect(0,0,size.Width/2,size.Height/7), Scalar.Black, -1);
                if (engine.ReadMenu(screen) != null) failures++;
            }
        }
        return failures == 0 ? 0 : 1;
    }
}
