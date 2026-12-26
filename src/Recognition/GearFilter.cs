namespace VTrack.Recognition;

// Require a persistent lane change. A brief loss of the lane must not move the HUD.
internal sealed class GearFilter
{
    int stable, candidate, votes;
    public int Read(int observed)
    {
        if (observed != candidate) { candidate = observed; votes = 0; }
        if (++votes >= (candidate == 0 ? 7 : 3)) stable = candidate;
        return stable;
    }
}
