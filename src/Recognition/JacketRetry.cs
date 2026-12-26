namespace VTrack.Recognition;

// A retry is a new live analysis, never another pass over the same bitmap.
// Missing evidence after a conflict is not a successful recheck.
internal sealed class JacketRetry
{
    public const int Limit = 5;
    Play? disputed;
    int attempts;
    public int Pending => attempts is > 0 and <= Limit ? attempts : 0;
    public bool Exhausted => attempts > Limit;
    public void Reset() { disputed = null; attempts = 0; }
    public Play Observe(Play current)
    {
        if (disputed == null && !current.Conflict) return current;
        if (!Exhausted && current.Jacket?.Agrees == true)
        {
            Reset();
            return current;
        }
        disputed ??= current with { Preview = null };
        if (!Exhausted) attempts++;
        return current with
        {
            Title = disputed.Title, Name = disputed.Name, Jacket = disputed.Jacket,
            Trusted = false, Reason = disputed.SongCheck
        };
    }
}
