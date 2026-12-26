using OpenCvSharp;
using VTrack.Storage;
using System.Numerics;

namespace VTrack.Recognition;

internal record JacketMatch(int Title, float Score, float Margin)
{
    public bool Strong => Score >= .80f && Margin >= .085f;
}

internal static class JacketMatcher
{
    // Zero-mean normalized BGR samples preserve layout and hue despite brightness changes.
    internal static unsafe float[]? Feature(Mat image)
    {
        if (image.Width < 12 || image.Height < 12 || image.Type() != MatType.CV_8UC3) return null;
        using var small = image.Resize(new Size(12, 12), 0, 0, InterpolationFlags.Area);
        var pixels = new ReadOnlySpan<byte>((void*)small.Data, 432);
        float sum = 0, norm = 0;
        foreach (byte p in pixels) sum += p;
        float mean = sum / pixels.Length;
        var data = new float[448];
        for (int i = 0; i < pixels.Length; i++)
        {
            float value = pixels[i] - mean;
            data[i] = value;
            norm += value * value;
        }
        if (norm < pixels.Length * 36) return null;
        float factor = 1f / MathF.Sqrt(norm);
        for (int i = 0; i < data.Length; i++) data[i] *= factor;
        return data;
    }

    internal static JacketMatch? Find(Mat region, Dictionary<int, JacketCache.Tile> tiles)
    {
        if (tiles.Count == 0 || Feature(region) is not { } query) return null;
        int id = -1;
        float best = 0, second = 0;
        foreach (var (key, tile) in tiles)
        {
            float score = 0;
            for (int i = 0; i < query.Length; i += Vector<float>.Count)
                score += Vector.Dot(new Vector<float>(query, i), new Vector<float>(tile.Feature, i));
            if (score > best) { second = best; best = score; id = key; }
            else if (score > second) second = score;
        }
        return id < 0 ? null : new(id, best, best - second);
    }
}
