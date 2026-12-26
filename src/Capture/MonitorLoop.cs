using System.Diagnostics;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using VTrack.Recognition;
namespace VTrack.Capture;

internal sealed record Feed(IntPtr Hwnd, string Message, int Width = 0, int Height = 0, Layout Layout = default,
    Analysis? Scan = null, BitmapSource? Preview = null, long TimeMs = 0, bool Manual = false, bool Settled = false, bool MissingRoundData = false,
    string? DetectedNick = null, int Retrying = 0);

internal sealed class MonitorLoop : IDisposable
{
    readonly Analyzer analyzer = new();
    readonly object ocrGate = new();
    readonly Func<Catalog> songs;
    readonly Func<Preferences> settings;
    readonly Action<Feed> update;
    readonly Action<Play> save;
    readonly Func<IntPtr> findGame, foreground;
    int manual;
    public MonitorLoop(Func<Catalog> db, Func<Preferences> config, Action<Feed> onFrame, Action<Play> onSave, Func<IntPtr>? window = null, Func<IntPtr>? active = null)
    {
        findGame = window ?? Desktop.FindGame; foreground = active ?? Desktop.GetForegroundWindow;
        songs = db; settings = config; update = onFrame; save = onSave;
    }
    public void Request() => Interlocked.Exchange(ref manual, 1);
    internal static BitmapSource Bitmap(Mat bgr)
    {
        var image = BitmapSource.Create(bgr.Width, bgr.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null,
            bgr.Data, checked((int)bgr.Step() * bgr.Height), (int)bgr.Step());
        image.Freeze(); return image;
    }
    public Feed Inspect(string path)
    {
        var cfg = settings();
        var bytes = File.ReadAllBytes(path);
        using var img = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (img.Empty() || img.Width < 150 || img.Height < 120) throw new InvalidDataException("분석할 수 없는 이미지입니다.");
        Analysis a;
        lock (ocrGate) a = analyzer.Read(img, songs(), cfg);
        if (a.Result is { HasReading: true })
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var preview = cfg.KeepReviewImage ? ReviewImage.Crops(img, a) : null;
            Play FileResult(Play p) => p with
            {
                Source = "file", SourceId = a.Rounds != null ? $"{hash}/{p.Round}" : hash,
                Reason = p.Trusted ? "파일에서 읽은 기록 확인" : p.Reason, Preview = preview
            };
            a = a with { Result = FileResult(a.Result), Rounds = a.Rounds?.Select(FileResult).ToArray() };
        }
        else a = a with { Result = null };
        using var marked = ReviewImage.Mark(img, a);
        return new(0, a.Result == null ? "지원하는 결과 패널을 찾지 못했습니다." : a.Detail, img.Width, img.Height, a.Layout, a, Bitmap(marked));
    }

    public async Task Run(CancellationToken ct)
    {
        long lastPicture = 0, lastFrame = 0, lastLight = 0;
        int lastGear = -1, lastSide = -1;
        string? lastNick = null;
        int generation = -1, profile = -1;
        GameCapture? capture = null;
        Recognition.Tracker tracker = new();
        GearFilter gears = new();
        ProfileReader reader = new();
        IntPtr game = 0;
        var clock = Stopwatch.StartNew();
        string lastState = "";
        void Pause(string state)
        {
            reader.Reset();
            if (lastState == state) return;
            lastState = state;
            update(new Feed(game, state));
        }
        void End()
        {
            capture?.Dispose(); capture = null;
            if (tracker.Flush() is { } pending) save(pending);
            tracker = new(); gears = new(); game = 0; generation = -1;
        }
        try
        {
            int delay = 0;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(delay, ct);
                delay = 320;
                try
                {
                    var cfg = settings();
                    if (profile != cfg.Profile)
                    {
                        tracker = new(); reader.Reset(); profile = cfg.Profile;
                    }
                    if (cfg.Gear != lastGear || cfg.Side != lastSide || cfg.GameNick != lastNick)
                    {
                        tracker.ResetVotes(); reader.Reset(); gears = new(); lastGear = cfg.Gear; lastSide = cfg.Side; lastNick = cfg.GameNick;
                    }
                    if (game == 0 || !Desktop.IsWindow(game) || capture?.Closed == true)
                    {
                        End();
                        game = findGame();
                    }
                    if (game == 0) { Pause("DJMAX 실행을 기다리는 중"); delay = 1350; continue; }
                    if (Desktop.Client(game).Width < 160 || foreground() != game)
                    {
                        capture?.Dispose(); capture = null;
                        tracker.ResetVotes(); Pause("게임으로 돌아가면 감지를 재개합니다"); delay = 550; continue;
                    }
                    if (capture == null)
                    {
                        Pause("게임 창 연결 중");
                        capture = new GameCapture(game);
                        lastLight = lastFrame = clock.ElapsedMilliseconds; generation = -1;
                        delay = 90;
                        continue;
                    }
                    using var frame = capture.Next();
                    var now = clock.ElapsedMilliseconds;
                    if (generation != capture.Revision) { tracker.ResetVotes(); reader.Reset(); generation = capture.Revision; }
                    if (frame == null)
                    {
                        delay = 110;
                        if (now - lastFrame > 4300)
                        {
                            Pause("새 프레임 대기 · 캡처 재연결 중");
                            capture.Dispose(); capture = null; delay = 850;
                        }
                        continue;
                    }
                    lastFrame = now;
                    bool force = Interlocked.Exchange(ref manual, 0) != 0;
                    using (var tiny = frame.Resize(new Size(80, 45), 0, 0, InterpolationFlags.Nearest))
                    {
                        var avg = Cv2.Mean(tiny);
                        if (avg.Val0 + avg.Val1 + avg.Val2 > 7) lastLight = now;
                        else if (now - lastLight > 4500 && !force)
                        {
                            Pause("검은 화면 감지 · 보더리스 모드 또는 이미지 열기를 사용하세요.");
                            tracker.ResetVotes(); delay = 800; continue;
                        }
                    }
                    var layout = LayoutFinder.Find(frame, cfg.Gear);
                    if (layout.Kind is Screen.Other or Screen.Round)
                        layout = layout with { Gear = cfg.Gear == 0 ? gears.Read(layout.Gear) : cfg.Gear };
                    Analysis? a = null;
                    var phase = layout.Label;
                    if (layout.IsResult || layout.Kind == Screen.Round)
                    {
                        if (!tracker.Settled || force || layout.Kind == Screen.Round || layout.Kind != tracker.LastScreen)
                        {
                            lock (ocrGate) a = analyzer.Read(frame, songs(), cfg, layout);
                            if (a.Result != null && cfg.KeepReviewImage && (!a.Result.Trusted || force))
                                a = a with { Result = a.Result with { Preview = ReviewImage.Crops(frame, a) } };
                        }
                        if (layout.Kind == Screen.Round) { phase = "대전 · 라운드 추적 중"; delay = 105; }
                        else { delay = tracker.Settled ? 340 : 105; phase = tracker.Settled ? "결과 확인 완료" : $"{layout.Label} · 확인 중"; }
                    }
                    MenuProfile? card = null;
                    bool readName = cfg.ReadProfile && !force && layout.Kind is Screen.Select or Screen.Other;
                    if (readName && reader.Due(now))
                    {
                        lock (ocrGate) card = analyzer.ReadMenu(frame);
                    }
                    if (ct.IsCancellationRequested || settings() != cfg || foreground() != game) { reader.Reset(); continue; }
                    if (force && a == null) a = new Analysis(layout, null, [], "보이는 영역에서 지원하는 결과를 찾지 못했습니다.");
                    var currentSize = Desktop.Client(game);
                    if (Math.Abs(currentSize.Width - frame.Width) > 2 || Math.Abs(currentSize.Height - frame.Height) > 2)
                    {
                        tracker.ResetVotes(); reader.Reset(); delay = 95; continue;
                    }
                    string? detected = null;
                    if (!readName) reader.Reset();
                    else if (reader.Due(now)) detected = reader.Observe(card, cfg.GameNick, now);
                    var actions = layout.Kind == Screen.MatchResult
                        ? tracker.ObserveSummary(layout, a?.Rounds ?? [], now, force)
                        : tracker.Observe(layout, a?.Result, now, force);
                    foreach (var p in actions) save(p);
                    if (force) phase = a?.Result is not { HasReading: true } ? "결과 미인식 · 화면 인식 탭 확인" : actions.Count == 0 ? "이미 처리된 플레이입니다" : "검토함에 저장했습니다";
                    BitmapSource? preview = null;
                    if (a != null && (force || now - lastPicture > 950 || tracker.Settled))
                    {
                        using var marked = ReviewImage.Mark(frame, a);
                        preview = Bitmap(marked); lastPicture = now;
                    }
                    lastState = "";
                    if (tracker.MissingRoundData) phase = "대전 종료 · 경기 중 RATE 미확인";
                    if (tracker.Retrying > 0) phase = $"곡명·재킷 불일치 · 재확인 {tracker.Retrying}/{JacketRetry.Limit}";
                    update(new Feed(game, phase, frame.Width, frame.Height, layout, a, preview, clock.ElapsedMilliseconds - now, force, tracker.Settled, tracker.MissingRoundData, detected, tracker.Retrying));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    capture?.Dispose(); capture = null;
                    Pause($"캡처 재시도 · {ex.GetType().Name} 0x{ex.HResult:X8}");
                    delay = 4200;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { End(); }
    }
    public void Dispose() { lock (ocrGate) analyzer.Dispose(); }
}
