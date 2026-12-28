using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using VTrack.Archive;
using VTrack.Capture;
using VTrack.Storage;
using VTrack.Ui;

namespace VTrack;

public partial class MainWindow
{
    bool applying, limitEdit, authOnly;
    (int Id,string Token)? selectedAccount;
    static readonly int[] durations = [3,5,8,10,15];

    void InitSettings()
    {
        Corner.ItemsSource = new[] { "왼쪽 위","오른쪽 위","왼쪽 아래","오른쪽 아래" };
        Duration.ItemsSource = durations.Select(n => $"{n}초").ToArray();
        Gear.ItemsSource = new[] { "자동 감지","왼쪽","가운데","오른쪽" };
        Side.ItemsSource = new[] { "닉네임 자동","왼쪽만","오른쪽만" };
        CaptureMethod.ItemsSource = new[] { "자동", "게임 창 영역", "Windows 캡처" };
    }
    void ApplySettings()
    {
        applying = true;
        var cfg = preferences;
        AccountName.Text = cfg.Nick;
        SyncState.Text = $"4B · 5B · 6B · 8B    최고 기록 {store.RemoteCount(cfg.Profile):N0}개";
        PinSwitch.IsChecked = !cfg.ReadProfile;
        PinBox.Visibility = ShowWhen(!cfg.ReadProfile);
        PinInput.Text = cfg.ReadProfile ? cfg.FixedNick : cfg.GameNick;
        ShowName();
        RewindSwitch.IsChecked = cfg.SaveRewind;
        OverlaySwitch.IsChecked = cfg.ShowOverlay;
        CaptureMethod.SelectedIndex = Enum.IsDefined(cfg.CaptureMode) ? (int)cfg.CaptureMode : 0;
        ShortcutButton.Content = ShortcutLabel(cfg);
        Corner.SelectedIndex = Math.Clamp(cfg.Corner,0,3);
        Duration.SelectedIndex = Array.IndexOf(durations,cfg.OverlaySeconds) is int i && i >= 0 ? i : 2;
        Gear.SelectedIndex = Math.Clamp(cfg.Gear,0,3); Side.SelectedIndex = Math.Clamp(cfg.Side,0,2);
        AvoidGear.IsChecked = cfg.AvoidGear;
        HudScale.Value = cfg.Scale; HudOpacity.Value = cfg.Opacity;
        SizeLabel.Text = $"{cfg.Scale}%"; AlphaLabel.Text = $"{cfg.Opacity}%";
        ResetLimit();
        ChooseTheme(store.Dark);
        applying = false;
    }
    void Save(Preferences cfg)
    {
        store.Settings = cfg;
        preferences = store.Settings;
    }
    void ChooseTheme(bool dark)
    {
        bool old = applying; applying = true;
        (dark ? FirstDark : FirstLight).IsChecked = true;
        (dark ? Dark : Light).IsChecked = true;
        DarkTick.Visibility = ShowWhen(dark); LightTick.Visibility = ShowWhen(!dark);
        FirstDark.SetResourceReference(BorderBrushProperty,dark ? "Accent" : "Line");
        FirstLight.SetResourceReference(BorderBrushProperty,dark ? "Line" : "Accent");
        if (handle != 0) Desktop.DarkTitle(handle,dark);
        Chart.InvalidateVisual();
        applying = old;
    }
    void ThemeChanged(object sender,RoutedEventArgs e)
    {
        if (!ready || applying) return;
        bool dark = ((RadioButton)sender).Tag?.ToString() == "dark";
        store.Dark = dark;
        Palette.Apply(dark);
        ChooseTheme(dark);
    }
    void StartSetup(bool change,bool replace)
    {
        batchRetry?.Cancel();
        editAccount = change;
        authOnly = replace;
        ArchiveName.Text = change && !replace ? "" : preferences.Nick;
        ArchiveName.IsReadOnly = false;
        selectedAccount = null;
        AccountFile.Text = "account.txt";
        AccountFile.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        SetupError.Visibility = Visibility.Collapsed;
        CancelSetup.Visibility = ShowWhen(change);
        Connect.Content = replace ? "인증 파일 교체" : "연결하고 시작하기";
        Connect.IsDefault = true;
        Main.Visibility = Visibility.Collapsed;
        Setup.Visibility = Visibility.Visible;
        result.Clear(); overlay.Hide();
        ArchiveName.Focus();
    }
    void ChangeAccount(object sender,RoutedEventArgs e) => StartSetup(true,false);
    void ReplaceAccount(object sender,RoutedEventArgs e) => StartSetup(true,true);
    void BackToAccount(object sender,RoutedEventArgs e)
    {
        selectedAccount = null; editAccount = false;
        Connect.IsDefault = false;
        Main.Visibility = Visibility.Visible;
        Setup.Visibility = Visibility.Collapsed;
    }
    void SetupMessage(string message)
    {
        SetupError.Text = message;
        SetupError.Visibility = Visibility.Visible;
    }
    void ChooseFile(object sender,RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "account.txt 선택",Filter = "인증 파일 (account.txt)|account.txt|텍스트 파일|*.txt",CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            selectedAccount = Vault.ReadFile(dialog.FileName);
            AccountFile.Text = "account.txt    ·    선택됨";
            AccountFile.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            SetupError.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            selectedAccount = null; AccountFile.Text = "account.txt"; SetupMessage(Sync.SafeError(ex));
        }
    }
    async void ConnectAccount(object sender,RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ArchiveName.Text)) { SetupMessage("V-ARCHIVE 닉네임을 입력해 주세요."); return; }
        if (selectedAccount is not { } account) { SetupMessage("account.txt를 먼저 선택해 주세요."); return; }
        if (authOnly && account.Id != preferences.Profile) { SetupMessage("현재 연결된 계정의 인증 파일을 선택해 주세요."); return; }
        Connect.IsEnabled = CancelSetup.IsEnabled = PickFile.IsEnabled = ArchiveName.IsEnabled = false;
        SetupError.Visibility = Visibility.Collapsed;
        var work = LinkAccount(ArchiveName.Text,account);
        tasks.Add(work);
        try { await work; }
        catch (Exception ex) { SetupMessage(Sync.SafeError(ex)); }
        finally { Connect.IsEnabled = CancelSetup.IsEnabled = PickFile.IsEnabled = ArchiveName.IsEnabled = true; }
    }
    internal async Task LinkAccount(string nickname,(int Id,string Token) account)
    {
        await network.WaitAsync(lifetime.Token);
        try
        {
            var next = await sync.Connect(nickname,account,lifetime.Token);
            preferences = next;
            BatchStatus.Visibility = Visibility.Collapsed;
            selectedAccount = null;
            group = trendKey = trendPlay = null;
            currentReview = null; reviewImages.Clear(); viewItems.Clear();
            GalleryCacheClear();
            foreach (var bar in new[] { PlayFilter,TrendFilter,ImageFilter }) bar.Reset(false);
            periods[0] = periods[1] = 0;
            ProblemMessage("");
            EnterApp();
            if (!test)
            {
                BeginServices();
                requestFull = true;
            }
        }
        finally { network.Release(); }
    }
    void ShowName()
    {
        var cfg = preferences;
        PlayerName.Text = cfg.GameNick.Length > 0 ? cfg.GameNick : "닉네임 미확인";
        PinnedIcon.Visibility = ShowWhen(!cfg.ReadProfile);
        var auto = cfg.ReadProfile ? cfg.GameNick : cfg.DetectedNick;
        Detected.Text = auto.Length > 0 ? $"자동 인식한 이름    {auto}" : "프리스타일 선곡 또는 온라인 메뉴에서 이름을 확인합니다.";
    }
    void OpenProfile(object sender,RoutedEventArgs e)
    {
        SettingsTab.IsChecked = true; Settings.ScrollToTop();
        if (PinBox.IsVisible) PinInput.Focus(); else PinSwitch.Focus();
    }
    void PinToggled(object sender,RoutedEventArgs e)
    {
        if (applying || !ready) return;
        bool enabled = PinSwitch.IsChecked == true;
        PinBox.Visibility = ShowWhen(enabled);
        if (enabled)
        {
            if (PinInput.Text.Length == 0) PinInput.Text = preferences.GameNick;
            PinInput.Focus(); PinInput.SelectAll();
        }
        else if (!preferences.ReadProfile)
        {
            Save(preferences.ReleaseName()); ShowName();
            Notify("다음 선곡 화면이나 온라인 메뉴에서 닉네임을 다시 확인합니다.");
        }
    }
    void SavePinKey(object sender,KeyEventArgs e) { if (e.Key == Key.Enter) SavePin(sender,e); }
    void SavePin(object sender,RoutedEventArgs e)
    {
        try
        {
            Save(preferences.PinName(PinInput.Text));
            ShowName(); Notify("게임 닉네임을 고정했습니다.");
        }
        catch (ArgumentException ex) { Notify(ex.Message); }
    }
    void ShowOptions(object sender,RoutedEventArgs e)
    {
        Options.Visibility = ShowWhen(!Options.IsVisible);
        MoreSettings.Content = Options.IsVisible ? "접기  ⌃" : "상세 설정  ›";
    }
    void SliderChanged(object sender,RoutedPropertyChangedEventArgs<double> args) => SettingsChanged(sender,args);
    void SettingsChanged(object sender,RoutedEventArgs e)
    {
        if (!ready || applying) return;
        Save(preferences with
        {
            SaveRewind = RewindSwitch.IsChecked == true,
            ShowOverlay = OverlaySwitch.IsChecked == true, Gear = Gear.SelectedIndex,
            CaptureMode = (CaptureMode)CaptureMethod.SelectedIndex,
            Side = Side.SelectedIndex, AvoidGear = AvoidGear.IsChecked == true, Corner = Corner.SelectedIndex,
            Scale = (int)HudScale.Value, Opacity = (int)HudOpacity.Value, OverlaySeconds = durations[Duration.SelectedIndex]
        });
        SizeLabel.Text = $"{preferences.Scale}%"; AlphaLabel.Text = $"{preferences.Opacity}%";
        if (!preferences.ShowOverlay) { notice = null; result.Clear(); overlay.Hide(); }
    }
    void ShowStorage()
    {
        ShowBackup();
        DisplayStorage(store.Captures(preferences.Profile).Where(c => c.Length > 0).ToList());
    }
    List<CaptureItem> storedImages = [];
    internal void DisplayStorage(List<CaptureItem> items)
    {
        storedImages = items;
        static string Size(IEnumerable<CaptureItem> rows) => CaptureItem.Bytes(rows.Sum(i => i.Length));
        ProtectedSize.Text = $"검토함 {Size(items.Where(i => i.Review))}    ·    보관함 {Size(items.Where(i => i.Pinned))}    ·    보호 용량 {Size(items.Where(i => i.Protected))} (중복 제외)";
        PreviewStorage();
        StorageUsed.Text = $"{items.Count:N0}장    ·    {CaptureItem.Bytes(items.Sum(i => i.Length))} / {CaptureItem.Bytes(preferences.LimitMb * 1_000_000L)}";
    }
    void PreviewStorage()
    {
        if (!int.TryParse(LimitInput.Text,out int mb) || mb is < 500 or > 10000)
            LimitPlan.Text = "500~10,000 MB 사이의 값을 입력해 주세요.";
        else if (mb == preferences.LimitMb) LimitPlan.Text = "";
        else
        {
            var plan = CleanupPlan.For(preferences.Profile,storedImages,mb * 1_000_000L);
            LimitPlan.Text = !plan.Possible ? "보호 용량이 한도를 넘습니다. 먼저 검토를 마치거나 보관을 해제해 주세요." :
                plan.Remove.Length == 0 ? "삭제할 캡처본이 없습니다." :
                $"적용 시 오래된 캡처 {plan.Remove.Length:N0}장({CaptureItem.Bytes(plan.Freed)}) 삭제 예정 · 플레이 기록은 유지됩니다.";
        }
        LimitPlan.Visibility = ShowWhen(LimitPlan.Text.Length > 0);
    }
    void ResetLimit()
    {
        limitEdit = true;
        Limit.Value = preferences.LimitMb;
        LimitInput.Text = preferences.LimitMb.ToString();
        ApplyStorage.IsEnabled = false;
        PreviewStorage();
        limitEdit = false;
    }
    void LimitTyped(object sender,TextChangedEventArgs e)
    {
        if (!ready || limitEdit) return;
        limitEdit = true;
        if (int.TryParse(LimitInput.Text,out int mb) && mb is >= 500 and <= 10000)
        {
            Limit.Value = mb; ApplyStorage.IsEnabled = mb != preferences.LimitMb;
        }
        else ApplyStorage.IsEnabled = false;
        PreviewStorage();
        limitEdit = false;
    }
    void LimitChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready || limitEdit) return;
        LimitInput.Text = ((int)Limit.Value).ToString();
    }
    void LimitKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SetLimit(sender,e);
        if (e.Key == Key.Escape) ResetLimit();
    }
    bool Confirm(string message) => MessageBox.Show(this,message,"VTrack",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel) == MessageBoxResult.OK;
    void SetLimit(object sender,RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(LimitInput.Text,out int mb) || mb is < 500 or > 10000) { Notify("500~10,000 MB 범위에서 입력해 주세요."); return; }
            var plan = store.PreviewLimit(preferences.Profile,mb);
            if (!plan.Possible) { Notify("검토 중이거나 보관한 화면이 새 한도보다 큽니다. 먼저 검토하거나 보관을 해제해 주세요."); return; }
            if (plan.Remove.Length > 0 && !Confirm($"오래된 캡처 {plan.Remove.Length:N0}장({CaptureItem.Bytes(plan.Freed)})을 삭제합니다. 플레이 기록은 유지됩니다. 계속할까요?")) return;
            store.ApplyLimit(plan);
            preferences = store.Settings;
            Notify($"최대 저장 용량을 {mb:N0} MB로 설정했습니다.");
        }
        catch (Exception ex) { Notify(Sync.SafeError(ex)); }
        finally { ResetLimit(); ShowStorage(); }
    }
    void OpenLicense(object sender, RoutedEventArgs e)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { Notify("설치 폴더에서 LICENSE.txt 파일을 열어 주세요."); }
    }
    void OpenFolder(object sender,RoutedEventArgs e) => Explore(null);
    void Explore(CaptureItem? item)
    {
        try
        {
            if (!store.Explore(preferences.Profile,item)) Notify("파일을 찾을 수 없어 계정 폴더를 열었습니다.");
        }
        catch { Notify("캡처 폴더를 열 수 없습니다. 설정에서 경로를 복사하고 폴더 권한을 확인해 주세요."); }
    }
    void CopyFolder(object sender,RoutedEventArgs e)
    {
        try { Clipboard.SetText(store.CaptureFolder(preferences.Profile)); Notify("폴더 경로를 복사했습니다."); }
        catch { Notify("클립보드를 사용할 수 없습니다."); }
    }
    string BackupPath => Path.Combine(store.Root,"Backups");
    void ShowBackup()
    {
        try
        {
            var folder = new DirectoryInfo(BackupPath);
            var last = folder.Exists ? folder.EnumerateFiles("backup-*.db").MaxBy(f => f.LastWriteTimeUtc) : null;
            BackupState.Text = last == null ? "아직 백업하지 않았습니다." : $"최근 백업   {last.LastWriteTime:yyyy.MM.dd  HH:mm}";
            BackupFolder.IsEnabled = folder.Exists;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            BackupState.Text = "백업 폴더를 확인할 수 없습니다.";
        }
    }
    void OpenBackups(object sender,RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BackupPath) { UseShellExecute = true })?.Dispose(); }
        catch { Notify("백업 폴더를 열 수 없습니다."); }
    }
    void Backup(object sender,RoutedEventArgs e)
    {
        try { store.BackupDatabase(); ShowBackup(); Notify("기록 DB를 백업했습니다."); }
        catch { Notify("백업을 완료하지 못했습니다. 로컬 저장 공간을 확인해 주세요."); }
    }
    void Export(object sender,RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "CSV 파일|*.csv", FileName = $"VTrack-{DateTime.Now:yyyyMMdd}.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var output = new StreamWriter(dialog.FileName,false,new UTF8Encoding(true));
            WriteCsv(output,history);
            Notify($"플레이 기록 {history.Count:N0}건을 내보냈습니다.");
        }
        catch { Notify("내보낼 위치와 파일 권한을 확인해 주세요."); }
    }
    internal static void WriteCsv(TextWriter output,IEnumerable<Row> data)
    {
        static string Field(string value)
        {
            var safe = value.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            if (safe.TrimStart().FirstOrDefault() is '=' or '+' or '-' or '@') safe = "'" + safe;
            return "\"" + safe.Replace("\"","\"\"") + "\"";
        }
        output.WriteLine("시각,곡번호,곡명,작곡가,DLC,모드,버튼,난이도,레벨,판정,정확도,콤보,BREAK,저장 상태,출처");
        foreach (var r in data)
            output.WriteLine(string.Join(',',new[] { r.Date.ToString("O"),r.Play.Title.ToString() ?? "",r.Name,r.Author,r.Dlc,r.Mode,
                r.Play.Button.ToString() ?? "",r.Play.Pattern ?? "",r.Level.ToString() ?? "",r.Judge,r.Rate,r.Combo,
                r.Play.Breaks.ToString() ?? "",r.Status,r.Play.Reviewed ? "수동 확인" : r.Play.Source }.Select(Field)));
    }
}
