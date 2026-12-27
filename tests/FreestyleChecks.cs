using VTrack.Recognition;
using Tracker = VTrack.Recognition.Tracker;
namespace VTrack.Tests;

internal static partial class Program
{
    static void FreestyleChecks(Play play)
    {
        var layout = new Layout(Screen.Freestyle, new(0,0,2560,1440), 0);
        var select = new Layout(Screen.Select, default, 0);
        var ready = play with { Rate = 9998, Raw = 999894, Breaks = 0, Mc = true, Picture = new([2], 2, "result") };
        var waiting = ready with { Mc = null, Trusted = false, Reason = "MAX COMBO 배지 확인 필요", Picture = new([1], 1, "result") };
        var early = waiting with { AwaitingReveal = true, Ended = false };
        var t = new Tracker();
        for (int i = 0; i < 12; i++)
            Check(t.Observe(layout, i < 5 ? early : waiting, i * 300).Count == 0 && !t.Settled,
                "animation and delayed MC cannot close a result");
        t.Observe(layout, ready, 3600);
        t.Observe(layout, ready, 3800);
        Check(t.Observe(layout, ready, 4000).Single() is { Trusted:true, StableReadings:3, Picture.At:2, Mc:true }
            && t.Flush() == null, "late MC keeps final JPEG exactly once");

        var skip = new Tracker();
        skip.Observe(layout, early, 0);
        skip.Observe(select, null, 180);
        var partial = skip.Observe(select, null, 500).Single();
        Check(!partial.Trusted && partial.Reason.Contains("연출 완료") && partial.Reason.Contains("MAX COMBO"),
            "early exit explains incomplete result and missing badge");
        var old = ReviewIssues.Describe(waiting with { StableReadings = 1 }, "원본 재판독 · 곡과 채보를 확인해 주세요.");
        Check(old.Contains("MAX COMBO") && old.Contains("1/3") && !old.Contains("채보"), "legacy review shows actual blockers");

        var fade = new Tracker();
        fade.Observe(layout, early, 0);
        fade.Observe(default, null, 200);
        Check(fade.Observe(default, null, 1650).Count == 0, "short transition preserves draft");
        fade.Observe(layout, ready, 1800);
        fade.Observe(layout, ready, 2000);
        fade.Observe(layout, waiting, 2200);
        fade.Observe(layout, early, 2400);
        var best = fade.Flush()!;
        Check(!best.Trusted && best.Mc == true && best.Picture?.At == 2 && best.Reason.Contains("2/3"),
            "fading frame does not replace the better review capture");

        var clear = new Tracker();
        var broken = ready with { Breaks = 1, Mc = false };
        for (int i = 0; i < 6; i++)
            Check(clear.Observe(layout, broken with { AwaitingReveal = true }, i * 300).Count == 0, "non-MC still waits for UI");
        clear.Observe(layout, broken, 1800);
        clear.Observe(layout, broken, 2000);
        Check(clear.Observe(layout, broken, 2200).Single() is { Trusted:true, Mc:false }, "non-MC needs no badge");

        var reward = new Tracker();
        reward.Observe(layout, early, 0);
        reward.Observe(layout, ready, 200);
        reward.Observe(layout, ready, 400);
        for (int i = 1; i <= 10; i++)
            Check(reward.Observe(new Layout(Screen.Other, default, 2), null, 400 + i * 3000).Count == 0,
                "long reward screen with pinned gear is not an exit");
        Check(reward.Observe(layout, ready, 31000).Count == 0 && reward.Samples == 1, "restart votes after reward");
        reward.Observe(layout, ready, 31200);
        Check(reward.Observe(layout, ready, 31400).Single().Trusted, "recover after reward");
        reward.Observe(default, null, 32000);
        reward.Observe(default, null, 56000);
        Check(reward.Settled && reward.Observe(layout, ready, 57000).Count == 0, "reward after save keeps duplicate guard");
        var gameplay = new Layout(Screen.Other, default, 2) { ObservedGear = 2 };
        for (int i = 0; i < 8; i++) reward.Observe(gameplay, null, 58000 + i * 1000);
        Check(!reward.Settled && reward.LastScreen == Screen.Other, "direct retry releases previous play");
    }
}
