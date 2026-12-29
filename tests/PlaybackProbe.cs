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
    public static int Run(string result, string select, bool open = false, string? expectedNick = null, string? conflictingImage = null,
        string? animation = null, string? loading = null, string? selectionJackets = null, bool resultShortcut = false,
        string? focusPlay = null, bool earlyExit = false, bool clientMode = false, bool exitOnReading = false)
    {
        if (clientMode) System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new App { TestHost = true }; app.InitializeComponent(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var source = new Image { Source = new BitmapImage(new Uri(Path.GetFullPath(focusPlay ?? loading ?? animation ?? result))) };
        if (clientMode) System.Windows.Media.RenderOptions.SetBitmapScalingMode(source,System.Windows.Media.BitmapScalingMode.HighQuality);
        var cover = new TextBlock
        {
            Text = "NEW ITEM", FontSize = 48, TextAlignment = TextAlignment.Center,
            Padding = new Thickness(0, 180, 0, 0), Visibility = Visibility.Collapsed,
            Background = System.Windows.Media.Brushes.MidnightBlue,
            Foreground = System.Windows.Media.Brushes.White
        };
        // Keep the replay at 16:9 when the test desktop is smaller than 1280x720.
        bool compact = expectedNick == null && selectionJackets == null ||
            SystemParameters.WorkArea.Width < 1300 || SystemParameters.WorkArea.Height < 745;
        var field = new Window
        {
            Title = "VTrack  ·  자체 캡처 검사",
            Topmost = clientMode,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            Left = SystemParameters.WorkArea.Left + 20,
            Top = SystemParameters.WorkArea.Top + 25,
            Width = compact ? 960 : 1280,
            Height = compact ? 540 : 720,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Content = new Grid { Children = { source, cover } }
        };
        var animator = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        animator.Tick += (_, _) => source.Opacity = source.Opacity < 1 ? 1 : .998;
        var hud = new Overlay();
        // The open review probe needs an explicit mismatch now that missing OCR is tolerated.
        var pref = new Preferences { CaptureMode = clientMode ? CaptureMode.Client : CaptureMode.Auto,
            GameNick = open ? "DifferentFixturePlayer" : "" };
        var folder = Path.Combine(".test", "playback-" + Guid.NewGuid().ToString("N"));
        using var store = new Store(folder);
        var db = store.Songs();
        if (selectionJackets != null)
        {
            var cache = new JacketCache(selectionJackets);
            db = new Catalog(db.Songs,cache);
            cache.Load(db,null,null,default).GetAwaiter().GetResult();
        }
        if (resultShortcut)
        {
            using var image = OpenCvSharp.Cv2.ImRead(result);
            using var ocr = new Analyzer();
            var match = ocr.Read(image,db,pref).Result!;
            pref = pref with { UserNo=7, GameNick=match.Left?.Nick ?? "" };
        }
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
                if (animation != null && !play.ValuesVerified && !ResultFooter.Match(frame, LayoutFinder.Find(frame)))
                    throw new Exception("saved animation instead of final frame");
                if (frame.Width < 900 || frame.Height < 500 || shot.Kind != "result" || review && !shot.Protected)
                    throw new Exception("bad capture evidence");
            }
            var handle = new WindowInteropHelper(field).Handle;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var onResult = new TaskCompletionSource<Screen>(TaskCreationOptions.RunContinuationsAsynchronously);
            var selectedSong = new TaskCompletionSource<Song>(TaskCreationOptions.RunContinuationsAsynchronously);
            int saves = 0, selected = 0, retries = 0;
            var reading = new TaskCompletionSource<ResultProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
            int active = 1, gameplay = 0, pauses = 0;
            string last = "";
            int consentRequests = 0;
            using var loop = new MonitorLoop(() => db, () => pref, f =>
            {
                if (f.Message != last) Console.WriteLine($"{time.ElapsedMilliseconds} {f.Message} {f.Width}x{f.Height} {f.TimeMs}ms");
                last = f.Message;
                if (f.Retrying > 0 && f.Retrying != ++retries) throw new Exception("retry order");
                if (expectedNick != null && f.DetectedNick == expectedNick) done.TrySetResult();
                if (f.Layout.Kind == Screen.Loading && f.SelectedSong != null) selectedSong.TrySetResult(f.SelectedSong);
                if (f.Layout.Kind == Screen.Select) Interlocked.Increment(ref selected);
                if (exitOnReading && f.Progress is { } message)
                {
                    if (f.InPlay || !f.Layout.IsResult || f.Settled || saves > 0)
                        throw new Exception("progress outside result OCR");
                    if (!message.Checking && !reading.TrySetResult(message))
                        throw new Exception("repeated capture notification");
                }
                if (f.Layout.IsResult) onResult.TrySetResult(f.Layout.Kind);
                if (earlyExit && f.Failure?.Contains("Enter")==true) done.TrySetResult();
                if (focusPlay != null)
                {
                    if (f.Failure != null) throw new Exception(f.Failure);
                    if (f.InPlay) Interlocked.Increment(ref gameplay);
                    if (f.Suspended) Interlocked.Increment(ref pauses);
                }
            }, p =>
            {
                if (earlyExit)
                {
                    throw new Exception("animation saved before reveal");
                }
                if (resultShortcut)
                {
                    if (!p.Trusted) throw new Exception("unexpected review: " + p.Reason);
                    Interlocked.Increment(ref saves);
                    return;
                }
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
            }, () => handle, () => Volatile.Read(ref active) == 1 ? handle : IntPtr.Zero,store.LeaveResult,
                () =>
                {
                    Interlocked.Increment(ref consentRequests);
                    return field.Dispatcher.InvokeAsync(GameCapture.RequestBorderless).Task.Unwrap();
                });
            animator.Start();
            var monitor = Task.Run(() => loop.Run(cts.Token));
            try
            {
                if (earlyExit)
                {
                    await onResult.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    source.Source = new BitmapImage(new Uri(Path.GetFullPath(select)));
                    await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Task.Delay(500);
                    if (saves != 0 || store.Counts(0) != (0,0,0)) throw new Exception("unexpected review count");
                    Console.WriteLine("PASS early exit advice, no review or upload");
                    exit = 0;
                    return;
                }
                if (focusPlay != null)
                {
                    async Task Wait(Func<bool> observed)
                    {
                        for (int i=0; i<200 && !observed(); i++) await Task.Delay(25);
                        if (!observed()) throw new Exception("missing focus transition " + last);
                    }
                    var final = new BitmapImage(new Uri(Path.GetFullPath(result)));
                    var menu = new BitmapImage(new Uri(Path.GetFullPath(select)));
                    await Wait(()=>gameplay>=2);
                    Volatile.Write(ref active,0);
                    await Wait(()=>pauses==1);
                    int prior = gameplay;
                    Volatile.Write(ref active,1);
                    await Wait(()=>gameplay>=prior+2);
                    Volatile.Write(ref active,0);
                    await Wait(()=>pauses==2);
                    source.Source = final;
                    await Task.Delay(480);
                    if (saves != 0 || onResult.Task.IsCompleted) throw new Exception("background capture");
                    Volatile.Write(ref active,1);
                    if (exitOnReading)
                    {
                        var progress = await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        hud.PopulateMessage(progress.Title,progress.Body);
                        if (!progress.Body.Contains("Enter") || hud.MessagePanel.Visibility != Visibility.Visible)
                            throw new Exception("missing early exit hint");
                        Console.WriteLine($"READING {progress.Title} · {progress.Body}");
                    }
                    else await Task.Delay(165);
                    source.Source = menu;
                    await Wait(()=>selected>=2);
                    if (exitOnReading && reading.Task.Result.Visible(pref.Profile,Environment.TickCount64))
                        throw new Exception("result progress survived menu transition");
                    if (saves != 1 || store.Recent(0,false).Count != 1) throw new Exception("missed or duplicate result");
                    int expected = !clientMode && OperatingSystem.IsWindowsVersionAtLeast(10,0,20348) ? 1 : 0;
                    if (consentRequests != expected) throw new Exception("unexpected number of permission requests");
                    Console.WriteLine("PASS gameplay refocus, final-note blur, fast Enter, one save");
                    exit = 0;
                    return;
                }
                if (resultShortcut)
                {
                    var screen = await onResult.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    var read = await loop.ScanSelection(handle,7,cts.Token,screen);
                    var again = await loop.ScanSelection(handle,7,cts.Token,screen);
                    if (read.ResultId == null || again != read || saves != (read.Automatic ? 1 : 0))
                        throw new Exception("shortcut duplication");
                    Console.WriteLine($"PASS {screen} {read.Detail} · automatic saves {saves}, repeat suppressed");
                    exit = 0;
                    return;
                }
                if (selectionJackets != null)
                {
                    for (int i=0; i<45 && selected==0; i++) await Task.Delay(100);
                    if (selected == 0) throw new Exception("no selection");
                    var score = await loop.ScanSelection(handle,0,cts.Token);
                    if (saves != 0 || store.Counts(0) != (0,0,0)) throw new Exception("selection created play");
                    Console.WriteLine($"PASS WGC two samples {score.Detail} · {score.Raw} · no plays");
                    exit = 0;
                    return;
                }
                if (loading != null)
                {
                    var song = await selectedSong.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Console.WriteLine($"LOADING {song.Name}");
                    if (saves != 0) throw new Exception("loading created a play");
                    source.Source = new BitmapImage(new Uri(Path.GetFullPath(animation ?? result)));
                }
                if (animation != null)
                {
                    await Task.Delay(2600);
                    if (saves != 0) throw new Exception("premature capture");
                    cover.Visibility = Visibility.Visible;
                    for (int i = 0; i < 24; i++)
                    {
                        cover.Opacity = i % 2 == 0 ? .97 : 1;
                        await Task.Delay(300);
                    }
                    if (saves != 0) throw new Exception("reward screen closed result");
                    source.Source = new BitmapImage(new Uri(Path.GetFullPath(result)));
                    cover.Visibility = Visibility.Collapsed;
                }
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
