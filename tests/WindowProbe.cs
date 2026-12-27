using VTrack.Capture;
using VTrack.Recognition;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Diagnostics;

namespace VTrack.Tests;

internal static class WindowProbe
{
    internal static int Run(string? path, bool clientMode = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window
        {
            Title = "VTrack · 창 캡처 자체 검사",
            Width = 960,
            Height = 540,
            Left = 50,
            Top = 40,
            ShowActivated = false,
            Topmost = clientMode,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Background = Brushes.MediumSeaGreen
        };
        if (path != null) window.Content = new Image { Source = new BitmapImage(new Uri(Path.GetFullPath(path))), Stretch = Stretch.Uniform };
        else window.Content = new TextBlock { Text = "VTrack    ·    CAPTURE TEST", FontSize = 32, Margin = new Thickness(48) };
        int result = 1;
        var render = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        render.Tick += (_, _) => { if (window.Content is UIElement control) control.Opacity = control.Opacity < 1 ? 1 : 0.998; };
        render.Start();
        window.ContentRendered += async (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            try
            {
                using var engine = new Analyzer();
                var catalog = Catalog.Load();
                bool allowed = !clientMode && await GameCapture.RequestBorderless();
                using IGameCapture cap = clientMode ? new ClientCapture(handle) : await Task.Run(() => new GameCapture(handle,allowed));
                if (cap is GameCapture wgc)
                {
                    Console.WriteLine($"WGC access={allowed}, borderless={wgc.Borderless}");
                    if (allowed && !wgc.Borderless) throw new Exception("Borderless session expected.");
                }
                else
                {
                    var cover = new Window { Owner=window, Width=160, Height=120, Left=110, Top=100,
                        ShowActivated=false, ShowInTaskbar=false, Topmost=true };
                    cover.Show();
                    await Task.Delay(150);
                    using var blocked = cap.Next();
                    cover.Close();
                    if (blocked != null) throw new Exception("Overlapping window included in capture");
                }
                foreach (var width in new[] { 960, 1152 })
                {
                    window.Width = width; window.Height = width * 9 / 16;
                    await Task.Delay(200);
                    await Task.Run(async () =>
                    {
                        for (int i = 0; i < 50; i++)
                        {
                            await Task.Delay(55);
                            using var frame = cap.Next();
                            var client = Desktop.Client(handle);
                            if (frame == null || frame.Width != client.Width || frame.Height != client.Height) continue;
                            var reading = engine.Read(frame, catalog, new());
                            var mean = OpenCvSharp.Cv2.Mean(frame);
                            Console.WriteLine($"{cap.GetType().Name} {frame.Width}x{frame.Height} rev.{cap.Revision} {reading.Detail} ({mean.Val1:F0})");
                            if (path == null && mean.Val1 > 90 || path != null && reading.Result?.Title != null) return;
                        }
                        throw new TimeoutException("No usable frame.");
                    });
                }
                result = 0;
            }
            catch (Exception e) { Console.WriteLine(e); }
            finally { render.Stop(); window.Close(); app.Shutdown(); }
        };
        app.Run(window);
        return result;
    }
}
