namespace VTrack.Capture;

// All ticks use the same monotonic clock. The start is the first positive
// layout detection, not the beginning of the game's result animation.
internal readonly record struct ResultTiming(long Detected, long Stable, long Frame, long Queued, long Started, long Read)
{
    internal string Report(long saved, long dispatched, long drawn) =>
        $"detectToStableMs={Stable-Detected}\nsubsequentFramesMs={Frame-Stable}\n" +
        $"captureAndChecksMs={Queued-Frame}\nqueueMs={Started-Queued}\nreadMs={Read-Started}\n" +
        $"encodeAndSaveMs={saved-Read}\nuiQueueMs={dispatched-saved}\nuiUpdateMs={drawn-dispatched}\n" +
        $"detectToOverlayCallMs={drawn-Detected}\n";

    // Only durations, no profile, timestamps, screenshots, or recognized values.
    public async Task WriteLatest(string folder, long saved, long dispatched, long drawn)
    {
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder,"last-result-timing.txt"),
                Report(saved,dispatched,drawn)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
