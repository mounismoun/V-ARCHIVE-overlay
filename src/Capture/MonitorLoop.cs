using System.Diagnostics;
using System.Threading.Channels;
using OpenCvSharp;
using VTrack.Recognition;
using Tracker = VTrack.Recognition.Tracker;

namespace VTrack.Capture;

// The capture thread can leave a result while an older frame is queued or being
// read. Revoke only the HUD, never the frame or the work needed to save it.
internal sealed class ResultView(Screen kind)
{
    public Screen Kind { get; } = kind;
    volatile bool active = true;
    public bool Active => active;
    public void End() => active = false;

    public static ResultView? Observe(ResultView? current, Screen screen, bool hasControls)
    {
        bool eligible = screen == Screen.MatchResult || Layout.SingleResult(screen) && hasControls;
        if (eligible && current is { Active:true } && current.Kind == screen) return current;
        current?.End();
        return eligible ? new ResultView(screen) : null;
    }
}

internal sealed record ResultProgress(int Profile, ResultView View, long Started, bool Checking)
{
    public string Title => Checking ? "결과 판독 중" : "캡처 완료 · 판독 중";
    public string Body => Checking ? "기록을 대조하고 있습니다. 잠시 기다려 주세요." :
        "지금 Enter를 눌러도 판독은 계속됩니다.";
    public bool Visible(int profile, long now) => profile == Profile && now - Started is >= 0 and < 5000 &&
        View.Active;
}

internal sealed record Feed(IntPtr Hwnd, string Message, int Width = 0, int Height = 0, Layout Layout = default,
    long TimeMs = 0, bool Settled = false, bool MissingRoundData = false, string? DetectedNick = null, int Retrying = 0,
    Song? SelectedSong = null, string? Failure = null, bool Suspended = false, ResultProgress? Progress = null)
{
    public bool InPlay => Layout.Kind == Screen.Round || Layout.Kind == Screen.Other && Layout.ObservedGear != 0;
    public bool ShortcutScreen => Layout.Kind == Screen.Select || Layout.SingleResult(Layout.Kind);
}

