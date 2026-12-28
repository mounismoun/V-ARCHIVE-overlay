using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
namespace VTrack.Recognition;

internal readonly record struct Reading(string Text, double Confidence)
{
    public override string ToString() => $"{Text} ({Confidence:F2})";
}

internal sealed class LineReader : IDisposable
{
    private readonly string[] alphabet;
    private readonly InferenceSession net;
    private readonly string input;
    private TextCache? cache;
    internal bool ReuseText
    {
        set
        {
            if (value) cache ??= new TextCache();
            else cache = null;
        }
    }
    public LineReader(string language)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", language);
        alphabet = ["", .. File.ReadAllLines(path + ".txt"), " "];
        using var opts = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1, EnableMemoryPattern = false, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        opts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        net = new InferenceSession(path + ".onnx", opts);
        input = net.InputMetadata.Keys.Single();
    }

    // PP-OCRv5 CTC, BGR order, height 48. Never send screenshots to an external OCR service.
    public unsafe Reading Read(Mat line, bool invert = false, double stretch = 1)
    {
        if (line.Empty() || line.Height < 3 || line.Width < 2) return new("", 0);
        using var color = new Mat();
        if (line.Channels() == 4) Cv2.CvtColor(line, color, ColorConversionCodes.BGRA2BGR);
        else if (line.Channels() == 1) Cv2.CvtColor(line, color, ColorConversionCodes.GRAY2BGR);
        var width = Math.Clamp((int)Math.Round(line.Width * 48d / line.Height * stretch), 12, 1024);
        using var scaled = new Mat();
        Cv2.Resize(line.Channels() == 3 ? line : color, scaled, new Size(width, 48), 0, 0, InterpolationFlags.Linear);
        int stride = Math.Max(160, ((width + 7) / 8) * 8), plane = stride * 48;
        // Resize creates a contiguous 48-row BGR image. Its length determines
        // width and padded stride. Compare the full input, including faint strokes.
        var p = (byte*)scaled.Data;
        var pixels = new ReadOnlySpan<byte>(p,width*48*3);
        if (cache != null && cache.TryRead(pixels,invert,out var previous)) return previous;
        var buffer = cache?.Tensor.AsMemory(0,plane*3) ?? new float[plane*3].AsMemory();
        var values = buffer.Span;
        if (cache != null && width != stride) values.Clear(); // padding must always be zero
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < width; x++)
                for (int c = 0; c < 3; c++)
                {
                    float v = *p++ / 127.5f - 1f;
                    values[c * plane + y * stride + x] = invert ? -v : v;
                }
        var tensor = new DenseTensor<float>(buffer, new[] { 1, 3, 48, stride });
        using var output = net.Run([NamedOnnxValue.CreateFromTensor(input, tensor)]);
        var logits = output.First().AsTensor<float>();
        var classes = logits.Dimensions[2];
        if (classes != alphabet.Length) throw new InvalidDataException($"OCR 문자 사전 불일치 {classes}/{alphabet.Length}");
        var spans = ((DenseTensor<float>)logits).Buffer.Span;
        int last = -1, n = 0;
        double total = 0;
        var s = new StringBuilder();
        for (int t = 0; t < logits.Dimensions[1]; t++)
        {
            var row = spans.Slice(t * classes, classes);
            int k = 0;
            for (int i = 1; i < row.Length; i++) if (row[i] > row[k]) k = i;
            if (k > 0 && k != last)
            {
                s.Append(alphabet[k]); n++; total += row[k];
            }
            last = k;
        }
        var reading = new Reading(s.ToString().Normalize().Trim(), n == 0 ? 0 : total / n);
        cache?.Remember(pixels,invert,reading);
        return reading;
    }

    public void Dispose() => net.Dispose();

    // Private to one language model. Only one read per model may run at a time. Cache only
    // text and confidence, never player identity, round state or finish evidence.
    sealed class TextCache
    {
        const int Limit = 24;
        readonly record struct Entry(byte[] Pixels,bool Inverted,Reading Value);
        readonly List<Entry> recent = new(Limit);
        public readonly float[] Tensor = new float[1024*48*3];

        public bool TryRead(ReadOnlySpan<byte> pixels,bool inverted,out Reading value)
        {
            for (int i=recent.Count-1;i>=0;i--)
            {
                var entry = recent[i];
                if (entry.Inverted != inverted || !pixels.SequenceEqual(entry.Pixels)) continue;
                recent.RemoveAt(i);
                recent.Add(entry);
                value = entry.Value;
                return true;
            }
            value = default;
            return false;
        }

        public void Remember(ReadOnlySpan<byte> pixels,bool inverted,Reading value)
        {
            if (recent.Count == Limit) recent.RemoveAt(0);
            recent.Add(new Entry(pixels.ToArray(),inverted,value));
        }
    }
}
