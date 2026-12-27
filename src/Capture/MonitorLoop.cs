using System.Diagnostics;
using System.Threading.Channels;
using OpenCvSharp;
using VTrack.Recognition;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Capture;

internal sealed record Feed(IntPtr Hwnd, string Message, int Width = 0, int Height = 0, Layout Layout = default,
    long TimeMs = 0, bool Settled = false, bool MissingRoundData = false, string? DetectedNick = null, int Retrying = 0,
    Song? SelectedSong = null);

internal sealed class MonitorLoop : IDisposable
{
    readonly Analyzer analyzer = new();
    readonly Func<Catalog> songs;
    readonly Func<Preferences> settings;
    readonly Action<Feed> update;
    readonly Action<Play> save;
    readonly Action<int>? leaveResult;
    readonly Func<IntPtr> findGame, foreground;
    public MonitorLoop(Func<Catalog> db, Func<Preferences> config, Action<Feed> onFrame, Action<Play> onSave,
        Func<IntPtr>? window = null, Func<IntPtr>? active = null, Action<int>? leaveResult = null)
    {
        findGame = window ?? Desktop.FindGame; foreground = active ?? Desktop.GetForegroundWindow;
        songs = db; settings = config; update = onFrame; save = onSave;
        this.leaveResult = leaveResult;
    }
    internal static System.Windows.Media.Imaging.BitmapSource Bitmap(Mat bgr)
    {
        var image = System.Windows.Media.Imaging.BitmapSource.Create(bgr.Width,bgr.Height,96,96,System.Windows.Media.PixelFormats.Bgr24,
            null,bgr.Data,checked((int)bgr.Step()*bgr.Height),(int)bgr.Step());
        image.Freeze();
        return image;
    }
    sealed record Frame(IntPtr Game, Preferences Config, Mat Image, Layout Layout, long Ms, int Generation) : IDisposable
    {
        public void Dispose() => Image.Dispose();
    }
    public async Task Run(CancellationToken ct)
    {
        // A slow OCR pass must not stall GPU readback on the transition into RESULT.
        var frames = Channel.CreateBounded<Frame>(new BoundedChannelOptions(4) {
            SingleWriter = true, SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
        },f => f.Dispose());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var source = Task.Run(() => Capture(frames.Writer,stop.Token));
        try
        {
            await foreach (var f in frames.Reader.ReadAllAsync(ct))
            {
                using (f)
                {
                    if (f.Game == 0)
                    {
                        if (tracker.Flush() is { } unfinished) save(unfinished);
                        tracker = new(); lastGame = 0; panel = null;
                        continue;
                    }
                    if (foreground() != f.Game || settings().Profile != f.Config.Profile) continue;
                    try { Analyze(f); }
                    catch (Exception e) when (e is OpenCVException or InvalidDataException or ArgumentException or OverflowException or
                        Microsoft.ML.OnnxRuntime.OnnxRuntimeException or System.Runtime.InteropServices.COMException)
                    {
                        update(new Feed(f.Game,"화면 일부를 읽지 못했습니다. 다음 화면에서 다시 확인합니다."));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            stop.Cancel();
            await source;
            while (frames.Reader.TryRead(out var f)) f.Dispose();
            if (tracker.Flush() is { } pending) save(pending);
        }
    }

    async Task Capture(ChannelWriter<Frame> writer,CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        GameCapture? capture = null;
        IntPtr game = 0;
        int generation = 0, revision = -1;
        long lastFrame = 0;
        string? state = null;
        bool hadWindow = false;
        int delay = 1;
        void Pause(string label)
        {
            if (state == label) return;
            state = label;
            update(new Feed(game,label));
        }
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(delay,ct);
                try
                {
                    if (game == 0 || !Desktop.IsWindow(game) || capture?.Closed == true)
                    {
                        capture?.Dispose(); capture = null; game = findGame();
                    }
                    if (game == 0)
                    {
                        if (hadWindow)
                        {
                            writer.TryWrite(new(0,settings(),new Mat(),default,clock.ElapsedMilliseconds,generation));
                            hadWindow = false;
                        }
                        Pause("DJMAX 대기"); delay = 1300; continue;
                    }
                    hadWindow = true;
                    if (Desktop.Client(game).Width < 160 || foreground() != game)
                    {
                        capture?.Dispose(); capture = null; Pause("게임 비활성"); delay = 460; continue;
                    }
                    if (capture == null)
                    {
                        capture = new GameCapture(game);
                        lastFrame = clock.ElapsedMilliseconds; revision = -1;
                    }
                    var cfg = settings();
                    Mat? image = capture.Next();
                    long now = clock.ElapsedMilliseconds;
                    if (image == null)
                    {
                        delay = 82;
                        if (now - lastFrame > 4200)
                        {
                            capture.Dispose(); capture = null; delay = 500;
                            Pause("게임 화면에 연결할 수 없습니다. 창 모드 또는 보더리스를 확인해 주세요.");
                        }
                        continue;
                    }
                    try
                    {
                        var size = Desktop.Client(game);
                        delay = 95;
                        if (foreground() != game || Math.Abs(image.Width-size.Width)>2 || Math.Abs(image.Height-size.Height)>2) continue;
                        if (revision != capture.Revision) { generation++; revision = capture.Revision; }
                        state = null; lastFrame = now;
                        var layout = LayoutFinder.Find(image,cfg.Gear);
                        delay = layout.Kind switch
                        {
                            Screen.MatchResult => 105, Screen.Round => 164,
                            Screen.Other or Screen.Select => 310, _ => 165
                        };
                        writer.TryWrite(new(game,cfg,image,layout,now,generation));
                        image = null; // ownership passed to the bounded queue
                    }
                    finally { image?.Dispose(); }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    capture?.Dispose(); capture = null;
                    Pause("게임 화면에 연결할 수 없습니다. 창 모드 또는 보더리스를 확인해 주세요.");
                    delay = 3200;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { capture?.Dispose(); writer.TryComplete(); }
    }

    Tracker tracker = new();
    readonly ProfileReader reader = new();
    GearFilter gears = new();
    Preferences? previous;
    int revision = -1;
    IntPtr lastGame;
    long lastMenu = -1000;
    long nextFreestyleScan;
    Song? selectedSong;
    long selectedAt;
    ImageProof? panel;
    string? lastValues;
    bool mayHaveVisibleResult = true;
    long awaySince = -1;
    int awayVotes;

    static ImageProof Encode(Mat frame,string kind) =>
        new(frame.ImEncode(".jpg",new ImageEncodingParam(ImwriteFlags.JpegQuality,95)),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),kind);

    void Analyze(Frame f)
    {
        var start = Stopwatch.GetTimestamp();
        var cfg = f.Config;
        if (previous?.Profile != cfg.Profile || lastGame != f.Game)
        {
            if (tracker.Flush() is { } pending) save(pending);
            tracker = new(); reader.Reset(); panel = null; lastValues = null;
            selectedSong = null;
            mayHaveVisibleResult = true; awayVotes = 0; awaySince = -1;
        }
        if (previous?.GameNick != cfg.GameNick || previous.Side != cfg.Side || previous.ReadProfile != cfg.ReadProfile)
        {
            tracker.ResetIdentity(); reader.Reset();
        }
        if (revision != f.Generation || previous?.Gear != cfg.Gear)
        {
            if (previous?.Gear != cfg.Gear) tracker.ResetLane();
            tracker.ResetVotes(); reader.Reset(); gears = new();
        }
        previous = cfg; lastGame = f.Game; revision = f.Generation;
        var layout = f.Layout;
        if (layout.Kind is Screen.Other or Screen.Round)
            layout = layout with { Gear = cfg.Gear == 0 ? gears.Read(layout.Gear) : cfg.Gear };
        string? detected = null;
        var game = f.Image;
        var actions = new List<Play>();
        if (layout.Kind == Screen.Other && analyzer.ReadLoading(game, songs()) is { } loaded)
        {
            selectedSong = loaded;
            selectedAt = f.Ms;
            layout = layout with { Kind = Screen.Loading, Gear = 0 };
        }
        else if (layout.IsResult || layout.Kind is Screen.Select or Screen.Round || f.Ms - selectedAt > 900000)
            selectedSong = null;
        if (layout.Kind is Screen.Select or Screen.Other && f.Ms - lastMenu >= 400)
        {
            lastMenu = f.Ms;
            var card = analyzer.ReadMenu(game);
            if (cfg.ReadProfile && reader.Due(f.Ms)) detected = reader.Observe(card,cfg.GameNick,f.Ms);
            string hint = analyzer.ReadMatchHint(game,tracker.CouldRematch);
            if (hint == "" && card != null) hint = "menu";
            if (hint != "") selectedSong = null;
            actions.AddRange(tracker.Context(hint,f.Ms));
        }
        else if (layout.Kind is not (Screen.Select or Screen.Other)) reader.Reset();
        // An incomplete result can stay on screen indefinitely. Keep watching for
        // late evidence at a lower cost after the same failed read repeats.
        if (layout.Kind == Screen.Freestyle && tracker.LastScreen == Screen.Freestyle &&
            tracker.Samples >= 5 && !tracker.Settled && f.Ms < nextFreestyleScan) return;
        nextFreestyleScan = layout.Kind == Screen.Freestyle ? f.Ms + 450 : 0;
        Analysis? scan = null;
        if (layout.Kind == Screen.Round && !tracker.Spectator ||
            layout.Kind == Screen.MatchResult && tracker.NeedSummary ||
            layout.IsResult && layout.Kind != Screen.MatchResult && (!tracker.Settled || layout.Kind != tracker.LastScreen))
            scan = analyzer.Read(game,songs(),cfg,layout,tracker.VerifiedLane,tracker.WantRow);
        if (settings().Profile != cfg.Profile || settings().GameNick != cfg.GameNick) return;
        if (layout.Kind == Screen.MatchResult)
        {
            if (tracker.CouldRematch) actions.AddRange(tracker.Context(analyzer.RematchHint(game),f.Ms));
            var rows = scan?.Rounds ?? [];
            if (rows.Count > 0)
            {
                var screen = Encode(game,"summary");
                rows = rows.Select(r => r with { Summary = screen }).ToArray();
            }
            actions.AddRange(tracker.ObserveSummary(layout,rows,f.Ms));
        }
        else
        {
            var p = scan?.Result;
            if (p is { HasReading: true })
            {
                if (layout.Kind == Screen.Round)
                {
                    string key = $"{p.Fingerprint}/{p.Lead}/{p.Leader}/{p.Ended}/{p.Gear}/{game.Width}/{game.Height}";
                    if (lastValues != key || panel == null || p.At-panel.At > 1000)
                        panel = Encode(game,"panel");
                    lastValues = key;
                    p = p with { Picture = panel };
                }
                else p = p with { Picture = Encode(game,"result") };
            }
            actions.AddRange(tracker.Observe(layout,p,f.Ms));
        }
        if (layout.Kind != Screen.Round) { panel = null; lastValues = null; }
        foreach (var p in actions) save(p);
        if (layout.IsResult || tracker.LastScreen == Screen.Freestyle && layout.Kind == Screen.Other)
        {
            mayHaveVisibleResult = true; awayVotes = 0; awaySince = -1;
        }
        else if (mayHaveVisibleResult)
        {
            if (awaySince < 0) awaySince = f.Ms;
            bool confirmed = layout.Kind is Screen.Select or Screen.Round;
            // A resize, Alt+Tab, a dark fade or one failed OCR pass isn't another play.
            if (layout.Kind == Screen.Loading || ++awayVotes >= 2 && (confirmed || f.Ms - awaySince > 5000 && LayoutFinder.HasEdges(game,layout.Frame)))
            {
                leaveResult?.Invoke(cfg.Profile);
                mayHaveVisibleResult = false;
            }
        }
        update(new Feed(f.Game,layout.Label,game.Width,game.Height,layout,
            (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,tracker.Settled,tracker.MissingRoundData,detected,tracker.Retrying,selectedSong));
    }
    public void Dispose() => analyzer.Dispose();
}
