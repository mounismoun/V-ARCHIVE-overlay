using System.Threading.Channels;
using VTrack.Recognition;

namespace VTrack.Capture;

// No screenshots, player identifiers, raw OCR text or exception messages.
internal sealed class RecognitionLog : IDisposable
{
    const int MaxBytes = 256 * 1024;
    readonly Channel<string> lines = Channel.CreateBounded<string>(128);
    readonly Task writer;
    (Screen Screen, int? Round, int? Title, bool Waiting, int Rows)? last;

    public RecognitionLog(string root) => writer = Task.Run(() => Write(Path.Combine(root,"recognition.log")));

    public void Observe(Screen screen, Play? current, bool waiting, int rows)
    {
        var state = (screen,current?.Round,current?.Title,waiting,rows);
        if (state == last) return;
        last = state;
        Record($"screen={screen} waitingForTable={waiting} rows={rows}",current);
    }

    public void Record(string action, Play? p = null)
    {
        var mode = p?.MatchMode is "ladder" or "vs" or "team" ? p.MatchMode : "-";
        string flags = p == null ? "" :
            $" mode={mode} song={p.Title} round={p.Round} chart={p.ChartSeen} identity={p.IdentitySeen} jacket={p.Jacket?.Agrees}" +
            $" ready={p.ValuesVerified} stable={p.StableReadings} clipped={p.ClippedRoundTitle}" +
            $" conflict={p.Conflict} judge={p.Judge != null} rate={p.Rate != null} raw={p.Raw != null} combo={p.Mc != null}" +
            $" matched={p.ResultsMatched} ended={p.Ended} provisional={p.Provisional} trusted={p.Trusted}";
        lines.Writer.TryWrite($"{DateTimeOffset.UtcNow:O} {action}{flags}\n");
    }

    async Task Write(string path)
    {
        await foreach (var line in lines.Reader.ReadAllAsync())
        {
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= MaxBytes) File.Move(path,path+".1",true);
                await File.AppendAllTextAsync(path,line).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        lines.Writer.TryComplete();
        writer.Wait(TimeSpan.FromMilliseconds(500));
    }
}