internal sealed class MonitorLoop : IDisposable
{
    readonly Analyzer analyzer = new();
    readonly Func<Catalog> songs;
    readonly Func<Preferences> settings;
    readonly Action<Feed> update;
    readonly Action<Play> save;
    readonly RecognitionLog? log;
    readonly Action<int>? leaveResult;
    readonly Func<IntPtr> findGame, foreground;
    readonly Func<Task<bool>> requestBorderless;
    public MonitorLoop(Func<Catalog> db, Func<Preferences> config, Action<Feed> onFrame, Action<Play> onSave,
        Func<IntPtr>? window = null, Func<IntPtr>? active = null, Action<int>? leaveResult = null,
        Func<Task<bool>>? requestBorderless = null, string? logRoot = null)
    {
        findGame = window ?? Desktop.FindGame; foreground = active ?? Desktop.GetForegroundWindow;
        songs = db; settings = config; update = onFrame;
        if (logRoot != null) log = new(logRoot);
        save = p =>
        {
            log?.Record("decision",p);
            onSave(p);
        };
        this.leaveResult = leaveResult;
        this.requestBorderless = requestBorderless ?? GameCapture.RequestBorderless;
    }
    internal static System.Windows.Media.Imaging.BitmapSource Bitmap(Mat bgr)
    {
        var image = System.Windows.Media.Imaging.BitmapSource.Create(bgr.Width,bgr.Height,96,96,System.Windows.Media.PixelFormats.Bgr24,
            null,bgr.Data,checked((int)bgr.Step()*bgr.Height),(int)bgr.Step());
        image.Freeze();
        return image;
    }
    sealed record Frame(IntPtr Game, Preferences Config, Mat Image, Layout Layout, long Ms, int Generation, long CapturedAt,
        bool Waiting = false, long Detected = 0, long Stable = 0, long Queued = 0, ResultView? View = null) : IDisposable
    {
        public void Dispose() => Image.Dispose();
    }
    sealed class Request(IntPtr game, int profile, Screen screen)
    {
        public readonly IntPtr Game = game;
        public readonly int Profile = profile;
        public Screen Target = screen;
        int misses;
        public bool Retry() => ++misses <= 3;
        public readonly long Start = Environment.TickCount64;
        public readonly TaskCompletionSource<SelectionScore> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SelectionScore? First;
    }
    Request? request;
    public async Task<SelectionScore> ScanSelection(IntPtr game, int profile, CancellationToken ct, Screen screen = Screen.Select)
    {
        var scan = new Request(game,profile,screen);
        if (Interlocked.CompareExchange(ref request,scan,null) != null)
            throw new InvalidDataException("이미 화면 기록을 읽고 있습니다.");
        try { return await scan.Done.Task.WaitAsync(TimeSpan.FromSeconds(4),ct); }
        catch (TimeoutException) { throw new InvalidDataException(Layout.SingleResult(scan.Target)
            ? "결과 확인을 마치지 못했습니다. 곡명과 성적이 선명해진 뒤 다시 눌러 주세요."
            : "화면을 제때 캡처하지 못했습니다. 게임 창을 활성화하고 창 모드 또는 보더리스를 확인해 주세요."); }
        finally { Interlocked.CompareExchange(ref request,null,scan); }
    }
    bool CheckSelection(Frame f)
    {
        var scan = Volatile.Read(ref request);
        if (scan == null || scan.Done.Task.IsCompleted || f.CapturedAt < scan.Start) return false;
        try
        {
            if (f.Game != scan.Game || foreground() != scan.Game || f.Config.Profile != scan.Profile || settings().Profile != scan.Profile)
                throw new InvalidDataException("게임 창 또는 계정이 바뀌어 전송을 취소했습니다.");
            var db = songs();
            Play? result = null;
            SelectionScore read;
            if (f.Layout.Kind == Screen.Other && scan.Retry()) return false;
            if (f.Layout.Kind == Screen.Other && f.Layout.ObservedGear != 0)
                throw new InvalidDataException("플레이 중에는 전송하지 않습니다. 선곡 또는 결과 화면에서 다시 눌러 주세요.");
            if (scan.Target == Screen.Other) scan.Target = f.Layout.Kind;
            if (Layout.SingleResult(scan.Target))
            {
                if (f.Layout.Kind != scan.Target || f.Config.GameNick != settings().GameNick)
                    throw new InvalidDataException("결과 화면 또는 게임 닉네임이 바뀌어 전송을 취소했습니다.");
                if (f.Waiting) return false;
                // Let the normal pipeline establish ownership on the first result frame.
                if (tracker.LastScreen != scan.Target && scan.Retry()) return false;
                var analysis = analyzer.Read(f.Image,db,f.Config,f.Layout);
                result = analysis.Result ?? throw new InvalidDataException(scan.Target == Screen.Team
                    ? analysis.Detail : "결과 패널을 읽지 못했습니다. 점수와 판정 상세를 확인해 주세요.");
                read = SelectionScore.FromResult(result,f.Config,db);
            }
            else
            {
                try { read = analyzer.ReadSelection(f.Image,f.Layout,db,scan.Profile); }
                catch (InvalidDataException) when (f.Layout.Kind == Screen.Select && scan.Retry())
                {
                    // A moving highlight can obscure the title for one frame. Keep any
                    // previous valid reading so a different chart still cancels the scan.
                    return false;
                }
            }
            if (scan.First == null && (result == null || !Tracker.VerifiedFrame(result)))
            {
                scan.First = read;
                return result != null;
            }
            if (scan.First != null && scan.First != read) throw new InvalidDataException("두 화면의 곡·채보 또는 성적이 다릅니다. 곡과 난이도를 고정한 뒤 다시 눌러 주세요.");
            if (Volatile.Read(ref request) == scan && !scan.Done.Task.IsCompleted)
                scan.Done.TrySetResult(result == null ? read : tracker.ClaimResult(f.Layout,result,read));
        }
        catch (Exception e) { scan.Done.TrySetException(e); }
        return false;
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
                    if (CheckSelection(f)) continue;
                    if (f.Game == 0)
                    {
                        log?.Record("game-closed",tracker.Current);
                        if (tracker.Flush() is { } unfinished) save(unfinished);
                        analyzer.SetLiveCache(false);
                        progress = null;
                        tracker = new(); lastGame = 0; panel = null;
                        continue;
                    }
                    if (!CanReadCaptured(f.Layout.Kind,f.Game,foreground(),f.Config,settings())) continue;
                    try { Analyze(f); }
                    catch (Exception e) when (e is OpenCVException or InvalidDataException or ArgumentException or OverflowException or
                        Microsoft.ML.OnnxRuntime.OnnxRuntimeException or System.Runtime.InteropServices.COMException)
                    {
                        log?.Record($"read-error screen={f.Layout.Kind} type={e.GetType().Name}");
                        string message = $"게임 화면({f.Image.Width}×{f.Image.Height})을 읽지 못했습니다. 창이 잘리지 않았는지 확인하고 창 모드 또는 보더리스로 전환해 주세요.";
                        update(new Feed(f.Game,message,Failure:message));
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

    // Capture checks focus before and after readback. A later Alt+Tab must
    // not discard the final score panel or table already waiting for OCR.
    internal static bool CanReadCaptured(Screen kind,IntPtr game,IntPtr active,Preferences captured,Preferences current) =>
        captured.Profile == current.Profile && (game == active ||
            kind is Screen.Round or Screen.MatchResult && captured.GameNick == current.GameNick &&
            captured.Side == current.Side && captured.Gear == current.Gear);

    internal static bool UseClient(CaptureMode mode, bool supportsBorderless) =>
        mode == CaptureMode.Client || mode == CaptureMode.Auto && !supportsBorderless;

    async Task Capture(ChannelWriter<Frame> writer,CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        IGameCapture? capture = null;
        bool supportsBorderless = OperatingSystem.IsWindowsVersionAtLeast(10,0,20348);
        bool? allowed = null;
        bool client = false;
        IntPtr game = 0;
        int generation = 0, revision = -1;
        long lastFrame = 0;
        using var stability = new ResultStability();
        ResultView? view = null;
        void ResetScreen()
        {
            view?.End();
            view = null;
            stability.Reset();
        }
        (int Generation,int Profile,string Nick,int Side,long? Request)? stream = null;
        long previewAt = -1, nextPreview = 0;
        Screen timedScreen = Screen.Other;
        long detected = 0, stable = 0;
        string? state = null;
        bool hadWindow = false;
        int delay = 1;
        void Pause(string label, bool suspended = false)
        {
            ResetScreen();
            timedScreen = Screen.Other;
            previewAt = -1; nextPreview = 0;
            if (state == label) return;
            state = label;
            update(new Feed(game,label,Failure: label.Contains("연결할 수 없습니다") ? label : null,Suspended:suspended));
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
                        capture?.Dispose(); capture = null;
                        var found = findGame();
                        // A minimized game can temporarily lose its capture session
                        // and visible main window while the same HWND still exists.
                        if (found != 0 || !Desktop.IsWindow(game)) game = found;
                    }
                    if (game == 0)
                    {
                        if (hadWindow)
                        {
                            writer.TryWrite(new(0,settings(),new Mat(),default,clock.ElapsedMilliseconds,generation,Environment.TickCount64));
                            hadWindow = false;
                        }
                        Pause("DJMAX 대기"); delay = 1300; continue;
                    }
                    hadWindow = true;
                    if (foreground() != game || Desktop.Client(game).Width < 160)
                    {
                        capture?.Dispose(); capture = null;
                        Volatile.Read(ref request)?.Done.TrySetException(new InvalidDataException("게임 창이 비활성화되어 전송을 취소했습니다."));
                        Pause("게임 비활성",true); delay = 32; continue;
                    }
                    var cfg = settings();
                    bool nextClient = UseClient(cfg.CaptureMode,supportsBorderless);
                    if (nextClient != client)
                    {
                        capture?.Dispose(); capture = null;
                        client = nextClient;
                    }
                    if (capture == null)
                    {
                        if (!client && supportsBorderless && allowed == null)
                        {
                            // Ask once, then recheck focus and preferences after the consent UI.
                            allowed = await requestBorderless().WaitAsync(ct);
                            continue;
                        }
                        capture = client ? new ClientCapture(game) : new GameCapture(game,allowed == true);
                        lastFrame = clock.ElapsedMilliseconds; revision = -1;
                    }
                    var active = Volatile.Read(ref request);
                    long capturedAt = Environment.TickCount64;
                    Mat? image = capture.Next();
                    long now = clock.ElapsedMilliseconds;
                    if (image == null)
                    {
                        delay = now - lastFrame < 300 ? 12 : 82;
                        if (now - lastFrame > 4200)
                        {
                            capture.Dispose(); capture = null; delay = 500;
                            Pause(client ? ClientCapture.Help : "게임 화면에 연결할 수 없습니다. 창 모드 또는 보더리스를 확인해 주세요.");
                        }
                        continue;
                    }
                    try
                    {
                        var size = Desktop.Client(game);
                        delay = 95;
                        if (foreground() != game || Math.Abs(image.Width-size.Width)>2 || Math.Abs(image.Height-size.Height)>2)
                        {
                            ResetScreen();
                            continue;
                        }
                        if (revision != capture.Revision) { generation++; revision = capture.Revision; }
                        state = null; lastFrame = now;
                        var layout = LayoutFinder.Find(image,cfg.Gear);
                        bool requested = active != null;
                        var source = (generation,cfg.Profile,cfg.GameNick,cfg.Side,active?.Start);
                        if (stream != source) ResetScreen();
                        if (stream != source || timedScreen != layout.Kind)
                        {
                            timedScreen = layout.Kind;
                            detected = capturedAt;
                            stable = 0;
                        }
                        stream = source;
                        delay = requested ? 85 : layout.Kind switch
                        {
                            Screen.MatchResult => 105, Screen.Round => 164,
                            Screen.Other or Screen.Select => 155, _ => 165
                        };
                        // Check for the first skippable frame frequently without flooding
                        // the OCR queue with animation frames or persisting partial results.
                        bool waiting = stability.Waiting(image,layout,now,out var sharper);
                        // Reuse the key templates already checked for stability. No footer
                        // is required for recognition, only for pre-OCR progress.
                        view = ResultView.Observe(view,layout.Kind,stability.HasControls);
                        if (sharper != null)
                        {
                            image.Dispose();
                            image = sharper;
                        }
                        if (waiting && requested) delay = 40;
                        if (waiting && !requested)
                        {
                            if (previewAt < 0) previewAt = now;
                            if (now - previewAt < 4000) delay = 40;
                            if (now < nextPreview) continue;
                            nextPreview = now + 320;
                        }
                        else { previewAt = -1; nextPreview = 0; }
                        if (!waiting && stable == 0) stable = capturedAt;
                        writer.TryWrite(new(game,cfg,image,layout,now,generation,capturedAt,waiting,
                            detected,stable,Environment.TickCount64,view));
                        image = null; // ownership passed to the bounded queue
                    }
                    finally { image?.Dispose(); }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    capture?.Dispose(); capture = null;
                    Pause(client ? ClientCapture.Help : "게임 화면에 연결할 수 없습니다. 창 모드 또는 보더리스를 확인해 주세요.");
                    delay = 3200;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { view?.End(); capture?.Dispose(); writer.TryComplete(); }
    }

    Tracker tracker = new();
    readonly ProfileReader reader = new();
    GearFilter gears = new();
    Preferences? previous;
    int revision = -1;
    IntPtr lastGame;
    long lastMenu = -1000;
    long nextResultScan;
    ResultProgress? progress;
    Song? selectedSong;
    long selectedAt;
    long unreadSince = -1;
    bool warned;
    readonly FreestyleExit exit = new();
    ImageProof? panel;
    string? lastValues;
    bool mayHaveVisibleResult = true;
    long awaySince = -1;
    int awayVotes;

    static ImageProof Encode(Mat frame,string kind) =>
        new(frame.ImEncode(".jpg",new ImageEncodingParam(ImwriteFlags.JpegQuality,95)),DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),kind);

    void Analyze(Frame f)
    {
        long started = Environment.TickCount64;
        var start = Stopwatch.GetTimestamp();
        var cfg = f.Config;
        if (previous?.Profile != cfg.Profile || lastGame != f.Game)
        {
            progress = null;
            analyzer.SetLiveCache(false);
            exit.Reset();
            unreadSince = -1; warned = false;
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
            progress = null;
            analyzer.SetLiveCache(false);
            exit.Reset();
            unreadSince = -1; warned = false; nextResultScan = 0;
            log?.Record("capture-reset",tracker.Current);
            if (previous?.Gear != cfg.Gear) tracker.ResetLane();
            tracker.ResetVotes(resumeCapture:previous?.Gear == cfg.Gear); reader.Reset(); gears = new();
        }
        previous = cfg; lastGame = f.Game; revision = f.Generation;
        var layout = f.Layout;
        if (progress?.View != f.View || f.View is not { Active:true } || !cfg.ShowOverlay) progress = null;
        bool resultFrame = Layout.SingleResult(layout.Kind);
        analyzer.SetLiveCache(resultFrame || layout.Kind == Screen.Round && !tracker.Spectator,resultFrame);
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
        bool throttle = !f.Waiting && (layout.Kind == Screen.Freestyle ||
            layout.Kind is Screen.OpenGroup or Screen.OpenDuel && tracker.Current?.OpenReady == true);
        if (throttle && tracker.LastScreen == layout.Kind &&
            tracker.Samples >= 5 && !tracker.Settled && f.Ms < nextResultScan) return;
        nextResultScan = throttle ? f.Ms + 450 : 0;
        Analysis? scan = null;
        if (layout.Kind == Screen.Round && !tracker.Spectator ||
            layout.Kind == Screen.MatchResult && tracker.NeedSummary ||
            !f.Waiting && Layout.SingleResult(layout.Kind) && (!tracker.Settled || layout.Kind != tracker.LastScreen))
        {
            if (resultFrame && f.View is { Active:true } && cfg.ShowOverlay && progress == null && foreground() == f.Game)
            {
                progress = new(cfg.Profile,f.View,Environment.TickCount64,layout.Kind == Screen.Team);
                update(new Feed(f.Game,layout.Label,game.Width,game.Height,layout,Progress:progress));
            }
            scan = analyzer.Read(game,songs(),cfg,layout,tracker.VerifiedLane,tracker.WantRow);
        }
        if (settings().Profile != cfg.Profile || settings().GameNick != cfg.GameNick) return;
        if (layout.Kind == Screen.MatchResult)
        {
            if (tracker.CouldRematch) actions.AddRange(tracker.Context(analyzer.RematchHint(game),f.Ms));
            var rows = scan?.Rounds ?? [];
            if (rows.Count > 0)
            {
                // A red bar by itself is not a match result. Wait for a requested
                // round with a chart and both final scores before displaying progress.
                if (progress == null && cfg.ShowOverlay && f.View is { Active:true } && foreground() == f.Game &&
                    rows.Any(r => r is { ChartSeen:true, Ended:true, Conflict:false, Left.Raw:not null, Right.Raw:not null }))
                    progress = new(cfg.Profile,f.View,Environment.TickCount64,true);
                var screen = Encode(game,"summary");
                rows = rows.Select(r => r with { Summary = screen }).ToArray();
            }
            foreach (var play in tracker.ObserveSummary(layout,rows,f.Ms))
            {
                var checkedPlay = Recheck.RetryChart(play,songs(),cfg,analyzer);
                if (checkedPlay.Trusted && !play.Trusted) tracker.ConfirmRetry(checkedPlay);
                actions.Add(checkedPlay);
            }
        }
        else
        {
            var p = scan?.Result;
            if (p is { HasReading:true, AwaitingReveal:false } && (!p.Rewind || cfg.SaveRewind))
            {
                if (layout.Kind == Screen.Round)
                {
                    string key = $"{p.Fingerprint}/{p.Lead}/{p.Leader}/{p.Ended}/{p.Gear}/{game.Width}/{game.Height}";
                    if (lastValues != key || panel == null || p.At-panel.At > 1000)
                        panel = Encode(game,"panel");
                    lastValues = key;
                    p = p with { Picture = panel };
                }
                else p = p with
                {
                    Timing = new(f.Detected,f.Stable,f.CapturedAt,f.Queued,started,Environment.TickCount64),
                    Picture = Encode(game,"result")
                };
            }
            actions.AddRange(tracker.Observe(layout,p,f.Ms));
        }
        if (layout.Kind != Screen.Round) { panel = null; lastValues = null; }
        log?.Observe(layout.Kind,tracker.Current,tracker.WaitingForTable,scan?.Rounds?.Count ?? 0);
        bool shortResult = exit.Observe(layout,scan?.Result,tracker.Settled,f.Ms,f.Waiting);
        foreach (var p in actions)
            save(shortResult && !p.Battle && !p.Trusted && !p.Conflict && p.StableReadings < ReviewIssues.Required
                ? p with { ShortResult = true } : p);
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
        string? failure = null;
        if (exit.ReturnedToMenu && actions.Count == 0 && tracker.Current == null)
            failure = shortResult ? "결과를 읽기 전에 리절트가 닫혔습니다.\n" + ReviewIssues.EnterTip :
                "결과 화면에서 곡명과 성적을 읽지 못했습니다. 점수와 곡명이 가려지지 않았는지 확인해 주세요.";
        if (!tracker.Settled && (f.Waiting || layout.Kind == Screen.Freestyle &&
            scan?.Result is { HasReading:true } or { Title:not null, Button:not null, Pattern:not null }))
        {
            if (unreadSince < 0) unreadSince = f.Ms;
            if (!warned && f.Ms - unreadSince > (f.Waiting ? 5000 : 2300))
            {
                warned = true;
                failure = f.Waiting ? "본인 기록이 모두 보이고 결과 연출이 끝날 때까지 기다려 주세요." :
                    scan?.Result is { Trusted: false } incomplete ? ReviewIssues.Explain(incomplete) :
                    $"결과 수치를 반복해서 읽지 못했습니다({game.Width}×{game.Height}). 화면 잘림이나 가림을 확인해 주세요.";
            }
        }
        else
        {
            unreadSince = -1; warned = false;
        }
        if (tracker.Settled || failure != null || actions.Count > 0 || f.View is not { Active:true }) progress = null;
        else if (progress is { Checking:false }) progress = progress with { Checking=true };
        if (foreground() != f.Game) return;
        update(new Feed(f.Game,layout.Label,game.Width,game.Height,layout,
            (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds,tracker.Settled,tracker.MissingRoundData,detected,
            tracker.Retrying,selectedSong,failure,Progress:progress));
    }
    public void Dispose()
    {
        log?.Dispose();
        analyzer.Dispose();
    }
}
