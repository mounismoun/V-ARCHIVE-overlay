using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using Microsoft.Win32;
using VTrack.Storage;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Ui;

namespace VTrack;

public partial class MainWindow : Window
{
    readonly Store store;
    readonly Api api = new();
    readonly Vault vault = new();
    readonly Sync sync;
    readonly MonitorLoop loop;
    readonly Overlay overlay;
    internal string SessionId { get; } = Guid.NewGuid().ToString("N");
    readonly DateTime started = DateTime.Now;
    readonly CancellationTokenSource lifetime = new();
    readonly DispatcherTimer hudTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    readonly DispatcherTimer bannerTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly bool test;
    readonly SemaphoreSlim syncLock = new(1);
    CancellationTokenSource? monitorCancel;
    Task? running, worker;
    Task? importing, jacketWork;
    CancellationTokenSource? jacketCancel;
    bool ready, closing, closed, changing, keysActive;
    bool hot8, hot9;
    IntPtr handle;
    volatile Catalog catalog;
    volatile Preferences preferences;
    Feed? feed;
    bool previewing, pin, hidden;
    long previewUntil;
    readonly ResultStatus result = new();
    List<LedgerRow> recent = [];
    bool IsRunning => running != null && !running.IsCompleted;
    bool Reviewing => ReviewTab.IsChecked == true;
    internal MainWindow(Store data, bool forTest = false)
    {
        store = data; test = forTest;
        preferences = store.Settings;
        catalog = store.Songs();
        sync = new(store, api, vault);
        InitializeComponent();
        overlay = new() { Jackets = store.Jackets };
        loop = new MonitorLoop(() => catalog, () => preferences, OnFrame, OnSave);
        Gear.ItemsSource = new[] { "자동 감지", "왼쪽", "가운데", "오른쪽" };
        Side.ItemsSource = new[] { "닉네임 자동 인식", "왼쪽 기록", "오른쪽 기록" };
        Corner.ItemsSource = new[] { "왼쪽 위", "오른쪽 위", "왼쪽 아래", "오른쪽 아래" };
        Filter.ItemsSource = new[] { "모든 버튼", "4B", "5B", "6B", "8B" };
        Filter.SelectedIndex = 0;
        var work = SystemParameters.WorkArea;
        if (work.Height < Height) Height = work.Height;
        if (work.Width < Width) Width = work.Width;
        SessionTime.Text = started.ToString("HH:mm") + " 시작";
        ApplySettings();
        Navigate(HomeTab, new RoutedEventArgs());
        UpdateButtons();
        RenderData();
        ready = true;
        SourceInitialized += InitializeDesktop;
        Loaded += LoadedWindow;
        Closing += ClosingWindow;
        bannerTimer.Tick += (_, _) => { Banner.Visibility = Visibility.Collapsed; bannerTimer.Stop(); };
        hudTimer.Tick += (_, _) => DrawOverlay();
    }
    void InitializeDesktop(object? sender, EventArgs args)
    {
        handle = new WindowInteropHelper(this).Handle;
        Desktop.DarkTitle(handle);
        if (test) return;
        HwndSource.FromHwnd(handle)?.AddHook(HandleKey);
    }
    void Hotkeys(bool active)
    {
        if (test || active == keysActive) return;
        keysActive = active;
        if (!active)
        {
            if (hot8) Desktop.UnregisterHotKey(handle, 8);
            if (hot9) Desktop.UnregisterHotKey(handle, 9);
            hot8 = hot9 = false;
            return;
        }
        HotkeyInfo.Text = "";
        foreach (int n in new[] { 8, 9 })
        {
            bool ok = Desktop.RegisterHotKey(handle, n, 0x4006, (uint)(0x6F + n));
            if (n == 8) hot8 = ok; else hot9 = ok;
            if (!ok) HotkeyInfo.Text += $"Ctrl + Shift + F{n} 키를 사용할 수 없습니다. ";
        }
    }
    async void LoadedWindow(object sender, RoutedEventArgs args)
    {
        if (test) return;
        hudTimer.Start();
        jacketWork = RefreshJackets(false, lifetime.Token);
        await jacketWork;
        if (closing) return;
        if (preferences.AutoStart) await ToggleMonitor();
        worker = Task.Run(() => BackgroundSync(lifetime.Token));
    }
    async void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        IsEnabled = false;
        hudTimer.Stop(); bannerTimer.Stop();
        overlay.Close();
        Hotkeys(false);
        lifetime.Cancel(); monitorCancel?.Cancel();
        try
        {
            await Task.WhenAll(running ?? Task.CompletedTask, worker ?? Task.CompletedTask, importing ?? Task.CompletedTask, jacketWork ?? Task.CompletedTask);
            await syncLock.WaitAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        monitorCancel?.Dispose();
        loop.Dispose(); store.Dispose(); api.Dispose(); lifetime.Dispose();
        closed = true;
        _ = Dispatcher.BeginInvoke(Close);
    }
    IntPtr HandleKey(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message == 0x0312 && feed is { Hwnd: var game } && game != 0 && Desktop.GetForegroundWindow() == game && IsRunning)
        {
            if ((int)w == 8) loop.Request();
            if ((int)w == 9)
            {
                if (pin || overlay.IsVisible) { pin = false; hidden = true; }
                else { pin = true; hidden = false; }
            }
            handled = true;
        }
        return 0;
    }
    void DrawOverlay()
    {
        long now = Environment.TickCount64;
        if (previewing && now >= previewUntil)
        {
            previewing = false; PreviewButton.Content = "오버레이 미리보기"; RenderHud();
        }
        var f = feed;
        Hotkeys(IsRunning && f != null && f.Hwnd != 0 && Desktop.GetForegroundWindow() == f.Hwnd);
        if (previewing && Desktop.GetForegroundWindow() == handle)
        {
            overlay.Place(Desktop.Client(handle), preferences, Desktop.GetDpiForWindow(handle), default); return;
        }
        if (!IsRunning || f == null || f.Hwnd == 0 || Desktop.GetForegroundWindow() != f.Hwnd || hidden ||
            !(pin || preferences.ShowOverlay && result.Visible(now)))
        {
            if (overlay.IsVisible) overlay.Hide();
            return;
        }
        overlay.Place(Desktop.Client(f.Hwnd), preferences, Desktop.GetDpiForWindow(f.Hwnd), f.Layout);
    }
    void PreviewClick(object sender, RoutedEventArgs e)
    {
        previewing = !previewing;
        previewUntil = Environment.TickCount64 + 7000;
        PreviewButton.Content = previewing ? "미리보기 닫기" : "오버레이 미리보기";
        RenderHud();
        DrawOverlay();
    }
    void Notify(string message)
    {
        if (closing) return;
        Feedback.Text = message; Banner.Visibility = Visibility.Visible;
        bannerTimer.Stop(); bannerTimer.Start();
    }
    void OnFrame(Feed f)
    {
        if (closing) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsRunning || closing) return;
            feed = f;
            if (f.DetectedNick != null) AcceptProfileName(f.DetectedNick);
            if (result.Observe(f, Environment.TickCount64)) RenderHud();
            Status.Text = f.Width > 0 ? $"{f.Message}    ·    {f.Width} × {f.Height}" + (f.Layout.Gear == 0 ? "" : $"    ·    기어 {GearLabel(f.Layout.Gear)}") : f.Message;
            StatusDot.Fill = f.Width > 0 ? Row.Mint : Row.Gold;
            if (f.Scan != null) ShowScan(f);
            else if (f.Width > 0 && Preview.Source == null) ScanSize.Text = $"{f.Width} × {f.Height} · {f.Layout.Label}";
        });
    }
    static string GearLabel(int g) => g switch { 1 => "왼쪽", 2 => "가운데", 3 => "오른쪽", _ => "탐색 중" };
    void ShowScan(Feed f)
    {
        string data = $"{f.Width} × {f.Height}  ·  {f.Layout.Label}";
        var area = f.Layout.Frame;
        if (area.Width > 0) data += $"\n{(f.Layout.Kind == Screen.Round ? "점수판" : "분석 영역")} {area.Width} × {area.Height}";
        if (f.Hwnd != 0) data += $"  ·  {f.TimeMs} ms";
        ScanSize.Text = data;
        ScanDetail.Text = f.Scan?.Detail ?? f.Message;
        if (f.Scan?.Result is { } p)
        {
            ScanDetail.Text = $"{p.Name}\n{p.ChartLabel}\n" + (p.Battle ?
                (p.OpenMatch ? p.Mode : $"기어 {GearLabel(p.Gear)}   ·   라운드 {p.Round}") +
                $"\n왼쪽   {Format.Rate(p.Left?.Rate)}   BREAK {p.Left?.Breaks}" +
                (p.MainPanel ? "" : $"\n오른쪽   {Format.Rate(p.Right?.Rate)}   BREAK {p.Right?.Breaks}") :
                $"{Format.Rate(p.Rate)}    {p.Combo}\n원점수  {p.Raw?.ToString() ?? "미확인"}") +
                (p.Trusted ? "" : "\n" + p.Reason);
            if (f.Retrying > 0) ScanDetail.Text += "\n" + f.Message;
            else if (!p.Conflict && p.Jacket != null) ScanDetail.Text += "\n" + p.SongCheck;
        }
        if (f.Preview != null) { Preview.Source = f.Preview; NoPreview.Visibility = Visibility.Collapsed; }
    }
    void OnSave(Play p)
    {
        var cfg = preferences;
        if (cfg.Profile != p.Profile) return;
        var row = store.Save(p with { Session = SessionId }, catalog, !p.Trusted || !p.Complete(catalog), cfg.AutoUpload && cfg.Buttons.Contains(p.Button ?? 0));
        if (row == null || closing) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (closing || preferences.Profile != row.Play.Profile) return;
            result.Saved(row, Environment.TickCount64);
            RenderData();
        });
    }
    void UpdateButtons()
    {
        MonitorText.Text = IsRunning ? "감지 중지" : "감지 시작";
        MonitorIcon.Text = IsRunning ? "\uE71A" : "\uE768";
        Toggle.Background = IsRunning ? Row.Make(37, 45, 64) : Row.Mint;
        Toggle.Foreground = IsRunning ? Brushes.White : Row.Make(8, 31, 32);
        if (!IsRunning) Hotkeys(false);
        Status.Text = IsRunning ? "DJMAX 연결 준비 중" : "자동 감지가 꺼져 있습니다";
        StatusDot.Fill = IsRunning ? Row.Gold : Row.Soft;
    }
    async Task ToggleMonitor()
    {
        Toggle.IsEnabled = false;
        try
        {
            if (IsRunning)
            {
                monitorCancel!.Cancel();
                await running!;
                feed = null; pin = hidden = false; result.Clear(); RenderHud();
            }
            else
            {
                monitorCancel?.Dispose();
                monitorCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var token = monitorCancel.Token;
                running = Task.Run(() => loop.Run(token));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        finally { Toggle.IsEnabled = true; UpdateButtons(); }
    }
    async void ToggleClick(object sender, RoutedEventArgs e) => await ToggleMonitor();
    void Navigate(object sender, RoutedEventArgs e)
    {
        if (HistoryPage == null || SettingsPage == null) return;
        HistoryPage.Visibility = sender == HomeTab || sender == ReviewTab ? Visibility.Visible : Visibility.Collapsed;
        ScanPage.Visibility = sender == ScanTab ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == OptionsTab ? Visibility.Visible : Visibility.Collapsed;
        Hero.Visibility = Reviewing ? Visibility.Collapsed : Visibility.Visible;
        Toolbar.Margin = Reviewing ? new Thickness(0, 0, 0, 14) : new Thickness(0, 20, 0, 14);
        AddButton.Visibility = Reviewing ? Visibility.Collapsed : Visibility.Visible;
        if (ready)
        {
            if (sender == OptionsTab) LinkLabels();
            Search.Clear(); Filter.SelectedIndex = 0;
            RenderData();
        }
    }
    void RenderData()
    {
        int id = preferences.Profile;
        recent = store.Recent(id, false, null, 5);
        var counts = store.Counts(id);
        int reviewCount = store.Recent(id, true, null, -1).Count(r => r.Play.HasReading);
        ReviewTab.Content = reviewCount == 0 ? "검토함" : $"검토함  {reviewCount}";
        var sessionPlays = store.Recent(id, false, SessionId, -1);
        int best = sessionPlays.Count(r => r.Play.Improved);
        PlayCount.Text = sessionPlays.Count.ToString();
        BestCount.Text = best.ToString();
        ComboCount.Text = sessionPlays.Count(r => r.Play.Mc == true).ToString();
        PlaySummary.Text = $"PERFECT PLAY  {sessionPlays.Count(r => r.Play.Rate == 10000)}     ·     전송 대기  {counts.Pending}     ·     검토  {reviewCount}";
        UserLabel.Text = preferences.Profile == 0 ? "로컬 전용" : $"{preferences.Nick}   ·   " + (preferences.AutoUpload ? "자동 업로드" : "수동 업로드");
        HeroJacket.Source = store.Jackets.Image(recent.FirstOrDefault()?.Play.Title);
        if (recent.FirstOrDefault() is { } first)
        {
            var row = new Row(first); var p = row.Play;
            ScoreLine.Visibility = Visibility.Visible;
            HeroTag.Text = $"최근 플레이    /    {p.ChartLabel}";
            HeroTitle.Text = p.Name;
            HeroScore.Text = row.Rate;
            HeroDiff.Text = row.Change; HeroDiff.Foreground = row.DiffColor;
            HeroSub.Text = $"{row.Combo}   ·   {row.Status}" + (p.Prior == null ? "" : $"   ·   이전 최고 {Format.Rate(p.Prior)}");
        }
        else
        {
            ScoreLine.Visibility = Visibility.Collapsed;
            HeroTag.Text = "기록 준비";
            HeroTitle.Text = "첫 플레이를 기다리고 있어요";
            HeroSub.Text = "DJMAX를 창 모드 또는 보더리스로 실행하세요.\n프리스타일 결과 화면에서 기록이 자동 저장됩니다.";
            HeroScore.Text = HeroDiff.Text = "";
        }
        RenderHud(); RenderList();
    }
    void RenderHud()
    {
        var row = result.Id == null ? null : store.Get(result.Id);
        if (row?.Play.Profile != preferences.Profile) row = null;
        result.Refresh(row, Environment.TickCount64);
        if (previewing && Desktop.GetForegroundWindow() == handle)
            overlay.Populate(new LedgerRow(new Play { Name = "DIE IN", Title = 553, Button = 6, Pattern = "SC", Judge = "NM", Rate = 9957, Mc = true, Prior = 9942 }, States.Posted, ""), "미리보기");
        else overlay.Populate(row, result.Phase, result.Candidate);
    }
    void RenderList()
    {
        if (PlayList == null) return;
        int? filter = Filter.SelectedIndex > 0 ? Format.Buttons[Filter.SelectedIndex - 1] : null;
        var query = Search.Text.Trim();
        Placeholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        ListTitle.Text = Reviewing ? "확인이 필요한 기록" : "전체 기록";
        ShowEmpty.Visibility = Reviewing ? Visibility.Visible : Visibility.Collapsed;
        var rows = store.Recent(preferences.Profile, Reviewing, null, -1)
            .Where(r => !Reviewing || ShowEmpty.IsChecked == true || r.Play.HasReading)
            .Where(r => (!filter.HasValue || r.Play.Button == filter) && r.Play.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(r => new Row(r, store.Jackets)).ToList();
        PlayList.ItemsSource = rows;
        ListCount.Text = rows.Count + "건";
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool filtered = filter.HasValue || query.Length > 0;
        EmptyTitle.Text = filtered ? "조건에 맞는 기록이 없습니다" : Reviewing ? "검토할 기록이 없습니다" : "아직 저장된 기록이 없습니다";
        EmptyText.Text = filtered ? "버튼이나 검색어를 바꿔 보세요." : Reviewing ? "불확실한 판독과 직접 불러온 이미지는 여기에서 확인합니다." : "결과 스크린샷을 끌어 놓으면 게임 없이도 인식을 확인할 수 있어요.";
        KeyHint.Text = rows.Count > 0 ? "두 번 클릭    상세 / 확인" : "Ctrl + Shift + F9    오버레이";
    }
    void ShowEmptyClick(object sender, RoutedEventArgs e) => RenderList();
    void FilterChanged(object sender, SelectionChangedEventArgs e) { if (ready) RenderList(); }
    void SearchChanged(object sender, TextChangedEventArgs e) { if (ready) RenderList(); }
    void RowOpen(object sender, MouseButtonEventArgs e) { if (PlayList.SelectedItem is Row r) Edit(r.Data); }
    void RowKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && PlayList.SelectedItem is Row r) Edit(r.Data); }
    void AddClick(object sender, RoutedEventArgs e) => Edit(null);
    void Edit(LedgerRow? row)
    {
        var dialog = new RecordWindow(catalog, store, preferences, SessionId, row) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            RenderData(); Notify(dialog.ActionText);
        }
    }
    void ImportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "DJMAX 스크린샷|*.png;*.jpg;*.jpeg;*.bmp;*.webp", Multiselect = true };
        if (dlg.ShowDialog(this) == true) StartImport(dlg.FileNames);
    }
    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) StartImport(paths);
    }
    void StartImport(string[] files)
    {
        if (importing is { IsCompleted: false }) { Notify("이미지를 분석하고 있습니다."); return; }
        importing = Import(files);
    }
    async Task Import(string[] files)
    {
        int added = 0, skip = 0, failed = 0, profile = preferences.Profile;
        foreach (var path in files)
        {
            if (closing || profile != preferences.Profile) break;
            try
            {
                if (!new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }.Contains(Path.GetExtension(path).ToLowerInvariant()) || new FileInfo(path).Length > 48 * 1024 * 1024)
                { failed++; continue; }
                var f = await Task.Run(() => loop.Inspect(path));
                if (closing || profile != preferences.Profile) break;
                ShowScan(f);
                if (f.Scan?.Result is not { } play) { failed++; continue; }
                foreach (var item in f.Scan.Rounds ?? [play])
                {
                    var stored = store.Save(item with { Session = SessionId, At = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds() }, catalog, true, false);
                    if (stored != null) added++; else skip++;
                }
            }
            catch (Exception) { failed++; }
        }
        if (closing) return;
        if (added > 0) ReviewTab.IsChecked = true;
        else if (failed > 0) ScanTab.IsChecked = true;
        RenderData();
        Notify($"검토함 추가 {added}건    ·    중복 {skip}건    ·    미인식 {failed}건" + (added > 0 ? "    /    두 번 클릭해 확인하세요." : ""));
    }
}
