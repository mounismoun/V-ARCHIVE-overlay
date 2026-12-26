using System.Windows;
using Microsoft.Win32;
using VTrack.Archive;
using VTrack.Storage;
using VTrack.Recognition;
namespace VTrack;

public partial class MainWindow
{
    void ApplySettings()
    {
        changing = true;
        var p = preferences;
        Nickname.Text = p.Nick;
        Gear.SelectedIndex = p.Gear; Side.SelectedIndex = p.Side; Corner.SelectedIndex = p.Corner;
        Zoom.Value = p.Scale; Alpha.Value = p.Opacity;
        GameNick.Text = p.GameNick;
        DetectNick.IsChecked = p.ReadProfile;
        ShowNickMode();
        OverlayOn.IsChecked = p.ShowOverlay;
        AvoidGear.IsChecked = p.AvoidGear;
        StartOn.IsChecked = p.AutoStart;
        KeepReview.IsChecked = p.KeepReviewImage;
        B4.IsChecked = p.Buttons.Contains(4); B5.IsChecked = p.Buttons.Contains(5);
        B6.IsChecked = p.Buttons.Contains(6); B8.IsChecked = p.Buttons.Contains(8);
        LinkLabels();
        changing = false;
    }
    void LinkLabels()
    {
        var p = preferences;
        ZoomLabel();
        bool linked = p.Profile > 0, hasKey = false;
        try { hasKey = !test && linked && vault.Load(p.Profile) != null; }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        LinkInfo.Text = linked ? $"{p.Nick}   ·   서버 기록 {store.RemoteCount(p.Profile):N0}개" : "닉네임으로 기존 기록을 불러올 수 있습니다.";
        CredInfo.Text = hasKey ? "Windows 자격 증명 관리자에 인증키가 저장되어 있습니다." : "계정을 연결한 다음 V-ARCHIVE 클라이언트의 인증 파일을 선택하세요.";
        AccountFile.IsEnabled = Disconnect.IsEnabled = RefreshRemote.IsEnabled = linked;
        AccountFile.Content = hasKey ? "인증키 삭제" : "account.txt 연결";
        Auto.IsEnabled = hasKey;
        Auto.IsChecked = hasKey && p.AutoUpload;
        AutoOpen.IsEnabled = hasKey && p.AutoUpload;
        AutoOpen.IsChecked = AutoOpen.IsEnabled && p.AutoOpen;
        if (jacketWork?.IsCompleted != false) ShowJacketCount();
    }
    void ZoomLabel() { ScaleText.Text = $"{Zoom.Value:0}%"; OpacityText.Text = $"{Alpha.Value:0}%"; }
    void SaveSettings(Preferences p) { store.Settings = p; preferences = p; }
    void ShowNickMode()
    {
        GameNick.IsReadOnly = preferences.ReadProfile;
        GameNickHint.Text = !preferences.ReadProfile ? "게임에 표시되는 이름을 직접 입력하세요." :
            preferences.GameNick.Length == 0 ? "프리스타일 선곡 또는 온라인 메뉴에서 프로필을 기다립니다." :
            "직접 수정하려면 자동 인식을 끄세요.";
    }
    internal void AcceptProfileName(string name)
    {
        var next = preferences.WithProfileName(name);
        if (next == preferences || !SettingsPage.IsEnabled) return;
        bool disabled = preferences.AutoOpen;
        SaveSettings(next);
        GameNick.Text = next.GameNick;
        ShowNickMode();
        LinkLabels();
        Notify($"DJMAX 닉네임 인식 · {next.GameNick}" + (disabled ? "   ·   오픈 매치 자동 업로드를 껐습니다." : ""));
    }
    void SimpleSettingChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || changing || closing) return;
        if (sender == OverlayOn) pin = hidden = false;
        SaveSettings(preferences with
        {
            Gear = Math.Max(0, Gear.SelectedIndex),
            Side = Math.Max(0, Side.SelectedIndex),
            GameNick = GameNick.Text.Trim(),
            AutoGameNick = DetectNick.IsChecked == true,
            AutoOpen = preferences.AutoOpen && preferences.GameNick == GameNick.Text.Trim() && sender != DetectNick,
            Corner = Math.Max(0, Corner.SelectedIndex),
            Scale = (int)Zoom.Value,
            Opacity = (int)Alpha.Value,
            KeepReviewImage = KeepReview.IsChecked == true,
            ShowOverlay = OverlayOn.IsChecked == true,
            AvoidGear = AvoidGear.IsChecked == true,
            AutoStart = StartOn.IsChecked == true
        });
        if (sender == GameNick || sender == DetectNick || sender == Side) { ShowNickMode(); LinkLabels(); }
        ZoomLabel();
    }
    void ApplyRecognition(object sender, RoutedEventArgs e) { SimpleSettingChanged(sender, e); Notify("인식 설정을 저장했습니다."); }
    int[] ButtonsSelected()
    {
        var checks = new[] { B4.IsChecked, B5.IsChecked, B6.IsChecked, B8.IsChecked };
        var selected = Format.Buttons.Where((_, i) => checks[i] == true).ToArray();
        if (selected.Length == 0) throw new InvalidDataException("동기화할 버튼을 하나 이상 선택하세요.");
        return selected;
    }
    void ButtonFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || changing || closing) return;
        if (B4.IsChecked != true && B5.IsChecked != true && B6.IsChecked != true && B8.IsChecked != true)
        {
            ((System.Windows.Controls.CheckBox)sender).IsChecked = true;
            Notify("동기화할 버튼을 하나 이상 선택하세요. 자동 업로드는 별도로 끌 수 있습니다.");
            return;
        }
        SaveSettings(preferences with { Buttons = ButtonsSelected() });
    }
    async Task Exclusive(Func<CancellationToken, Task> change)
    {
        if (test || closing) return;
        SettingsPage.IsEnabled = false;
        try
        {
            await syncLock.WaitAsync(lifetime.Token);
            try { await change(lifetime.Token); }
            finally { syncLock.Release(); }
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        finally
        {
            if (!closing) { SettingsPage.IsEnabled = true; LinkLabels(); RenderData(); }
        }
    }
    async void ConnectClick(object sender, RoutedEventArgs args)
    {
        string nick = Nickname.Text.Trim(), token = OpenToken.Password.Trim();
        OpenToken.Clear();
        await Exclusive(async ct =>
        {
            var selected = ButtonsSelected();
            var cfg = await sync.Connect(preferences with { Nick = nick, Buttons = selected }, token, ct);
            if (cfg.Profile != preferences.Profile)
            {
                result.Clear(); Preview.Source = null; NoPreview.Visibility = Visibility.Visible; ScanDetail.Text = ScanSize.Text = "";
            }
            SaveSettings(cfg); ApplySettings();
            await sync.Refresh(cfg, true, ct, selected[0]);
            Notify($"{cfg.Nick} 계정의 기록을 불러왔습니다.");
        });
    }
    async void RefreshClick(object sender, RoutedEventArgs args) => await Exclusive(async ct =>
    {
        var cfg = preferences with { Buttons = ButtonsSelected() };
        var nick = await sync.Refresh(cfg, true, ct);
        SaveSettings(cfg with { Nick = nick });
        Nickname.Text = nick; Notify("기록을 동기화했습니다.");
    });
    async void DisconnectClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "이 계정의 저장된 인증키를 삭제하고 로컬 전용으로 전환할까요? 기존 플레이 기록은 같은 계정으로 연결하면 다시 볼 수 있습니다.", "계정 연결 해제", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Exclusive(ct =>
        {
            store.HaltUploads(preferences.Profile, "계정 연결 해제");
            vault.Remove(preferences.Profile); vault.Remove(preferences.Profile, true);
            SaveSettings(preferences with { Nick = "", UserNo = null, AutoUpload = false });
            ApplySettings();
            Preview.Source = null; NoPreview.Visibility = Visibility.Visible; ScanDetail.Text = ScanSize.Text = "";
            result.Clear();
            Notify("로컬 전용으로 전환했습니다.");
            return Task.CompletedTask;
        });
    }
    async void AuthClick(object sender, RoutedEventArgs e)
    {
        await Exclusive(async ct =>
        {
            var cfg = preferences;
            if (vault.Load(cfg.Profile) != null)
            {
                if (MessageBox.Show(this, "저장한 등록 인증키를 삭제하고 자동 전송을 중지할까요? 원본 account.txt는 유지됩니다.", "인증키 삭제", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                store.HaltUploads(cfg.Profile, "인증키 삭제");
                SaveSettings(cfg with { AutoUpload = false });
                vault.Remove(cfg.Profile);
                Notify("인증키를 삭제했습니다."); return;
            }
            var dialog = new OpenFileDialog { Title = "V-ARCHIVE 인증 파일 선택", Filter = "V-ARCHIVE 계정|account.txt|텍스트 파일|*.txt" };
            if (dialog.ShowDialog(this) != true) return;
            if (new FileInfo(dialog.FileName).Length > 2048) throw new InvalidDataException("인증 파일 형식을 확인하세요.");
            var (id, secret) = Vault.Parse(await File.ReadAllTextAsync(dialog.FileName, ct));
            if (id != cfg.Profile) throw new InvalidDataException("파일과 조회 계정의 유저 번호가 다릅니다.");
            await api.Get(cfg.Nick, cfg.Buttons[0], ct, id, 0);
            vault.Put(id, secret);
            Notify("계정 번호가 일치합니다. 등록 인증키를 저장했습니다.");
        });
    }
    void AutoClick(object sender, RoutedEventArgs e)
    {
        if (!ready || changing) return;
        bool auto = Auto.IsChecked == true;
        if (auto && MessageBox.Show(this, $"{preferences.Nick} 계정에 새로 감지한 일반 판정 기록을 자동 전송할까요?\n\n정확한 판독과 서버 재조회를 통과한 기록만 전송합니다. 보류 중인 이전 자동 전송도 재개합니다.", "자동 업로드", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        { Auto.IsChecked = false; return; }
        SaveSettings(preferences with { AutoUpload = auto, AutoOpen = false }); LinkLabels(); RenderData();
    }
    void AutoOpenClick(object sender, RoutedEventArgs e)
    {
        if (!ready || changing || closing) return;
        bool enable = AutoOpen.IsChecked == true;
        if (enable && string.IsNullOrWhiteSpace(preferences.GameNick))
        {
            AutoOpen.IsChecked = false; Notify("화면 인식에서 DJMAX 닉네임을 먼저 설정하세요."); return;
        }
        if (enable && MessageBox.Show(this, $"게임 닉네임 {preferences.GameNick}과 일치하는 오픈 매치의 신규·개선 기록을 {preferences.Nick} 계정으로 자동 전송할까요?", "오픈 매치 업로드", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        { AutoOpen.IsChecked = false; return; }
        SaveSettings(preferences with { AutoOpen = enable });
    }
    void ShowJacketCount() => SongsInfo.Text = $"곡 사전 {catalog.Songs.Length:N0}곡    ·    재킷 {store.Jackets.Count:N0}장";
    void UpdateSongs(object sender, RoutedEventArgs e)
    {
        if (jacketWork?.IsCompleted == false) { jacketCancel?.Cancel(); return; }
        if (test || closing) return;
        jacketCancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        jacketWork = RefreshJackets(true, jacketCancel.Token);
    }
    async Task RefreshJackets(bool download, CancellationToken ct)
    {
        UpdateDb.IsEnabled = download;
        UpdateDb.Content = download ? "갱신 중지" : "재킷 확인 중";
        SongsInfo.Text = download ? "곡 목록을 불러오는 중" : "저장된 재킷을 확인하는 중";
        try
        {
            if (download)
            {
                var data = await api.Songs(ct);
                ct.ThrowIfCancellationRequested();
                store.UpdateSongs(data.Json);
                catalog = new Catalog(data.Songs.Songs, store.Jackets);
            }
            var progress = new Progress<JacketProgress>(s =>
            {
                if (closing || jacketWork?.IsCompleted != false) return;
                SongsInfo.Text = $"재킷 {s.Ready:N0} / {s.Total:N0}   ·   새로 저장 {s.Fetched}   ·   실패 {s.Failed}";
            });
            var summary = await Task.Run(() => store.Jackets.Load(catalog, download ? api : null, progress, ct), ct);
            if (download) Notify(summary.Ready == summary.Total ?
                $"곡 DB 갱신 완료 · 재킷 {summary.Ready}장 중 {summary.Fetched}장 새로 저장" :
                $"곡 DB 저장 완료 · 재킷 {summary.Total - summary.Ready}장 미수신. 다음 갱신 때 다시 받습니다.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { Notify("갱신 중지 · 저장한 재킷은 유지합니다."); }
        catch (Exception ex) { Notify("곡 DB·재킷 갱신 오류 · " + Sync.SafeError(ex)); }
        finally
        {
            jacketCancel?.Dispose(); jacketCancel = null;
            if (!closing)
            {
                UpdateDb.IsEnabled = true; UpdateDb.Content = "곡 DB·재킷 갱신";
                ShowJacketCount(); RenderData();
            }
        }
    }
    async void ExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = $"VTrack-{DateTime.Today:yyyyMMdd}.json", Filter = "내 기록|*.json", AddExtension = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var records = store.Recent(preferences.Profile, false, null, -1).Select(r => r.Play with { Left = null, Right = null, Preview = null });
            await File.WriteAllTextAsync(dialog.FileName, Format.Encode(records));
            Notify("확정한 기록을 JSON으로 내보냈습니다.");
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
    }
    async Task BackgroundSync(CancellationToken ct)
    {
        long next = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var cfg = preferences;
                if (cfg.Profile > 0)
                {
                    await syncLock.WaitAsync(ct);
                    try
                    {
                        if (preferences.Profile != cfg.Profile) continue;
                        bool changed = await sync.ProcessOne(cfg, catalog, ct);
                        if (changed)
                        {
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (closing) return;
                                if (!store.Settings.AutoUpload && preferences.AutoUpload)
                                {
                                    preferences = store.Settings; Notify("인증 오류로 자동 전송을 중단했습니다.");
                                }
                                RenderData(); LinkLabels();
                            });
                        }
                        if (Environment.TickCount64 > next)
                        {
                            next = Environment.TickCount64 + 900000;
                            var nick = await sync.Refresh(cfg, false, ct);
                            await Dispatcher.InvokeAsync(() =>
                            {
                                if (closing) return;
                                if (preferences.Profile == cfg.Profile && preferences.Nick != nick) SaveSettings(preferences with { Nick = nick });
                                LinkLabels(); RenderData();
                            });
                        }
                    }
                    finally { syncLock.Release(); }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                if (!closing) await Dispatcher.InvokeAsync(() => Notify("동기화 보류 · " + Sync.SafeError(ex)));
                next = Environment.TickCount64 + 180000;
            }
            try { await Task.Delay(3500, ct); } catch (OperationCanceledException) { break; }
        }
    }
}
