using VTrack.Recognition;

namespace VTrack.Capture;

// Use capture timestamps, not OCR completion times. No keyboard monitoring.
internal sealed class FreestyleExit
{
    long first = -1, revealed = -1, last = -1;
    int selections;
    public bool ReturnedToMenu { get; private set; }

    public void Reset()
    {
        first = revealed = last = -1;
        selections = 0;
        ReturnedToMenu = false;
    }

    public bool Observe(Layout layout, Play? read, bool settled, long ms, bool waiting = false)
    {
        ReturnedToMenu = false;
        if (settled || read is { Conflict:true } || read is { Battle:true })
        {
            Reset();
            return false;
        }
        if (layout.Kind == Screen.Freestyle)
        {
            selections = 0;
            if (!waiting && read is not ({ HasReading:true } or { Title:not null, Button:not null, Pattern:not null })) return false;
            if (first < 0) first = ms;
            if (!waiting && read is { AwaitingReveal:false } && revealed < 0) revealed = ms;
            last = ms;
            return false;
        }
        if (first < 0) return false;
        // A dark fade or item popup by itself is never proof of leaving the result.
        if (layout.Kind == Screen.Other && layout.ObservedGear == 0 && ms - last <= 2000)
        {
            selections = 0;
            return false;
        }
        if (layout.Kind == Screen.Select && ms - last <= 2000)
        {
            if (++selections < 2) return false;
            bool brief = last - (revealed >= 0 ? revealed : first) < 1200;
            Reset();
            ReturnedToMenu = true;
            return brief;
        }
        Reset();
        return false;
    }
}
