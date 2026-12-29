using System.Windows;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Recognition;
using VTrack.Storage;
namespace VTrack;

public partial class MainWindow
{
    readonly List<Task> tasks = [];
    readonly SemaphoreSlim network = new(1,1);
    readonly SemaphoreSlim assets = new(1,1);
    bool started;
    volatile bool requestFull;
    volatile bool playing;
    Feed? lastFeed;
    string? hudKey;
    string? syncIssue;

    void Ui(Action action)
    {
        if (lifetime.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        Dispatcher.InvokeAsync(() => { if (!closing) action(); });
    }
    void BeginServices()
    {
        if (started || test || preferences.Profile <= 0) return;
        started = true;
        tasks.Add(Task.Run(async () =>
        {
            try { await store.Jackets.Load(catalog,null,null,lifetime.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Ui(() => Notify("일부 재킷을 읽을 수 없습니다.")); }
            Ui(() => { LoadCatalog(); Reload(); });
            await loop.Run(lifetime.Token);
        }));
        tasks.Add(Task.Run(() => ProcessNetwork(lifetime.Token)));
        tasks.Add(Task.Run(() => MaintainCatalog(lifetime.Token)));
    }
    void OnFrame(Feed f)
    {
        playing = f.Width > 0;
        Ui(() =>
        {
            var lastReading = lastFeed?.Progress;
            lastFeed = f;
            if (f.Layout.Kind == Recognition.Screen.Loading || f.InPlay || f.Hwnd == 0 ||
                f.Progress != null && lastReading == null && sendingSelection?.IsCompleted != false ||
                notice?.ResultOnly == true && !f.Layout.IsResult && !f.Suspended) notice = null;
            UpdateShortcut();
            if (f.Failure != null) ShowNotice("화면 인식 확인 필요",f.Failure,resultOnly:f.Layout.IsResult);
            if (f.Layout.Kind == Recognition.Screen.Loading) result.Clear();
            if (f.Width > 0 || f.Hwnd == 0)
                ShowTrack(f.SelectedSong);
            result.Observe(f);
            if (f.Width == 0 && f.Message.Contains("연결할 수 없")) ProblemMessage(f.Message,"캡처 방식 확인");
            else if (f.Width > 0 && Problem.Text.StartsWith("게임 화면")) ProblemMessage("");
            if (f.DetectedNick is { } nick && preferences.ReadProfile && !editAccount)
            {
                Save(preferences.WithProfileName(nick));
                ShowName();
            }
            DrawOverlay();
        });
    }
    internal void ShowTrack(Song? song)
    {
        if (Equals(SelectedTrack.Tag, song)) return;
        SelectedTrack.Tag = song;
        SelectedTrack.Visibility = ShowWhen(song != null);
        TrackArt.Source = store.Jackets.Image(song?.Title);
        TrackName.Text = song == null ? "" : $"{song.Name}    ·    {song.Composer}";
        TrackName.ToolTip = TrackName.Text;
    }
    void OnSave(Play p)
    {
        var cfg = preferences;
        if (p.Profile <= 0 || p.Rewind && !cfg.SaveRewind) return;
        var db = catalog;
        p = p with { Session = sessionId };
        bool valid = p.Complete(db) && p.CanAuto(cfg);
        if (!valid && string.IsNullOrWhiteSpace(p.Reason)) p = p with { Reason = "본인 또는 채보와 최종 기록을 확인해 주세요." };
        try
        {
            var row = store.Save(p,db,!valid,valid,visibleResult:true);
            if (row == null) return;
            string? warning = store.Attach(row.Play);
            long saved = Environment.TickCount64;
            Ui(() =>
            {
                long dispatched = Environment.TickCount64;
                if (preferences.Profile != row.Play.Profile) return;
                if (lastFeed?.Progress != null) lastFeed = lastFeed with { Progress = null };
                if (!editAccount)
                {
                    notice = null;
                    if (preferences.ShowOverlay) result.Saved(row,Environment.TickCount64,preferences.OverlaySeconds);
                    if (row.Status == States.Review && !row.Play.Late)
                        ShowNotice("기록 인식 실패 · 검토함",Recognition.ReviewIssues.Explain(row.Play),play:row.Play);
                    else if (row.Status != States.Review) HideNotice(this,new RoutedEventArgs());
                }
                if (warning != null) ProblemMessage(warning);
                DrawOverlay();
                if (p.Timing is { } timing && result.Id == row.Play.Id && overlay.IsVisible)
                    _ = timing.WriteLatest(store.Root,saved,dispatched,Environment.TickCount64);
                RefreshPlay(row.Play.Id);
            });
        }
        catch (Exception ex)
        {
            Ui(() => ProblemMessage("기록을 저장하지 못했습니다. 저장 공간을 확인해 주세요. " + Sync.SafeError(ex)));
        }
    }
    void UploadChanged(string id)
    {
        var latest = store.Get(id);
        Ui(() =>
        {
            if (latest?.Play.Profile != preferences.Profile) return;
            if (result.Id == id) result.Refresh(latest,Environment.TickCount64);
            if (store.NeedsKey(preferences.Profile))
            {
                ProblemMessage("인증 파일을 다시 선택해 주세요.","파일 교체");
                Reload();
            }
            else RefreshPlay(id);
            DrawOverlay();
        });
    }
    void DrawOverlay()
    {
        var pref = preferences;
        var now = Environment.TickCount64;
        var feed = lastFeed;
        if (pref.ShowOverlay && !editAccount && notice is { } msg && msg.Profile == pref.Profile && msg.Until > now &&
            feed != null && !feed.InPlay && (!msg.ResultOnly || feed.Layout.IsResult) &&
            feed.Hwnd != 0 && Desktop.GetForegroundWindow() == feed.Hwnd)
        {
            string key = $"message/{msg.Until}/{msg.Title}";
            if (hudKey != key) { overlay.PopulateMessage(msg.Title,msg.Text); hudKey = key; }
            overlay.Place(Desktop.Client(feed.Hwnd),pref,Desktop.GetDpiForWindow(feed.Hwnd),default);
            return;
        }
        if (pref.ShowOverlay && !editAccount && feed is { Progress: { } reading, Width: > 0 } &&
            feed.Layout.IsResult && feed.Layout.Kind == reading.View.Kind && !feed.Suspended && !feed.Settled &&
            reading.Visible(pref.Profile,now) && feed.Hwnd != 0 && Desktop.GetForegroundWindow() == feed.Hwnd)
        {
            string key = reading.Checking ? "checking" : "reading";
            if (hudKey != key) { overlay.PopulateMessage(reading.Title,reading.Body); hudKey = key; }
            overlay.Place(Desktop.Client(feed.Hwnd),pref,Desktop.GetDpiForWindow(feed.Hwnd),feed.Layout);
            return;
        }
        if (pref.ShowOverlay && !editAccount && feed is { Layout.Kind: Recognition.Screen.Loading, SelectedSong: { } track, Width: > 0 } &&
            feed.Hwnd != 0 && Desktop.GetForegroundWindow() == feed.Hwnd)
        {
            string loading = $"loading/{track.Title}";
            if (hudKey != loading) { overlay.PopulateLoading(track); hudKey = loading; }
            overlay.Place(Desktop.Client(feed.Hwnd),pref,Desktop.GetDpiForWindow(feed.Hwnd),feed.Layout);
            return;
        }
        if (!pref.ShowOverlay || !result.Visible(now) || result.Current == null || feed == null || feed.Width == 0 ||
            feed.Hwnd == 0 || Desktop.GetForegroundWindow() != feed.Hwnd || result.Current.Play.Profile != pref.Profile)
        {
            if (overlay.IsVisible) overlay.Hide();
            if (!result.Visible(now)) result.Clear();
            hudKey = null;
            return;
        }
        string stamp = $"{result.Id}/{result.Current.Status}/{pref.GameNick}";
        if (stamp != hudKey) { overlay.Populate(result.Current,pref.GameNick); hudKey = stamp; }
        overlay.Place(Desktop.Client(feed.Hwnd),pref,Desktop.GetDpiForWindow(feed.Hwnd),feed.Layout with { Gear = result.Current.Play.Gear });
    }

    async Task ProcessNetwork(CancellationToken ct)
    {
        long due = 0;
        int profile = 0;
        int[]? retry = null;
        bool full = false;
        while (!ct.IsCancellationRequested)
        {
            bool processed = false;
            await network.WaitAsync(ct);
            try
            {
                var cfg = preferences;
                if (cfg.Profile != profile) { profile = cfg.Profile; due = 0; retry = null; full = false; }
                if (!store.NeedsKey(profile))
                {
                    processed = await sync.ProcessOne(cfg,catalog,ct);
                    if (!processed && (requestFull || Environment.TickCount64 >= due))
                    {
                        if (requestFull) { retry = null; full = true; requestFull = false; }
                        var info = await sync.Refresh(cfg,full,ct,retry);
                        retry = info.Failed.Length > 0 ? info.Failed : null;
                        if (retry == null) full = false;
                        due = Environment.TickCount64 + (retry != null ? 45000L : 900000L);
                        Ui(() =>
                        {
                            if (cfg.Profile != preferences.Profile) return;
                            if (info.Nick != cfg.Nick) Save(preferences with { Nick = info.Nick });
                            syncIssue = info.Failed.Length > 0 ? string.Join(" · ",info.Failed.Select(b => b + "B")) + " 다시 시도 예정" : null;
                            SyncState.Text = syncIssue ?? $"4B · 5B · 6B · 8B    최고 기록 {store.RemoteCount(cfg.Profile):N0}개";
                            SyncAgain.IsEnabled = true;
                            if (store.NeedsKey(cfg.Profile))
                            {
                                ProblemMessage("닉네임과 인증 파일을 다시 확인해 주세요.","파일 교체");
                                Reload();
                            }
                        });
                    }
                }
                else Ui(() => SyncAgain.IsEnabled = true);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                Ui(() => { SyncAgain.IsEnabled = true; SyncState.Text = Sync.SafeError(ex); });
                due = Environment.TickCount64 + 45000;
            }
            finally { network.Release(); }
            await Task.Delay(processed ? 450 : 1350,ct);
        }
    }
    void SyncAll(object sender,RoutedEventArgs e)
    {
        if (store.NeedsKey(preferences.Profile)) { ReplaceAccount(sender,e); return; }
        SyncState.Text = "전체 기록을 동기화하고 있습니다.";
        SyncAgain.IsEnabled = false; requestFull = true;
    }
    async Task MaintainCatalog(CancellationToken ct)
    {
        await Task.Delay(4500,ct);
        while (!ct.IsCancellationRequested)
        {
            long age = DateTimeOffset.UtcNow.ToUnixTimeSeconds()-store.LastSongs;
            if (!playing && (age >= 86400 || age < 0 || store.Jackets.Count < catalog.Songs.Length))
                await UpdateCatalog(false,ct);
            await Task.Delay(TimeSpan.FromMinutes(10),ct);
        }
    }
    void RefreshSongs(object sender,RoutedEventArgs e)
    {
        RefreshCatalog.IsEnabled = false;
        tasks.Add(Task.Run(() => UpdateCatalog(true,lifetime.Token)));
    }
    async Task UpdateCatalog(bool manual,CancellationToken ct)
    {
        await assets.WaitAsync(ct);
        try
        {
            Ui(() => { RefreshCatalog.IsEnabled = false; CatalogState.Text = "곡 목록을 확인하고 있습니다."; });
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (manual || now - store.LastSongs is < 0 or >= 86400)
            {
                var set = await api.Songs(ct);
                try { store.UpdatePacks(await api.Packs(ct)); }
                catch (Exception e) when (!ct.IsCancellationRequested && e is ApiFailure or HttpRequestException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException) { }
                store.UpdateSongs(set.Json);
                store.LastSongs = now;
                catalog = store.Songs();
            }
            var changes = new Progress<JacketProgress>(status =>
            {
                if (status.Ready % 20 == 0) Ui(() => CatalogState.Text = $"재킷 {status.Ready:N0} / {status.Total:N0}장");
            });
            var loaded = await store.Jackets.Load(catalog,api,changes,ct,() => !manual && playing);
            Ui(() =>
            {
                LoadCatalog(); Reload();
                if (manual) Notify(loaded.Failed == 0 ? "곡 목록과 재킷을 갱신했습니다." : "받지 못한 재킷은 다음에 다시 시도합니다.");
            });
            if (!playing) await RecheckInbox(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Ui(() => { CatalogState.Text = "최근에 저장한 곡 목록을 사용합니다."; if (manual) Notify(Sync.SafeError(ex)); });
        }
        finally { assets.Release(); Ui(() => RefreshCatalog.IsEnabled = true); }
    }
}
