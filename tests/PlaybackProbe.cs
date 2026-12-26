using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using VTrack.Storage;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Ui;

namespace VTrack.Tests;

// Window -> D3D11 -> OCR -> stability gate -> SQLite -> HUD. Entirely local, no game process or credentials.
internal static class PlaybackProbe
{
    public static int Run(string result, string select, bool open = false, string? expectedNick = null, string? conflictingImage = null)
    {
        var app = new App { TestHost = true }; app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var source = new Image { Source = new BitmapImage(new Uri(Path.GetFullPath(result))) };
        var field = new Window
        {
            Title = "VTrack  ·  자체 캡처 검사",
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            Left = SystemParameters.WorkArea.Left + 20,
            Top = SystemParameters.WorkArea.Top + 25,
            Width = expectedNick == null ? 960 : 1280,
            Height = expectedNick == null ? 540 : 720,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Content = source
        };
        var animator = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        animator.Tick += (_, _) => source.Opacity = source.Opacity < 1 ? 1 : .998;
        var hud = new Overlay();
        var pref = new Preferences();
        var folder = Path.Combine(".test", "playback-" + Guid.NewGuid().ToString("N"));
        using var store = new Store(folder);
        var db = store.Songs();
        if (conflictingImage != null)
        {
            var root = Directory.CreateDirectory(Path.Combine(folder, "Jackets"));
            File.Copy(conflictingImage, Path.Combine(root.FullName, "0.jpg"));
            store.Jackets.Load(db, null, null, default).GetAwaiter().GetResult();
        }
        using var cts = new CancellationTokenSource();
        var time = Stopwatch.StartNew();
        int exit = 1;
        field.ContentRendered += async (_, _) =>
        {
            void SaveCapture(Play play, bool review)
            {
                if (store.Save(play,db,review,false,visibleResult:true) == null || store.Attach(play) != null)
                    throw new Exception("could not save capture and play");
                var shot = store.Captures(play.Profile,play.Id).Single();
                var bytes = store.Original(shot) ?? throw new Exception("no stored JPEG");
                using var frame = OpenCvSharp.Cv2.ImDecode(bytes,OpenCvSharp.ImreadModes.Color);
                if (frame.Width < 900 || frame.Height < 500 || shot.Kind != "result" || review && !shot.Protected)
                    throw new Exception("bad capture evidence");
            }
            var handle = new WindowInteropHelper(field).Handle;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int saves = 0, selected = 0, retries = 0;
            string last = "";
            using var loop = new MonitorLoop(() => db, () => pref, f =>
            {
                if (f.Message != last) Console.WriteLine($"{time.ElapsedMilliseconds} {f.Message} {f.Width}x{f.Height} {f.TimeMs}ms");
                last = f.Message;
                if (f.Retrying > 0 && f.Retrying != ++retries) throw new Exception("retry order");
                if (expectedNick != null && f.DetectedNick == expectedNick) done.TrySetResult();
                if (f.Layout.Kind == Screen.Select) Interlocked.Increment(ref selected);
            }, p =>
            {
                if (conflictingImage != null)
                {
                    if (!p.Conflict || p.Trusted || retries != 5) throw new Exception("unexpected conflict result");
                    SaveCapture(p,true);
                    Interlocked.Increment(ref saves);
                    done.TrySetResult();
                    return;
                }
                if (open ? !p.OpenMatch || p.Trusted || p.Left?.Rate == null || p.Right?.Rate == null :
                    !p.Trusted || !p.Complete(db)) throw new InvalidOperationException("Unexpected result");
                SaveCapture(p,open);
                Console.WriteLine($"SAVE {p.Name} {p.Button} {p.Judge} {p.Rate} MC={p.Mc}");
                if (Interlocked.Increment(ref saves) == 1 && expectedNick == null) done.TrySetResult();
            }, () => handle, () => handle,store.LeaveResult);
            animator.Start();
            var monitor = Task.Run(() => loop.Run(cts.Token));
            try
            {
                await done.Task.WaitAsync(TimeSpan.FromSeconds(9));
                if (conflictingImage != null)
                {
                    await Task.Delay(1200);
                    if (saves != 1 || store.Counts(0).Review != 1 || store.Counts(0).Pending != 0)
                        throw new Exception("retry review count");
                    Console.WriteLine("PASS WGC, 5 retries, one review, no upload");
                    exit = 0;
                    return;
                }
                if (expectedNick != null)
                {
                    if (saves != 0) throw new Exception("menu created a play");
                    Console.WriteLine("PASS WGC, menu name detected, no play saved");
                    exit = 0;
                    return;
                }
                var recent = store.Recent(0, open);
                hud.Populate(recent[0]);
                var hudBounds = Desktop.Client(handle);
                hudBounds.X = -15000;
                hud.Place(hudBounds, pref, Desktop.GetDpiForWindow(handle), default);
                if (hud.IsVisible == open) throw new Exception("unexpected overlay visibility");
                hud.Place(hudBounds,pref with { ShowOverlay=false },Desktop.GetDpiForWindow(handle),default);
                if (hud.IsVisible) throw new Exception("overlay disabled");
                await Task.Delay(500);
                field.Width = 1152; field.Height = 648;
                await Task.Delay(1800);
                if (saves != 1) throw new Exception("duplicate after resize");
                source.Source = new BitmapImage(new Uri(Path.GetFullPath(select)));
                for (int i = 0; i < 35 && selected < 3; i++) await Task.Delay(110);
                if (selected < 3) throw new Exception("missing selection");
                source.Source = new BitmapImage(new Uri(Path.GetFullPath(result)));
                for (int i = 0; i < 55 && saves < 2; i++) await Task.Delay(110);
                await Task.Delay(850);
                var all = store.Recent(0, open);
                if (saves != 2 || all.Count != 2 || (!open && all[0].Play.Prior != all[1].Play.Rate) || store.Counts(0).Pending != 0)
                    throw new Exception("replay check");
                Console.WriteLine("PASS WGC, OCR, HUD policy, JPEG, resize, dedup, repeated play, SQLite");
                exit = 0;
            }
            catch (Exception ex) { Console.WriteLine(ex); }
            finally
            {
                cts.Cancel(); await monitor; animator.Stop(); hud.Close(); field.Close(); app.Shutdown();
            }
        };
        app.Run(field);
        return exit;
    }
}
