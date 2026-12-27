using OpenCvSharp;
namespace VTrack.Recognition;

internal sealed partial class Analyzer
{
    // Only a selection hint. Never feed these values into score recognition.
    internal Song? ReadLoading(Mat image, Catalog catalog)
    {
        if (image.Height < 400 || image.Width < image.Height) return null;
        foreach (var frame in LayoutFinder.Frames(image, borders: false))
        {
            // The thin progress line can disappear when scaled. Check the dark
            // bands on both sides of it before running OCR during gameplay.
            var band = frame.Field(0, 612, 2560, 228);
            int dark = 0;
            for (int i = 1; i <= 20; i++)
            {
                int x = band.Left + band.Width*i/21;
                if (image.At<Vec3b>(band.Top, x).Item1 < 92 && image.At<Vec3b>(band.Bottom, x).Item1 < 92) dark++;
            }
            if (dark < 17) continue;
            var credits = frame.Field(45, 785, 195, 44);
            var percent = frame.Field(2440, 725, 112, 36);
            if (!LayoutFinder.HasEdges(image, credits) || !LayoutFinder.HasEdges(image, percent) ||
                LayoutFinder.White(image, frame.Field(38, 634, 390, 92)) < .008) continue;
            using var label = new Mat(image, credits);
            var composed = En.Read(label);
            if (composed.Confidence < .78 || Catalog.Key(composed.Text) != "COMPOSEDBY") continue;
            using var title = new Mat(image, frame.Field(24, 620, 2500, 110));
            using var artist = new Mat(image, frame.Field(244, 786, 260, 41));
            var match = FindSong(title, artist, catalog);
            if (match.Certain) return match.Song;
        }
        return null;
    }
}
