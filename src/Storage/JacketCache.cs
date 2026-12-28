using System.Net;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Recognition;

namespace VTrack.Storage;

internal sealed record JacketProgress(int Ready, int Total, int Fetched, int Failed, bool Stopped = false);

internal sealed class JacketCache(string folder)
{
    internal sealed record Tile(BitmapSource Image, float[] Feature, float[]? Summary);
    // One background writer publishes snapshots for the capture and UI threads.
    volatile Dictionary<int, Tile> tiles = [];
    public int Count => tiles.Count;
    public BitmapSource? Image(int? id) => id.HasValue ? tiles.GetValueOrDefault(id.Value)?.Image : null;
    public JacketMatch? Match(Mat region, bool summary = false) => JacketMatcher.Find(region, tiles,summary);

    static Tile? Decode(byte[] data)
    {
        if (data.Length is < 128 or > 524288 || data[0] != 255 || data[1] != 216 ||
            data[^2] != 255 || data[^1] != 217) return null;
        try
        {
            using var stream = new MemoryStream(data);
            var jpeg = new JpegBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = jpeg.Frames[0];
            if (frame.PixelWidth is < 48 or > 512 || frame.PixelWidth != frame.PixelHeight) return null;
            using var mat = Cv2.ImDecode(data, ImreadModes.Color);
            if (mat.Empty()) return null;
            using var thumb = mat.Resize(new Size(120,120), 0, 0, InterpolationFlags.Area);
            var feature = JacketMatcher.Feature(thumb);
            return feature == null ? null : new Tile(MonitorLoop.Bitmap(thumb), feature, JacketMatcher.Feature(thumb,summary:true));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or FormatException or
            OpenCVException or System.Runtime.InteropServices.COMException) { return null; }
    }

    static Tile? Local(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= 524288 ? Decode(File.ReadAllBytes(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task<JacketProgress> Load(Catalog db, Api? download, IProgress<JacketProgress>? progress, CancellationToken ct, Func<bool>? pause = null)
    {
        var next = new Dictionary<int, Tile>();
        int total = db.Songs.Length, fetched = 0, failed = 0, consecutive = 0;
        bool stopped = false;
        JacketProgress Status() => new(next.Count, total, fetched, failed, stopped);
        string PathFor(int id) => Path.Combine(folder, $"{id}.jpg");
        foreach (var song in db.Songs)
        {
            ct.ThrowIfCancellationRequested();
            if (Local(PathFor(song.Title)) is { } tile) next[song.Title] = tile;
        }
        tiles = new(next);
        progress?.Report(Status());
        if (download == null || next.Count == total) return Status();
        Directory.CreateDirectory(folder);
        foreach (var song in db.Songs.OrderBy(s => s.Title))
        {
            if (next.ContainsKey(song.Title)) continue;
            if (pause?.Invoke() == true) { stopped = true; break; }
            ct.ThrowIfCancellationRequested();
            try
            {
                var bytes = await download.Jacket(song.Title, ct).ConfigureAwait(false);
                var tile = Decode(bytes) ?? throw new InvalidDataException("재킷 파일 오류");
                string path = PathFor(song.Title), tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
                    File.Move(tmp, path, true);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
                next[song.Title] = tile;
                fetched++; consecutive = 0;
                tiles = new(next);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidDataException or TaskCanceledException)
            {
                failed++;
                stopped = ++consecutive >= 4 || ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden };
            }
            progress?.Report(Status());
            if (stopped) break;
            await Task.Delay(125, ct).ConfigureAwait(false);
        }
        return Status();
    }
}
